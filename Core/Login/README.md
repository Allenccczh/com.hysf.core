# Login 平台身份兑换与游戏服登录

[返回包首页](../../README.md)

登录分为两个独立步骤。Portal 用平台临时凭证兑换账号，游戏服用账号换取玩家编号。已有账号可以直接登录游戏服，只需要 openID 时可以在 Portal 成功后结束。

业务程序集引用 `Core.Runtime`，使用 `Core.Login`、`Core.Platform` 和 `Core.Net`。在 Unity 主线程等待[平台初始化](../Platform/README.md)完成。服务地址可直接传入，或从 [Config](../Config/README.md) 获取。平台初始化和配置下载均不会自动登录。

## 选择登录入口

| 目标 | 异步调用 | 前置条件 |
|---|---|---|
| 仅获取平台身份 | `PortalLoginService.loginAsync(portalUrl)` | 已选择 Game ID，微信或抖音 SDK 可用，无需配置游戏服 |
| 用已有账号登录 | `LoginService.loginServerAsync(accountName, openID)` | 已调用 `ShortConnect.initialize(serverUrl)`，可省略 openID |
| 一次完成小游戏登录 | `LoginService.loginAsync(portalUrl)` | 同时满足以上两项 |
| 调试账号登录 | `LoginService.debugLoginAsync(accountName)` | 已配置游戏服，仅限编辑器、Windows 和普通 Web |
| 开局后台登录、自动重试 | `LoginService.startBackgroundLoginAsync(lifetime)` | 已选平台和 Game ID，提供服务地址或配置地址 |

## 读取当前登录状态

在 Unity 主线程通过 `LoginService.currentLogin` 读取本次运行中最近一次成功的游戏服登录结果，未登录时为 null。普通登录、调试登录、`LoginCommand` 和后台登录共享该状态。仅兑换 Portal 身份不会设置玩家登录状态。

```csharp
if (LoginService.isLoggedIn)
{
    int playerID = LoginService.currentLogin.playerID;
}
```

- `isLoggingIn` 表示正在请求登录或等待后台重试。已有身份时可以直接复用 `currentLogin`。显式调用单次登录接口仍会发送请求。
- `currentLogin.stage` 和 `recordList` 是登录时快照。当前进度与记录应从 StageControl、RecordControl 获取。
- 登录前后均可用 [SaveManager](../Save/README.md) 直接设置云存档开关，无需创建登录选项。

<a id="background"></a>

## 开局后台登录

在常驻游戏宿主内，与资源加载并行启动下列流程。示例使用 `Core.Save`、`System.Threading` 和 `System.Threading.Tasks`。在游戏结束时取消 `lifetime`，不要在加载界面关闭时取消。已有宿主启动平台初始化时复用它返回的任务。

```csharp
private async Task<LoginResult> loginInBackgroundAsync(Task platformReady, CancellationToken lifetime)
{
    await platformReady;
    SaveManager.setCloudSaveEnabled(true);
    return await LoginService.startBackgroundLoginAsync(lifetime, debugAccount: "tester");
}
```

保存返回任务用于观察结果。资源就绪即可进入游戏，不要把这项任务加入加载批次，也不要同时调度登录命令。后台入口每局复用首次调用的任务与参数。任务完成表示身份已取得、可用存档已应用，不等待上传。

