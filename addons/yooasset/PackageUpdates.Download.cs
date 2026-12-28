using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace YooAsset;

public sealed record DownloadOptions(int Concurrency = 4, int Retries = 2, long ReserveBytes = 32L << 20, int TimeoutSeconds = 90)
{
    internal void Validate()
    {
        if (Concurrency is < 1 or > 32 || Retries is < 0 or > 8 || ReserveBytes < 0 || TimeoutSeconds is < 1 or > 3600)
            throw new ArgumentOutOfRangeException(nameof(DownloadOptions));
    }
}

public sealed partial class PackageUpdates
{
    public Task<ResourceDownloader> RequestPackageVersionAsync(Uri server, CancellationToken token = default) =>
        RequestPackageVersionAsync(server, null, token);

    private static void ValidateServer(Uri server)
    {
        if (!server.IsAbsoluteUri || !(server.Scheme == "https" || server.Scheme == "http" && server.IsLoopback)
            || !server.AbsolutePath.EndsWith('/') || server.Query.Length > 0 || server.Fragment.Length > 0 || server.UserInfo.Length > 0)
            throw new ArgumentException("Use an HTTPS directory URL ending in /, or HTTP on loopback.");
    }

    public async Task<ResourceDownloader> RequestPackageVersionAsync(Uri server, Uri? fallback, CancellationToken token = default)
    {
        if (RequiresJournalRepair) throw new InvalidDataException("Update journal needs repair.");
        var servers = fallback == null || server == fallback ? new[] { server } : new[] { server, fallback };
        foreach (var url in servers) ValidateServer(url);
        using var life = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var ct = life.Token;
        for (int i = 0; i < servers.Length; ++i)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await Client.GetAsync(new Uri(servers[i], "latest.json"), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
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
                var missing = new HashSet<string>(StringComparer.Ordinal);
                foreach (var file in manifest.Files.DistinctBy(f => f.Blob))
                    if (!await CachedAsync(file, ct)) missing.Add(file.Blob);
                return new ResourceDownloader(this, servers, bytes, manifest, manifest.Files, missing);
            }
            catch (Exception e) when (i + 1 < servers.Length && !ct.IsCancellationRequested &&
                e is HttpRequestException or IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
            { LastError = e.Message; }
        }
        throw new IOException("No usable server.");
    }

    public sealed class ResourceDownloader
    {
        private readonly PackageUpdates _owner;
        private readonly Uri[] _servers;
        private readonly byte[] _bytes;
        private readonly PackageManifest _manifest;
        private readonly ContentFile[] _selected;
        private readonly HashSet<string> _missing;
        private readonly ContentFile[] _files;
        public int Version => _manifest.Version;
        public int TotalDownloadCount => _files.Length;
        public long TotalDownloadBytes { get; }
        public long RemainingBytes => _files.Sum(f => f.Size - _owner.PartLength(f));
        public IReadOnlyList<string> SelectedPaths => _selected.Select(f => f.Path).ToArray();
        public IReadOnlyList<string> AvailableTags => _manifest.Files.SelectMany(f => f.Tags ?? Array.Empty<string>()).Distinct().Order().ToArray();

        internal ResourceDownloader(PackageUpdates owner, Uri[] servers, byte[] data, PackageManifest manifest,
            ContentFile[] selected, HashSet<string> missing)
        {
            _owner = owner;
            _servers = servers;
            _bytes = data;
            _manifest = manifest;
            _missing = missing;
            _selected = selected;
            _files = selected.DistinctBy(f => f.Blob).Where(f => missing.Contains(f.Blob)).ToArray();
            TotalDownloadBytes = _files.Sum(f => f.Size);
        }

        // Untagged content is mandatory. A tag includes the complete transitive dependency closure.
        public ResourceDownloader ForTags(params string[] tags)
        {
            var lookup = _manifest.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
            var wanted = tags.ToHashSet(StringComparer.Ordinal);
            if (wanted.Except(AvailableTags).Any()) throw new ArgumentException("Unknown content tag.");
            var todo = new Stack<ContentFile>(lookup.Values.Where(f => f.Tags is not { Length: > 0 } || f.Tags.Any(wanted.Contains)));
            var included = new HashSet<string>();
            while (todo.TryPop(out var next))
                if (included.Add(next.Path))
                    foreach (var dep in next.Dependencies ?? Array.Empty<string>()) todo.Push(lookup[dep]);
            if (included.Count == 0) throw new InvalidOperationException("No content selected.");
            return new(_owner, _servers, _bytes, _manifest, _manifest.Files.Where(f => included.Contains(f.Path)).ToArray(), _missing);
        }

