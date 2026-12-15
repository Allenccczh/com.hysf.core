# Net 网络请求与游戏服短连接

[返回包首页](../../README.md)

在 Unity 主线程调用，业务程序集引用 `Core.Runtime`，使用 `Core.Net`。网络层基于 `UnityWebRequest` 和 `JsonUtility`。JSON 协议类使用 `[Serializable]` 和公开字段，避免匿名对象、字典及顶层数组。

## 选择请求入口

| 任务 | 入口 | 地址与响应 |
|---|---|---|
| 读取文本 | `HttpTextRequester.requestTextAsync(url, options)` | 完整 URL，返回字符串 |
| 读取通用 JSON | `HttpJsonRequester.requestJsonAsync<T>(url, options)` | 完整 URL，返回类型 `T`，无需业务码 |
| 调用游戏服 | `ShortConnect.sendRequest<T>` 或 `sendRequestAsync<T>` | 游戏服根地址加接口路径，响应继承 `BaseAck` |

要按渠道读取 `serverUrl` 和 `portalUrl`，可直接使用 [Config](../Config/README.md)。要从平台凭证取得玩家编号，见 [Login](../Login/README.md)。

## 通用 HTTP

以下为两种独立调用。示例中的 `ConfigData` 由接入方按 JSON 字段定义。

```csharp
string text = await HttpTextRequester.requestTextAsync(url);
var config = await HttpJsonRequester.requestJsonAsync<ConfigData>(url,
    new HttpRequestOptions { timeoutMs = 3000, retryCount = 1 });
```

`HttpRequestOptions` 支持 `method`（默认 GET，支持 POST、PUT、DELETE）、`headers`、字符串 `body`、`timeoutMs`、`retryCount`、`retryIntervalMs`。间隔默认 0 毫秒，超时立即重试。通过 `LogCategory.Net` 控制诊断。

## 游戏服短连接

调用 `ShortConnect.initialize(serverUrl)` 设置游戏服根地址。短连接将请求对象序列化为 JSON，通过 POST 发送。响应类继承 `BaseAck`，包含顶层整数 `code` 和可选的 `msg`，其他字段由业务定义。

以下示例借用 `Core.Login` 的 `LoginReq`、`LoginAck` 演示协议。先准备请求，再选择一种调用方式。`handleError` 和 `handlePlayer` 由业务实现。

```csharp
ShortConnect.initialize(serverUrl);
var request = new LoginReq { accountName = accountName, platform = 1 };
```

### 回调

```csharp
ShortConnect.sendRequest<LoginAck>(request, ack =>
{
    if (ack.code != 0) { handleError(ack.code, ack.msg); return; }
    if (ack.data == null || ack.data.id <= 0) throw new System.FormatException("玩家编号无效");
    handlePlayer(ack.data.id);
}, "/sc_login", true);
```

### 异步等待

```csharp
try
{
    var ack = await ShortConnect.sendRequestAsync<LoginAck>(request, "/sc_login", true);
    if (ack.data == null || ack.data.id <= 0) throw new System.FormatException("玩家编号无效");
    handlePlayer(ack.data.id);
}
catch (ShortConnectException ex)
{
    handleError(ex.code, ex.Message);
}
```

### 指定重试次数和间隔

对允许重复提交的操作，可用异步重载指定额外重试次数和间隔，`cancellation` 可省略。

```csharp
await ShortConnect.sendRequestAsync<BaseAck>(request, urlSuffix,
    retryCount: 3, retryIntervalMs: 2000, cancellation: lifetime);
```

首次请求不计入 `retryCount`。示例最多发送 4 次，传输失败或超时后等待 2 秒再试。请求体在首次发送前序列化一次，重试期间保持不变。取消令牌可以中止请求和重试等待。原有 `needRetry` 和通用 HTTP 的重试规则保持不变。

## 超时、重试与错误处理

| 请求 | 单次超时 | 额外重试 |
|---|---:|---:|
| 通用 HTTP | 8 秒 | 2 |
| 游戏服默认 | 5 秒 | 0 |
| 游戏服开启 `needRetry` | 5 秒 | 4 |
| 游戏服异步指定次数和间隔 | 5 秒 | `retryCount` 次 |

只有传输失败、超时或非 2xx 才按配置重试。仅对可重复执行的操作开启重试。解析错误、业务错误及回调异常均不会重发。

| 情况 | `sendRequest` | `sendRequestAsync` |
|---|---|---|
| `code == 0` | 回调一次 | 返回响应 |
| 非零业务码，包括负数 | 回调原响应，业务检查 `code` 和 `msg` | 抛出 `ShortConnectException`，保留 `code` 和 `Message` |
| 网络耗尽重试、解析或协议异常 | 记录错误，不调用回调 | 抛出相应异常 |

回调传 `null` 仍会发送请求，失败由底层记录。回调自身异常只记录一次。需要对网络失败展示 UI 时使用异步入口捕获异常。
