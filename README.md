# Hysf Core

Hysf Core 是面向 Unity／团结引擎小游戏的基础运行库，以 Unity Package Manager（UPM）包 `com.hysf.core` 发布。已有基础能力满足需求时，优先复用对应模块。

**本文是使用导航，不是全部 API 手册。** 开发者与 Agent 应先按任务找到模块，再阅读该模块的前置条件、示例、生命周期和限制；不要仅凭能力名称推断接口或渠道支持。

## 版本与安装

- 当前包版本为 **0.7.0**，版本及依赖以 [package.json](<package.json>) 为准。
- 包清单声明最低 Unity 版本：**2022.3**。
- 开发验证工程使用**团结引擎 1.10.1**（`2022.3.62t13`）。历史记录中 `v0.1.0` 已完成该编辑器下的编译和测试，此记录不代表后续版本或所有渠道均已全面验证。
- 查阅文档时切换到项目锁定的版本标签或提交；升级时查阅目标版本，不将默认分支说明直接套用到旧版本。

在编辑器中打开 **Window → Package Manager → + → Add package from git URL...**，输入固定版本地址：

```text
https://github.com/Allenccczh/com.hysf.core.git#v0.7.0
```

安装后在 **In Project** 列表中找到 **Hysf Core**。将使用方项目的 UPM 依赖声明和锁定文件一并纳入版本控制，不直接跟随开发分支。

