using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace YooAsset;

public sealed record CacheInfo(int Files, long Bytes, long ReclaimableBytes, long PartialBytes);

public sealed partial class PackageUpdates
{
    private long PartLength(ContentFile item)
    {
        var file = new FileInfo(BlobPath(item) + ".part");
        return file.Exists && file.Length <= item.Size ? file.Length : 0;
    }

    private Task<bool> CachedAsync(ContentFile item, CancellationToken ct) => Matches(BlobPath(item), item, ct);

    private static async Task<bool> Matches(string path, ContentFile item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(path) || new FileInfo(path).Length != item.Size) return false;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct).ConfigureAwait(false)) == item.Sha256;
    }

    private void CheckSpace(long required)
    {
        if (OperatingSystem.IsBrowser()) return;
        var drive = new DriveInfo(Path.GetPathRoot(_root)!);
        if (drive.IsReady && drive.AvailableFreeSpace < required)
            throw new IOException($"Insufficient disk space. Need {required} bytes including reserve.");
    }

    public CacheInfo InspectCache() => Cache(false, false);
    public CacheInfo ClearUnusedCache(bool discardPartialDownloads = false) => Cache(true, discardPartialDownloads);

    private CacheInfo Cache(bool clear, bool partial)
    {
        if (clear && RequiresJournalRepair)
            throw new InvalidOperationException("Repair the update journal before clearing cached versions.");
        if (Interlocked.CompareExchange(ref _jobs, 1, 0) != 0) throw new InvalidOperationException("Package busy.");
        try
        {
            var protectedFiles = new HashSet<string>(StringComparer.Ordinal);
            var keep = new[] { ActiveVersion, _state.Current, _state.Previous, _state.Pending }.Where(v => v > 0).Distinct().ToArray();
            foreach (int version in keep)
                foreach (var item in ReadInstalled(version)) protectedFiles.Add(item.Blob);
            long bytes = 0, unused = 0, partialBytes = 0;
            int count = 0;
            foreach (var file in new DirectoryInfo(Path.Combine(_root, "blobs")).EnumerateFiles())
            {
                if (file.Name.Length <= 65 || file.Name[64] != '.' || !file.Name.Take(64).All(char.IsAsciiHexDigit)) continue;
                bytes += file.Length;
                count++;
                if (file.Name.EndsWith(".part", StringComparison.Ordinal))
                {
                    partialBytes += file.Length;
                    if (!partial) continue;
                }
                else if (protectedFiles.Contains(file.Name)) continue;
                unused += file.Length;
                if (clear) file.Delete();
            }
            if (clear)
                foreach (var path in Directory.EnumerateFiles(_root, "*.json"))
                    if (int.TryParse(Path.GetFileNameWithoutExtension(path), out int version) &&
                        version < ActiveVersion && !keep.Contains(version)) File.Delete(path);
            return new CacheInfo(count, bytes, unused, partialBytes);
        }
        finally { Volatile.Write(ref _jobs, 0); }
    }
}
