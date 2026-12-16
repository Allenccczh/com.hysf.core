# Common：通用基础能力

[返回包首页](../../README.md)

Common 提供强类型事件、帧驱动命令、模块生命周期、普通 C# 单例、基础本地存储和时间计算。它不是自动启动的游戏框架，也不会接管资源、音频或场景对象的释放。

## 使用前提与目录

- 运行时程序集为 **`Core.Runtime`**；业务使用自定义 asmdef 时引用它。子目录不是独立程序集，准确 namespace 见各节。
- 在 Unity 主线程使用模块管理器、命令调度器和本地存储。事件总线不提供跨线程并发保证。单例创建使用锁，不代表派生服务的业务方法线程安全。
- 使用命令前先接入[统一生命周期宿主](#modules)。需要诊断输出时，按[日志模块](../Log/README.md)配置 `CoreLog`；命令内部使用 `LogCategory.Command`。
- 本页代码中的示例类由业务项目创建，不是包内已有类型。每段完整类型声明放入业务 C# 脚本；MonoBehaviour 脚本文件名与组件类名一致。

| 小节 | 解决的问题 | namespace |
| --- | --- | --- |
| [Events](#events) | 按消息类型同步通知订阅者 | `Core.Common.Events` |
| [Commands](#commands) | 顺序/并发推进一次性工作及子流程 | `Core.Common.Commands` |
| [Modules](#modules) | 统一启动、逐帧更新和停止长期运行模块 | `Core.Common.Modules` |
| [Singletons](#singletons) | 为普通 C# 服务提供显式工厂的单例存储 | `Core.Common.Singletons` |
| [Storage](#storage) | 读写少量非敏感基础数据 | `Core.Common.Storage` |
| [TimeAssit](#time-assit) | Unix 秒和设备本地日历重置边界 | `Core.Common` |

<a id="events"></a>
## Events：强类型同步事件

入口为 `new EventBus()`，也可通过 `IEventBus` 注入给其他对象。它不是全局单例；只有共享同一总线实例的发布者和订阅者才能通信。

### 最小示例

下面的组件拥有自己的总线：启用时订阅，停用时解除本次订阅，销毁时释放总线。实际跨对象通信时，应由共同所有者创建并传递同一个 `IEventBus`，不要让每个对象各自 new 一条总线。

```csharp
using System;
using Core.Common.Events;
using UnityEngine;

/// <summary>携带一次分数变更后的完整值。</summary>
public readonly struct ScoreChangedMessage
{
    public int Value { get; }

    /// <summary>创建分数消息。</summary>
    public ScoreChangedMessage(int value)
    {
        Value = value;
    }
}

/// <summary>演示总线所有权及订阅令牌的生命周期。</summary>
public sealed class ScoreEventExample : MonoBehaviour
{
    private readonly IEventBus m_events = new EventBus();
    private IDisposable m_subscription;
    private int m_displayedScore;

    public int DisplayedScore => m_displayedScore;

    /// <summary>组件启用时建立本次订阅。</summary>
    private void OnEnable()
    {
        m_subscription = m_events.Subscribe<ScoreChangedMessage>(onScoreChanged);
    }

    /// <summary>在调用线程同步发布新的分数。</summary>
    public void publishScore(int value)
    {
        m_events.Publish(new ScoreChangedMessage(value));
    }

    /// <summary>处理匹配类型的消息。</summary>
    private void onScoreChanged(ScoreChangedMessage message)
    {
        m_displayedScore = message.Value;
    }

    /// <summary>组件停用时只解除自己的订阅。</summary>
    private void OnDisable()
    {
        m_subscription?.Dispose();
        m_subscription = null;
    }

    /// <summary>总线所有者销毁时解除全部剩余订阅。</summary>
    private void OnDestroy()
    {
        m_events.Dispose();
    }
}
```

### 主要 API 与行为

| API | 约定 |
| --- | --- |
| `IEventBus.Subscribe<TEvent>(Action<TEvent>)` | 返回 `IDisposable` 令牌，精确解除本次登记；handler 不可为 null。 |
| `IEventBus.Publish<TEvent>(TEvent)` | 在调用线程按订阅顺序同步调用处理器，以泛型类型作为消息标识。 |
| `Dispose()` | 令牌释放和总线释放都可重复调用；总线释放后禁止再次订阅或发布。 |

- 消息只匹配相同的 `TEvent`，不要期待基类/接口订阅自动收到派生类型发布。
- 同一委托订阅两次形成两份登记，释放一个令牌不影响另一个。
- 发布时使用处理器快照；发布期间新增或解除订阅从下一次发布生效，不能阻止当前快照中尚未执行的处理器。
- 处理器异常立即向发布者传播，后续处理器不再执行；它不是异常隔离或异步消息队列。
- 使用共享总线的订阅者只释放自己的令牌；只有总线所有者才能释放总线本身。

源码：[接口](Runtime/Events/IEventBus.cs) · [事件总线](Runtime/Events/EventBus.cs)。

<a id="commands"></a>
## Commands：一次性帧驱动命令

入口是 `CommandScheduler.Instance.AddCommand(command, mode)`。调度器是一个生产模块，必须先启动，命令从后续 Tick 开始执行。`Concurrent` 表示每帧共同推进，**不是多线程并行**。

### 最小示例：顺序等待与统一宿主

将以下代码放入业务项目的 `CommandHostExample.cs`，把组件挂在一个生命周期覆盖整个运行会话的对象上。工程只保留一个全局模块宿主，避免多个组件重复驱动 Manager。若项目已有宿主，只复用 `WaitSecondsCommand` 并通过现有调度器提交。

```csharp
using System;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Logging;
using UnityEngine;

/// <summary>在累计指定秒数后完成自身工作。</summary>
public sealed class WaitSecondsCommand : Command
{
    private float m_remainingSeconds;

    /// <summary>创建尚未调度的一次性等待命令。</summary>
    public WaitSecondsCommand(float seconds)
    {
        if (seconds < 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }

        m_remainingSeconds = seconds;
    }

    /// <summary>只在自身未完成时累计帧时间。</summary>
    protected override bool OnTick(CommandContext context, float deltaTime)
    {
        m_remainingSeconds -= deltaTime;
        return m_remainingSeconds <= 0f;
    }
}

/// <summary>演示一个会话中唯一的模块生命周期宿主。</summary>
public sealed class CommandHostExample : MonoBehaviour
{
    private ModuleManager m_manager;

    /// <summary>先创建并登记调度器，再启动管理器和提交命令。</summary>
    private void Start()
    {
        m_manager = ModuleManager.Instance;
        CommandScheduler scheduler = CommandScheduler.Instance;
        m_manager.Start();

        if (!scheduler.AddCommand(new WaitSecondsCommand(1f)))
        {
            CoreLog.Warning(LogCategory.Command, "命令未被调度器接受。", this);
        }

        scheduler.AddCommand(new WaitSecondsCommand(0.5f));
    }

    /// <summary>只通过管理器统一推进模块，不重复直接 Tick 调度器。</summary>
    private void Update()
    {
        if (m_manager != null && m_manager.IsStarted)
        {
            m_manager.Tick(Time.deltaTime);
        }
    }

    /// <summary>全局宿主退出时停止模块并取消未完成命令。</summary>
    private void OnDestroy()
    {
        m_manager?.Stop();
    }
}
```

顺序是默认模式；要让两个同级命令共同推进，可在业务方法中调用：

```csharp
// 每次提交都使用新实例；此处假定上面的宿主已启动调度器。
CommandScheduler.Instance.AddCommand(
    new WaitSecondsCommand(1f), CommandQueueMode.Concurrent);
CommandScheduler.Instance.AddCommand(
    new WaitSecondsCommand(2f), CommandQueueMode.Concurrent);
```

### 子命令、完成与失败

`OnStart` 和 `OnTick` 中可通过上下文添加子命令。以下类型与上面的 `WaitSecondsCommand` 一同使用：

```csharp
using Core.Common.Commands;

/// <summary>自身立即完成，但等待两个子命令全部成功。</summary>
public sealed class PrepareSessionCommand : Command
{
    /// <summary>把两个步骤登记到当前父命令下。</summary>
    protected override void OnStart(CommandContext context)
    {
        context.Enqueue(new WaitSecondsCommand(1f));
        context.Enqueue(new WaitSecondsCommand(2f), CommandQueueMode.Concurrent);
    }

    /// <summary>返回 true 只表示父命令自身逻辑已完成。</summary>
    protected override bool OnTick(CommandContext context, float deltaTime)
    {
        return true;
    }
}
```

- 同一调度器的 `AddCommand` 在 `OnStart/OnTick` 回调内调用，也会隐式加入当前栈顶命令的**子队列**，不是根队列。嵌套调用时归属最内层命令。
- `CommandContext` 仅在启动/帧回调期间可用于入队，不要保存它到异步回调中继续使用。
- 首次执行在同次 Tick 中依次调用 `OnStart`、`OnTick`，然后推进子队列。`OnTick` 首次返回 true 后不再调用，但命令仍等待全部子命令成功才进入 `Succeeded`。
- 子队列/根队列都先推进并发集合，再推进顺序队列。立即成功的顺序命令可让后续命令在同帧继续执行，不能依赖“一个命令至少占一帧”。

### 主要 API

| API | 说明 |
| --- | --- |
| `CommandScheduler.Instance` | 惰性创建并自动登记到全局 ModuleManager 的唯一调度器。 |
| `AddCommand(Command, CommandQueueMode = Sequential)` | 接受时返回 true；未启动返回 false。null、非法模式、重复命令实例仍抛参数/状态异常。 |
| `IsStarted` / `HasPendingCommands` | 分别表示调度器可用、是否仍有待执行根命令；队列为空不等于流程成功。 |
| `Start()` / `Tick(float)` / `Stop()` | 由统一 Manager 调用；Tick 前必须启动；Stop 取消全部未完成根命令及其子命令。 |
| `Command.State` / `Failure` | 状态为 `Created/Running/Succeeded/Failed/Canceled`；Failure 在 Failed 时提供原因。 |
| `OnStart(context)` / `OnTick(context, deltaTime)` | 派生命令实现启动与自身逐帧工作；OnTick 必须实现。 |
| `OnSucceeded()` / `OnFailed(exception)` / `OnCanceled()` | 派生命令的终态回调，适合提交结果或清理本命令拥有的运行状态。 |
| `Fail(exception)` | protected；仅运行中可调用，把已知业务失败交给命令系统处理。 |
| `CommandContext.Enqueue(command, mode)` | 在当前启动/帧回调内加入全新的子命令。 |

### 限制与排错

- 命令实例只能被接受入队一次，包括已经成功、失败或取消的实例；再次执行必须重新创建。未启动时被拒绝的实例未消耗入队资格。
- `Fail(exception)` 会让当前流程失败并取消剩余同级命令；清理正常时不会把该业务异常再抛出 Tick。未处理的回调异常会在清理后继续向宿主抛出。清理回调自身失败可能产生聚合异常。
- 不要只用 `HasPendingCommands == false` 判断成功；保留关键根命令并检查其 `State/Failure`。
- `OnCanceled` 可能在命令尚未 OnStart 时执行，清理代码必须允许“尚未初始化”。取消不自动撤回已经产生的外部业务副作用。
- 不要在命令回调中嵌套 Tick 或停止调度器，也不要从终态回调或其他执行栈外位置在同次 Tick 中修改根队列。
- 调度器不代替业务持有的资源句柄、事件令牌等的释放；这些应由命令/业务所有者在合适的终态处理。

源码：[命令](Runtime/Commands/Command.cs) · [上下文](Runtime/Commands/CommandContext.cs) · [调度器](Runtime/Commands/CommandScheduler.cs) · [队列模式](Runtime/Commands/CommandQueueMode.cs) · [状态](Runtime/Commands/CommandState.cs)。启动加载进度见 [Load](../Load/README.md)。

<a id="modules"></a>
## Modules：统一模块生命周期

生产模块继承 `Module<TSelf>`，自身类型必须与 `TSelf` 完全一致；使用私有构造和显式 `Instance` 工厂。基类构造只自动登记实例，不调用业务 Start，业务初始化必须放在 `Start()` 中。

```csharp
using Core.Common.Modules;

/// <summary>演示运行期帧计数模块。</summary>
public sealed class SessionCounterModule : Module<SessionCounterModule>
{
    private int m_frameCount;

    public static SessionCounterModule Instance =>
        GetOrCreate(() => new SessionCounterModule());

    public int FrameCount => m_frameCount;

    /// <summary>仅构造对象，由基类完成自动登记。</summary>
    private SessionCounterModule()
    {
    }

    /// <summary>建立当前运行周期的初始状态。</summary>
    public override void Start()
    {
        m_frameCount = 0;
    }

    /// <summary>记录管理器推进的帧数。</summary>
    public override void Tick(float deltaTime)
    {
        m_frameCount++;
    }

    /// <summary>释放本模块拥有的运行期状态。</summary>
    public override void Stop()
    {
        m_frameCount = 0;
    }
}
```

在[命令宿主示例](#commands)的 `m_manager.Start()` **之前**增加 `SessionCounterModule counter = SessionCounterModule.Instance;` 即可把它纳入同一宿主。随后可用 `ModuleManager.Instance.GetRequired<SessionCounterModule>()` 取得已登记模块。不要再创建第二个宿主。

| API | 约定 |
| --- | --- |
| `ModuleManager.Instance` | 当前会话的唯一管理器，不是 MonoBehaviour。 |
| `IModule.Start/Tick/Stop` | 生命周期合同；生产实现使用 `Module<TSelf>`，不直接 new 一个实现后期待自动管理。 |
| `ModuleManager.Start()` | 按登记顺序启动调用前已有的模块；已启动时重复调用无操作。 |
| `ModuleManager.Tick(float)` | 先启动上一阶段迟登记的模块，再按启动顺序更新；必须先 Start。 |
| `ModuleManager.Stop()` | 反序停止全部成功启动模块；未启动时无操作，尚未启动的待处理模块不接收 Stop。 |
| `IsStarted` | 管理器已成功启动且尚未停止。 |
| `TryGet<TModule>(out module)` | 按精确具体类型查询已登记实例，不创建模块。 |
| `GetRequired<TModule>()` | 查询已登记实例；不存在时抛 InvalidOperationException。 |

### 顺序、所有权和异常边界

1. 模块只有在实例被构造时才登记，没有自动扫描。先访问哪些 `Instance` 决定登记顺序；管理器不分析依赖或做拓扑排序。
2. Manager 启动后新登记的模块，在下次 Tick 开头启动并参与该次 Tick。Start/Tick 回调内新登记的模块也推迟到下一次 Tick，不修改当前遍历。
3. Start 失败（包括迟启动失败）会反序 Stop 已成功启动的模块，Manager 回到未启动状态。失败模块自身未完成 Start，不会因此自动收到 Stop，其部分初始化需自行处理。
4. 普通模块 Tick 的未处理异常继续抛给宿主，不代表管理器自动停止全部模块；宿主需按项目策略处理。Stop 会尽力停止全部已启动模块，并聚合停止异常。
5. Stop 结束本次运行周期，但不清除登记与生产单例，可以再次 Start。Unity `SubsystemRegistration` 阶段另行清理旧会话的 Manager 和已登记模块单例。
6. 全局生命周期由唯一宿主拥有；普通业务组件不应随自身销毁而停止全局 Manager。宿主若跨场景使用，其对象生命周期也应由业务项目明确维护。
7. 这里只管理实现了该模块合同的服务；不要推断资源、音频等其他模块会因此自动初始化或释放。

源码：[生命周期合同](Runtime/Modules/IModule.cs) · [生产模块基类](Runtime/Modules/Module.cs) · [模块管理器](Runtime/Modules/ModuleManager.cs)。

<a id="singletons"></a>
## Singletons：显式工厂单例

`Singleton<T>` 为普通 C# 服务提供每种封闭泛型类型独立的实例槽，无反射，适用于 AOT。它不自动生成公共 Instance、不自动调用生命周期，也不负责所有派生类的会话重置。

```csharp
using System;
using Core.Common.Singletons;

/// <summary>演示由业务所有者显式重置的会话标识服务。</summary>
public sealed class SessionIdentityService : Singleton<SessionIdentityService>
{
    private readonly string m_id = Guid.NewGuid().ToString("N");

    public static SessionIdentityService Instance =>
        GetOrCreate(() => new SessionIdentityService());

    public string Id => m_id;

    /// <summary>限制生产代码通过唯一工厂创建实例。</summary>
    private SessionIdentityService()
    {
    }

    /// <summary>由业务会话所有者清理实例槽，不触发新建。</summary>
    public static void clearSession()
    {
        SessionIdentityService existing = GetExistingInstance();
        if (existing != null)
        {
            ClearInstance(existing);
        }
    }
}
```

| protected API | 约定 |
| --- | --- |
| `GetOrCreate(Func<T>)` | 在锁内取得或创建唯一实例；工厂和返回值均不能为 null。 |
| `GetExistingInstance()` | 只查询，不触发创建；不存在时返回 null。 |
| `ClearInstance(expectedInstance)` | 仅引用仍匹配时清空实例槽并返回 true；expected 不可为 null。 |

清理实例槽不会 Dispose 对象、释放对象拥有的资源，也不会使外部旧引用失效。派生服务必须自行确定清理职责，不能把实例创建锁当成整个服务线程安全的保证。需要 Manager 驱动的服务应使用 [Modules](#modules)，不要再手动登记普通单例。

源码：[单例基类](Runtime/Singletons/Singleton.cs)。

<a id="storage"></a>
## Storage：基础类型本地存储

`LocalStorage` 默认使用 Unity PlayerPrefs。小游戏渠道在场景加载前接入各自的本地存储。Stage 和 Record 读取本地存档都不需要联网或登录。

- 微信小游戏由 `Core.Platform.Wechat` 调用 `WX.Storage*Sync`。
- 抖音小游戏由 `Core.Platform.Douyin` 检查宿主的本地存储能力。支持时先调用 `TTFileSystemManager.MigratingData()` 让 SDK 检查并迁移旧档，再使用 `TTStorage` 同步读写。不支持时保留 Unity PlayerPrefs。

只适合少量非敏感、无需防篡改的数据。不提供对象序列化、加密、云同步或批量事务。

```csharp
using Core.Common.Storage;

/// <summary>以稳定业务键保存最近解锁的关卡。</summary>
public static class LevelProgressExample
{
    private const string UNLOCKED_LEVEL_KEY = "progress.unlockedLevel";

    /// <summary>缺少存储时使用第一关，而不是假定读取结果为零。</summary>
    public static int loadLevel()
    {
        return LocalStorage.GetInt(UNLOCKED_LEVEL_KEY) ?? 1;
    }

    /// <summary>提交到当前平台的本地存储。</summary>
    public static void saveLevel(int level)
    {
        LocalStorage.SetInt(UNLOCKED_LEVEL_KEY, level);
    }

    /// <summary>只删除本功能拥有的键。</summary>
    public static void clearLevel()
    {
        LocalStorage.DeleteKey(UNLOCKED_LEVEL_KEY);
    }
}
```

| API | 读取/写入约定 |
| --- | --- |
| `SetInt` / `GetInt` | int；读取返回 int?。 |
| `SetFloat` / `GetFloat` | float；读取返回 float?。 |
| `SetString` / `GetString` | string；null 值不可写入，空字符串可写入。 |
| `SetBool` / `GetBool` | 以整数 1/0 写入；读取非零整数视为 true，返回 bool?。 |
| `HasKey` | 查询键是否存在。 |
| `DeleteKey` | 删除并立即保存，不存在时不报错。 |

- 所有 Get 缺键时返回 null，由业务提供默认值。键存在不代表其类型正确，同一个键始终使用相同类型。
- 键不能为 null、空字符串或纯空白；不会自动给业务键增加命名空间，需自行避免冲突。
- 每次 Set/Delete 都立即提交，不适合每帧高频写入。默认实现调用 `PlayerPrefs.Save()`。微信 SDK 0.1.32 会先更新缓存，再排队写入微信本地存储，方法返回时无法确认写入是否已完成。
- 在 Unity 主线程调用；不要存密码、服务端凭证或防作弊关键状态。

源码：[本地存储](Runtime/Storage/LocalStorage.cs)。带周期有效期的整数计数见 [Record](../Record/README.md)。

<a id="time-assit"></a>
## TimeAssit：Unix 秒与本地重置边界

准确类型名是 `Core.Common.TimeAssit`。当前时间来自设备系统时钟，周期边界按**设备本地时区**计算，不是服务器时间，也不是固定 UTC 时区。

```csharp
using Core.Common;

/// <summary>演示从当前设备时间计算下一个本地日重置点。</summary>
public static class ResetScheduleExample
{
    /// <summary>返回严格晚于当前时刻的下一个本地凌晨五点，单位为 Unix 秒。</summary>
    public static long getNextDailyReset()
    {
        long now = TimeAssit.GetCurrentTime();
        return TimeAssit.GetNextResetTime(now, 5);
    }
}
```

| API | 约定 |
| --- | --- |
| `GetCurrentTime()` | 当前完整 Unix 秒，返回 long；不是毫秒。 |
| `GetNextResetTime(long time, int hour)` | 从指定 Unix 秒求严格未来的本地每日边界；hour 为 0–24，24 表示下一日零点。 |
| `GetNextWeekStartTime()` | 从当前时间求下一个本地周一零点。 |
| `GetNextMonthStartTime()` | 从当前时间求下个月首日零点。 |

- 已到候选重置点时取下一周期；周/月函数不是取“本周/本月开始”。
- 以起点为参数的周/月重载是 internal，不是业务项目可调用的公共 API。
- 夏令时缺失的本地时间会推进到第一个有效分钟；重复时刻使用较早的对应瞬间。不要把本地日历周期等同于固定 24 小时。
- 设备改时钟/改时区会影响计算，不适用于服务器权威限次或防作弊判断。

源码：[时间辅助](Runtime/TimeAssit.cs)。[Record](../Record/README.md) 使用这些边界计算日/周/月截止时间。

## 关联模块

- [Load](../Load/README.md)：在命令成功终态累计一批步骤的加权进度。
- [Record](../Record/README.md)：基于 LocalStorage 和 TimeAssit 的整数记录及周期有效期。
- [Log](../Log/README.md)：统一配置命令及业务日志输出。
- [包首页](../../README.md)：安装、程序集引用及其他模块入口。