**0.7.0 升级说明**　新增 [RecordControl.doRecord](Core/Record/README.md#业务日志上报)，登录后可独立上报业务事件，无需开启云存档。[日志配置](Core/Log/README.md#默认开关)新增默认开启的 `Record` 和 `Save` 分类，分别控制记录与业务上报、云存档诊断。升级后如需关闭这些日志，请单独调整对应开关。

**0.6.1 升级说明**　修复微信、抖音小游戏重启后可能读不到 Stage 和 Record 本地存档的问题。[LocalStorage](Core/Common/README.md#storage) 在场景加载前接入渠道存储，登录前即可读取。业务接口和云端合并规则不变。升级后需重新构建小游戏包。

**0.6.0 升级说明**　新增[后台登录与共享登录状态](Core/Login/README.md)、[关卡进度](Core/Stage/README.md)和 [Record 云存档](Core/Record/README.md#云端合并和上传)。默认仍只保存本地数据，已有 Record 读写接口和本地键保持兼容。调用 [SaveManager.setCloudSaveEnabled(true)](Core/Save/README.md) 即可统一启用云同步。两个模块各自按顺序上传，每项传输失败后最多重试 3 次，间隔 2 秒。UPM 会引入 Newtonsoft JSON 3.2.2。

需要远程配置时，在项目的 `QuickStartAppConfigs.cs` 中设置共用的 `CONFIG_URL` 并传给 `AppConfigItem` 的可选参数 `configUrl`。初始化平台不会自动下载配置或登录。

## 快速开始（推荐）

在 Package Manager 的 **Hysf Core → Samples** 中导入 **Quick Start**。将 `UIRoot.prefab` 与 `AudioResident.prefab` 拖入空场景，在空对象上添加 `CoreQuickStartBootstrap` 后按 Play。可将 `DefaultLogConfig.asset` 指定给启动脚本，留空时会创建默认配置。完整步骤见 [Quick Start](<Samples~/QuickStart/README.md>)。

也可通过 Hierarchy 的 **GameObject → Hysf Core** 菜单创建 **UI Root**、**Audio Resident (2D Only / 2D + 3D)** 或 **FPS HUD**。

## 在业务脚本中引用

业务脚本使用自定义 `.asmdef` 时，在 **Assembly Definition References** 中添加 **`Core.Runtime`**；默认 `Assembly-CSharp` 可以直接使用包内公共类型。基础模块共用 [Core.Runtime](<Core/Core.Runtime.asmdef>)，不是每个目录各有一个运行时程序集。

包清单声明 Addressables、uGUI 等依赖；**小游戏官方渠道 SDK 不由 Core 自动安装**，接入条件见[平台模块](<Core/Platform/README.md>)。目录名不总等于命名空间，请以模块说明和源码为准。

## 按任务查找使用说明

| 业务需求 | 模块 | 使用说明 |
| --- | --- | --- |
| 同步事件发布、订阅与取消 | Common / Events | [事件总线](<Core/Common/README.md#events>) |
| 顺序／并发命令、父子命令、失败与取消 | Common / Commands | [命令调度](<Core/Common/README.md#commands>) |
| 模块启动、逐帧更新和停止 | Common / Modules | [模块生命周期](<Core/Common/README.md#modules>) |
| 纯 C# 单例 | Common / Singletons | [单例](<Core/Common/README.md#singletons>) |
| 本地键值存储 | Common / Storage | [LocalStorage](<Core/Common/README.md#storage>) |
| 登录前后开启或关闭云存档 | Save | [SaveManager](Core/Save/README.md) |
| Unix 时间、日／周／月边界 | Common / TimeAssit | [时间工具](<Core/Common/README.md#time-assit>) |
| 主线进度、云端进度保护与主动恢复 | Stage | [关卡进度](<Core/Stage/README.md>) |
| 整数记录、周期计数、离线修改、云同步与业务日志上报 | Record | [记录与周期计数](<Core/Record/README.md>) · [doRecord](Core/Record/README.md#业务日志上报) |
| Addressables 资源、Prefab 实例、场景和资源托管池 | Resource | [资源与场景管理](<Core/Resource/README.md>) |
| 已持有 Prefab 的独立实例复用 | Pool | [对象池](<Core/Pool/README.md>) |
| 加载步骤加权统计、加载进度 | Load | [加载进度](<Core/Load/README.md>) |
| 背景音乐、二维／三维音效与可选监听器 | Audio | [音频](<Core/Audio/README.md>) |
| 资源 UI、场景 UI、界面栈与安全区 | UI | [UI 管理](<Core/UI/README.md>) |
| 分类日志、自定义标签和错误保护 | Log | [日志](<Core/Log/README.md>) |
| 帧率及最近最长帧间隔显示 | Fps | [帧率显示](<Core/Fps/README.md>) |
| HTTP 文本、JSON 与游戏服短连接 | Net | [请求与业务码处理](Core/Net/README.md) |
| 下载远程配置、按渠道选择服务地址 | Config | [配置字段与加载方式](Core/Config/README.md) |
| 获取平台身份、登录游戏服、组合加载命令 | Login | [登录接入与迁移](Core/Login/README.md) |
| Game ID 配置、渠道初始化、登录、广告和抖音侧边栏入口 | Platform | [平台接入与能力矩阵](<Core/Platform/README.md>) |

## 接入前必读

按业务场景所需的能力选择以下接入步骤。

1. **先配置日志**：创建 LogConfig，由业务启动入口显式调用 `CoreLog.Configure`，早于其他模块输出日志。漏配时首次输出会附带一次 Warning，见[日志配置](<Core/Log/README.md>)。
2. **需要命令时接入帧循环**：先访问所需模块的 `Instance` 完成登记，再启动 ModuleManager，并由业务宿主驱动 `Tick` 和 `Stop`，见[模块生命周期](<Core/Common/README.md#modules>)。普通工具或场景组件不因此自动纳入管理。
3. **需要资源时配置 Addressables**：由使用方创建 Settings、分配资源／场景地址，并准备对应构建内容；取得的资源句柄和实例必须对称归还，见[资源管理](<Core/Resource/README.md>)。
4. **需要 UI 或音频时搭建场景**：使用上面的菜单或示例预制体，并按 [UI](<Core/UI/README.md>) 和[音频](<Core/Audio/README.md>)说明调整场景；音频组件默认在运行时补齐内部引用。
5. **需要小游戏能力时配置渠道 SDK**：在主线程初始化并等待完成；渠道支持和模拟行为以[平台矩阵](<Core/Platform/README.md#support>)为准，尤其微信插屏当前不支持。

## 升级、开发与发布

- **0.2.0 有配置 API 不兼容调整**：原 `PlatformSettings` 及相关初始化方式已移除；升级步骤、序列化迁移边界和兼容入口见 [0.2.0 平台迁移说明](<Core/Platform/README.md#migration-020>)。
- 开发接入、源码测试、小游戏验证工程操作以及 `main` → `upm` 发布流程见[开发与发布说明](<Documentation~/Development.md>)。
- UPM 发布规则保留随该版本提交的文档、Quick Start 示例和[平台配置模板](<Core/Platform/Examples/AppConfigBootstrapExample.cs>)，不包含开发工程的测试场景、宿主 SDK 或各模块 Tests。现有标签不会随文档更新而变化；无法访问远端时，可查阅已安装版本随包提供的文档与公共源码，不用其他版本的示例猜测 API。
