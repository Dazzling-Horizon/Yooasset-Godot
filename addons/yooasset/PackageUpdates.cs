using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace YooAsset;

public sealed record ContentFile(string Path, long Size, string Sha256)
{
    public string Blob => Sha256 + System.IO.Path.GetExtension(Path);
}
public sealed record PackageManifest(string Package, string Platform, int Version, ContentFile[] Files, int Format = 1);
public sealed record SignedManifest(byte[] Payload, byte[] Signature);
public readonly record struct DownloadProgress(int Completed, int Total, long Bytes, long TotalBytes);

/// <summary>Signed content snapshots. The previous confirmed snapshot survives a failed launch.</summary>
public sealed class PackageUpdates
{
    private sealed record State(int Current = 0, int Previous = 0, int Pending = 0, bool Trying = false, int Rejected = 0);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(45) };
    private readonly string _root, _key, _package, _platform;
    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);
    private State _state = new();
    private string StatePath => Path.Combine(_root, "state.json");
    private string ManifestPath(int version) => Path.Combine(_root, $"{version}.json");
    private string BlobPath(ContentFile item) => Path.Combine(_root, "blobs", item.Blob);
    public int ActiveVersion { get; private set; }
    public int PendingVersion => _state.Pending;
    public int RejectedVersion => _state.Rejected;
    public string? LastError { get; private set; }
    private bool _busy;

    public PackageUpdates(string name, string platform, string publicKeyPem, string cacheDirectory)
    {
        CheckName(name);
        CheckName(platform);
        _package = name;
        _platform = platform;
        _key = publicKeyPem;
        _root = Path.Combine(Path.GetFullPath(cacheDirectory), name, platform);
        Directory.CreateDirectory(Path.Combine(_root, "blobs"));
        if (File.Exists(StatePath))
        {
            try { _state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(StatePath)) ?? new(); }
            catch (JsonException ex) { LastError = ex.Message; }
        }
        // A process that never reached ConfirmLaunch must not keep trying a bad update.
        if (_state.Trying)
        {
            LastError = $"Unconfirmed launch of version {_state.Pending}. Rolling back.";
            Save(_state with { Pending = 0, Trying = false, Rejected = _state.Pending });
        }
        foreach (var version in new[] { _state.Pending, _state.Current, _state.Previous })
        {
            if (version <= 0) continue;
            try
            {
                var manifest = Verify(File.ReadAllBytes(ManifestPath(version)));
                if (manifest.Version != version || !manifest.Files.All(Cached))
                    throw new InvalidDataException($"Corrupt snapshot {version}");
                foreach (var item in manifest.Files) _paths.Add("res://" + item.Path, BlobPath(item).Replace('\\', '/'));
                ActiveVersion = version;
                break;
            }
            catch (Exception e) when (e is InvalidDataException or IOException or CryptographicException or JsonException or ArgumentException)
            {
                LastError = e.Message;
            }
        }
        if (_state.Pending != 0 && ActiveVersion == _state.Pending) Save(_state with { Trying = true });
        else if (_state.Current != ActiveVersion) Save(new State(ActiveVersion, Rejected: _state.Rejected));
        else if (_state.Pending != 0) Save(_state with { Pending = 0 });
    }

    public void ConfirmLaunch()
    {
        if (_state.Trying) Save(new State(ActiveVersion, _state.Current));
    }

    public void AllowRetry(int version)
    {
        if (version <= 0 || version != RejectedVersion || _busy || _state.Trying)
            throw new InvalidOperationException("Only a quarantined release can be retried.");
        Save(_state with { Rejected = 0 });
    }

    private void CheckRelease(int version, byte[] bytes)
    {
        if (version < Math.Max(ActiveVersion, PendingVersion))
            throw new InvalidDataException("Refusing an older version.");
        if (version <= RejectedVersion && version != ActiveVersion)
            throw new InvalidDataException($"Version {version} quarantined after an unconfirmed launch.");
        var path = ManifestPath(version);
        if (File.Exists(path))
        {
            var previous = File.ReadAllBytes(path);
            try { Verify(previous); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or CryptographicException or ArgumentException)
            {
                if (ActiveVersion == version || PendingVersion == version) throw;
                return;
            }
            if (!SamePayload(previous, bytes))
                throw new InvalidDataException($"Version {version} has different content. Increment the version number.");
        }
    }

    public static bool SamePayload(byte[] first, byte[] second) =>
        JsonSerializer.Deserialize<SignedManifest>(first)!.Payload.AsSpan()
            .SequenceEqual(JsonSerializer.Deserialize<SignedManifest>(second)!.Payload);

    public string Resolve(string resPath) => _paths.GetValueOrDefault(resPath, resPath);

    public static void CheckName(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 100 ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new ArgumentException($"Invalid package name or platform: {value}");
    }

    public static void Validate(PackageManifest manifest)
    {
        CheckName(manifest.Package);
        CheckName(manifest.Platform);
        if (manifest.Format != 1 || manifest.Version <= 0 || manifest.Files is not { Length: > 0 and <= 4096 })
            throw new InvalidDataException("Invalid manifest version or file count.");
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Files)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Path) || item.Path.Length > 240 ||
                item.Path.Split('/').Any(p => p is "" or "." or ".." || p.Contains('\\') || p.Contains(':') || p.StartsWith('.')) ||
                Path.GetExtension(item.Path) is not (".bytes" or ".json" or ".png" or ".jpg" or ".webp" or ".wav" or ".ogg") ||
                item.Sha256 is not { Length: 64 } || !item.Sha256.All(char.IsAsciiHexDigit) ||
                item.Size is < 1 or > 268435456 || !unique.Add(item.Path))
                throw new InvalidDataException($"Invalid or duplicate content: {item?.Path}");
        }
    }

    private PackageManifest Verify(byte[] data)
    {
        var signed = JsonSerializer.Deserialize<SignedManifest>(data) ?? throw new InvalidDataException("Empty manifest.");
        using var verifier = ECDsa.Create();
        verifier.ImportFromPem(_key);
        if (signed.Payload == null || signed.Signature == null ||
            !verifier.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Invalid manifest signature.");
        var manifest = JsonSerializer.Deserialize<PackageManifest>(signed.Payload) ?? throw new InvalidDataException("Empty payload.");
        Validate(manifest);
        if (manifest.Package != _package || manifest.Platform != _platform)
            throw new InvalidDataException("Wrong package or platform.");
        return manifest;
    }

    private bool Cached(ContentFile item)
    {
        var path = BlobPath(item);
        if (!File.Exists(path) || new FileInfo(path).Length != item.Size) return false;
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)) == item.Sha256;
    }

    private void Save(State next)
    {
        WriteAtomic(StatePath, JsonSerializer.SerializeToUtf8Bytes(next));
        _state = next;
    }

    public static void WriteAtomic(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }

    public async Task<ResourceDownloader> RequestPackageVersionAsync(Uri server, CancellationToken token = default)
    {
        if (!server.IsAbsoluteUri || !(server.Scheme == "https" || server.Scheme == "http" && server.IsLoopback)
            || !server.AbsolutePath.EndsWith('/') || server.Query.Length > 0 || server.Fragment.Length > 0 || server.UserInfo.Length > 0)
            throw new ArgumentException("Use an HTTPS directory URL ending in /, or HTTP on loopback.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await Client.GetAsync(new Uri(server, "latest.json"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var data = new MemoryStream();
        var buffer = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token)) != 0)
        {
            if (data.Length + count > 4 * 1024 * 1024) throw new InvalidDataException("Manifest too large.");
            data.Write(buffer, 0, count);
        }
        var bytes = data.ToArray();
        var manifest = Verify(bytes);
        CheckRelease(manifest.Version, bytes);
        var files = manifest.Files.DistinctBy(f => f.Blob).Where(f => !Cached(f)).ToArray();
        return new ResourceDownloader(this, server, bytes, manifest.Version, files);
    }

    public sealed class ResourceDownloader
    {
        private readonly PackageUpdates _owner;
        private readonly Uri _server;
        private readonly byte[] _manifest;
        private readonly ContentFile[] _files;
        public int Version { get; }
        public int TotalDownloadCount => _files.Length;
        public long TotalDownloadBytes { get; }
        internal ResourceDownloader(PackageUpdates owner, Uri server, byte[] data, int version, ContentFile[] files)
        {
            _owner = owner;
            _server = server;
            _manifest = data;
            Version = version;
            _files = files;
            TotalDownloadBytes = files.Sum(f => f.Size);
        }

        public async Task BeginDownloadAsync(Action<DownloadProgress>? progress = null, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (_owner._busy || _owner._state.Trying) throw new InvalidOperationException("Busy or unconfirmed launch.");
            _owner.CheckRelease(Version, _manifest);
            if (Version == Math.Max(_owner.ActiveVersion, _owner.PendingVersion) && _files.Length == 0) return;
            _owner._busy = true;
            try
            {
                long downloaded = 0;
                int done = 0;
                foreach (var item in _files)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_owner.Cached(item))
                    {
                        for (int attempt = 0; ; attempt++)
                        {
                            try { await Fetch(item, token); break; }
                            catch (HttpRequestException) when (attempt < 2) { await Task.Delay(250 << attempt, token); }
                        }
                    }
                    downloaded += item.Size;
                    progress?.Invoke(new(++done, _files.Length, downloaded, TotalDownloadBytes));
                }
                token.ThrowIfCancellationRequested();
                if (!_owner.Verify(_manifest).Files.All(_owner.Cached))
                    throw new InvalidDataException("Missing or corrupt content after download.");
                WriteAtomic(_owner.ManifestPath(Version), _manifest);
                if (Version != _owner.ActiveVersion) _owner.Save(_owner._state with { Pending = Version });
            }
            finally { _owner._busy = false; }
        }

        private async Task Fetch(ContentFile item, CancellationToken token)
        {
            var target = _owner.BlobPath(item);
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                var ct = timeout.Token;
                using var response = await Client.GetAsync(new Uri(_server, "blobs/" + item.Blob), HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long size && size != item.Size)
                    throw new InvalidDataException($"Wrong length: {item.Path}");
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    byte[] buffer = new byte[65536];
                    int count;
                    while ((count = await input.ReadAsync(buffer, ct)) != 0)
                    {
                        total += count;
                        if (total > item.Size) throw new InvalidDataException($"Too large: {item.Path}");
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                }
                if (total != item.Size || Convert.ToHexString(hash.GetHashAndReset()) != item.Sha256)
                    throw new InvalidDataException($"Wrong hash or length: {item.Path}");
                File.Move(temp, target, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
