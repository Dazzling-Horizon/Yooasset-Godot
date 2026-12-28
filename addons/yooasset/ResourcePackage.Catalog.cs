using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace YooAsset;

public sealed record AssetDiagnostic(string Address, string Path, string[] Tags, string? Bundle, string[] Dependencies,
    int References, bool Cached, bool Pending);

public sealed partial class ResourcePackage
{
    private readonly Dictionary<string, CatalogBundle> _bundles = new();
    private readonly Dictionary<string, CatalogAsset> _catalog = new();
    private readonly HashSet<string> _mounted = new();
    private string? _directory;
    public AssetCatalog? Catalog { get; private set; }
    public int MountedCount => _mounted.Count;

    public void LoadCatalog(string? directory = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Catalog != null) throw new InvalidOperationException("Catalog already loaded.");
        var root = directory == null ? null : Path.GetFullPath(directory);
        var path = root == null ? ResolvePath("res://catalog.json") : Path.Combine(root, "catalog.json");
        if (root == null && (Updates == null || !Updates.IsInstalled("res://catalog.json")))
            throw new InvalidOperationException("No active signed catalog.");
        var catalog = AssetCatalog.Parse(File.ReadAllBytes(path));
        if (catalog.Package != PackageName || (root == null && catalog.Version != PackageVersion))
            throw new InvalidDataException("Catalog does not match package or version.");
        if (catalog.Assets.Any(a => _locations.ContainsKey(a.Address))) throw new InvalidOperationException("Address already registered.");
        foreach (var b in catalog.Bundles) _bundles.Add(b.Name, b);
        foreach (var a in catalog.Assets)
        {
            Register(a.Address, a.Path, a.Tags);
            _catalog.Add(a.Address, a);
        }
        Catalog = catalog;
        _directory = root;
    }

    private string? BundlePath(CatalogBundle bundle)
    {
        if (_directory != null) return Path.Combine(_directory, bundle.File);
        string key = "res://" + bundle.File;
        return Updates?.IsInstalled(key) == true ? ResolvePath(key) : null;
    }

    public bool IsAvailable(string location)
    {
        if (!_catalog.TryGetValue(location, out var asset)) return CheckLocationValid(location);
        bool Has(string name) => _mounted.Contains(name) ||
            (File.Exists(BundlePath(_bundles[name])) && _bundles[name].Requires.All(Has));
        return Has(asset.Bundle);
    }

    private string PrepareAsset(string location)
    {
        var info = GetAssetInfo(location);
        if (_catalog.TryGetValue(location, out var asset)) Mount(asset.Bundle);
        return ResolvePath(info.AssetPath);
    }

    private void Mount(string name)
    {
        if (_mounted.Contains(name)) return;
        var bundle = _bundles[name];
        foreach (var dependency in bundle.Requires) Mount(dependency);
        var path = BundlePath(bundle) ?? throw new FileNotFoundException($"Download {name} before loading assets.");
        using (var file = File.OpenRead(path))
            if (file.Length != bundle.Size || Convert.ToHexString(SHA256.HashData(file)) != bundle.Sha256)
                throw new InvalidDataException($"Bundle changed: {name}");
        YooAssets.MountCatalogPack(path, bundle);
        _mounted.Add(name);
    }

    public IReadOnlyList<AssetDiagnostic> Diagnostics()
    {
        return _locations.Values.Select(info =>
        {
            var path = ResolvePath(info.AssetPath);
            _catalog.TryGetValue(info.Location, out var asset);
            _cache.TryGetValue(path, out var cached);
            return new AssetDiagnostic(info.Location, path, info.Tags.ToArray(), asset?.Bundle,
                asset?.Dependencies ?? Array.Empty<string>(), cached?.References ?? 0, cached != null, _pending.ContainsKey(path));
        }).ToArray();
    }
}
