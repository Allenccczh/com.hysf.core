# 开发、验证与发布

[返回使用导航](<../README.md>)

本文面向 Hysf Core 维护者，区别于业务项目的[模块接入说明](<../README.md#按任务查找使用说明>)。包源码仓库与开发验证工程不是同一份文件树；不要把验证工程的场景、SDK 或构建配置当作安装 UPM 包后自带的内容。

## 工程与发布边界

| 环境 | 包含内容与用途 |
| --- | --- |
| 包仓库 `main` | 包源码、模块说明、配置模板和模块 Tests；用于维护与源码测试。 |
| 包仓库 `upm`／版本标签 | 从开发提交生成的发布快照；[导出规则](<../.gitattributes>)剔除全部 Tests 目录及其元数据，保留使用文档与模板。 |
| 开发验证工程 `HysfCoreDev_Unity` | 包嵌入于 `Packages/com.hysf.core/`，工程另有 `Assets/`、`ProjectSettings/`、宿主 SDK 和平台测试场景；这些工程内容不在 Core 包仓库内。 |
| 业务工程 | 通过固定版本安装 Core；自行维护启动入口、资源地址、业务场景、配置和目标渠道 SDK。 |

以下代码块中的工程路径均**相对于开发验证工程根目录**，不是包内可点击的文件入口：

```text
HysfCoreDev_Unity/
├── Assets/Scenes/PlatformSdkTest.unity
├── Assets/PlatformTests/PlatformSdkTest.cs
├── Assets/PlatformTests/PlatformSdkLogConfig.asset
├── Packages/com.hysf.core/
├── Packages/manifest.json
├── ProjectSettings/
└── SdkPackages/TTSDK@6.9.8/
```

仅取得 UPM 包时，无法直接打开上述预置测试场景。可以在自己的工程按[平台文档](<../Core/Platform/README.md>)搭建验证入口；需要复现现有测试场景时，应使用团队的开发验证工程，而非在包目录中寻找该场景。

## 开发接入

- 当前开发工程使用团结引擎 **1.10.1**（编辑器版本 `2022.3.62t13`）；最低兼容声明以[包清单](<../package.json>)为准。
- 可以把包源码嵌入工程 `Packages/com.hysf.core/`，或在 Package Manager 选择 **Add package from disk...** 并打开包根的 [package.json](<../package.json>)。
- 使用 `main` 开发源码和测试，不在已生成的发布快照、Unity 的 Library 缓存或第三方 SDK 源码中修复 Core。
- 公共运行时代码共用 [Core.Runtime](<../Core/Core.Runtime.asmdef>)；渠道和编辑器程序集有各自编译条件。不要为文档中的模块目录推断不存在的运行时程序集。
- 自有代码日志经由 [CoreLog](<../Core/Log/README.md>) 输出。运行测试或场景前按需配置日志分类，避免把默认关闭的诊断输出当作未执行。

## 源码测试与回归

**以下是维护时应执行的验证步骤，不是对本次或任意版本已通过测试的声明。** 使用项目指定编辑器，先确认编译通过，再根据影响范围执行：

- Edit Mode：Audio、Common、Load、Log、Platform、Record、Resource 和 UI 的现有模块测试。
- Play Mode：资源场景加载与生命周期相关测试；修改其他运行时生命周期时补充相应验证。
- Audio 的场景接线、声音播放和相机跟随，以及 Fps 的实际显示效果，按模块说明补充场景验证。

模块 Tests 随 `main` 源码维护，发布快照会剔除它们。开发验证工程通过 `Packages/manifest.json` 直接依赖 `com.unity.test-framework`，生产包从 0.3.0 起移除此依赖。外部源码包若需要被 Unity Test Runner 发现，可在**验证工程**的 UPM 清单顶层配置 `testables` 后打开 **Window → General → Test Runner**；该设置属于验证工程，不是 Core 包清单的依赖：

```json
"testables": ["com.hysf.core"]
```

编辑清单时将此属性合并到既有 JSON 根对象，不替换其他依赖或已有 `testables`。通过发布标签安装的包已剔除测试，仅配置 `testables` 不会恢复它们。

## 小游戏 SDK 与验证工程测试

### SDK 条件

业务接入通用要求及能力矩阵见[平台模块](<../Core/Platform/README.md>)。团结引擎 MiniGame 构建需要选择目标子平台，并在宿主工程安装对应官方 SDK；每次构建只激活一个渠道。

当前验证工程的依赖记录为：微信 WXSDK **0.1.32**（Git 提交 `f67e7851c345f514e9079819cae16273ff05b33c`），抖音 SDK 为本地 **TTSDK@6.9.8**。本地目录名中的版本用于构建窗口的 SDK 版本识别。该记录不是 Core 自动安装的依赖，也不代表所有 SDK／引擎组合都受支持。

官方入口：[微信 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/WechatSDK.html) · [抖音 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/DouyinSDK.html)。

### 预置场景操作

在开发验证工程中执行，而不是在包目录中执行：

首页“测试登录”和云存档页“同步存档”共用 [LoginService](../Core/Login/README.md#background) 的登录任务和身份。编辑器使用场景调试账号直连 `http://127.0.0.1:8300`。小游戏通过当前 Game ID 的远程配置取得地址，经 SDK 取码、Portal 兑换后登录游戏服。首次点击允许交互登录，自动重试使用静默取码。

云存档开关立即生效。开启后不点“同步存档”，返回首页点“测试登录”，应在 Console 看到 `[SaveManager] 云存档加载完成`。测试场景自动恢复领先的云端关卡。先登录再开启也应应用快照，两个页面的 playerID 一致。关闭开关或返回首页不会登出。再次开启同步时不应重新请求登录或用旧快照覆盖新进度。

测试[业务日志](../Core/Record/README.md#业务日志上报)时，先在首页登录，再进入“云存档测试”。依次填写 Reason、CustomReason 和 CustomData，例如 `STAGE`、`startStage`、`{"stageID":1001}`。后两项可留空。点击“提交日志”只发起一次 `/sc_doRecord` 请求，云存档关闭时也可用。开启 **Record Enabled** 后在 Console 搜索 `[doRecord]` 查看结果，云存档诊断由 **Save Enabled** 控制。

在 Console 中检查 **Config Enabled**、**Login Enabled** 和 **Net Enabled** 对应的步骤日志。按失败阶段查阅[配置字段](../Core/Config/README.md)、[登录流程](../Core/Login/README.md#background)或[网络与业务错误](../Core/Net/README.md)。

1. 打开 `Assets/Scenes/PlatformSdkTest.unity`，该场景已加入工程构建场景列表。保留场景中绑定的两个 Text、三个 Button 和日志配置；仅挂测试脚本不等于完成场景接线。
2. 在开发工程导入的 `Quick Start/Scripts/QuickStartAppConfigs.cs` 顶部填写项目共用的 `CONFIG_URL`，在 `Resolve` 中按 Game ID 配置各渠道广告位。编辑器、Windows 和普通 WebGL 使用 Bootstrap 的 **Preview Game Id**。发布模板中的地址留空，避免将开发测试地址带给接入项目。
3. 在 **File → Build Settings → MiniGame** 激活目标渠道，在目标 Build Profile 的 Inspector 填写小游戏 AppID、导出目录及与解析分支匹配的 **Game ID**。只勾选本次目标 Profile，再执行原生 **Build**；构建扩展将绑定的 Game ID 写入包内资源。
4. 在渠道开发者工具或真机中核对显示的 Game ID 和平台，分别操作**测试登录**、**测试激励广告**和**测试插屏广告**。登录成功后核对游戏服返回的玩家编号。
5. 激励视频分别验证完整观看和提前关闭；广告结果以[渠道矩阵](<../Core/Platform/README.md#support>)为准。微信插屏当前返回 `false`，不能把这个结果当作测试场景接线故障；桌面和普通 WebGL 的激励成功只是模拟。
6. 抖音插屏首次展示及相邻展示受宿主频率限制，拒绝时核对 SDK 错误码，不通过重复高频调用绕过限制。[抖音插屏接口](https://developer.open-douyin.com/docs/resource/zh-CN/mini-game/develop/api/c-api/ads/interstitial-ad)。

测试场景使用自己的 `PlatformSdkLogConfig`；平台初始化、登录与广告状态由 `LogCategory.Platform` 记录，检查配置中的 **Platform Enabled**。真机／渠道构建结果应单独记录，不能以编辑器模拟成功代替。

## 发布流程

现有仓库使用 `main` 维护开发源码和测试，使用唯一的 `upm` 分支维护发布快照。维护流程：

1. 在 `main` 更新[包版本](<../package.json>)与[根 README 安装地址](<../README.md#版本与安装>)，同步相关模块说明和迁移说明。版本标签、包版本和安装示例保持一致。
2. 从选定的 `main` 提交生成 `git archive` 快照；[.gitattributes](<../.gitattributes>)会排除各模块 Tests 和对应元数据。不要手动删改开发分支的测试来制作发布包。
3. 用快照替换 `upm` 分支包文件并提交。替换前确认操作的绝对路径和分支，保留仓库元数据；核对最终文件树，不夹带开发工程资产或宿主 SDK。
4. 核对根导航、各模块的 `Core/<模块名>/README.md`、开发说明、配置模板、`Samples~/QuickStart` 和必要的 `.meta` 均保留。检查发布快照中的相对链接，确保使用文档不依赖被排除的 Tests 或工程外路径。
5. 在空白 Unity／团结引擎工程中从该发布提交安装，确认依赖解析及编译、生产包清单无 `com.unity.test-framework`，并通过 Package Manager 导入 Quick Start，确认脚本编译及预制体引用有效。平台能力另外按目标渠道验证。
6. 为 `upm` 的发布提交创建与包版本一致的 `v<版本号>` 标签，一同推送 `main`、`upm` 和标签。不为每个版本另建发布分支，也不移动已经发布的版本标签。

使用方固定标签或提交；`upm` 分支会随新版本更新，不应作为生产工程自动跟随的版本。涉及不兼容 API 时在根页保留醒目升级入口，并把具体适配步骤放在对应模块；现有例子为 [0.2.0 平台迁移](<../Core/Platform/README.md#migration-020>)。
