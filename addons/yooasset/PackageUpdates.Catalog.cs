using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace YooAsset;

public sealed record CatalogAsset(string Address, string Path, string Bundle, string[] Tags, string[] Dependencies);
public sealed record CatalogBundle(string Name, string File, long Size, string Sha256, string[] Requires, string[] Tags, string[] Paths);
public sealed record AssetCatalog(string Package, string Platform, int Version, CatalogAsset[] Assets, CatalogBundle[] Bundles)
{
    public static AssetCatalog Parse(byte[] data)
    {
        var catalog = JsonSerializer.Deserialize<AssetCatalog>(data) ?? throw new InvalidDataException("Empty catalog");
        catalog.Validate();
        return catalog;
    }

    public void Validate()
    {
        PackageUpdates.CheckName(Package);
        PackageUpdates.CheckName(Platform);
        if (Version < 1 || Assets is not { Length: > 0 } || Bundles is not { Length: > 0 }) throw new InvalidDataException("Empty build");
        var index = new Dictionary<string, CatalogBundle>(StringComparer.OrdinalIgnoreCase);
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in Bundles)
        {
            PackageUpdates.CheckName(b.Name);
            if (!index.TryAdd(b.Name, b) || b.File != $"Packs/{b.Name}.pck" || b.Size <= 0 || b.Sha256.Length != 64 ||
                !b.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException($"Invalid bundle {b.Name}");
            foreach (var path in b.Paths)
                if (!path.StartsWith("res://", StringComparison.Ordinal) || path.Contains("..") || !paths.TryAdd(path,b.Name))
                    throw new InvalidDataException($"Invalid or duplicate resource {path}");
        }
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Assets)
        {
            if (string.IsNullOrWhiteSpace(a.Address) || !addresses.Add(a.Address) || !index.ContainsKey(a.Bundle) ||
                paths.GetValueOrDefault(a.Path) != a.Bundle || a.Dependencies.Any(d => !paths.ContainsKey(d)))
                throw new InvalidDataException($"Invalid or duplicate address {a.Address}");
        }
        var visited = new HashSet<string>();
        var stack = new HashSet<string>();
        void Visit(string name)
        {
            if (visited.Contains(name)) return;
            if (!stack.Add(name) || !index.TryGetValue(name, out var bundle)) throw new InvalidDataException($"Missing or cyclic bundle {name}");
            foreach (var dep in bundle.Requires) Visit(dep);
            stack.Remove(name);
            visited.Add(name);
        }
        foreach (var b in Bundles) Visit(b.Name);
    }
}
