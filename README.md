# Yooasset-Godot

Godot 4.7.2 .NET / C# / Windows x64 资源管理库。参考 [YooAsset](https://github.com/tuyoogame/YooAsset) 的包、地址、句柄和更新流程独立实现。运行库只依赖 GodotSharp 和 .NET 8。与 Unity 版的 AssetBundle、清单及 API 不直接兼容。

## 跑通示例

用 Godot .NET 导入根目录的 `project.godot`，构建后按 F5。[Demo/Main.cs](Demo/Main.cs) 展示两个包、同路径请求合并、单个调用方取消、引用释放和场景实例化。把 [addons/yooasset](addons/yooasset) 复制到自己的工程即可接入。项目需启用 C# 可空引用类型。

```csharp
using Godot;
using YooAsset;

public partial class Start : Node
{
    public override async void _Ready()
    {
        var package = YooAssets.CreatePackage("DefaultPackage");
        package.Register("Badge", "res://Demo/Badge.tscn", "ui");
        using var handle = await package.LoadAssetAsync<PackedScene>("Badge");
        AddChild(handle.AssetObject.Instantiate());
    }

    public override void _Process(double delta) => YooAssets.Update();
    public override void _ExitTree() => YooAssets.Destroy();
}
```

将更新驱动放在一个常驻节点上，每帧在主线程调用一次。包名全局唯一。每个包独立维护地址、标签和引用。调用 `GetAssetInfos("ui")` 查询标签，`LoadAssetSync<T>` 同步获取句柄，`LoadRawFile` 读取二进制。使用完毕后释放句柄，切场时调用 `UnloadUnusedAssets()` 移除无句柄的缓存。节点仍持有的资源由 Godot 管理。自定义原始文件需要在 Godot 的导出过滤器中显式包含。

本地可信 PCK 可通过 `YooAssets.MountTrustedPack(path)` 在首次读取前挂载，默认保留已有同名文件。挂载对整个进程生效，销毁包不会卸载 PCK。示例测试用 Godot 的 PCKPacker 实际打包并读取数据。

## 制作增量更新

在构建机器上准备独立的内容目录和签名密钥。以下命令在仓库根目录执行，`../content` 内的路径与游戏中 `res://` 后的相对路径一致。私钥只在构建端保存。公钥放进客户端的可信配置。把 `artifacts/feed` 作为静态站点发布，先上传 `blobs`，最后发布 `latest.json`。

```powershell
dotnet run --project Tools/YooPack -- keygen ../publisher.pem ../public.pem
dotnet run --project Tools/YooPack -- build DefaultPackage Windows-x64 1 ../content artifacts/feed ../publisher.pem
python -m http.server 8000 --bind 127.0.0.1 --directory artifacts/feed
```

上面的本机服务用于联调。正式环境需要 HTTPS 目录地址，末尾保留斜杠。每次发布递增版本号，提供覆盖层的完整快照。相同内容按摘要复用。新快照里移除的路径回到基础包。支持 bytes、json、png、jpg、webp、wav、ogg。脚本、DLL、场景和远程 PCK 不参与更新。单文件上限 256 MiB，最多 4096 个文件。原始图片和音频在主线程解码，适合小型资源。

```csharp
// 包创建后，首次加载前
var updates = package.ConfigureUpdates(publicKeyPem,
    ProjectSettings.GlobalizePath("user://packages"), "Windows-x64");
var tablePath = package.ResolvePath("res://Data/items.bytes");
// 成功打开首窗后再提交本次启动
updates.ConfirmLaunch();
// 在更新入口调用。下载失败时保留现有版本
var plan = await updates.RequestPackageVersionAsync(new System.Uri("http://127.0.0.1:8000/"));
await plan.BeginDownloadAsync(p => GD.Print($"{p.Bytes}/{p.TotalBytes}"));
```

客户端校验 ECDSA 签名、包名、平台、文件长度和 SHA-256。下载进度按完整文件报告。下载完成后，下一次启动应用新内容。若首次启动未确认，下一次启动回退。缓存损坏时尝试旧版本，最后回到内置资源。每个缓存目录同时只供一个游戏进程使用。当前不会自动回收历史内容，也不做分块续传。

## 验证

```powershell
dotnet run --project Tests
dotnet build YooAssetGodot.csproj
& $godot --headless --path . --import
& $godot --headless --path . --quit-after 600 -- --smoke-test
```

`$godot` 指向 Godot .NET 控制台程序。成功时分别输出 `YOO_UPDATE_PASS` 和 `YOOASSET_GODOT_PASS`。更新测试在回环地址启动临时 HTTP 服务，每次生成临时密钥，覆盖增量、取消、错误签名、错误摘要、版本回退和缓存损坏。
