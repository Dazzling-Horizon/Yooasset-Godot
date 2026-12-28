using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace YooAsset;

public sealed record ContentFile(string Path, long Size, string Sha256)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Tags { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Dependencies { get; init; }
    public string Blob => Sha256 + System.IO.Path.GetExtension(Path);
}
public sealed record PackageManifest(string Package, string Platform, int Version, ContentFile[] Files, int Format = 1);
public sealed record SignedManifest(byte[] Payload, byte[] Signature);
public readonly record struct DownloadProgress(int Completed, int Total, long Bytes, long TotalBytes);

/// <summary>Signed content snapshots. The previous confirmed snapshot survives a failed launch.</summary>
public sealed partial class PackageUpdates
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
    private readonly CancellationTokenSource _lifetime = new();
    private int _jobs;
    private bool _busy => Volatile.Read(ref _jobs) != 0;
    public DownloadOptions Options { get; set; } = new();
    public bool IsTrial => _state.Trying;
    public bool IsInstalled(string path) => _paths.ContainsKey(path);
    internal void Close() => _lifetime.Cancel();
    private sealed record Snapshot(byte[] Payload, byte[] Signature, string[]? Installed);
    private readonly bool _allowPacks;

    public PackageUpdates(string name, string platform, string publicKeyPem, string cacheDirectory, bool allowTrustedPacks = false)
    {
        CheckName(name);
        CheckName(platform);
        _package = name;
        _platform = platform;
        _key = publicKeyPem;
        _allowPacks = allowTrustedPacks;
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
                var installed = ReadInstalled(version);
                if (!installed.All(Cached)) throw new InvalidDataException($"Corrupt snapshot {version}");
                Activate(installed);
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
                Path.GetExtension(item.Path) is not (".bytes" or ".json" or ".png" or ".jpg" or ".webp" or ".wav" or ".ogg" or ".pck") ||
                item.Sha256 is not { Length: 64 } || !item.Sha256.All(char.IsAsciiHexDigit) || item.Sha256 != item.Sha256.ToUpperInvariant() ||
                item.Size is < 1 or > 268435456 || !unique.Add(item.Path))
                throw new InvalidDataException($"Invalid or duplicate content: {item?.Path}");
            if (item.Tags != null) foreach (var tag in item.Tags) CheckName(tag);
        }
        var exact = manifest.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var item in manifest.Files)
            if (item.Dependencies?.Any(d => !exact.Contains(d)) == true)
                throw new InvalidDataException($"Unknown dependency: {item.Path}");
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
        if (!_allowPacks && manifest.Files.Any(f => f.Path.EndsWith(".pck", StringComparison.Ordinal)))
            throw new InvalidDataException("PCK distribution requires an explicitly trusted publisher.");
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

    private void Activate(IEnumerable<ContentFile> installed)
    {
        _paths.Clear();
        foreach (var item in installed) _paths.Add("res://" + item.Path, BlobPath(item).Replace('\\', '/'));
    }

    private ContentFile[] ReadInstalled(int version)
    {
        var data = File.ReadAllBytes(ManifestPath(version));
        var manifest = Verify(data);
        if (manifest.Version != version) throw new InvalidDataException($"Wrong snapshot version {version}");
        var selected = JsonSerializer.Deserialize<Snapshot>(data)!.Installed;
        if (selected == null) return manifest.Files; // 0.1 full snapshot
        var names = selected.ToHashSet(StringComparer.Ordinal);
        var installed = manifest.Files.Where(f => names.Contains(f.Path)).ToArray();
        if (installed.Length == 0 || installed.Length != names.Count ||
            manifest.Files.Any(f => f.Tags is not { Length: > 0 } && !names.Contains(f.Path)) ||
            installed.Any(f => f.Dependencies?.Any(d => !names.Contains(d)) == true))
            throw new InvalidDataException("Incomplete installed dependency set.");
        return installed;
    }

    private void Install(PackageManifest manifest, byte[] bytes, ContentFile[] chosen)
    {
        int version = manifest.Version;
        CheckRelease(version, bytes);
        if (version == ActiveVersion || version == PendingVersion)
            chosen = chosen.UnionBy(ReadInstalled(version), f => f.Path).ToArray();
        var signed = JsonSerializer.Deserialize<SignedManifest>(bytes)!;
        var selection = chosen.Length == manifest.Files.Length ? null : chosen.Select(f => f.Path).ToArray();
        WriteAtomic(ManifestPath(version), JsonSerializer.SerializeToUtf8Bytes(new Snapshot(signed.Payload, signed.Signature, selection)));
        if (version == ActiveVersion) Activate(chosen);
        else Save(_state with { Pending = version });
    }
}
