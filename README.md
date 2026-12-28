# Yooasset-Godot

给 Godot C# 项目用的资源管理库。用逻辑地址加载资源，用句柄管理引用，把场景和共享依赖构建成多个 PCK，再按标签下载需要的内容。灵感来自 [YooAsset](https://github.com/tuyoogame/YooAsset)，在 Godot 上独立实现。

**Godot 4.7.2 .NET · .NET 10 LTS · 已验证 Windows x64 · [MIT](LICENSE)**

[快速开始](#快速开始) · [功能清单](#功能清单) · [未完成与限制](#未完成与限制) · [接入已有项目](#接入已有项目) · [资源收集与自动分包](#资源收集与自动分包) · [发布与下载](#发布与下载) · [版本恢复与发行](#版本恢复与发行) · [验证](#验证) · [故障排查](#故障排查)

![示例在加载 Badge 后只缓存一份资源，持有一个句柄，等待请求为零](docs/dashboard.png)

**可以独立使用。** 只加载本地资源时，复制 [addons/yooasset](addons/yooasset) 即可。需要窗口、流程、配置表和游戏代码更新时，可参考集成项目 [TEngine-Godot](https://github.com/Dazzling-Horizon/TEngine-Godot)。本仓库不依赖该框架。

## 快速开始

安装 [Godot 4.7.2 的 .NET 版](https://godotengine.org/download/archive/4.7.2-stable/) 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。首次还原 NuGet 依赖可能需要网络。默认演示只使用本地资源。

```powershell
git clone https://github.com/Dazzling-Horizon/Yooasset-Godot.git
Set-Location Yooasset-Godot
dotnet build YooAssetGodot.sln
```

在 Godot 项目管理器导入仓库根目录的 [project.godot](project.godot)，等待导入完成后按 **F5**。也可以在 PowerShell 7.2 或更高版本中运行。请将控制台程序路径换成本机安装路径，后文复用 `$godot`。

```powershell
$godot = 'C:\Godot\Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path . --import
& $godot --path .
```

### 观察一次资源的完整生命周期

| 操作 | 可以观察到的变化 |
| --- | --- |
| 点击 **Load asset** | 异步加载 `Badge`，完成后 `Cached = 1`、`Handles = 1`、`Pending = 0` |
| 按 **F3** 或点击 **Inspector** | `Badge` 与 `Alias` 都指向 `res://Demo/Badge.tscn`。两个地址共享同一条资源路径 |
| 持有句柄时点击 **Clear unused** | 资源仍在使用，缓存保留 |
| 点击 **Release** | 句柄数归零，缓存暂时保留以便复用 |
| 再点 **Clear unused** | 移除空闲缓存项。若其他节点仍引用资源，实际内存释放由 Godot 管理 |

示例代码见 [Demo/Main.cs](Demo/Main.cs) 和 [Demo/Dashboard.cs](Demo/Dashboard.cs)。想看两个包如何共享依赖，可直接运行[完整验证](#验证)。

## 功能清单

| 能力 | 当前实现 | 源码 |
| --- | --- | --- |
| 多包与地址 | 默认包、显式创建和销毁、包内地址与标签、同路径别名、包间隔离 | [YooAssets](addons/yooasset/YooAssets.cs) |
| 加载与释放 | 同步和异步句柄、同路径请求合并、取消单个等待方、引用计数、清理空闲项 | [ResourcePackage](addons/yooasset/ResourcePackage.cs) |
| 场景和批量操作 | 延迟实例化、叠加场景、句柄卸载、按标签预载、原始文件分帧读取 | [Operations](addons/yooasset/ResourcePackage.Operations.cs) |
| 资源构建 | 目录与模式筛选、自动地址、冲突检查、递归依赖、共享分包、构建差异报告 | [PackBuilder](addons/yooasset_editor/PackBuilder.cs) |
| 本地与远程 PCK | 本地目录、已签名目录、依赖检查、按需挂载、可用性查询、同版本追加 DLC | [Catalog](addons/yooasset/ResourcePackage.Catalog.cs) |
| 下载 | HTTPS 主备站、限并发、重试、取消、进度、标签依赖、HTTP Range 续传、空间预检 | [下载器](addons/yooasset/PackageUpdates.Download.cs) |
| 发布与回退 | ECDSA 签名清单、SHA-256 摘要、版本内容不可变、试用确认、失败隔离、双份状态记录与本地回退 | [YooPack](Tools/YooPack/Program.cs) · [版本管理](addons/yooasset/PackageUpdates.cs) |
| 缓存和诊断 | 查看可回收空间、保护当前版和上一版、清理断点文件、按地址查看引用与依赖 | [缓存管理](addons/yooasset/PackageUpdates.Cache.cs) · [检查面板](addons/yooasset/PackageInspector.cs) |

## 未完成与限制

| 范围 | 当前边界与影响 |
| --- | --- |
| Unity 兼容 | 无法直接读取 Unity AssetBundle、YooAsset 旧版清单或场景。未做 Unity 原库全量 API 对照。迁移时需重新收集和导出 Godot 资源 |
| 运行时换包 | PCK 对进程全局生效。销毁资源包或清除缓存不能卸载已挂载的 PCK。同路径内容发生变化时需要重启 |
| 更新粒度 | 按完整文件的摘要复用，文件内部没有二进制差分。修改一个大型 PCK 仍需要下载新的整个 PCK |
| 收集器 | 无法推断动态拼接路径。脚本和未支持的文件类型会被拒绝。各平台应使用对应的导入产物 |
| 性能与容量 | 主线程解码图片和音频，大型资源需要单独测帧时间和峰值内存。单文件最多 256 MiB，每份更新清单最多 4096 项。一个缓存目录同时只供一个游戏进程使用 |
| 信任边界 | 不提供不可信 Mod 沙箱、可执行代码更新器或密钥托管服务。签名验证不能代替对发布内容的审查 |
| 发布环境 | 完整验证使用 Windows x64 和回环服务器。未覆盖生产 CDN、灰度发布、代理、长期弱网、全链路告警和密钥轮换 |
| 平台 | Android、iOS、Web、Linux 和 macOS 尚无与 Windows 同等级的导出和设备测试。配置里的 `Platform` 只用于内容隔离 |

## 接入已有项目

1. 复制 [addons/yooasset](addons/yooasset) 到 `res://addons/yooasset`，在 C# 工程启用 `<Nullable>enable</Nullable>`。
2. 准备一个 `PackedScene`。可直接复制示例的 [Demo/Badge.tscn](Demo/Badge.tscn)，或者把下面的地址换成自己项目中的路径。
3. 将以下 `Start.cs` 挂到一个常驻节点上。这个最小示例由该节点拥有全部包，退出时统一清理。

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

如果已有全局驱动，复用它即可。只拥有一个包的场景应释放自己持有的句柄，避免销毁其他场景共用的包。直接 Dispose 包会注销同名注册并令句柄失效。调用方仍应释放句柄。

### 场景、预载与原始文件

以下片段在常驻节点的异步方法中使用。`package` 是前面创建的包，`token` 是调用方的 `CancellationToken`，`otherPackage` 则已将 `Raw` 注册到一个实际存在的原始文件。完整用例见 [Main.cs](Demo/Main.cs)。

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

## 发布与下载

先选一种发布方式。`build` 发布原始文件快照，`publish` 发布收集器生成的可信 PCK 目录。两者的包名、版本和密钥应根据实际产品分别管理。以下示例在发布机执行。

### 生成本地演示密钥

```powershell
$keys = Join-Path ([IO.Path]::GetTempPath()) ("YooKeys-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $keys | Out-Null
dotnet run --project Tools/YooPack -- keygen "$keys/private.pem" "$keys/public.pem"
```

演示结束后删除临时密钥。正式密钥仅存放在受控发布端，禁止提交到 Git 或放到静态站点。客户端只内置公钥。每个通道使用独立的 feed 目录，发布时先上传 `blobs/`，最后更新 `latest.json`。

### 发布分包并按需下载

完成上一节的示例构建后执行下面的命令。包名、平台和版本必须与 `catalog.json` 匹配。

```powershell
dotnet run --project Tools/YooPack -- publish DemoContent Windows-x64 1 artifacts/Packs/DemoContent/Windows-x64/1 artifacts/pack-feed "$keys/private.pem"
python -m http.server 8000 --bind 127.0.0.1 --directory artifacts/pack-feed
```

客户端默认拒绝远程 PCK。**只对受控发布方开启 `allowTrustedPacks`**。本机演示的 `primary` 可以使用 `new Uri("http://127.0.0.1:8000/")`。`backup` 为备用目录的 `Uri`，没有备站时可以传 `null`。`publicKeyPem` 为公钥文本，`cacheDirectory` 是客户端独占的绝对路径。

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

### 发布普通文件

准备独立的内容目录，使其中的路径与游戏资源去掉 `res://` 后一致。下面创建一个演示用目录和数据文件，使用另一个端口和 feed 目录。若将两条发布路径用于生产，请分别生成密钥并使用独立发布权限。

```powershell
$content = Join-Path $keys 'content'
New-Item -ItemType Directory -Path "$content/Data" | Out-Null
[IO.File]::WriteAllBytes("$content/Data/items.bytes", [byte[]](1, 2, 3))
dotnet run --project Tools/YooPack -- build DefaultPackage Windows-x64 1 $content artifacts/file-feed "$keys/private.pem"
python -m http.server 8001 --bind 127.0.0.1 --directory artifacts/file-feed
```

这个 HTTP 服务只用于回环联调。正式环境需要 HTTPS 目录地址，末尾保留斜杠。每次发布递增版本号，提供覆盖层的完整快照。相同内容按摘要复用。新快照里移除的路径回到基础包。支持 bytes、json、png、jpg、webp、wav、ogg。原始文件更新拒绝脚本、DLL、场景和 PCK。场景请使用上面的可信分包模式。单文件上限 256 MiB，最多 4096 个文件。原始图片和音频在主线程解码，适合小型资源。

```csharp
// 包创建后，首次加载前
var updates = package.ConfigureUpdates(publicKeyPem,
    ProjectSettings.GlobalizePath("user://packages"), "Windows-x64");
var tablePath = package.ResolvePath("res://Data/items.bytes");
// 成功打开首窗后再提交本次启动
updates.ConfirmLaunch();
// 在更新入口调用。下载失败时保留现有版本
var plan = await updates.RequestPackageVersionAsync(new System.Uri("http://127.0.0.1:8001/"));
await plan.BeginDownloadAsync(p => GD.Print($"{p.Bytes}/{p.TotalBytes}"));
```

下载器默认并发数为 4，重试次数为 2，空间预留为 32 MiB。可通过 `DownloadOptions` 调整。客户端校验 ECDSA 签名、包名、平台、文件长度和 SHA-256。下载进度包含文件数和已写字节数。支持受限并发、失败重试、备站和 HTTP Range 续传。服务端忽略 Range 时从头写入，完整文件校验通过后才替换。下载完成后，下一次启动应用新内容。若首次启动未确认，下一次启动回退。缓存损坏时尝试旧版本，最后回到内置资源。每个缓存目录同时只供一个游戏进程使用。未通过首次启动的版本会被隔离，可发布更高版本，或经过人工确认后调用 `AllowRetry(version)`。同版本不同内容会被拒绝。使用 `InspectCache()` 查看空间，`ClearUnusedCache()` 保护当前、上一版和待启用的快照。传入 true 还会删除残留的部分下载。调用前结束下载任务。

## 版本恢复与发行

`HighestConfirmedVersion` 记录已确认过的最高版本。当前缓存损坏时允许在本地使用上一版或基础包，网络下载仍须符合已确认版本下限。同版本只接受原清单内容。发布方如需恢复历史内容，应以更高版本号重新签发。旧版状态文件在首次启动时迁移。

主状态文件损坏时优先读取恢复副本。两份状态均无法解析时，`RequiresJournalRepair` 为真，客户端使用内置资源，停止在线更新和缓存清理。应保留故障目录供诊断，恢复可信的安装备份或通过发行渠道交付新的基础包。此机制处理普通磁盘故障，不能阻止本机用户清除全部缓存。

使用 .NET 10 SDK。Windows 验证工具会检查打包的实际运行库、缺失组件和误带的开发文件，将调试符号另存到 symbols。将 `YOO_RELEASE_PASS` 输出目录传给 `./Tools/PackWindows.ps1 -Release $release -Version 0.4.0-rc1` 即可生成包含第三方声明的 ZIP、校验报告和 SHA-256。可追加 `-RequireSigned`，要求主程序已具有有效的 Windows 签名。默认生成的演示包用于验证，不能代替产品的签名和发布流程。

## 验证

Windows 完整验收使用 PowerShell 7.2 或更高版本、Python 3 与同版本的 Windows .NET 模板，运行 `./Tools/Verify.ps1 -Godot $godot`。脚本会创建临时密钥，导出不含 DLC 的 Windows 客户端，逐次验证分包、安装、按需下载与离线重启。测试目录会保留供排查，脚本退出时移除临时私钥。

```powershell
dotnet run --project Tests
dotnet build YooAssetGodot.csproj
& $godot --headless --path . --import
& $godot --headless --path . --quit-after 600 -- --smoke-test
```

上述命令可以单独运行。`dotnet run --project Tests` 启动本地回环服务，用临时密钥执行更新和传输测试。Godot 集成验证需要先完成 C# 构建和导入。

### 这轮验证覆盖了哪些场景

| 验证 | 通过标记 | 主要覆盖内容 |
| --- | --- | --- |
| [更新测试](Tests/Program.cs) | `YOO_UPDATE_PASS checks=38` | 错误签名、数据损坏、取消、版本冲突、回退、隔离、状态恢复与旧格式迁移 |
| [传输测试](Tests/TransferTests.cs) | `YOO_TRANSFER_PASS checks=15` | 并发上限、断点续传、服务器忽略 Range、备站、标签依赖、空间不足与缓存保护 |
| [Godot 集成](Demo/Main.cs) | `YOOASSET_GODOT_PASS` | 多包、别名请求、单独取消、场景生命周期、原始 PCK 读取与资源释放 |
| [Windows 导出联调](Demo/ReleaseTest.cs) | `YOO_STAGE_PASS`、`YOO_DLC_PASS`、`YOO_PACK_PASS` | 基础客户端排除 DLC，首次取得目录、Harbor 和 Shared，随后只补一个 Range 包，关停服务器后仍可加载 |
| [发布包检查](Tools/CheckWindows.ps1) | `WINDOWS_PAYLOAD_PASS` | 核对实际运行库、必需组件、调试文件和签名状态。默认允许没有发行者签名的演示程序 |

```powershell
./Tools/Verify.ps1 -Godot $godot
# 将最后一行 YOO_RELEASE_PASS 后面的目录赋给 $release
./Tools/PackWindows.ps1 -Release $release -Version 0.4.0-rc1
```

## 故障排查

| 现象 | 优先检查 |
| --- | --- |
| 异步加载一直等待 | 是否有常驻节点在主线程每帧驱动包，节点是否因场景切换或暂停停止运行 |
| 点击 Release 后内存没有立刻下降 | 查看 `HandleCount`、`CachedCount` 和 F3 检查面板。释放所有句柄后清理空闲缓存，并检查场景实例是否仍持有资源 |
| 构建时报地址重复 | 默认地址使用不带扩展名的文件名。调整同名文件或收集规则，确认不同组没有重复采集 |
| 本地正常，导出后找不到资源 | 对照 `report.md`、导出过滤器和目标平台的导入文件。原始文件需显式包含，DLC 需检查 `IsAvailable` |
| 下载成功但还是旧版 | 检查 `PendingVersion` 和 `ActiveVersion`。新版本需重启，首次启动应在关键资源可用后调用 `ConfirmLaunch()` |
| 恢复旧内容时被拒绝 | 查看 `HighestConfirmedVersion`、`RejectedVersion` 和 `LastError`。用更高版本号签发已验证的旧内容，避免重用旧版本号 |
| 缓存目录需要修复 | 新下载和清理都会暂停。保留故障目录，检查两份状态文件及备份。不要在诊断前删除全部记录 |

## 反馈与贡献

欢迎通过 [Issues](https://github.com/Dazzling-Horizon/Yooasset-Godot/issues) 提供最小工程、Godot 与 .NET 版本、资源类型、包版本、复现步骤和脱敏日志。不要上传私钥、令牌或私有 CDN 地址。修改下载或回退逻辑时，请附失败路径测试。调整分包器时，请说明旧目录格式是否仍可读取。

## 许可与致谢

自有代码使用 [MIT License](LICENSE)，Copyright (c) 2026 Dazzling-Horizon。允许商用、修改和再分发。分发软件副本或实质性部分时，请保留版权声明和许可文本。随 Windows 示例分发的 Godot 和 .NET 运行库遵循各自许可，相关文件见 [Notices](Notices)。

感谢 [YooAsset](https://github.com/tuyoogame/YooAsset) 的资源包、句柄和版本管理设计。本项目由 Dazzling-Horizon 独立维护，与上游项目没有官方隶属关系。