        public async Task BeginDownloadAsync(Action<DownloadProgress>? progress = null, CancellationToken token = default)
        {
            using var group = CancellationTokenSource.CreateLinkedTokenSource(token, _owner._lifetime.Token);
            var ct = group.Token;
            ct.ThrowIfCancellationRequested();
            var options = _owner.Options;
            options.Validate();
            if (_owner.IsTrial || Interlocked.CompareExchange(ref _owner._jobs, 1, 0) != 0)
                throw new InvalidOperationException("Busy or unconfirmed launch.");
            try
            {
                _owner.CheckRelease(Version, _bytes);
                var files = _selected.DistinctBy(f => f.Blob).ToArray();
                var jobs = new List<ContentFile>();
                foreach (var item in files)
                    if (!await _owner.CachedAsync(item, ct)) jobs.Add(item);
                _owner.CheckSpace(checked(jobs.Sum(f => f.Size - _owner.PartLength(f)) + options.ReserveBytes));
                int done = 0, cursor = -1;
                var total = jobs.Sum(f => f.Size);
                long bytes = 0;
                var gate = new object();
                var tasks = new List<Task>();
                async Task Worker()
                {
                    try
                    {
                        while (true)
                        {
                            int index = Interlocked.Increment(ref cursor);
                            if (index >= jobs.Count) return;
                            var file = jobs[index];
                            long reported = 0;
                            void Report(long position, bool complete)
                            {
                                lock (gate)
                                {
                                    bytes += position - reported;
                                    reported = position;
                                    if (complete) done++;
                                    progress?.Invoke(new(done, jobs.Count, bytes, total));
                                }
                            }
                            await Fetch(file, options, pos => Report(pos, false), ct);
                            Report(file.Size, true);
                        }
                    }
                    catch { group.Cancel(); throw; }
                }
                for (int i = 0; i < Math.Min(options.Concurrency, jobs.Count); ++i) tasks.Add(Worker());
                await Task.WhenAll(tasks);
                ct.ThrowIfCancellationRequested();
                if (jobs.Count == 0 && (Version == _owner.ActiveVersion || Version == _owner.PendingVersion) &&
                    _selected.Select(f => f.Path).Except(_owner.ReadInstalled(Version).Select(f => f.Path)).Any() == false) return;
                _owner.Install(_manifest, _bytes, _selected);
            }
            finally { Volatile.Write(ref _owner._jobs, 0); }
        }

        private async Task Fetch(ContentFile item, DownloadOptions options, Action<long> report, CancellationToken ct)
        {
            for (int attempt = 0; ; ++attempt)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await FetchOnce(item, _servers[attempt % _servers.Length], options, report, ct);
                    return;
                }
                catch (Exception e) when (!ct.IsCancellationRequested &&
                    (attempt + 1 < _servers.Length || attempt < options.Retries) &&
                    e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException)
                {
                    _owner.LastError = e.Message;
                    await Task.Delay(Math.Min(2000, 100 << attempt), ct);
                }
            }
        }

        private async Task FetchOnce(ContentFile item, Uri server, DownloadOptions options, Action<long> report, CancellationToken token)
        {
            var target = _owner.BlobPath(item);
            var part = target + ".part";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            var ct = timeout.Token;
            long offset = _owner.PartLength(item);
            if (offset == item.Size)
            {
                if (await Matches(part, item, ct)) { File.Move(part, target, true); return; }
                offset = 0;
                File.Delete(part);
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server, "blobs/" + item.Blob));
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) File.Delete(part);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range == null || range.Unit != "bytes" || range.From != offset || range.Length != item.Size || range.To != item.Size - 1)
                    throw new InvalidDataException($"Invalid Content-Range: {item.Path}");
            }
            else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
            else throw new InvalidDataException($"Invalid HTTP response: {response.StatusCode}");
            if (response.Content.Headers.ContentLength is long size && size != item.Size - offset)
                throw new InvalidDataException($"Wrong length: {item.Path}");
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            long total = offset;
            await using (var output = new FileStream(part, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 65536, true))
            {
                if (output.Length != offset) throw new IOException("Partial file changed.");
                byte[] buffer = new byte[65536];
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += count;
                    if (total > item.Size) throw new InvalidDataException($"Too large: {item.Path}");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    if (total < item.Size) report(total);
                }
            }
            if (total < item.Size) throw new IOException($"Interrupted download: {item.Path}");
            if (!await Matches(part, item, ct))
            {
                File.Delete(part);
                throw new InvalidDataException($"Wrong digest: {item.Path}");
            }
            File.Move(part, target, true);
        }
    }
}
