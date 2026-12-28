using Godot;
using System;
using System.Linq;

namespace YooAsset;

/// <summary>Read-only live reference and dependency view. Add to any scene, then call Watch.</summary>
public partial class PackageInspector : CanvasLayer
{
    private ResourcePackage? _package;
    private RichTextLabel _view = null!;
    private double _next;
    public void Watch(ResourcePackage package) { _package = package; _next = 0; }
    public override void _Ready()
    {
        Layer = 95;
        _view = new RichTextLabel { Position = new(32, 96), Size = new(840, 500), BbcodeEnabled = true, SelectionEnabled = true };
        _view.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color("101e30fa"),
            ContentMarginLeft = 26, ContentMarginTop = 20, ContentMarginRight = 26, ContentMarginBottom = 20 });
        AddChild(_view);
    }
    public override void _Process(double delta)
    {
        if (!Visible || _package == null || _package.IsDisposed || (_next -= delta) > 0) return;
        _next = 0.5;
        var p = _package;
        int scroll = _view.GetVScrollBar().Value > 0 ? _view.GetVisibleLineCount() : 0;
        var lines = p.Diagnostics().Select(row =>
            $"[color=#6ee6d7]{Escape(row.Address)}[/color]     {Escape(row.Bundle ?? "local")}     refs {row.References}     " +
            $"{(row.Pending ? "loading" : row.Cached ? "cached" : "idle")}\n{Escape(row.Path)}\n" +
            string.Concat(row.Dependencies.Select(d => "     → " + Escape(d) + "\n")));
        string text = $"[font_size=21]F3    /    {Escape(p.PackageName)}[/font_size]\n\n" +
            $"Version {p.PackageVersion}     Mounted {p.MountedCount}     Handles {p.HandleCount}     Pending {p.PendingCount}\n\n" +
            string.Join("\n", lines);
        if (_view.Text != text)
        {
            double previous = _view.GetVScrollBar().Value;
            _view.Text = text;
            if (scroll > 0) _view.GetVScrollBar().Value = previous;
        }
    }
    private static string Escape(string value) => value.Replace("[", "[lb]");
}
