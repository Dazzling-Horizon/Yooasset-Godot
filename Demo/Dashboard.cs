using Godot;
using System;
using YooAsset;

internal sealed class Dashboard
{
    private readonly ResourcePackage _package;
    private readonly PackageInspector _inspector = new() { Visible = false };
    private readonly Label _stats, _status, _address;
    private readonly Button _release;
    private AssetHandle<PackedScene>? _lease;
    private bool _loading;

    public Dashboard(Node owner, ResourcePackage package)
    {
        _package = package;
        var root = new ColorRect { Color = new Color("08111e") };
        owner.AddChild(root);
        root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        Panel(root, 55, 117, 1042, 417, "101e30");
        Panel(root, 78, 215, 996, 94, "172b40");
        Text(root, "Yooasset", 58, 32, 245, 44, 30, "f0f5fa");
        Text(root, "GODOT    /    .NET", 246, 39, 290, 36, 15, "809bb9");
        Text(root, "●    LOCAL PACKAGE", 891, 38, 195, 34, 14, "62ddc6");
        Text(root, "DefaultPackage", 90, 144, 410, 46, 27, "e6f0fc");
        _stats = Text(root, "", 630, 146, 431, 42, 16, "8faecf");
        _stats.HorizontalAlignment = HorizontalAlignment.Right;
        Text(root, "PackedScene", 99, 231, 260, 25, 14, "5ed4bf");
        _address = Text(root, "", 99, 258, 590, 40, 20, "e7f3ff");
        Button(root, "Load asset", 731, 237, 160, true, Load);
        _release = Button(root, "Release", 907, 237, 146, false, Release);
        Text(root, "Activity", 94, 349, 440, 31, 17, "e1eaf7");
        _status = Text(root, "Ready. Load the asset to acquire a handle.", 94, 388, 927, 34, 17, "9cb8d0");
        Button(root, "Clear unused", 91, 450, 185, false, () =>
        {
            int removed = package.UnloadUnusedAssets();
            _status.Text = $"Removed {removed} unused entries. In-use resources are retained.";
            Refresh();
        });
        Button(root, "Inspector   F3", 295, 450, 191, false, Toggle);
        Text(root, "ASSET LIFETIME     /     Resolved by address     ·     Shared by path     ·     Released by handle", 62, 564, 1030, 41, 15, "788fa9");
        owner.AddChild(_inspector);
        _inspector.Watch(package);
        Refresh();
    }
    private void Refresh()
    {
        _stats.Text = $"Cached    {_package.CachedCount}       Handles    {_package.HandleCount}       Pending    {_package.PendingCount}";
        _address.Text = $"Badge      /      {_package.GetAssetInfo("Badge").AssetPath}";
        _release.Disabled = _lease == null;
    }
    private async void Load()
    {
        if (_loading || _lease != null) { _status.Text = "This view already owns the asset."; return; }
        _loading = true;
        try
        {
            var request = _package.LoadAssetAsync<PackedScene>("Badge");
            Refresh();
            _lease = await request;
            _status.Text = "Handle acquired. Open the inspector to see both aliases pointing to one resource.";
        }
        catch (Exception error) { if (!_package.IsDisposed) _status.Text = error.Message; }
        finally { _loading = false; if (!_package.IsDisposed) Refresh(); }
    }
    private void Release()
    {
        _lease?.Release();
        _lease = null;
        _status.Text = "Handle released. Clear unused entries to drop the cached reference.";
        Refresh();
    }
    public void Close() => _lease?.Dispose();
    public void Toggle() => _inspector.Visible = !_inspector.Visible;
    private static StyleBoxFlat Shape(string color)
    {
        var style = new StyleBoxFlat { BgColor = new Color(color) };
        style.SetCornerRadiusAll(12);
        return style;
    }
    private static void Panel(Node root, int x, int y, int w, int h, string color)
    {
        var panel = new Panel { Position = new(x,y), Size = new(w,h) };
        panel.AddThemeStyleboxOverride("panel", Shape(color));
        root.AddChild(panel);
    }
    private static Label Text(Node root, string text, int x, int y, int w, int h, int size, string color)
    {
        var label = new Label { Position = new(x,y), Size = new(w,h), Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeColorOverride("font_color", new Color(color));
        label.AddThemeFontSizeOverride("font_size", size);
        root.AddChild(label);
        return label;
    }
    private static Button Button(Node root, string text, int x, int y, int width, bool primary, Action action)
    {
        var button = new Button { Position = new(x,y), Size = new(width,50), Text = text, MouseDefaultCursorShape = Control.CursorShape.PointingHand };
        button.AddThemeStyleboxOverride("normal", Shape(primary ? "69e1c9" : "233e55"));
        button.AddThemeStyleboxOverride("hover", Shape(primary ? "8bf0da" : "315775"));
        button.AddThemeStyleboxOverride("disabled", Shape("1d354a"));
        button.AddThemeStyleboxOverride("pressed", Shape("4aa490"));
        button.AddThemeColorOverride("font_color", new Color(primary ? "081b22" : "e1edf6"));
        button.AddThemeColorOverride("font_hover_color", new Color(primary ? "081b22" : "ffffff"));
        button.Pressed += action;
        root.AddChild(button);
        return button;
    }
}
