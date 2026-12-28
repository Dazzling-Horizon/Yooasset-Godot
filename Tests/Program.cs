using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using YooAsset;

using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var dir = Directory.CreateTempSubdirectory("YooAsset-Test-");
using var socket = new TcpListener(IPAddress.Loopback, 0);
socket.Start();
var url = new Uri($"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/");
socket.Stop();
using var server = new HttpListener();
server.Prefixes.Add(url.AbsoluteUri);
server.Start();
var responses = new System.Collections.Concurrent.ConcurrentDictionary<string,byte[]>();
async Task Serve()
{
    while (server.IsListening)
    {
        var ctx = await server.GetContextAsync();
        using var response = ctx.Response;
        var data = responses[ctx.Request.Url!.AbsolutePath];
        response.ContentLength64 = data.Length;
        await response.OutputStream.WriteAsync(data);
    }
}
var running = Serve();
PackageUpdates Boot() => new("Default", "Windows", key.ExportSubjectPublicKeyInfoPem(), dir.FullName);
static ContentFile FileInfoFor(string path, byte[] data) => new(path, data.Length, Convert.ToHexString(SHA256.HashData(data)));
string Publish(int version, byte value)
{
    var entries = new[] { FileInfoFor("Config/table.bytes", [value]), FileInfoFor("en.json", [123,125]) };
    string path = "/blobs/" + entries[0].Blob;
    responses[path] = [value];
    responses["/blobs/" + entries[1].Blob] = [123,125];
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new PackageManifest("Default","Windows",version,entries));
    responses["/latest.json"] = JsonSerializer.SerializeToUtf8Bytes(new SignedManifest(bytes, key.SignData(bytes, HashAlgorithmName.SHA256)));
    return path;
}
int checks = 0;
void Check(bool ok) { if (!ok) throw new Exception($"Check {checks + 1} failed"); checks++; }
async Task Reject(Func<Task> action)
{
    try { await action(); throw new Exception("Unexpected success"); }
    catch (InvalidDataException) { checks++; }
}
try
{
    foreach (var bad in new[] { "../data.bytes", "code.dll", "/root.json", "project.godot", "nested/a.cs" })
        await Reject(() => { PackageUpdates.Validate(new("Default","Windows",1,[FileInfoFor(bad,[1])])); return Task.CompletedTask; });
    Publish(1, 42);
    var pkg = Boot();
    var first = await pkg.RequestPackageVersionAsync(url);
    Check(first.TotalDownloadCount == 2 && first.TotalDownloadBytes == 3);
    await first.BeginDownloadAsync();
    Check(pkg.ActiveVersion == 0 && pkg.PendingVersion == 1);
    pkg = Boot();
    Check(File.ReadAllBytes(pkg.Resolve("res://Config/table.bytes"))[0] == 42);
    pkg.ConfirmLaunch();
    Check((await pkg.RequestPackageVersionAsync(url)).TotalDownloadCount == 0);
    var path = Publish(2, 88);
    var second = await pkg.RequestPackageVersionAsync(url);
    Check(second.TotalDownloadCount == 1);
    responses[path] = [99];
    await Reject(() => second.BeginDownloadAsync());
    Check(Boot().ActiveVersion == 1);
    responses[path] = [88];
    using var cancel = new CancellationTokenSource();
    cancel.Cancel();
    try { await second.BeginDownloadAsync(null, cancel.Token); throw new Exception("Cancellation ignored"); }
    catch (OperationCanceledException) { checks++; }
    await second.BeginDownloadAsync();
    Check(Boot().ActiveVersion == 2);
    pkg = Boot();
    Check(pkg.ActiveVersion == 1 && pkg.LastError != null);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    pkg = Boot();
    Check(pkg.RejectedVersion == 2 && pkg.PendingVersion == 0);
    pkg.AllowRetry(2);
    await (await pkg.RequestPackageVersionAsync(url)).BeginDownloadAsync();
    pkg = Boot();
    pkg.ConfirmLaunch();
    Publish(2, 77);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    Publish(2, 88);
    Check((await pkg.RequestPackageVersionAsync(url)).TotalDownloadCount == 0);
    var signed = JsonSerializer.Deserialize<SignedManifest>(responses["/latest.json"])!;
    signed.Signature[0] ^= 1;
    responses["/latest.json"] = JsonSerializer.SerializeToUtf8Bytes(signed);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    Publish(1, 42);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    File.WriteAllBytes(pkg.Resolve("res://Config/table.bytes"), [11]);
    Check(Boot().ActiveVersion == 1);
    // Local recovery must never lower the minimum version accepted from the network.
    pkg = Boot();
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    string cache = Path.Combine(dir.FullName, "Default", "Windows");
    File.Delete(Path.Combine(cache, "2.json"));
    Publish(2, 71);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    Publish(2, 88);
    await (await pkg.RequestPackageVersionAsync(url)).BeginDownloadAsync();
    pkg = Boot();
    Check(pkg.ActiveVersion == 2 && pkg.IsTrial);
    pkg.ConfirmLaunch();
    File.WriteAllText(Path.Combine(cache, "state.json"), "{");
    pkg = Boot();
    Check(pkg.ActiveVersion == 2 && !pkg.IsTrial && pkg.LastError != null);
    Publish(1, 42);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    Publish(3, 27);
    await (await pkg.RequestPackageVersionAsync(url)).BeginDownloadAsync();
    Check(Boot().IsTrial);
    File.Delete(Path.Combine(cache, "state.json"));
    pkg = Boot();
    Check(pkg.ActiveVersion == 2 && pkg.RejectedVersion == 3);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    await Reject(() => { PackageUpdates.Validate(new("Default","Windows",4,[FileInfoFor("empty.bytes", [])])); return Task.CompletedTask; });
    Publish(4, 54);
    await (await pkg.RequestPackageVersionAsync(url)).BeginDownloadAsync();
    pkg = Boot();
    pkg.ConfirmLaunch();
    Check(pkg.HighestConfirmedVersion == 4);
    // Upgrade the original journal format without forgetting the version after a fallback.
    File.WriteAllText(Path.Combine(cache, "state.json"), """{"Current":4,"Previous":2,"Pending":0,"Trying":false,"Rejected":0}""");
    File.Delete(Path.Combine(cache, "state.recovery.json"));
    File.WriteAllBytes(pkg.Resolve("res://Config/table.bytes"), [99]);
    pkg = Boot();
    Check(pkg.ActiveVersion == 2 && pkg.HighestConfirmedVersion == 4);
    Publish(3, 27);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    File.WriteAllText(Path.Combine(cache, "state.json"), "{}");
    File.WriteAllText(Path.Combine(cache, "state.recovery.json"), "{");
    pkg = Boot();
    Check(pkg.ActiveVersion == 0 && pkg.RequiresJournalRepair);
    await Reject(() => pkg.RequestPackageVersionAsync(url));
    try { pkg.ClearUnusedCache(); throw new Exception("Damaged journal allowed cleanup"); }
    catch (InvalidOperationException) { checks++; }
    Check(!dir.EnumerateFiles("*.tmp", SearchOption.AllDirectories).Any());
    Console.WriteLine($"YOO_UPDATE_PASS checks={checks}");
}
finally
{
    server.Stop();
    try { await running; } catch (HttpListenerException) { } catch (ObjectDisposedException) { }
    dir.Delete(true);
}
await TransferTests.Run();
