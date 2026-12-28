# Yooasset-Godot

Godot 4.7.2 .NET / C# / Windows x64 资源管理库。参考 [YooAsset](https://github.com/tuyoogame/YooAsset) 的包、地址、句柄和更新流程独立实现。运行库只依赖 GodotSharp 和 .NET 10 LTS。与 Unity 版的 AssetBundle、清单及 API 不直接兼容。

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

运行示例可点击 Load asset、Release、Clear unused 并按 F3 检查引用。直接 Dispose 包会注销同名注册并令句柄失效。调用方仍应释放句柄。

### 场景、预载与原始文件

```csharp
// 先预载同一类型的资源。取消或失败时，自动释放本次已取得的所有句柄。
using var cached = await package.LoadAllAssetsAsync<PackedScene>("ui", token);
// 不传父节点时暂不实例化。多个 SceneHandle 可同时挂在不同容器下。
using var scene = await package.LoadSceneAsync("Badge", token: token);
var instance = scene.Activate(this);
// 在窗口或关卡结束时释放，示例中 using 作用域结束会自动卸载。
var bytes = await otherPackage.LoadRawFileAsync("Raw", token);
```

调用方负责场景的使用期。释放 SceneHandle 会移除场景实例并归还资源句柄，释放批量句柄只结束预载。按标签加载要求匹配的地址类型一致。原始文件分帧读取，每包每帧合计最多 256 KiB，默认单文件上限 64 MiB。可以通过 maxBytes 设置上限。上述操作都需要在主线程驱动 YooAssets.Update。

将更新驱动放在一个常驻节点上，每帧在主线程调用一次。包名全局唯一。每个包独立维护地址、标签和引用。调用 `GetAssetInfos("ui")` 查询标签，`LoadAssetSync<T>` 同步获取句柄，`LoadRawFile` 读取二进制。使用完毕后释放句柄，切场时调用 `UnloadUnusedAssets()` 移除无句柄的缓存。节点仍持有的资源由 Godot 管理。自定义原始文件需要在 Godot 的导出过滤器中显式包含。

如果宿主要求所有脚本回调都在主线程上，可用 `YooAssets.CreatePackage("Main", threadedLoading: false)`。此时每包每帧处理一个待加载路径，保留请求合并与取消。大场景同步读取可能阻塞当前帧，官方 .NET 客户端默认使用 Godot 后台加载。

本地可信 PCK 可通过 `YooAssets.MountTrustedPack(path)` 在首次读取前挂载，默认保留已有同名文件。挂载对整个进程生效，销毁包不会卸载 PCK。示例测试用 Godot 的 PCKPacker 实际打包并读取数据。

## 资源收集与自动分包

构建项目后在插件列表启用 `Yooasset-Godot`，使用底部面板的「扫描依赖」「构建 PCK」。命令行也能执行相同流程。

```powershell
dotnet build YooAssetGodot.sln
& $godot --headless --path . --import
& $godot --headless --path . res://addons/yooasset_editor/Build.tscn -- --scan
& $godot --headless --path . res://addons/yooasset_editor/Build.tscn
```

[示例配置](yooasset.build.json) 每个分组指定目录、包含模式、可选 Exclude 列表、标签。以文件名去掉扩展名作为地址。冲突直接报错，递归读取 Godot 依赖，共用资源放在 Shared。对导入资源收集 remap 元数据和当前平台导入产物。构建目录为 `artifacts/Packs/包名/平台/版本/`，包含 catalog.json、Packs 和 report.md，报告列出引用组、大小和版本差异。重复构建同一版本只允许产物完全相同。请在对应目标的导入环境构建，不要用修改平台名来代替跨平台导入。

本地内容可调用 `package.LoadCatalog(绝对构建目录)`。另一个工程若要使用编辑器工具，复制 `addons/yooasset_editor` 和配置，并将 artifacts 目录排除在导出之外。动态拼出的资源路径无法自动分析，需要显式配置收集。当前收集器对场景脚本和未知文件类型会报错。

## 分包发布和按需下载

```powershell
dotnet run --project Tools/YooPack -- publish DemoContent Windows-x64 1 artifacts/Packs/DemoContent/Windows-x64/1 artifacts/feed ../publisher.pem
```

密钥生成命令见下节。客户端默认拒绝远程 PCK。**只有完全信任发布方时**才可显式开启 `allowTrustedPacks`。PCK 挂载会改变全进程资源映射，应当像游戏程序一样审查打包内容和保护签名密钥。不要为外部 Mod 开启这个选项。

```csharp
var pkg = YooAssets.CreatePackage("DemoContent");
var patches = pkg.ConfigureUpdates(publicKeyPem, cacheDirectory, "Windows-x64", allowTrustedPacks: true);
patches.Options = new DownloadOptions(Concurrency: 4, Retries: 2);
if (patches.ActiveVersion == 0)
{
    var first = await patches.RequestPackageVersionAsync(primary, backup);
    await first.ForTags("harbor").BeginDownloadAsync();
    return; // 下次启动使用新快照
}
pkg.LoadCatalog();
using var handle = await pkg.LoadAssetAsync<PackedScene>("HarborCard");
AddChild(handle.AssetObject.Instantiate());
patches.ConfirmLaunch();
var plan = await patches.RequestPackageVersionAsync(primary, backup);
await plan.ForTags("range").BeginDownloadAsync();
```

