#if TOOLS
using Godot;
using System;

namespace YooAsset.Editor;

public partial class Build : Node
{
    public override void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            var config = Array.Find(args, a => a.StartsWith("res://")) ?? PackBuilder.DefaultConfig;
            var result = PackBuilder.Build(config, Array.IndexOf(args, "--scan") >= 0);
            GD.Print(result.Report);
            GD.Print($"YOO_BUILD_PASS {result.Directory}");
            GetTree().Quit();
        }
        catch (Exception ex) { GD.PushError(ex.ToString()); GetTree().Quit(1); }
    }
}
#endif
