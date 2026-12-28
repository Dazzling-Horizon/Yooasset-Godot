#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Godot;

namespace YooAsset.Editor;

public sealed record Collector(string Name, string Directory, string[] Include, string[] Tags, string[]? Exclude = null);
public sealed record BuildConfig(string Package, string Platform, int Version, Collector[] Groups);
public sealed record BuildResult(string Directory, AssetCatalog Catalog, string Report);

public static class PackBuilder
{
    public const string DefaultConfig = "res://yooasset.build.json";
    public static BuildResult Build(string configPath = DefaultConfig, bool scan = false)
    {
        var config = JsonSerializer.Deserialize<BuildConfig>(File.ReadAllBytes(ProjectSettings.GlobalizePath(configPath)))
            ?? throw new InvalidDataException("Empty build config.");
        PackageUpdates.CheckName(config.Package);
        PackageUpdates.CheckName(config.Platform);
        if (config.Version <= 0 || config.Groups.Length == 0) throw new InvalidDataException("Missing groups or version.");
        var project = ProjectSettings.GlobalizePath("res://");
        var output = Path.Combine(project, "artifacts", "Packs", config.Package, config.Platform);
        string destination = Path.Combine(output, config.Version.ToString());
        var roots = new SortedDictionary<string, (string Path, Collector Rule)>(StringComparer.OrdinalIgnoreCase);
        var rules = new Dictionary<string,Collector>(StringComparer.OrdinalIgnoreCase);
        var deps = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var owners = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var group in config.Groups)
        {
            PackageUpdates.CheckName(group.Name);
            foreach (var tag in group.Tags) PackageUpdates.CheckName(tag);
            if (group.Name.Equals("Shared", StringComparison.OrdinalIgnoreCase) || !rules.TryAdd(group.Name, group))
                throw new InvalidDataException($"Reserved or duplicate group {group.Name}");
            if (!group.Directory.StartsWith("res://", StringComparison.Ordinal) || group.Directory.Contains("..") || group.Directory.Contains('\\'))
                throw new InvalidDataException($"Bad collector root: {group.Directory}");
            var folder = ProjectSettings.GlobalizePath(group.Directory);
            int before = roots.Count;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden, IgnoreInaccessible = false };
            foreach (var file in Directory.EnumerateFiles(folder, "*", options).Order(StringComparer.Ordinal))
            {
                string relative = Path.GetRelativePath(folder, file).Replace('\\','/');
                string path = "res://" + Path.GetRelativePath(project, file).Replace('\\','/');
                if (path.StartsWith("res://artifacts/") || path.Contains("/.") || path.EndsWith(".uid") || path.EndsWith(".import")) continue;
                bool Match(string pattern) => FileSystemName.MatchesSimpleExpression(pattern, relative, true);
                if (!group.Include.Any(Match) || group.Exclude?.Any(Match) == true) continue;
                var address = Path.GetFileNameWithoutExtension(file);
                if (!roots.TryAdd(address, (path, group))) throw new InvalidDataException($"Duplicate address {address}: {roots[address].Path}, {path}");
                Collect(path, group.Name);
            }
            if (roots.Count == before) throw new InvalidDataException($"Collector is empty: {group.Name}");
        }

        void Collect(string path, string owner)
        {
            if (!owners.TryGetValue(path, out var users)) owners[path] = users = new(StringComparer.Ordinal);
            if (!users.Add(owner)) return;
            if (!deps.TryGetValue(path, out var edges))
            {
                if (!path.StartsWith("res://", StringComparison.Ordinal) || path.Contains("..") || !Godot.FileAccess.FileExists(path))
                    throw new FileNotFoundException($"Missing dependency {path}");
                if (Path.GetExtension(path).ToLowerInvariant() is not (".tscn" or ".scn" or ".tres" or ".res" or ".png" or ".svg" or
                    ".jpg" or ".webp" or ".wav" or ".ogg" or ".mp3" or ".ttf" or ".otf" or ".glb" or ".gltf" or ".json" or ".bytes" or ".txt"))
                    throw new InvalidDataException($"Disallowed resource or script: {path}");
                edges = ResourceLoader.Exists(path) ? ResourceLoader.GetDependencies(path)
                    .Select(Resolve).Distinct().Order(StringComparer.Ordinal).ToArray() : Array.Empty<string>();
                deps.Add(path, edges);
            }
            foreach (var edge in edges) Collect(edge, owner);
        }

        string Bundle(string path) => owners[path].Count > 1 ? "Shared" : owners[path].Min!;
        var assets = roots.Select(pair => new CatalogAsset(pair.Key, pair.Value.Path, Bundle(pair.Value.Path),
            pair.Value.Rule.Tags, deps[pair.Value.Path])).ToArray();
        var bundles = new List<CatalogBundle>();
        string staging = Path.Combine(output, ".build-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (!scan)
            {
                Directory.CreateDirectory(Path.Combine(staging, "Packs"));
                File.WriteAllText(Path.Combine(project, "artifacts", ".gdignore"), "");
            }
            foreach (var group in owners.Keys.GroupBy(Bundle).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var paths = group.Order(StringComparer.Ordinal).ToArray();
                string name = group.Key;
                var requires = paths.SelectMany(p => deps[p]).Select(Bundle).Where(n => n != name).Distinct().Order(StringComparer.Ordinal).ToArray();
                string[] tags = name == "Shared" ? new[] { "shared" } : rules[name].Tags;
                var relative = $"Packs/{name}.pck";
                var target = Path.Combine(staging, relative);
                string hash = new('0',64);
                long size = paths.Sum(p => new FileInfo(ProjectSettings.GlobalizePath(p)).Length);
                if (!scan)
                {
                    using (var pack = new PckPacker())
                    {
                        Ensure(pack.PckStart(target), target);
                        var written = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var path in paths)
                            foreach (var part in FileParts(path))
                                if (written.Add(part)) Ensure(pack.AddFile(part, part), part);
                        Ensure(pack.Flush(), target);
                    }
                    using var stream = File.OpenRead(target);
                    hash = Convert.ToHexString(SHA256.HashData(stream));
                    size = stream.Length;
                }
                bundles.Add(new(name, relative, Math.Max(1, size), hash, requires, tags, paths));
            }
            var catalog = new AssetCatalog(config.Package, config.Platform, config.Version, assets, bundles.ToArray());
            catalog.Validate();
            var previous = Directory.Exists(output) ? Directory.GetDirectories(output)
                .Where(d => int.TryParse(Path.GetFileName(d), out var v) && v < config.Version && File.Exists(Path.Combine(d,"catalog.json")))
                .OrderByDescending(d => int.Parse(Path.GetFileName(d))).FirstOrDefault() : null;
            var prior = previous == null ? null : AssetCatalog.Parse(File.ReadAllBytes(Path.Combine(previous,"catalog.json")));
            var report = Describe(catalog, prior, owners, scan);
            if (!scan)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllBytes(Path.Combine(staging, "catalog.json"), bytes);
                File.WriteAllText(Path.Combine(staging, "report.md"), report);
                if (!Directory.Exists(destination)) Directory.Move(staging, destination);
                else if (!File.ReadAllBytes(Path.Combine(destination, "catalog.json")).SequenceEqual(bytes))
                    throw new InvalidOperationException($"Build v{config.Version} already exists with different content. Increment Version.");
                else foreach (var bundle in bundles)
                {
                    using var old = File.OpenRead(Path.Combine(destination, bundle.File));
                    if (Convert.ToHexString(SHA256.HashData(old)) != bundle.Sha256) throw new InvalidDataException("Existing PCK is corrupt.");
                }
            }
            return new(destination, catalog, report);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private static IEnumerable<string> FileParts(string path)
    {
        if (!Godot.FileAccess.FileExists(path + ".import"))
        {
            if (Path.GetExtension(path) is not (".tscn" or ".tres" or ".scn" or ".res" or ".bytes" or ".json" or ".txt"))
                throw new InvalidDataException($"Import {path} with Godot before building.");
            yield return path;
            yield break;
        }
        var cfg = new ConfigFile();
        Ensure(cfg.Load(path + ".import"), path);
        yield return path + ".import";
        bool found = false;
        foreach (var key in cfg.GetSectionKeys("remap").Where(k => k == "path" || k.StartsWith("path.")))
        {
            string imported = cfg.GetValue("remap", key).AsString();
            if (!imported.StartsWith("res://.godot/imported/", StringComparison.Ordinal) || !Godot.FileAccess.FileExists(imported))
                throw new FileNotFoundException($"Missing import {imported}");
            found = true;
            yield return imported;
        }
        if (!found) throw new InvalidDataException($"No platform import for {path}");
    }

    private static string Resolve(string value)
    {
        var parts = value.Split("::");
        var path = parts[0];
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            var id = ResourceUid.TextToId(path);
            if (ResourceUid.HasId(id)) return ResourceUid.GetIdPath(id);
            if (parts.Length >= 3) return parts[^1];
        }
        return path;
    }

    private static void Ensure(Error result, string item)
    {
        if (result != Error.Ok) throw new IOException($"{item}: {result}");
    }

    private static string Describe(AssetCatalog next, AssetCatalog? prior, Dictionary<string,SortedSet<string>> owners, bool scan)
    {
        var lines = new List<string> { $"# {next.Package}  /  {next.Platform}  /  v{next.Version}",
            $"{next.Assets.Length} addresses, {owners.Count} resources, {next.Bundles.Length} bundles",
            scan ? "Source sizes only" : $"Compared with v{prior?.Version ?? 0}", "" };
        var previous = prior?.Bundles.ToDictionary(b => b.Name) ?? new();
        foreach (var bundle in next.Bundles)
        {
            var change = scan ? "scan" : !previous.TryGetValue(bundle.Name, out var old) ? "new" : old.Sha256 == bundle.Sha256 ? "unchanged" : "changed";
            lines.Add($"## {bundle.Name}  /  {change}  /  {bundle.Size:N0} B");
            previous.Remove(bundle.Name);
            foreach (var path in bundle.Paths) lines.Add($"- {path}  ({string.Join(", ", owners[path])})");
            lines.Add("");
        }
        foreach (var name in previous.Keys) lines.Add($"- removed {name}");
        return string.Join("\n", lines);
    }
}
#endif