无标签文件属于基础内容，标签选择自动包含依赖。已启用版本的新增标签下载后立即可用，跨版本切换在下次启动完成。包内资源使用 `IsAvailable` 判断本地状态。PCK 首次读取前校验并挂载，再按需加载。清缓存不会卸载已挂载的包。需要热切换时应使用新进程。可通过 `package.Diagnostics()` 或 `PackageInspector.Watch(package)` 查看引用、依赖和等待状态。

## 制作增量更新

在构建机器上准备独立的内容目录和签名密钥。以下命令在仓库根目录执行，`../content` 内的路径与游戏中 `res://` 后的相对路径一致。私钥只在构建端保存。公钥放进客户端的可信配置。把 `artifacts/feed` 作为静态站点发布，先上传 `blobs`，最后发布 `latest.json`。

```powershell
dotnet run --project Tools/YooPack -- keygen ../publisher.pem ../public.pem
dotnet run --project Tools/YooPack -- build DefaultPackage Windows-x64 1 ../content artifacts/feed ../publisher.pem
python -m http.server 8000 --bind 127.0.0.1 --directory artifacts/feed
```

上面的本机服务用于联调。正式环境需要 HTTPS 目录地址，末尾保留斜杠。每次发布递增版本号，提供覆盖层的完整快照。相同内容按摘要复用。新快照里移除的路径回到基础包。支持 bytes、json、png、jpg、webp、wav、ogg。原始文件更新拒绝脚本、DLL、场景和 PCK。场景请使用上面的可信分包模式。单文件上限 256 MiB，最多 4096 个文件。原始图片和音频在主线程解码，适合小型资源。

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

客户端校验 ECDSA 签名、包名、平台、文件长度和 SHA-256。下载进度包含文件数和已写字节数。支持受限并发、失败重试、备站和 HTTP Range 续传。服务端忽略 Range 时从头写入，完整文件校验通过后才替换。下载完成后，下一次启动应用新内容。若首次启动未确认，下一次启动回退。缓存损坏时尝试旧版本，最后回到内置资源。每个缓存目录同时只供一个游戏进程使用。未通过首次启动的版本会被隔离，可发布更高版本，或经过人工确认后调用 `AllowRetry(version)`。同版本不同内容会被拒绝。使用 `InspectCache()` 查看空间，`ClearUnusedCache()` 保护当前、上一版和待启用的快照。传入 true 还会删除残留的部分下载。调用前结束下载任务。

## 版本恢复与发行

`HighestConfirmedVersion` 记录已确认过的最高版本。当前缓存损坏时允许在本地使用上一版或基础包，网络下载仍须符合已确认版本下限。同版本只接受原清单内容。发布方如需恢复历史内容，应以更高版本号重新签发。旧版状态文件在首次启动时迁移。

主状态文件损坏时优先读取恢复副本。两份状态均无法解析时，`RequiresJournalRepair` 为真，客户端使用内置资源，停止在线更新和缓存清理。应保留故障目录供诊断，恢复可信的安装备份或通过发行渠道交付新的基础包。此机制处理普通磁盘故障，不能阻止本机用户清除全部缓存。

使用 .NET 10 SDK。Windows 验证工具会检查打包的实际运行库、缺失组件和误带的开发文件，将调试符号另存到 symbols。将 `YOO_RELEASE_PASS` 输出目录传给 `./Tools/PackWindows.ps1 -Release $release -Version 0.4.0-rc1` 即可生成包含第三方声明的 ZIP、校验报告和 SHA-256。可追加 `-RequireSigned`，要求主程序已具有有效的 Windows 签名。默认生成的演示包用于验证，不能代替产品的签名和发布流程。

## 验证

Windows 完整验收使用 PowerShell 7、Python 3 与同版本的 Windows .NET 模板，运行 `./Tools/Verify.ps1 -Godot $godot`。脚本会创建临时密钥，导出不含 DLC 的 Windows 客户端，逐次验证分包、安装、按需下载与离线重启。测试目录会保留供排查，脚本退出时移除临时私钥。

```powershell
dotnet run --project Tests
dotnet build YooAssetGodot.csproj
& $godot --headless --path . --import
& $godot --headless --path . --quit-after 600 -- --smoke-test
```

`$godot` 指向 Godot .NET 控制台程序。成功时分别输出 `YOO_UPDATE_PASS` 和 `YOOASSET_GODOT_PASS`。更新测试在回环地址启动临时 HTTP 服务，每次生成临时密钥，覆盖增量、取消、错误签名、错误摘要、版本回退和缓存损坏。