- 简单入口支持 `debugAccount`、`serverUrl` 和 `interactiveFirstAttempt`。调试平台必须提供 `debugAccount`，小游戏忽略它。缺少地址时从当前 `AppConfig` 的 `configUrl` 下载。需要自定义 Portal 地址或重试间隔时仍可使用 `BackgroundLoginOptions`。
- 取码等待上限 10 秒。默认静默取码，用户主动点击登录时可设置 `interactiveFirstAttempt = true`，允许首次调用平台的交互登录。后续自动重试仍静默取码。失败默认间隔 10 秒重试，取得 Portal 账号后只重试游戏服。地址或平台配置错误需修正配置。
- 默认只登录。用 `SaveManager.setCloudSaveEnabled(true)` 开启后，后台登录、单次登录和登录命令都在游戏服成功返回时处理 [Stage](../Stage/README.md) 和 [Record](../Record/README.md)。登录的 `retryIntervalSeconds` 不影响[存档上传重试](../Save/README.md#上传队列和重试)。
- 本地共用一份存档，playerID 仅用于本次上传。换号也会按相同规则合并。服务器没有条件写入，多设备并发写入仍可能覆盖彼此。

### 小游戏登录

已有两个服务地址时，使用快捷入口即可取得 `LoginResult`。

```csharp
ShortConnect.initialize(serverUrl);
LoginResult result = await LoginService.loginAsync(portalUrl);
int playerID = result.playerID;
```

如果需要在两个阶段之间处理业务逻辑，可改用以下分步调用。

```csharp
PortalLoginResult identity = await PortalLoginService.loginAsync(portalUrl);
// 只需要平台身份时，到这里即可返回。
ShortConnect.initialize(serverUrl);
LoginResult result = await LoginService.loginServerAsync(identity.accountName, identity.openID);
```

### 编辑器、Windows 和 Web

调试入口跳过平台取码和 Portal，使用指定账号直连游戏服。小游戏正式登录失败时不会自动切换到调试账号。

```csharp
ShortConnect.initialize(serverUrl);
LoginResult result = await LoginService.debugLoginAsync("tester");
```

## 账号与协议

- Portal 请求包含当前 `AppConfig.getGameID()` 对应的 `portalAppID` 和平台临时 `code`。微信额外发送 `chid = 1`、`subchid = ""`。单次超时 10 秒，不自动重试。
- `PortalLoginResult.accountName` 保留完整的 `username`，格式为 `渠道@游戏ID@openid`。`openID` 取第三段。结果不包含临时凭证。
- 游戏服通过 [ShortConnect](../Net/README.md) 向 `/sc_login` 发送 `{ accountName, platform }`，开启传输重试。微信使用 `1`，抖音使用 `66`，Windows 和 Web 使用 `-1`。
- `LoginResult` 返回 `accountName`、`openID` 和正整数 `playerID`。直接传账号时不会解析其格式，未提供的 openID 默认为空字符串。
- `isNew`、`stage`、`recordList` 为登录时快照。服务器用两层 JSON 属性名表示 key 和 custom，客户端返回只读的 `LoginRecord` 列表。若返回有效 isNew 且省略 recordList，视为该玩家还没有记录。无效或不可用的存档字段为 null，对应模块本局仅使用本地数据。

<a id="command-flow"></a>

## 用命令组合加载流程

已知地址或账号时，可独立调度 `new PortalLoginCommand(portalUrl)` 或 `new LoginCommand(accountName)`。每步默认权重为 1。每个命令只能调度一次。

以下小游戏示例使用 [Config](../Config/README.md) 下载地址。另需引入 `Core.Config`、`Core.Common.Commands` 和 `Core.Loading`。由业务宿主启动并逐帧驱动[命令调度器](../Common/README.md#commands)。仅在独立[加载批次](../Load/README.md)开始前重置进度。

```csharp
var scheduler = CommandScheduler.Instance;
string configUrl = AppConfig.getAppConfig().configUrl;
if (!scheduler.IsStarted || scheduler.HasPendingCommands || string.IsNullOrWhiteSpace(configUrl)) return;

LoadProgressTracker.Instance.Reset();
var config = new ConfigCommand(configUrl, PlatformManager.instance.Type);
var portal = PortalLoginCommand.createDeferred(() =>
{
    var addresses = config.result;
    if (string.IsNullOrWhiteSpace(addresses.serverUrl) || string.IsNullOrWhiteSpace(addresses.portalUrl))
        throw new System.InvalidOperationException("小游戏登录缺少服务地址");
    return addresses.portalUrl;
});
var login = LoginCommand.createDeferred(() =>
{
    ShortConnect.initialize(config.result.serverUrl);
    return (portal.result.accountName, portal.result.openID);
});

scheduler.AddCommand(config);
scheduler.AddCommand(portal);
scheduler.AddCommand(login);
```

先创建全部命令以登记权重。`createDeferred` 的参数函数在对应命令开始时执行一次。上一步成功后才读取其 `result`。失败查看对应命令的 `Failure`，取消或失败后不会启动后续步骤。已发出的请求可能完成，迟到结果不会发布。

Windows 和 Web 只需调度配置和游戏服登录两步。在游戏服命令的延迟函数中初始化 `ShortConnect`，返回 `(debugAccount, "")` 即可。

## 错误处理与迁移

- 两个服务都要求顶层整数 `code == 0`。非零时分别抛出 `PortalException` 或 `ShortConnectException`，通过 `code` 和 `Message` 获取业务错误。网络、解析和协议异常会结束当前尝试。
- 小游戏需配置远程配置、Portal 和游戏服的合法请求域名。通过 [Log](../Log/README.md) 的 `Login` 分类查看登录阶段，`Net` 查看传输，`Config` 查看配置加载。
- **迁移旧调用**　`LoginCommand` 的首个参数是账号，拒绝空白或含 `://` 的地址。原来的 `new LoginCommand(portalUrl)` 改为上述两个登录命令，或直接使用 `LoginService.loginAsync(portalUrl)`。旧版调试构造方式改为 `new LoginCommand("tester")`。
