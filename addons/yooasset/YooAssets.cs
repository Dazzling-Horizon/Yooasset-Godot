using System;
using System.Collections.Generic;
using Godot;

namespace YooAsset;

/// <summary>Package registry. Drive Update from Godot's main thread.</summary>
public static class YooAssets
{
    private static readonly Dictionary<string, ResourcePackage> Packages = new(StringComparer.Ordinal);
    private static ResourcePackage[] _snapshot = Array.Empty<ResourcePackage>();
    private static readonly Dictionary<string, string> Mounted = new(StringComparer.OrdinalIgnoreCase);
    internal static void MountCatalogPack(string path, CatalogBundle bundle)
    {
        // PCK mounts are process-global. An older instance cannot be replaced in a running game.
        foreach (var file in bundle.Paths)
            if (Mounted.TryGetValue(file, out var hash) && hash != bundle.Sha256)
                throw new InvalidOperationException($"Restart required to replace {file}");
        if (Mounted.ContainsValue(bundle.Sha256)) return;
        MountTrustedPack(path, replaceFiles: true);
        foreach (var file in bundle.Paths) Mounted[file] = bundle.Sha256;
    }
    public static ResourcePackage? DefaultPackage { get; private set; }
    /// <summary>Godot mounts PCK files process-wide. Only mount trusted local packs before loading assets.</summary>
    public static void MountTrustedPack(string path, bool replaceFiles = false)
    {
        if (!ProjectSettings.LoadResourcePack(path, replaceFiles))
            throw new System.IO.IOException($"Cannot mount resource pack: {path}");
    }
    public static ResourcePackage CreatePackage(string name) => CreatePackage(name, threadedLoading: true);
    public static ResourcePackage CreatePackage(string name, bool threadedLoading)
    {
        var package = new ResourcePackage(name, threadedLoading);
        if (!Packages.TryAdd(name, package)) throw new InvalidOperationException($"Duplicate package: {name}");
        _snapshot = new List<ResourcePackage>(Packages.Values).ToArray();
        DefaultPackage ??= package;
        return package;
    }
    public static ResourcePackage GetPackage(string name) => Packages[name];
    public static ResourcePackage? TryGetPackage(string name) => Packages.GetValueOrDefault(name);
    public static void SetDefaultPackage(ResourcePackage package)
    {
        if (TryGetPackage(package.PackageName) != package) throw new ArgumentException("Unregistered package.");
        DefaultPackage = package;
    }
    public static void Update()
    {
        foreach (var package in _snapshot) package.Update();
    }
    public static void DestroyPackage(string name)
    {
        TryGetPackage(name)?.Dispose();
    }
    internal static void Unregister(ResourcePackage package)
    {
        if (TryGetPackage(package.PackageName) != package) return;
        Packages.Remove(package.PackageName);
        _snapshot = new List<ResourcePackage>(Packages.Values).ToArray();
        if (package == DefaultPackage) DefaultPackage = _snapshot.Length > 0 ? _snapshot[0] : null;
    }
    public static void Destroy()
    {
        foreach (var package in _snapshot) package.Dispose();
    }
}

/// <summary>Releases package ownership only. Never dispose a Godot resource shared with a live node.</summary>
public sealed class AssetHandle<T> : IDisposable where T : Resource
{
    private T? _asset;
    private Action? _release;
    private ResourcePackage? _package;
    internal AssetHandle(ResourcePackage package, T asset, Action release) { _package = package; _asset = asset; _release = release; }
    public bool IsValid => _package is { IsDisposed: false } && _asset != null && GodotObject.IsInstanceValid(_asset);
    public T AssetObject => IsValid ? _asset! : throw new ObjectDisposedException(nameof(AssetHandle<T>));
    public void Release() => Dispose();
    public void Dispose()
    {
        _asset = null;
        _package = null;
        var release = _release;
        _release = null;
        release?.Invoke();
    }
}

public sealed record AssetInfo(string Location, string AssetPath, IReadOnlyList<string> Tags);
