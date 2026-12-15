# Hysf Core Quick Start

1. 在 Package Manager 中选择 **Hysf Core → Samples → Quick Start → Import**。
2. 打开空场景，将 `Prefabs/UIRoot.prefab` 和 `Prefabs/AudioResident.prefab` 拖入 Hierarchy。如果场景相机已有 `AudioListener`，可关闭它，或关闭 `AudioManager` 的 **Manage Audio Listener** 以继续使用相机上的监听器。
3. 创建空对象并添加 `CoreQuickStartBootstrap`。可将 `Configs/DefaultLogConfig.asset` 拖到 **Log Config**，留空时使用运行时默认配置。
4. 按 Play。`AudioResident` 会补齐二维播放源，`UIRoot/Panels` 会注册 `UIManager`。只有工程已配置 Addressables 时才开启 **Initialize Addressables**。如需体验平台初始化，可开启 **Initialize Platform**，编辑器使用 Windows 预览实现。

在导入后的 `Scripts/QuickStartAppConfigs.cs` 顶部填写一次 `CONFIG_URL`，例如 `"https://example.com/game/config.json"`。主包和马甲包共用此地址，不用远程配置时留空。各渠道广告位仍按 Game ID 在 `Resolve` 中填写。若某个马甲需要独立地址，只改该分支的 `configUrl` 参数。

开启 **Initialize Platform** 后，`CoreQuickStartBootstrap` 在 `Awake()`（执行顺序 `-10000`）启动平台初始化。业务 UI 脚本可在 `Start()` 中直接等待 `PlatformManager.initializeAsync()`，完成后通过 `PlatformManager.instance` 调用平台接口。

编辑器、Windows 和普通 WebGL 使用 **Preview Game Id**（默认值为 `QuickStartAppConfigs.MainGameId`）。微信和抖音小游戏构建读取对应 **Build Profile** 中绑定的 **Game ID**。未绑定 Game ID 时，平台初始化报错，不会回退到预览 ID。

平台初始化只选用配置，不会自动下载或登录。需要自动重试和云存档时，在常驻宿主按[后台登录示例](../../Core/Login/README.md#background)传入平台初始化任务和游戏生命周期令牌。只需下载配置时，以下示例使用 `Core.Platform` 和 `Core.Config`。

```csharp
string url = AppConfig.getAppConfig().configUrl;
if (!string.IsNullOrWhiteSpace(url))
{
    ConfigResult config = await ConfigService.loadAsync(url, PlatformManager.instance.Type);
}
```

要观察界面回调，在 `UIRoot/Panels` 下创建带 `RectTransform` 的子对象，挂载 `QuickStartPanel`，可为 **Label** 指定一个 uGUI `Text`。从业务脚本的 `Start` 调用以下代码，并把 `panel` 指向场景里的组件。

```csharp
UIManager.Instance.OpenSceneUI("quick-start", panel, "Hello, Hysf Core!");
// 关闭按钮或业务代码可调用 UIManager.Instance.CloseAsync(panel)。
```

需要鼠标或触摸交互时，为场景添加与项目输入设置匹配的 `EventSystem`。
