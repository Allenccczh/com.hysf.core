# Hysf Core

Hysf Core 是面向 Unity 小游戏的基础运行库，以 Unity Package Manager（UPM）包 `com.hysf.core` 发布。它提供事件总线、命令调度、本地存储和存档，以及基于 Addressables 的资源与场景加载、加载进度、对象池、音频播放、UI 管理、日志和帧率显示。

## 适用版本

- 包清单声明的最低 Unity 版本为 **2022.3**。
- `v0.1.0` 已在**团结引擎 1.10.1**（编辑器版本 `2022.3.62t13`）完成编译和测试。

## 通过 Git URL 安装

1. 确认本机已安装 Git，并能在命令行运行 `git --version`。
2. 在 Unity 编辑器中打开 **Window → Package Manager**，点击左上角 **+**，选择 **Add package from git URL...**。
3. 粘贴下方地址，点击 **Add**。末尾的 `#v0.1.0` 将项目固定在该发布版本。

```text
https://github.com/Allenccczh/com.hysf.core.git#v0.1.0
```

安装完成后，可在 Package Manager 的 **In Project** 列表中找到 **Hysf Core**。UPM 会自动解析包清单中声明的 Addressables、uGUI 等依赖。

如果已经把仓库克隆到本机，也可以选择 **+ → Add package from disk...**，选中仓库根目录的 `package.json`。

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

## 平台模块

`Core.Platform` 提供微信小游戏、抖音小游戏、Windows 和 Web 的统一入口。游戏在主线程启动时提供广告位配置并初始化一次。初始化完成后，业务通过 `PlatformManager.instance` 调用当前平台。

```csharp
using System.Threading.Tasks;
using Core.Platform;

public sealed class PlatformExample
{
    public Task startAsync(PlatformSettings settings) => PlatformManager.initializeAsync(settings);

    public Task<string> getLoginCodeAsync() => PlatformManager.instance.loginAsync();

    public Task<bool> showRewardAsync() => PlatformManager.instance.showRewardAdAsync();

    public Task<bool> showInterstitialAsync() => PlatformManager.instance.showInterstitialAdAsync();
}
```

登录返回临时凭证，用于游戏服务端兑换会话。激励广告完整观看后返回 `true`，插屏成功展示并关闭后返回 `true`。并发广告请求、播放失败或提前关闭激励广告返回 `false`，SDK 错误记录在 Unity 日志。Windows、普通 WebGL 和编辑器模拟激励广告成功，登录和插屏不可用。

SDK 初始化、登录、广告加载与播放状态均由平台模块通过 `CoreLog` 记录，在 `LogConfig` 中使用 `Platform Enabled` 开关控制。测试场景使用自带的 `PlatformSdkLogConfig`。

### 小游戏 SDK 安装与测试

团结引擎的 MiniGame 构建使用对应子平台和官方 SDK。游戏工程安装并锁定 SDK，Core 的渠道程序集会在对应包存在并且子平台激活时参与播放器编译。当前测试工程锁定微信 WXSDK `0.1.32`，并从 `SdkPackages/TTSDK@6.9.8` 加载本地抖音 SDK。目录名中的版本用于团结引擎构建窗口的 SDK 版本识别。每次构建激活一个子平台。 [微信 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/WechatSDK.html) · [抖音 SDK](https://docs.unity.cn/cn/tuanjiemanual/Manual/DouyinSDK.html)

1. 打开测试工程中的 `Assets/Scenes/PlatformSdkTest.unity`。它已加入构建场景列表。
2. 选中场景里的 `PlatformSdkTest`，填写目标渠道的激励和插屏广告位 ID。在 **File → Build Settings → MiniGame** 中激活目标渠道，使用该渠道的 **Build Profile** 配置小游戏 AppID 和导出目录。
3. 构建后在对应渠道开发者工具或真机中使用 **测试登录**、**测试激励广告**、**测试插屏广告** 三个按钮。登录界面只报告凭证是否取得。激励视频可以分别验证完整观看和提前关闭。

抖音插屏首次展示和相邻展示存在宿主频率限制。测试被拒绝时可查阅 SDK 日志中的错误码。 [抖音插屏接口](https://developer.open-douyin.com/docs/resource/zh-CN/mini-game/develop/api/c-api/ads/interstitial-ad)
