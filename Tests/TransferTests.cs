using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using YooAsset;

internal static class TransferTests
{
    public static async Task Run()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var directory = Directory.CreateTempSubdirectory("YooTransfers-");
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var home = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/");
        socket.Stop();
        var bad = new Uri(home, "offline/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(home.AbsoluteUri);
        listener.Start();
        var blobs = new Dictionary<string,byte[]>();
        ContentFile Make(string name, int seed, string[]? tags = null, string[]? deps = null)
        {
            byte[] data = new byte[128 * 1024];
            new Random(seed).NextBytes(data);
            var item = new ContentFile(name, data.Length, Convert.ToHexString(SHA256.HashData(data))) { Tags = tags, Dependencies = deps };
            blobs[item.Blob] = data;
            return item;
        }
        var core = Make("core.bytes",1);
        var common = Make("base.bytes",2,["shared"]);
        var a = Make("a.bytes",3,["a"],["base.bytes"]);
        var b = Make("b.bytes",4,["b"],["base.bytes"]);
        byte[] manifest = [];
        void Publish(int version, params ContentFile[] files)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new PackageManifest("Game","Win",version,files));
            manifest = JsonSerializer.SerializeToUtf8Bytes(new SignedManifest(bytes,key.SignData(bytes,HashAlgorithmName.SHA256)));
        }
        Publish(1, core, common, a, b);
        int active = 0, peak = 0, outages = 0, ranges = 0, fullFallbacks = 0;
        bool ignoreRange = false, drop = true;
        async Task Respond(HttpListenerContext ctx)
        {
            using var res = ctx.Response;
            var path = ctx.Request.Url!.AbsolutePath;
            if (path.StartsWith("/offline/")) { outages++; res.StatusCode = 503; return; }
            if (path == "/latest.json") { await res.OutputStream.WriteAsync(manifest); return; }
            int simultaneous = Interlocked.Increment(ref active);
            try
            {
                peak = Math.Max(peak, simultaneous);
                await Task.Delay(60);
                var name = Path.GetFileName(path);
                var data = blobs[name];
                int start = 0;
                if (ctx.Request.Headers["Range"] is { } range)
                {
                    if (ignoreRange) fullFallbacks++;
                    else
                    {
                        start = int.Parse(range[6..^1]);
                        ranges++;
                        res.StatusCode = 206;
                        res.Headers["Content-Range"] = $"bytes {start}-{data.Length - 1}/{data.Length}";
                    }
                }
                res.ContentLength64 = data.Length - start;
                if (drop && name == core.Blob)
                {
                    drop = false;
                    await res.OutputStream.WriteAsync(data.AsMemory(0, 32768));
                    await res.OutputStream.FlushAsync();
                    await Task.Delay(50);
                    res.Abort();
                    return;
                }
                await res.OutputStream.WriteAsync(data.AsMemory(start));
            }
            finally { Interlocked.Decrement(ref active); }
        }
        async Task Serve()
        {
            var pending = new List<Task>();
            try { while (listener.IsListening) pending.Add(Respond(await listener.GetContextAsync())); }
            catch (Exception e) when (!listener.IsListening && e is HttpListenerException or ObjectDisposedException) { }
            finally { await Task.WhenAll(pending); }
        }
        var app = Serve();
        PackageUpdates Boot() => new("Game", "Win", key.ExportSubjectPublicKeyInfoPem(), directory.FullName);
        int count = 0;
        void Check(bool yes, string name)
        {
            if (!yes) throw new Exception($"Transfer check failed: {name}");
            count++;
        }
        try
        {
            var manager = Boot();
            manager.Options = new(Concurrency: 2, Retries: 0, TimeoutSeconds: 3);
            var plan = await manager.RequestPackageVersionAsync(bad, home);
            Check(plan.TotalDownloadCount == 4 && outages == 1, "manifest fallback");
            var selected = plan.ForTags("a");
            Check(selected.TotalDownloadCount == 3 && !selected.SelectedPaths.Contains("b.bytes"), "tag closure");
            try { await selected.BeginDownloadAsync(); throw new Exception("Expected dropped request"); }
            catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException) { }
            Check(manager.PendingVersion == 0 && manager.InspectCache().PartialBytes > 0, "resume data preserved");
            manager.Options = new(Concurrency: 2, Retries: 3);
            DownloadProgress last = default;
            await selected.BeginDownloadAsync(p => last = p);
            Check(last.Bytes == last.TotalBytes && last.Completed == last.Total, "progress");
            Check(ranges > 0 && outages > 2, "range and CDN retry");
            Check(peak == 2, "concurrency limit");
            manager = Boot();
            manager.ConfirmLaunch();
            Check(manager.IsInstalled("res://a.bytes") && !manager.IsInstalled("res://b.bytes"), "optional content excluded");
            var extra = (await manager.RequestPackageVersionAsync(home)).ForTags("b");
            Check(extra.TotalDownloadCount == 1, "shared dependency reused");
            var blobDir = Path.Combine(directory.FullName,"Game","Win","blobs");
            File.WriteAllBytes(Path.Combine(blobDir, b.Blob + ".part"), [1,2,3]);
            ignoreRange = true;
            await extra.BeginDownloadAsync();
            Check(fullFallbacks == 1 && manager.IsInstalled("res://b.bytes") && manager.IsInstalled("res://a.bytes"), "HTTP 200 reset and live addition");
            Check(Boot().IsInstalled("res://b.bytes"), "persistent DLC");
            Publish(2, Make("core.bytes",5));
            manager.Options = new(ReserveBytes: 1L << 61);
            try { await (await manager.RequestPackageVersionAsync(home)).BeginDownloadAsync(); throw new Exception("Disk guard absent"); }
            catch (IOException e) when (e.Message.Contains("disk space")) { count++; }
            manager.Options = new();
            await (await manager.RequestPackageVersionAsync(home)).BeginDownloadAsync();
            Check(manager.ClearUnusedCache().ReclaimableBytes == 0, "pending snapshot protected");
            manager = Boot();
            manager.ConfirmLaunch();
            Check(manager.ClearUnusedCache().ReclaimableBytes == 0, "rollback snapshot protected");
            Publish(3, Make("core.bytes",6));
            await (await manager.RequestPackageVersionAsync(home)).BeginDownloadAsync();
            manager = Boot();
            manager.ConfirmLaunch();
            Check(manager.ClearUnusedCache().ReclaimableBytes == core.Size * 4 && manager.InspectCache().Files == 2, "prune historical version");
            Check(Boot().ActiveVersion == 3, "survives cleanup");
            Console.WriteLine($"YOO_TRANSFER_PASS checks={count} peak={peak} ranges={ranges}");
        }
        finally { listener.Stop(); await app; directory.Delete(true); }
    }
}
