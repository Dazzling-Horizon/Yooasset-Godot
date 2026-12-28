#if TOOLS
using Godot;
using System;

namespace YooAsset.Editor;

[Tool]
public partial class YooEditor : EditorPlugin
{
    private VBoxContainer _dock = null!;
    private EditorDock _host = null!;
    private LineEdit _config = null!;
    private TextEdit _report = null!;
    public override void _EnterTree()
    {
        _dock = new VBoxContainer { CustomMinimumSize = new(0, 255) };
        var tools = new HBoxContainer();
        _dock.AddChild(tools);
        _config = new LineEdit { Text = PackBuilder.DefaultConfig, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        tools.AddChild(_config);
        void Button(string name, Action clicked)
        {
            var button = new Button { Text = name };
            button.Pressed += clicked;
            tools.AddChild(button);
        }
        Button("扫描依赖", () => Run(true));
        Button("构建 PCK", () => Run(false));
        Button("打开产物", () => OS.ShellOpen(ProjectSettings.GlobalizePath("res://artifacts/Packs")));
        _report = new TextEdit { Editable = false, SizeFlagsVertical = Control.SizeFlags.ExpandFill, Text = "选择收集配置，扫描依赖或构建版本包。" };
        _dock.AddChild(_report);
        _host = new EditorDock { Title = "Yooasset", LayoutKey = "YooassetGodot", DefaultSlot = EditorDock.DockSlot.Bottom };
        _host.AddChild(_dock);
        AddDock(_host);
    }
    private void Run(bool scan)
    {
        try { _report.Text = PackBuilder.Build(_config.Text, scan).Report; }
        catch (Exception ex) { _report.Text = ex.Message; GD.PushError(ex.Message); }
    }
    public override void _ExitTree() { RemoveDock(_host); _host.QueueFree(); }
}
#endif
