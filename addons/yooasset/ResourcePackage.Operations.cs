using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using GFile = Godot.FileAccess;

namespace YooAsset;

/// <summary>Owns a staged or mounted scene. Always dispose on the Godot main thread.</summary>
public sealed class SceneHandle : IDisposable
{
    private readonly AssetHandle<PackedScene> _asset;
    private Node? _instance;
    public bool IsValid => _asset.IsValid;
    public bool IsActive => GodotObject.IsInstanceValid(_instance) && !_instance!.IsQueuedForDeletion();
    public Node Instance => IsActive ? _instance! : throw new InvalidOperationException("Scene is inactive.");

    internal SceneHandle(AssetHandle<PackedScene> asset) => _asset = asset;

    public Node Activate(Node parent)
    {
        if (!IsValid) throw new ObjectDisposedException(nameof(SceneHandle));
        if (!GodotObject.IsInstanceValid(parent) || parent.IsQueuedForDeletion()) throw new ArgumentException("Invalid scene parent.");
        if (IsActive)
        {
            if (_instance!.GetParent() != parent) throw new InvalidOperationException("Already active under a different parent.");
            return _instance;
        }
        var instance = _asset.AssetObject.Instantiate();
        try
        {
            parent.AddChild(instance);
            if (instance.GetParent() != parent) throw new InvalidOperationException("Cannot attach scene.");
            return _instance = instance;
        }
        catch
        {
            if (GodotObject.IsInstanceValid(instance)) instance.QueueFree();
            throw;
        }
    }
    public void Unload() => Dispose();
    public void Dispose()
    {
        if (IsActive) _instance!.QueueFree();
        _instance = null;
        _asset.Dispose();
    }
}

public sealed class AssetGroup<T> : IDisposable where T : Resource
{
    private readonly Dictionary<string,AssetHandle<T>> _handles = new(StringComparer.Ordinal);
    public int Count => _handles.Count;
    public T this[string address] => _handles[address].AssetObject;
    internal void Add(string address, AssetHandle<T> handle) => _handles.Add(address, handle);
    public void Dispose()
    {
        foreach (var handle in _handles.Values) handle.Dispose();
        _handles.Clear();
    }
}

public sealed partial class ResourcePackage
{
    private sealed class RawRequest(GFile file, int size, CancellationToken cancellation)
    {
        public readonly GFile File = file;
        public readonly CancellationToken Cancellation = cancellation;
        public readonly byte[] Data = new byte[size];
        public readonly TaskCompletionSource<byte[]> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Position;
    }

    private readonly Queue<RawRequest> _raw = new();
    /// <summary>One bounded chunk per package per Update. Supports files inside mounted PCKs.</summary>
    public Task<byte[]> LoadRawFileAsync(string location, CancellationToken token = default, int maxBytes = 64 << 20)
    {
        token.ThrowIfCancellationRequested();
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var path = PrepareAsset(location);
        var file = GFile.Open(path, GFile.ModeFlags.Read) ?? throw new IOException($"Cannot open {path}: {GFile.GetOpenError()}");
        try
        {
            if (file.GetLength() > (ulong)maxBytes) throw new InvalidDataException("Raw file exceeds configured limit.");
            var request = new RawRequest(file, checked((int)file.GetLength()), token);
            _raw.Enqueue(request);
            return request.Result.Task;
        }
        catch { file.Dispose(); throw; }
    }

    private void PumpRaw()
    {
        if (!_raw.TryDequeue(out var item)) return;
        try
        {
            if (item.Cancellation.IsCancellationRequested)
            {
                item.File.Dispose();
                item.Result.TrySetCanceled(item.Cancellation);
                return;
            }
            int count = Math.Min(256 * 1024, item.Data.Length - item.Position);
            if (count > 0)
            {
                var chunk = item.File.GetBuffer(count);
                if (chunk.Length != count) throw new EndOfStreamException("Truncated raw file.");
                Buffer.BlockCopy(chunk,0,item.Data,item.Position,count);
                item.Position += count;
            }
            if (item.Position < item.Data.Length) { _raw.Enqueue(item); return; }
            item.File.Dispose();
            item.Result.TrySetResult(item.Data);
        }
        catch (Exception error) { item.File.Dispose(); item.Result.TrySetException(error); }
    }

    public async Task<SceneHandle> LoadSceneAsync(string location, Node? parent = null, CancellationToken token = default)
    {
        var scene = new SceneHandle(await LoadAssetAsync<PackedScene>(location,token));
        try
        {
            token.ThrowIfCancellationRequested();
            if (parent != null) scene.Activate(parent);
            return scene;
        }
        catch { scene.Dispose(); throw; }
    }

    public async Task<AssetGroup<T>> LoadAllAssetsAsync<T>(string tag, CancellationToken token = default,
        Action<int,int>? progress = null) where T : Resource
    {
        ObjectDisposedException.ThrowIf(_closed,this);
        token.ThrowIfCancellationRequested();
        var items = GetAssetInfos(tag);
        var group = new AssetGroup<T>();
        try
        {
            foreach (var info in items)
            {
                group.Add(info.Location, await LoadAssetAsync<T>(info.Location, token));
                progress?.Invoke(group.Count, items.Count);
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(_closed,this);
            }
            return group;
        }
        catch { group.Dispose(); throw; }
    }
}
