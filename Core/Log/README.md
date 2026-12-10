[返回包首页](<../../README.md>)

# Log：按功能分类的日志

## 作用与入口

目录名为 Log，但真实命名空间是 **`Core.Logging`**，不是 `Core.Log`。自定义业务程序集引用 **`Core.Runtime`**。

`CoreLog` 把普通、警告、错误和异常交给 Unity 日志系统，并通过 `LogConfig` 按功能分类过滤。它不提供文件轮转、远程收集、按严重度阈值过滤或发行构建自动剔除功能；被关闭分类中的错误、异常也不会输出。

## 必须先配置

1. 在使用方工程通过 **Create → Core → Logging → Log Config** 创建 `LogConfig` 资产。
2. 在 Inspector 调整分类开关，将资产引用绑定到业务启动脚本。
3. 在其他模块开始输出日志之前调用 `CoreLog.Configure(config)`。**创建资产不等于配置生效**：模块不会自动从 Resources 搜索，也没有隐式启动组件。
4. 每次新的播放会话都要重新配置。`BeforeSceneLoad` 初始化钩子会重置全局配置，因此不要仅在更早的运行时初始化阶段配置后就假定会一直保留。通常在启动场景的早期 `Awake` 注入，并安排它早于其他组件的 `Awake`。

```csharp
using Core.Logging;
using UnityEngine;

// 在启动场景提前注入日志配置；Inspector 必须绑定有效资产。
[DefaultExecutionOrder(-12000)]
public sealed class CoreLoggingBootstrap : MonoBehaviour
{
    [SerializeField] private LogConfig m_logConfig;

    // 先配置，再让后续业务组件使用 CoreLog。
    private void Awake()
    {
        CoreLog.Configure(m_logConfig);
    }
}
```

`-12000` 是示例的执行顺序，不是包内约定；如果其他组件执行得更早，仍需由项目统一安排初始化顺序。不要在每个场景放置互相覆盖的配置入口。

## 默认开关

[LogConfig](<Runtime/LogConfig.cs>) 通过 Inspector 序列化开关，没有供业务逐项写入的公开 setter。

| 分类 | 默认启用 | 典型内容 |
| --- | --- | --- |
| `Stage` | 是 | 阶段状态 |
| `Login` | 是 | 业务登录 |
| `Sdk` | 是 | 其他 SDK 接入 |
| `UI` | 是 | 界面管理 |
| `Platform` | 是 | 平台选择、渠道登录与广告 |
| `Resource` | 否 | 资源加载与所有权 |
| `Pool` | 否 | 对象池 |
| `Load` | 否 | 加载流程 |
| `Command` | 否 | 命令执行 |

这些是独立功能开关，不是日志等级。例如关闭 **Platform Enabled** 会同时屏蔽该分类的普通、警告、错误和异常；仅开启 Sdk 不会开启 Platform。

## 最小调用与公共 API

在已经完成配置的业务方法中使用：

```csharp
CoreLog.Log(LogCategory.Stage, "进入大厅");
CoreLog.Warning(LogCategory.UI, "界面请求被拒绝");
CoreLog.Error(LogCategory.Login, "登录会话失效");
```

| 入口 | 行为 |
| --- | --- |
| `CoreLog.Configure(LogConfig config)` | 替换全局配置并重置漏配诊断状态；允许 `null` |
| `CoreLog.IsEnabled(LogCategory category)` | 检查分类是否启用；不会自行输出漏配诊断 |
| `CoreLog.Log(category, object message, UnityEngine.Object context = null)` | 普通日志 |
| `CoreLog.Warning(category, object message, UnityEngine.Object context = null)` | 警告日志 |
| `CoreLog.Error(category, object message, UnityEngine.Object context = null)` | 错误日志 |
| `CoreLog.Error(category, System.Exception exception, UnityEngine.Object context = null)` | 以 Unity 异常日志语义输出，保留异常堆栈 |
| `LogConfig.IsEnabled(category)` | 查询指定配置资产的开关；不是修改全局配置 |

可以传 `context` 将输出关联到 Unity 对象，例如 MonoBehaviour 方法内的 `CoreLog.Log(LogCategory.UI, "打开界面", this)`。捕获到异常时直接把异常对象传给 `Error`，不要为了输出而先转换成字符串；若传入的是空异常，按普通空消息 Error 处理。

`IsEnabled` 可用于避免在关闭分类时仍构造昂贵消息：

```csharp
if (CoreLog.IsEnabled(LogCategory.Resource))
{
    CoreLog.Log(LogCategory.Resource, $"当前阶段：{Time.frameCount}");
}
```

关闭分类不能阻止调用前已经发生的字符串插值或参数求值；成本较高时应像上面一样先判断。源定义见 [CoreLog](<Runtime/CoreLog.cs>)、[LogCategory](<Runtime/LogCategory.cs>)。

## 漏配、生命周期与排错

- **没有配置时并不静默**：所有分类默认放行，首次实际调用 `Log/Warning/Error` 前会额外输出一次 Unity **Error**：`[CoreLog] LogConfig is not configured; all log categories are enabled.`，随后仍输出原请求消息。
- 单独调用 `IsEnabled` 不会输出上述错误。未配置时它返回 `true`；不要据此判断配置资产已经正确注入。
- `Configure(null)` 会恢复漏配状态并允许下次实际输出再次报告漏配。只绑定了空 Inspector 引用也会进入这个状态。
- 配置后未定义的 `LogCategory` 值不会启用；不要通过枚举整数构造自定义分类。
- “错误没有输出”先检查对应功能分类，而不是只找错误级别开关；当前没有独立的错误级别保底通道。
- 每次开始播放/新运行会话会清除旧全局配置，避免依赖上次运行残留状态；场景切换本身不会自动创建新配置资产或重新绑定启动脚本。
- 这是 Unity 日志适配入口，不应视为向后台线程提供了线程安全保证；日志资产配置与 Unity 对象相关操作应遵循 Unity 的线程约束。

## 关联模块

- [Platform](<../Platform/README.md>)：登录和广告诊断使用 Platform 分类。
- [UI](<../UI/README.md>)：界面请求、生命周期与清理诊断使用 UI 分类。
- [Resource](<../Resource/README.md>)、[Pool](<../Pool/README.md>)、[Load](<../Load/README.md>)、[Command](<../Common/README.md#commands>)：默认关闭的细节分类可按排错需要启用。
- [开发与验证](<../../Documentation~/Development.md>)：开发工程中的配置资产与验证入口不等于发布包预置的全局配置。
