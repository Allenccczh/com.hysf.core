# Load：加载步骤的加权成功进度

[返回包首页](../../README.md)

Load 为一批启动/加载命令登记权重，并在步骤成功时累计归一化进度。它**不负责资源加载、不启动命令、不自动刷新 UI**，也不把命令内部的下载/解压/资源加载百分比汇总进来。实际资源操作请使用 [Resource](../Resource/README.md)，需要编排步骤时使用 [Common / Commands](../Common/README.md#commands)。

## 前置条件与入口

- 准确 namespace 为 **`Core.Loading`**，不是 `Core.Load`；程序集为 **`Core.Runtime`**，业务自定义 asmdef 引用它。
- 自定义步骤继承 `LoadCommand`，实现来自 Command 的 `OnTick`，可按需覆盖 OnStart/OnFailed/OnCanceled。
- `LoadProgressTracker.Instance` 是普通单例，提供 `Progress` 和 `Reset()`；它不是 IModule，无需 Start/Stop，也没有业务 Dispose 入口。
- 命令的真实执行仍依赖 [Common 的模块宿主](../Common/README.md#modules)：先访问 `CommandScheduler.Instance` 完成登记，再启动 Manager，逐帧 Tick，宿主退出时 Stop。应在同一个 Unity 主线程使用这一套状态。
- 日志使用 [Log](../Log/README.md) 的 `LogCategory.Load`；每个命令本身的生命周期另属 `LogCategory.Command`。

## 最小示例：权重 1 和 3 的两个步骤

将下面代码放入业务项目的 `LoadBatchExample.cs` 并挂载组件。示例用帧数模拟业务完成，没有隐含资源加载。Inspector 中的进度字段在第一帧推进后为 0.25，下一帧为 1。若项目已有全局模块宿主，只复用步骤及批次构造/入队逻辑，**不要再挂载第二个驱动 Manager 的宿主**。

```csharp
using System;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Loading;
using UnityEngine;

/// <summary>经过指定帧数后成功，用于演示权重累计。</summary>
public sealed class FrameLoadStep : LoadCommand
{
    private readonly int m_requiredTicks;
    private int m_tickCount;

    /// <summary>构造时即登记权重，调用方保证 requiredTicks 为正数。</summary>
    public FrameLoadStep(float weight, int requiredTicks) : base(weight)
    {
        m_requiredTicks = requiredTicks;
    }

    /// <summary>自身完成后由 LoadCommand 自动累计成功权重。</summary>
    protected override bool OnTick(CommandContext context, float deltaTime)
    {
        m_tickCount++;
        return m_tickCount >= m_requiredTicks;
    }
}

/// <summary>演示单一宿主中一批预先构造的加载步骤。</summary>
public sealed class LoadBatchExample : MonoBehaviour
{
    [SerializeField, Range(0f, 1f)] private float m_displayedProgress;
    private ModuleManager m_manager;
    private LoadProgressTracker m_tracker;
    private FrameLoadStep m_first;
    private FrameLoadStep m_second;

    public float Progress => m_displayedProgress;

    public bool IsSuccessful =>
        m_first != null && m_second != null &&
        m_first.State == CommandState.Succeeded &&
        m_second.State == CommandState.Succeeded;

    /// <summary>先开启空批次、构造全部步骤，再启动调度器并提交。</summary>
    private void Start()
    {
        m_tracker = LoadProgressTracker.Instance;
        m_tracker.Reset();
        m_first = new FrameLoadStep(weight: 1f, requiredTicks: 1);
        m_second = new FrameLoadStep(weight: 3f, requiredTicks: 2);

        m_manager = ModuleManager.Instance;
        CommandScheduler scheduler = CommandScheduler.Instance;
        m_manager.Start();
        if (!scheduler.AddCommand(m_first) || !scheduler.AddCommand(m_second))
        {
            throw new InvalidOperationException("加载步骤未被调度器接受。");
        }
    }

    /// <summary>统一推进模块后读取进度，实际 UI 可在这里消费该值。</summary>
    private void Update()
    {
        if (m_manager == null || !m_manager.IsStarted)
        {
            return;
        }

        m_manager.Tick(Time.deltaTime);
        m_displayedProgress = m_tracker.Progress;
    }

    /// <summary>仅全局宿主停止整个 Manager；此操作会取消未完成命令。</summary>
    private void OnDestroy()
    {
        m_manager?.Stop();
    }
}
```

示例创建步骤的构造参数都有效。生产派生类若还需校验额外参数，宜在进入构造前完成：LoadCommand 的基类构造已经登记权重，派生构造后续抛异常不会自动撤销登记。

## 主要公开 API

| API | 用法与约定 |
| --- | --- |
| `LoadCommand(float weight = 1f)` | protected 构造，派生类通过 `base(weight)` 调用；**立即**向当前全局批次登记权重。 |
| `LoadCommand.Weight` | 本步骤成功时累计的权重，只读。 |
| `LoadProgressTracker.Instance` | 当前会话惰性创建的唯一进度记录器。 |
| `Progress` | 成功权重 / 总登记权重，float，范围 0–1；未登记步骤时为 0。 |
| `Reset()` | 把当前总权重和成功权重清零，允许登记下一批；不停止或取消任何命令。 |
| `State` / `Failure` | 继承自 Command，分别检查成功/失败/取消及失败原因。 |
| `OnStart` / `OnTick` / `OnFailed` / `OnCanceled` | 继承的命令扩展点；OnTick 必须实现。OnTick 返回 true 仅表示自身完成。 |

`LoadCommand` 的 `OnSucceeded` 已 sealed，不能覆盖；只有自身与全部子命令成功之后才自动累计一次权重。需要提交业务结果时在步骤自身完成路径处理，不要再次手动累计进度。`RegisterWeight/UpdateProgress` 是 internal，不属于业务可调用 API。

不存在 `LoadModule`、`LoadState`、`BeginLoad` 或 UI 完成事件。步骤调度、取消/失败策略以及界面显示由业务和 Common 命令系统负责。

## 批次生命周期与所有权

### 正常顺序

1. **先确认上一批所有旧 LoadCommand 已结束或已取消**，没有遗留命令会在稍后成功。
2. 调用 Tracker.Reset，建立唯一的全局新批次。
3. **在本批首次成功前构造整批 LoadCommand**，确定完整分母；可先全部构造再统一入队。
4. 确认调度器已启动，检查 AddCommand 返回值，再按顺序或并发方式调度。
5. 宿主逐帧驱动命令，业务读取 Progress 并观察关键命令终态。所有步骤成功后本批达到 1。
6. 处理结果后，再按第 1 步开启下一批，使用全新的命令实例。

### 必须知道的边界

- **构造即登记，不是入队时登记**。只 new 不提交、提交被拒绝、或创建后丢弃，都会让权重留在总量里；没有公开的撤销单个登记入口。
- **首次成功累计后，权重登记集合被封存**。之后构造任何 LoadCommand 都会抛 InvalidOperationException，直到下一次 Reset。仅仅“开始运行”还未成功不会封存，但仍建议预先构造整批，避免分母变化。
- 通过 OnStart/OnTick 动态 new 子加载步骤，也受同一封存规则约束。需要子加载步骤时预先构造后再入队；父子若都继承 LoadCommand，二者权重都会登记和累计，应有意设计总权重而不是期待子项自动替代父权重。
- 成功进度与字节数、耗时无关，是**成功终态的离散跳变**。一个长步骤自身进行到 90% 时，本模块仍不增加其权重。
- 失败/取消不累计成功权重，也不会自动从总量扣除；Progress 未到 1 不代表仍有命令在运行。队列因失败结束时，必须通过命令 State/Failure 识别，而不能只等 Progress==1。
- Reset 仅清计数，**不取消旧命令，不回滚其副作用，也不释放其业务资源**。旧步骤随后成功会污染下一批，甚至因权重不足触发异常；切批前必须先处理旧流程。
- Tracker 是全局单例，没有多个并行批次的隔离。业务应明确唯一批次所有者，不能由互不相关的加载界面随意 Reset。
- 命令实例只能被调度一次。重试时先结束旧流程、Reset，并创建新实例；不要复用 Failed/Canceled/Succeeded 对象。

全局宿主退出时 `ModuleManager.Stop()` 会通过 Scheduler 取消未完成命令；但 Tracker.Reset 不依赖它，也不能代替它。需要中止批次时遵循项目现有命令所有权策略；不要由局部加载面板为了重置进度而随意停止全局 Manager。Unity 子系统初始化时会清理已有 Tracker 的会话状态；本模块无业务 Dispose 方法。

## 限制与排错

| 现象 | 检查事项 |
| --- | --- |
| 构造时抛 ArgumentOutOfRangeException | weight 必须大于 0 且有限；0、负数、NaN、Infinity 均不允许。 |
| 构造时报本批已开始累计 | 已有步骤成功封存了登记；不要在完成部分步骤后再 new，先预构造整批。 |
| 无命令运行但进度不到 1 | 是否有已构造未入队、失败或取消的步骤；检查 State/Failure，不要仅等待进度。 |
| AddCommand 返回 false | Scheduler 尚未启动；若在 Manager.Start 后才首次取得调度器，它要等下一次 Manager.Tick 才迟启动。 |
| Reset 后莫名增加进度或报累计超过总量 | 上一批仍有未结束的加载步骤，Reset 没有取消它们。 |
| 进度很久不动后突然跳跃 | 这是成功步骤加权，而不是任务内部百分比；需要细分步骤或另行显示具体资源操作进度。 |
| 看不到进度日志 | 按日志模块配置 CoreLog，检查 Load 分类开关；不要把没有日志当成没有执行。 |

## 依赖与关联模块

- [Common / Commands](../Common/README.md#commands)：一次性状态机、子命令、失败传播和取消。
- [Common / Modules](../Common/README.md#modules)：调度器的统一宿主生命周期。
- [Common / Singletons](../Common/README.md#singletons)：全局 Tracker 实例存储。
- [Log](../Log/README.md)：Load 与 Command 分类诊断。
- [Resource](../Resource/README.md)：真正的资源/场景加载；本模块不替代资源句柄的释放职责。
- [包首页](../../README.md)：安装和统一的 Core.Runtime 引用方式。

源码：[LoadCommand](Runtime/LoadCommand.cs) · [LoadProgressTracker](Runtime/LoadProgressTracker.cs)。
