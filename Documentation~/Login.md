# Config、PortalLogin 与 Login

平台初始化不会下载配置，也不会自动登录。业务可以只使用其中任意一步，或全部跳过。引擎的测试按钮在每次点击时重新创建批次。

| 任务 | 独立异步入口 | 对应命令 | 必要条件 |
|---|---|---|---|
| 取得服务地址 | `ConfigService.loadAsync(configUrl, type)` | `ConfigCommand` | 提供配置 URL 和平台枚举，无需初始化 SDK |
| 取得账号与 openID | `PortalLoginService.loginAsync(portalUrl)` | `PortalLoginCommand` | 选择 Game ID 并初始化真实小游戏 SDK，无需游戏服 |
| 用已有账号登录 | `LoginService.loginServerAsync(accountName, openID)` | `LoginCommand` | 已初始化平台并调用 `ShortConnect.initialize(serverUrl)`，openID 可省略 |

**迁移旧调用**　原来的 `new LoginCommand(portalUrl)` 需改成两个命令，或在初始化游戏服后使用保留的 `LoginService.loginAsync(portalUrl)`。新的 `LoginCommand` 第一项必须是账号，拒绝空白和含 `://` 的地址。原来的调试构造方式改为 `new LoginCommand("tester")`。快捷入口 `LoginService.debugLoginAsync("tester")` 仍限 Windows、编辑器和普通 Web。

## 远程配置

```json
{
  "serverUrl": "https://game.example.com",
  "portal_wx_url": "https://portal.example.com/wechat",
  "portal_url": "https://portal.example.com/douyin",
  "portal_ks_url": "https://portal.example.com/ks",
  "portal_bl_url": "https://portal.example.com/bilibili"
}
```

配置使用 GET，单次超时 2 秒，额外重试 5 次，非超时失败重试间隔 1 秒。返回只读的 `serverUrl` 和 `portalUrl`，不修改 ShortConnect。业务按需检查所需字段，缺失地址不回退到其他渠道或上次结果。

| 实际渠道 | Portal 字段 | 游戏服 platform |
|---|---|---:|
| Windows / Web | 无，返回空字符串 | -1 |
| 微信 | portal_wx_url | 1 |
| 抖音 | portal_url | 66 |
| 快手（仅 Cocos） | portal_ks_url | 88 |
| 哔哩哔哩（仅 Cocos） | portal_bl_url | 99 |

小游戏用 SDK 临时 code 和当前 `portalAppID` 兑换身份，微信附加 `chid = 1` 和 `subchid = ""`。Portal 返回 `username`，保存完整账号并从第三段提取 `openID`。游戏服只接收 `{ accountName, platform }`，请求路径为 `/sc_login`。两步都要求整数 `code == 0`。最终 `LoginResult` 包含账号、传入的 openID（默认空）和来自 `data.id` 的正整数 playerID。

## Unity 示例

业务程序集引用 `Core.Runtime`。使用 `Core.Config`、`Core.Login`、`Core.Net`、`Core.Platform`、`Core.Loading` 和 `Core.Common.Commands`。以下两种方式任选一种，平台初始化见 [Platform](../Core/Platform/README.md)。

导入 Quick Start 后，在 `Scripts/QuickStartAppConfigs.cs` 顶部的 `CONFIG_URL` 填写一次完整地址，所有 Game ID 默认共用。平台初始化时仅选择当前配置。以下示例从当前配置读取 URL，自行管理地址的业务也可直接传入 URL。

```csharp
string configUrl = AppConfig.getAppConfig().configUrl;
if (string.IsNullOrWhiteSpace(configUrl)) return;
var type = PlatformManager.instance.Type;
var config = await ConfigService.loadAsync(configUrl, type);
ShortConnect.initialize(config.serverUrl);
var result = type == PlatformType.Windows || type == PlatformType.Web
    ? await LoginService.debugLoginAsync("tester")
    : await LoginService.loginAsync(config.portalUrl);
```

组合命令时在调度器空闲且新批次开始前清空进度，提前创建所有加载命令。下面的小游戏示例假设配置包含两个有效地址。

```csharp
string configUrl = AppConfig.getAppConfig().configUrl;
if (string.IsNullOrWhiteSpace(configUrl)) return;
var scheduler = CommandScheduler.Instance;
LoadProgressTracker.Instance.Reset();
var config = new ConfigCommand(configUrl, PlatformManager.instance.Type);
var portal = PortalLoginCommand.createDeferred(() => config.result.portalUrl);
var login = LoginCommand.createDeferred(() =>
{
    ShortConnect.initialize(config.result.serverUrl);
    return (portal.result.accountName, portal.result.openID);
});
scheduler.AddCommand(config);
scheduler.AddCommand(portal);
scheduler.AddCommand(login);
```

由已启动的 ModuleManager 逐帧驱动。每个命令在 `State == CommandState.Succeeded` 后才能读取 `result`。失败时检查对应命令的 `Failure`。Portal 和游戏服分别保留 `PortalException`、`ShortConnectException` 的 `code` 和 `Message`。

每条命令默认权重为 1。延迟函数在本步骤开始时求值一次，失败或取消后不再启动下一步，已发送的请求可能完成，迟到结果不会发布。配置地址默认留空，未配置时测试按钮提示“请先配置远程配置地址”。小游戏需为配置、Portal 和游戏服设置合法请求域名。日志分类分别为 Config、Login、Net，详见[短连接协议](Net.md)。
