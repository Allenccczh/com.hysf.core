# Net 网络请求

使用 `Core.Runtime` 程序集中的 `Core.Net`。在 Unity 主线程调用。使用 `UnityWebRequest` 和 `JsonUtility`，请求与响应采用 `[Serializable]` 类和公开字段，避免匿名对象、字典及顶层数组。

```csharp
using Core.Net;
using Core.Login;

// 取得文本，或将响应反序列化为接入项目定义的 ConfigData。
string text = await HttpTextRequester.requestTextAsync(url);
var config = await HttpJsonRequester.requestJsonAsync<ConfigData>(url,
    new HttpRequestOptions { timeoutMs = 3000, retryCount = 1 });
```

`HttpRequestOptions` 支持 `method`（默认 GET，支持 POST、PUT、DELETE）、`headers`、字符串 `body`、`timeoutMs`、`retryCount`、`retryIntervalMs`。间隔默认 0 毫秒，超时立即重试。通过 `LogCategory.Net` 控制诊断。

## 游戏服短连接

配置一次 `ShortConnect.initialize(serverUrl)`。响应类继承 `BaseAck`，新增业务字段。以下是两种独立的调用方式，示例使用 [Login](Login.md) 的公开协议类。

```csharp
var request = new LoginReq { accountName = accountName, platform = 1 };
ShortConnect.sendRequest<LoginAck>(request, ack =>
{
    if (ack.code != 0) { handleError(ack.code, ack.msg); return; }
    handlePlayer(ack.data.id);
}, "/sc_login", true);
```

```csharp
try
{
    var ack = await ShortConnect.sendRequestAsync<LoginAck>(request, "/sc_login", true);
    handlePlayer(ack.data.id);
}
catch (ShortConnectException ex)
{
    handleError(ex.code, ex.Message);
}
```

| 请求 | 单次超时 | 额外重试 |
|---|---:|---:|
| 通用 HTTP | 8 秒 | 2 |
| Portal | 10 秒 | 0 |
| 游戏服默认 | 5 秒 | 0 |
| 游戏服开启 `needRetry` | 5 秒 | 4 |

只有传输失败、超时或非 2xx 才按配置重试。仅对可重复执行的操作开启重试。解析错误、业务错误及回调异常均不会重发。短连接发送 JSON POST，需要顶层整数 `code`，可选 `msg`。普通 HTTP 配置下载无需这些字段。

| 情况 | `sendRequest` | `sendRequestAsync` |
|---|---|---|
| `code == 0` | 回调一次 | 返回响应 |
| 非零业务码，包括负数 | 回调原响应，业务检查 `code` 和 `msg` | 抛出业务异常 |
| 网络耗尽重试、解析或协议异常 | 记录错误，不调用回调 | 抛出相应异常 |

回调传 `null` 仍会发送请求，失败由底层记录。回调自身异常只记录一次。需要对网络失败展示 UI 时使用异步入口捕获异常。
