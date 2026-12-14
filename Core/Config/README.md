# Config 远程配置

[返回包首页](../../README.md)

Config 下载一份远程 JSON，按传入的实际平台选出游戏服和 Portal 地址。它可以独立使用，无需先启动平台 SDK。下载完成后由业务决定是否初始化 [ShortConnect](../Net/README.md) 或执行[登录](../Login/README.md)。

## 配置入口

业务程序集引用 `Core.Runtime`，使用 `Core.Config` 和 `Core.Platform`。调用时需要配置文件的完整 URL 和 `PlatformType`。

- 已导入 [Quick Start](../../Samples~/QuickStart/README.md) 的项目，在 `Scripts/QuickStartAppConfigs.cs` 的 `CONFIG_URL` 中填写一次完整地址，所有 Game ID 默认共用。个别马甲可单独设置 `AppConfigItem.configUrl`。
- 使用 [Platform](../Platform/README.md) 初始化后，通过 `AppConfig.getAppConfig().configUrl` 读取当前地址，通过 `PlatformManager.instance.Type` 取得实际平台。初始化平台不会触发配置下载。
- 自行管理地址的项目可直接传入 URL 和平台枚举。不需要远程配置时可留空并跳过此步骤。

## 配置文件与渠道映射

配置文件可以包含其他业务字段。以下地址仅作示例，使用时请替换为实际服务地址。

```json
{
  "serverUrl": "https://game.example.com",
  "portal_wx_url": "https://portal.example.com/wechat",
  "portal_url": "https://portal.example.com/douyin"
}
```

| 平台 | `ConfigResult.serverUrl` | `ConfigResult.portalUrl` |
|---|---|---|
| 编辑器、Windows、普通 Web | `serverUrl` | 空字符串 |
| 微信小游戏 | `serverUrl` | `portal_wx_url` |
| 抖音小游戏 | `serverUrl` | `portal_url` |

两个结果字段均为只读字符串，会去除首尾空白。缺失字段返回空字符串，不回退到其他渠道或上次结果。Windows 调试登录只需要 `serverUrl`。小游戏完整登录需要两个地址，应在请求平台凭证前检查。

## 按需加载

直接等待 `ConfigService.loadAsync` 即可取得 `ConfigResult`。下例使用已初始化的平台。

```csharp
string url = AppConfig.getAppConfig().configUrl;
if (string.IsNullOrWhiteSpace(url)) return;
ConfigResult config = await ConfigService.loadAsync(url, PlatformManager.instance.Type);
```

使用[命令调度器](../Common/README.md#commands)时，可改为在同一[加载批次](../Load/README.md)开始前创建 `ConfigCommand`，默认权重为 1。以下示例还需引入 `Core.Common.Commands`，并由宿主启动和逐帧驱动调度器。

```csharp
var command = new ConfigCommand(configUrl, PlatformType.Wechat);
CommandScheduler.Instance.AddCommand(command);
```

仅在 `command.State == CommandState.Succeeded` 后读取 `command.result`。失败时查看 `command.Failure`。若要把结果交给下一步，参考 [Login 的命令组合示例](../Login/README.md#command-flow)。

## 失败与排查

- 空地址会在 `ConfigService` 中触发警告和 `ArgumentException`，不会发出请求。调用方主动跳过加载时没有 Core 请求日志。
- HTTP GET 单次超时 2 秒，最多额外重试 5 次。超时立即重试，其他传输失败间隔 1 秒。JSON 解析失败不重试。
- `LogCategory.Config` 记录加载与解析，`LogCategory.Net` 记录传输。若 GET 成功后解析失败，先检查 JSON 格式，例如最后一个字段后是否多了逗号。
