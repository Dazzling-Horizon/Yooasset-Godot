using System;
using System.IO;
using System.Threading.Tasks;
using Godot;
using YooAsset;

internal static class ReleaseTest
{
    public static async Task Run(string[] args)
    {
        string Value(string prefix) => Array.Find(args, arg => arg.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..]
            ?? throw new ArgumentException($"Missing {prefix}");
        if (ResourceLoader.Exists("res://Demo/Content/Harbor/HarborCard.tscn"))
            throw new Exception("Base export accidentally includes DLC.");
        var package = YooAssets.CreatePackage("DemoContent");
        var updates = package.ConfigureUpdates(File.ReadAllText(Value("--public=")), Value("--cache="), "Windows-x64", true);
        var url = new Uri(Value("--url="));
        if (updates.ActiveVersion == 0)
        {
            var first = (await updates.RequestPackageVersionAsync(url)).ForTags("harbor");
            if (first.TotalDownloadCount != 3) throw new Exception("Expected catalog, shared and harbor.");
            await first.BeginDownloadAsync();
            GD.Print($"YOO_STAGE_PASS pending={updates.PendingVersion} files={first.TotalDownloadCount}");
            return;
        }
        package.LoadCatalog();
        using var harbor = await package.LoadAssetAsync<PackedScene>("HarborCard");
        CheckCard(harbor, "Harbor");
        updates.ConfirmLaunch();
        if (!package.IsAvailable("RangeCard"))
        {
            var plan = (await updates.RequestPackageVersionAsync(url)).ForTags("range");
            if (plan.TotalDownloadCount != 1) throw new Exception("Shared pack downloaded twice");
            await plan.BeginDownloadAsync();
            GD.Print("YOO_DLC_PASS new=1 shared=1");
        }
        using var range = await package.LoadAssetAsync<PackedScene>("RangeCard");
        CheckCard(range, "Range");
        if (package.MountedCount != 3 || package.Diagnostics().Count != 2) throw new Exception("PCK mount count");
        GD.Print($"YOO_PACK_PASS active={updates.ActiveVersion} bundles={package.MountedCount}");
    }
    private static void CheckCard(AssetHandle<PackedScene> handle, string text)
    {
        var label = handle.AssetObject.Instantiate<Label>();
        try
        {
            if (label.Text != text || label.LabelSettings?.FontSize != 23) throw new InvalidDataException("Missing scene or shared resource.");
        }
        finally { label.Free(); }
    }
}
