using Godot;
using YooAsset;
using System;
using System.Threading;

public partial class Main : Node
{
    private Dashboard? _dashboard;
    public override async void _Ready()
    {
        var smoke = Array.Exists(OS.GetCmdlineUserArgs(), arg => arg == "--smoke-test");
        try
        {
            if (Array.Exists(OS.GetCmdlineUserArgs(), a => a == "--release-test"))
            {
                await ReleaseTest.Run(OS.GetCmdlineUserArgs());
                GetTree().Quit();
                return;
            }
            var package = YooAssets.CreatePackage("DefaultPackage");
            var other = YooAssets.CreatePackage("Second");
            if (smoke)
            {
                using (var scoped = YooAssets.CreatePackage("Scoped")) { }
                if (YooAssets.TryGetPackage("Scoped") != null) throw new Exception("Dispose did not unregister");
                var replacement = YooAssets.CreatePackage("Scoped");
                replacement.Register("Badge", "res://Demo/Badge.tscn");
                using var scopedHandle = replacement.LoadAssetSync<PackedScene>("Badge");
                replacement.Dispose();
                if (scopedHandle.IsValid || replacement.HandleCount != 0) throw new Exception("Stale scoped handle");
                var recreated = YooAssets.CreatePackage("Scoped");
                replacement.Dispose();
                if (YooAssets.GetPackage("Scoped") != recreated) throw new Exception("Removed newer registration");
                recreated.Dispose();
                const string packPath = "user://demo-test.pck";
                using (var packer = new PckPacker())
                {
                    if (packer.PckStart(packPath) != Error.Ok ||
                        packer.AddFileFromBuffer("res://DLC/demo.bytes", new byte[] { 19, 91 }) != Error.Ok ||
                        packer.Flush() != Error.Ok) throw new Exception("PCK build failed");
                }
                YooAssets.MountTrustedPack(packPath);
                other.Register("Raw", "res://DLC/demo.bytes");
                if (other.LoadRawFile("Raw") is not [19, 91]) throw new Exception("PCK content mismatch");
                if (await other.LoadRawFileAsync("Raw") is not [19, 91]) throw new Exception("Raw async mismatch");
                using var abort = new CancellationTokenSource();
                var pending = other.LoadRawFileAsync("Raw", abort.Token);
                abort.Cancel();
                try { await pending; throw new Exception("Raw cancellation ignored"); }
                catch (OperationCanceledException) { }
            }
            package.Register("Badge", "res://Demo/Badge.tscn", "ui");
            package.Register("Alias", "res://Demo/Badge.tscn", "ui");
            other.Register("Badge", "res://Demo/Main.tscn");
            if (!smoke)
            {
                _dashboard = new Dashboard(this, package);
                return;
            }
            if (package.GetAssetInfos("ui").Count != 2 || !other.CheckLocationValid("Badge") ||
                other.GetAssetInfo("Badge") == package.GetAssetInfo("Badge")) throw new Exception("Package isolation");
            using var cancel = new CancellationTokenSource();
            var first = package.LoadAssetAsync<PackedScene>("Badge", cancel.Token);
            var stillNeeded = package.LoadAssetAsync<PackedScene>("Alias");
            if (package.PendingCount != 1) throw new Exception("Duplicated request");
            cancel.Cancel();
            try { await first; throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { }
            using var handle = await stillNeeded;
            using var another = package.LoadAssetSync<PackedScene>("Badge");
            if (handle.AssetObject != another.AssetObject || package.HandleCount != 2) throw new Exception("Shared ownership");
            var badge = handle.AssetObject.Instantiate<Label>();
            AddChild(badge);
            handle.Release();
            if (package.UnloadUnusedAssets() != 0 || handle.IsValid) throw new Exception("Live asset was released");
            another.Release();
            if (package.UnloadUnusedAssets() != 1 || package.HandleCount != 0) throw new Exception("Stale handles");
            using (var group = await package.LoadAllAssetsAsync<PackedScene>("ui"))
            {
                if (group.Count != 2 || group["Badge"] != group["Alias"]) throw new Exception("Tag preloading failed");
                using var scene = await package.LoadSceneAsync("Badge");
                if (scene.IsActive || scene.Activate(this) is not Label || scene.Instance != scene.Activate(this))
                    throw new Exception("Staged scene activation failed");
                scene.Unload();
                if (scene.IsActive || scene.IsValid) throw new Exception("Staged scene was not released");
            }
            using (var stop = new CancellationTokenSource())
            {
                try
                {
                    using var aborted = await package.LoadAllAssetsAsync<PackedScene>("ui", stop.Token, (_,_) => stop.Cancel());
                    throw new Exception("Preload cancellation ignored");
                }
                catch (OperationCanceledException) { }
            }
            if (package.HandleCount != 0 || package.UnloadUnusedAssets() != 1) throw new Exception("Preload leaked");
            using (var owner = YooAssets.CreatePackage("Owner", threadedLoading: false))
            {
                owner.Register("Badge","res://Demo/Badge.tscn");
                using var cancelOne = new CancellationTokenSource();
                var skipped = owner.LoadAssetAsync<PackedScene>("Badge", cancelOne.Token);
                var deferred = owner.LoadAssetAsync<PackedScene>("Badge");
                if (deferred.IsCompleted || owner.PendingCount != 1) throw new Exception("Expected main thread queue");
                cancelOne.Cancel();
                try { await skipped; throw new Exception("Ignored main thread cancellation"); }
                catch (OperationCanceledException) { }
                using var resolved = await deferred;
                if (!resolved.IsValid || owner.PendingCount != 0 || owner.HandleCount != 1) throw new Exception("Owner queue failed");
            }
            badge.Text += "\n\n2 packages    /    2 aliases    /    1 shared request\nIndependent cancellation    /    0 retained handles";
            GD.Print("YOOASSET_GODOT_PASS packages=2 requests=0 handles=0");
            if (smoke) GetTree().Quit();
        }
        catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }
    public override void _Process(double delta) => YooAssets.Update();
    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Keycode: Key.F3, Pressed: true, Echo: false }) _dashboard?.Toggle();
    }
    public override void _ExitTree() { _dashboard?.Close(); YooAssets.Destroy(); }
}
