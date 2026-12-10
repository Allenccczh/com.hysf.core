# Hysf Core

Hysf Core 是面向 Unity 小游戏的基础运行库，以 Unity Package Manager（UPM）包 `com.hysf.core` 发布。它提供事件总线、命令调度、本地存储和存档，以及基于 Addressables 的资源与场景加载、加载进度、对象池、音频播放、UI 管理、日志和帧率显示。

## 适用版本

- 包清单声明的最低 Unity 版本为 **2022.3**。
- `v0.1.0` 已在**团结引擎 1.10.1**（编辑器版本 `2022.3.62t13`）完成编译和测试。

## 通过 Git URL 安装

在 Unity 编辑器中打开 **Window → Package Manager**，点击 **+ → Add package from git URL...**，输入带版本标签的地址。安装完成后，可以在 **In Project** 列表中找到 **Hysf Core**。

```text
https://github.com/Allenccczh/com.hysf.core.git#v0.2.0
```

## 开发与发布

`main` 保留开发源码和测试。开发时可以把包放入 Unity 项目的 `Packages` 目录，或选择 **Add package from disk...** 并打开包根目录的 `package.json`。

发布时，在 `main` 更新 `package.json` 的版本和上面的安装地址，再从该提交生成 `git archive` 快照。`.gitattributes` 会排除各模块的 `Tests` 目录及其 `Tests.meta`。用快照替换 `upm` 分支的包文件并提交，核对提交的文件树，并在空白 Unity 项目中从该发布提交安装、编译。发布时只维护一个 `upm` 分支：为该分支的新发布提交创建与 `package.json` 一致的 `v<版本号>` 标签，并一同推送 `main`、`upm` 和标签，不为每个版本创建新分支。使用方建议固定版本标签，`upm` 分支会随新版本更新。

## 在业务脚本中使用

如果业务脚本使用自定义程序集定义（`.asmdef`），在其 **Assembly Definition References** 中添加 `Core.Runtime`。默认的 `Assembly-CSharp` 可以直接引用包中的类型。

例如，使用 `LocalStorage` 记录玩家最近解锁的关卡。首次读取时，`GetInt` 返回 `null`，示例以第 1 关作为默认值。

```csharp
using Core.Common.Storage;

public static class LevelProgress
{
    private const string LevelKey = "progress.unlockedLevel";

    public static int Load() => LocalStorage.GetInt(LevelKey) ?? 1;

    public static void Save(int level) => LocalStorage.SetInt(LevelKey, level);
}
```

使用资源或场景加载模块时，需要在游戏项目中创建 Addressables Settings，并为要加载的资源或场景分配地址。

## 0.2.0 升级说明

- 新增按 Game ID 解析配置的 `PlatformManager.initializeAsync(resolveAppConfig, fallbackGameID)` 入口，只创建并复用当前马甲配置。`fallbackGameID` 可省略，包内 Game ID 优先。
- **配置 API 有不兼容调整**：移除 `PlatformSettings`、`AppConfigItem.platformSettings` 和 `PlatformManager.initializeAsync(PlatformSettings)`。请将四个渠道广告位直接传入 `AppConfigItem` 构造函数，并按下方模板改用配置解析入口。
- `AppConfig.register()`、`AppConfig.setCurrentGameID()` 和无参 `PlatformManager.initializeAsync()` 仍可使用；原先传入 `PlatformSettings` 的 `AppConfigItem` 构造调用也需改为直接传入广告位。
- 已序列化在场景或预制体中的旧嵌套广告位会在反序列化时迁移到新字段，已填写的新字段优先。该迁移不替代上述 C# 调用代码的适配。
- 新增全局 AppConfig 启动模板，涵盖微信、抖音以及编辑器、Windows 和普通 WebGL 的备用 Game ID。

## 平台模块

`Core.Platform` 提供微信小游戏、抖音小游戏、Windows 和 Web 的统一入口。同一个 Unity 项目的**所有马甲包都在同一个全局启动脚本中定义**。以 `gameID` 为键，同一 ID 的微信和抖音广告位写在同一个配置分支里。把示例复制到使用方项目，取消注释后按需添加 Game ID 和广告位。 [全局 AppConfig 模板](Core/Platform/Examples/AppConfigBootstrapExample.cs)

在 Unity 主线程调用 `PlatformManager.initializeAsync(resolveAppConfig)`。平台按当前 Game ID 调用解析函数，仅创建并保存命中的 `AppConfigItem`。等待初始化完成后，通过 `PlatformManager.instance` 调用 `loginAsync()`、`showRewardAdAsync()` 或 `showInterstitialAdAsync()`。

小游戏通过 Build Profile 选择渠道和 Game ID。编辑器、Windows、普通 WebGL 以及有意留空 Game ID 的小游戏，可以通过 `fallbackGameID` 指定要解析的 ID。有包内 ID 时优先使用包内 ID。缺少 ID 或找不到对应配置时，初始化会报错。

`AppConfig.getGameID()` 和 `AppConfig.getAppConfig()` 返回当前马甲。同一次运行重复初始化会复用当前配置和任务。已有逐项调用 `AppConfig.register()` 和无参初始化的项目可以继续使用原来的接入方式。

登录返回临时凭证，用于游戏服务端兑换会话。激励广告完整观看后返回 `true`，插屏成功展示并关闭后返回 `true`。并发广告请求、播放失败或提前关闭激励广告返回 `false`，SDK 错误记录在 Unity 日志。Windows、普通 WebGL 和编辑器模拟激励广告成功，登录和插屏不可用。

SDK 初始化、登录、广告加载与播放状态均由平台模块通过 `CoreLog` 记录，在 `LogConfig` 中使用 `Platform Enabled` 开关控制。测试场景使用自带的 `PlatformSdkLogConfig`。

### 小游戏 SDK 安装与测试

团结引擎的 MiniGame 构建使用对应子平台和官方 SDK。游戏工程安装并锁定 SDK，Core 的渠道程序集会在对应包存在并且子平台激活时参与播放器编译。当前测试工程锁定微信 WXSDK `0.1.32`，并从 `SdkPackages/TTSDK@6.9.8` 加载本地抖音 SDK。目录名中的版本用于团结引擎构建窗口的 SDK 版本识别。每次构建激活一个子平台。 [微信 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/WechatSDK.html) · [抖音 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/DouyinSDK.html)

1. 打开测试工程中的 `Assets/Scenes/PlatformSdkTest.unity`。它已加入构建场景列表。
2. 在 `Assets/PlatformTests/PlatformSdkTest.cs` 的 `resolveAppConfig()` 中按 Game ID 配置微信和抖音广告位。编辑器、Windows 和普通 WebGL 的预览使用 `5386`。
3. 在 **File → Build Settings → MiniGame** 激活目标渠道。在 **Build Profile** 的 Inspector 填写小游戏 AppID、导出目录和与 `resolveAppConfig()` 匹配的 **Game ID**。只勾选本次要打的 Profile，再点击原生 **Build**。构建会将已绑定的 Game ID 写入游戏资源。
4. 在渠道开发者工具或真机上核对场景显示的 Game ID 和平台，再使用 **测试登录**、**测试激励广告**、**测试插屏广告** 三个按钮。登录界面只报告凭证是否取得。激励视频可以分别验证完整观看和提前关闭。

抖音插屏首次展示和相邻展示存在宿主频率限制。测试被拒绝时可查阅 SDK 日志中的错误码。 [抖音插屏接口](https://developer.open-douyin.com/docs/resource/zh-CN/mini-game/develop/api/c-api/ads/interstitial-ad)
