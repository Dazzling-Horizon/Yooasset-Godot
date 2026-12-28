using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace YooAsset;

public sealed partial class ResourcePackage : IDisposable
{
    private sealed class Entry(Resource asset)
    {
        public Resource Asset { get; } = asset;
        public int References;
    }

    private readonly Dictionary<string, AssetInfo> _locations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource<Resource>> _pending = new(StringComparer.Ordinal);
    private readonly List<string> _frame = new();
    private bool _closed;
    public bool IsDisposed => _closed;
    public string PackageName { get; }
    public PackageUpdates? Updates { get; private set; }
    public int PackageVersion => Updates?.ActiveVersion ?? 0;
    public int PendingCount => _pending.Count + _raw.Count;
    public int CachedCount => _cache.Count;
    public int HandleCount { get; private set; }

    public bool ThreadedLoading { get; }
    internal ResourcePackage(string name, bool threadedLoading)
    {
        PackageUpdates.CheckName(name);
        PackageName = name;
        ThreadedLoading = threadedLoading;
    }

    public PackageUpdates ConfigureUpdates(string publicKeyPem, string cacheDirectory, string platform, bool allowTrustedPacks = false)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (Updates != null || _cache.Count != 0 || PendingCount != 0)
            throw new InvalidOperationException("Configure updates once, before loading assets.");
        return Updates = new PackageUpdates(PackageName, platform, publicKeyPem, cacheDirectory, allowTrustedPacks);
    }

    public void Register(string location, string path, params string[] tags)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (string.IsNullOrWhiteSpace(location) || !path.StartsWith("res://", StringComparison.Ordinal)
            || path.Contains("..") || path.Contains('\\'))
            throw new ArgumentException($"Invalid resource mapping: {location} → {path}");
        if (_locations.TryGetValue(location, out var existing))
        {
            if (existing.AssetPath != path || !System.Linq.Enumerable.SequenceEqual(existing.Tags, tags))
                throw new InvalidOperationException($"Duplicate resource location: {location}");
            return;
        }
        _locations.Add(location, new AssetInfo(location, path, Array.AsReadOnly((string[])tags.Clone())));
    }

    public AssetInfo GetAssetInfo(string location) => _locations.TryGetValue(location, out var info)
        ? info : throw new KeyNotFoundException($"Missing resource mapping: {location}");

    public IReadOnlyList<AssetInfo> GetAssetInfos(params string[] tags)
    {
        var list = new List<AssetInfo>();
        foreach (var info in _locations.Values)
        {
            if (tags.Length == 0) { list.Add(info); continue; }
            foreach (var tag in info.Tags)
                if (Array.IndexOf(tags, tag) >= 0) { list.Add(info); break; }
        }
        return list;
    }

    public string ResolvePath(string path)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return Updates?.Resolve(path) ?? path;
    }

    public bool CheckLocationValid(string location)
    {
        if (!_locations.TryGetValue(location, out var info)) return false;
        if (_catalog.ContainsKey(location)) return IsAvailable(location);
        var path = ResolvePath(info.AssetPath);
        return ResourceLoader.Exists(path) || Godot.FileAccess.FileExists(path);
    }

    public byte[] LoadRawFile(string location)
    {
        var path = PrepareAsset(location);
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
            ?? throw new IOException($"Cannot read {path} ({Godot.FileAccess.GetOpenError()})");
        return file.GetBuffer(checked((long)file.GetLength()));
    }

    public AssetHandle<T> LoadAssetSync<T>(string location) where T : Resource
    {
        var path = PrepareAsset(location);
        if (!_cache.TryGetValue(path, out var entry))
        {
            var asset = path.StartsWith("res://", StringComparison.Ordinal) ? ResourceLoader.Load(path) : LoadContent(path);
            if (asset == null) throw new InvalidDataException($"Cannot load {location} ({path})");
            _cache[path] = entry = new Entry(asset);
        }
        return Acquire<T>(location, entry);
    }

    private static Resource LoadContent(string path)
    {
        switch (Path.GetExtension(path))
        {
            case ".png": case ".jpg": case ".webp":
                using (var image = Image.LoadFromFile(path))
                {
                    if (image == null || image.IsEmpty()) throw new InvalidDataException(path);
                    return ImageTexture.CreateFromImage(image);
                }
            case ".wav": return AudioStreamWav.LoadFromFile(path);
            case ".ogg": return AudioStreamOggVorbis.LoadFromFile(path);
            default: throw new InvalidDataException($"Use LoadRawFile for {path}");
        }
    }

    public async Task<AssetHandle<T>> LoadAssetAsync<T>(string location, CancellationToken token = default) where T : Resource
    {
        token.ThrowIfCancellationRequested();
        var path = PrepareAsset(location);
        if (_cache.TryGetValue(path, out var entry)) return Acquire<T>(location, entry);
        // Downloaded images and sound are raw files, not Godot-imported resources.
        if (!path.StartsWith("res://", StringComparison.Ordinal)) return LoadAssetSync<T>(location);
        if (!_pending.TryGetValue(path, out var request))
        {
            if (ThreadedLoading)
            {
                var error = ResourceLoader.LoadThreadedRequest(path);
                if (error != Error.Ok) throw new InvalidOperationException($"Load {location} ({path}): {error}");
            }
            _pending[path] = request = new TaskCompletionSource<Resource>();
        }
        // In owner-thread mode the queued read itself is the cancellation boundary.
        // Avoid dispatching a WaitAsync cancellation continuation to a worker thread.
        var asset = ThreadedLoading ? await request.Task.WaitAsync(token) : await request.Task;
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!_cache.TryGetValue(path, out entry)) _cache[path] = entry = new Entry(asset);
        return Acquire<T>(location, entry);
    }

    private AssetHandle<T> Acquire<T>(string location, Entry entry) where T : Resource
    {
        if (entry.Asset is not T typed) throw new InvalidCastException($"{location} requires {typeof(T).Name}");
        entry.References++;
        HandleCount++;
        return new AssetHandle<T>(this, typed, () => { entry.References--; if (!_closed) HandleCount--; });
    }

    public int UnloadUnusedAssets()
    {
        int removed = 0;
        foreach (var pair in _cache)
            if (pair.Value.References == 0 && _cache.Remove(pair.Key)) removed++;
        return removed;
    }

    public void Update()
    {
        PumpRaw();
        if (_closed || _pending.Count == 0) return;
        _frame.Clear();
        _frame.AddRange(_pending.Keys);
        foreach (var path in _frame)
        {
            if (!_pending.TryGetValue(path, out var request)) continue;
            if (!ThreadedLoading)
            {
                // Interpreter hosts may require all C# script callbacks on the owner thread.
                // Bound work to one scene per frame and retain independent cancellable waiters.
                _pending.Remove(path);
                try
                {
                    var loaded = ResourceLoader.Load(path) ?? throw new IOException($"Load {path} failed.");
                    request.TrySetResult(loaded);
                }
                catch (Exception error) { request.TrySetException(error); }
                return;
            }
            var status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
            _pending.Remove(path);
            var asset = status == ResourceLoader.ThreadLoadStatus.InvalidResource ? null : ResourceLoader.LoadThreadedGet(path);
            if (status == ResourceLoader.ThreadLoadStatus.Loaded && asset != null) request.TrySetResult(asset);
            else request.TrySetException(new IOException($"Load {path}: {status}"));
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        YooAssets.Unregister(this);
        Updates?.Close();
        while (_raw.TryDequeue(out var pending))
        {
            pending.File.Dispose();
            pending.Result.TrySetCanceled();
        }
        HandleCount = 0;
        foreach (var (path, request) in _pending)
        {
            request.TrySetCanceled();
            if (ThreadedLoading) ResourceLoader.LoadThreadedGet(path);
        }
        _pending.Clear();
        _cache.Clear();
        _locations.Clear();
        _catalog.Clear();
        _bundles.Clear();
        _mounted.Clear();
        Catalog = null;
    }
}
