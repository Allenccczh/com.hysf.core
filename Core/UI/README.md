[返回包首页](<../../README.md>)

# UI：界面管理与安全区

## 作用与边界

使用 **`Core.UI`** 命名空间，自定义业务程序集引用 **`Core.Runtime`**。`UIManager` 在场景中统一管理界面的打开、关闭、缓存、打开栈与生命周期事件；支持 Addressables Prefab 和场景预置 UI 两条接入路线。`SafeAreaFitter` 是可独立使用的安全区容器组件。

本模块不自动创建 Canvas、EventSystem、输入模块、资源地址或全局常驻对象；打开栈只记录管理顺序并把打开的界面放到最后 sibling，不自动实现遮罩、互斥页面、返回键或输入穿透策略。

## 场景与资源前置

通过 Hierarchy 的 **GameObject → Hysf Core → UI Root** 创建 Canvas 和全屏 `Panels` 容器。容器已挂载 `UIManager`，当场景缺少活动的 `EventSystem` 时，菜单会创建带 `StandaloneInputModule` 的对象。也可导入 [Quick Start](<../../Samples~/QuickStart/README.md>) 后拖入 `UIRoot.prefab`，并按项目的输入方案配置 `EventSystem`。

1. 在业务场景创建适合项目的 Canvas、CanvasScaler，并为交互 UI 配置 GraphicRaycaster、EventSystem 和对应输入模块。
2. 在 Canvas 的 UI 根节点挂一个 `UIManager`。界面打开后会成为 Manager 的直接子节点，按此组织层级；不要依赖打开前的其他父节点继续控制布局。
3. 一次只能存在一个有效的已注册 Manager；`Awake` 注册实例，第二个 Manager 会抛异常。`UIManager.Instance` 不会自动创建组件，无实例时抛 `InvalidOperationException`；不确定是否存在时用 `TryGetInstance(out manager)`。
4. 每个完整 UI 的根节点挂 **恰好一个 `UIBase` 派生组件**，不要只挂在 Prefab 子节点，也不要把场景 UI 和 Manager 挂在同一 GameObject。
5. 先完成 [Log 配置](<../Log/README.md>)；UI 诊断使用 `LogCategory.UI`。调用 UI/资源入口应在 Unity 主线程进行。

只有资源路线需要 Addressables Settings、有效 Prefab 地址及 [Resource 模块](<../Resource/README.md>)。场景路线不要求把场景对象配置成 Addressable，也不经 ResourceManager 获取或归还它。

## 定义一个接收参数的界面

以下业务类型可用于两条路线。在 Prefab 或场景 UI 根节点添加组件，并在 Inspector 绑定文字引用。

```csharp
using Core.UI;
using UnityEngine;
using UnityEngine.UI;

// 通过强类型参数显示本次打开时的数量。
public sealed class CounterPanel : UIBase, IUIParameterReceiver<int>
{
    [SerializeField] private Text m_countText;
    private int m_count;

    // 接收本次参数；此时只保存数据，不依赖 Awake/OnEnable 的先后顺序。
    public void SetParameters(int parameters)
    {
        m_count = parameters;
    }

    // 参数已经写入且打开状态已提交，在这里刷新本次视图。
    protected override void OnOpened()
    {
        m_countText.text = m_count.ToString();
    }
}
```

`SetParameters` 是 `IUIParameterReceiver<T>` 的固定接口名；生命周期 override 也需保留真实 API 名称。跨程序集继承 `UIBase` 时，示例使用 `protected override`。

**参数只保证在 `OnOpened` 前写入，不保证早于 Unity 的 `Awake` 或 `OnEnable`**。不要在 `OnEnable` 中假定已经收到本次打开参数；是否允许传入 `null` 参数由具体界面自行约定。

## 路线一：Addressables Prefab

1. 将带有 `CounterPanel` 的完整 Prefab 配置成 Addressable，例如地址 `ui/counter`。
2. 确保场景 Manager 已执行 `Awake`。业务启动的其他 `Awake` 不保证晚于 Manager；通常在后续启动阶段调用，或显式安排脚本执行顺序。
3. 在业务异步流程中调用并等待 `OpenAsync`。Manager 通过 ResourceManager 加载实例，调用方不要另行 `Instantiate` 或再次归还同一个实例。

```csharp
using System.Threading.Tasks;
using Core.UI;

// 演示打开 Addressables 界面并处理同地址冲突。
public static class CounterPanelFlow
{
    // 在场景 Manager 就绪后，由 Unity 主线程上的业务流程调用并等待。
    public static async Task<CounterPanel> openAsync(int count)
    {
        CounterPanel panel = await UIManager.Instance
            .OpenAsync<CounterPanel, int>("ui/counter", count, cache: true);
        if (panel == null)
        {
            // 同地址正在加载/关闭；此次请求未打开界面，不要继续使用空引用。
            return null;
        }

        return panel;
    }
}
```

取得界面后，由业务所有者决定关闭时机。例如在已有异步业务方法中，明确驱逐本次实例：

```csharp
bool closed = await UIManager.Instance.CloseAsync("ui/counter", destroy: true);
```

省略 `destroy:true` 则默认关闭并缓存该实例，供下次打开复用。`closed` 为 `false` 表示没有可关闭的活动目标或目标已经在关闭，不等同于抛出的加载/业务异常。

资源加载失败、根组件合同不符、请求类型不匹配以及参数/打开回调异常，会令任务失败，应由调用方的异步业务边界捕获。`null` 表示冲突拒绝，不代表全部异常都被转成了 `null`。打开/关闭方法可传入 `cancellationToken`；任务与取消源由业务所有者管理，负责 `await` 并区分 `OperationCanceledException` 和其他异常，不要仅启动后丢弃任务。

## 路线二：场景预置 UI

可以选择以下一种方式：

- **Inspector 初始列表**：在 Manager 的 **Initial Scene UIs** 数组中按打开顺序填写唯一 Key 和 UI 引用。Manager 在 `Awake` 中依次接管并打开；数组为空时不操作。Key、引用或根组件非法、重复 Key、重复 UI 引用都会显式失败。列表不携带强类型打开参数。
- **业务手动接管**：通过 `OpenSceneUI(key, ui)` 或参数重载接管场景引用。适合需要先准备参数的界面。

```csharp
using Core.UI;
using UnityEngine;

// 演示在场景 Manager Awake 之后接管一个预置界面。
public sealed class SceneCounterEntry : MonoBehaviour
{
    [SerializeField] private CounterPanel m_scenePanel;

    // Unity 在 Start 前已经执行场景中已启用对象的 Awake。
    private void Start()
    {
        CounterPanel panel = UIManager.Instance
            .OpenSceneUI<CounterPanel, int>("scene/counter", m_scenePanel, 3);
        if (panel == null)
        {
            // 同键异实例、同实例异键或加载/关闭冲突；本次未接管成功。
            return;
        }
    }
}
```

场景 UI 会被移到 Manager 下、激活并置顶。它仍归场景所有：关闭时仅停用，驱逐记录也不会调用 ResourceManager 或销毁场景对象；驱逐后可再次用 `OpenSceneUI` 显式接管。

场景 Key 和资源 address 使用同一个、大小写敏感的索引空间，应避免重名。场景 UI 的 Key 不需要是 Addressables 地址；不要用 `OpenAsync` 尝试重新加载一个只存在于场景中的对象。

## 公共 API 速查

| 入口 | 结果与用途 |
| --- | --- |
| `UIManager.Instance` / `TryGetInstance(out manager)` | 获取已由场景注册的 Manager |
| `OpenAsync<TUI>(address, cache = true, cancellationToken = default)` | `Task<TUI>`；加载或复用资源界面 |
| `OpenAsync<TUI, TParameters>(address, parameters, cache = true, cancellationToken = default)` | 在打开回调前注入参数；要求实现 `IUIParameterReceiver<TParameters>` |
| `OpenSceneUI<TUI>(key, ui)` / `OpenSceneUI<TUI, TParameters>(key, ui, parameters)` | 同步接管/重新打开场景界面，冲突返回 `null` |
| `CloseAsync(address, destroy = false, cancellationToken = default)` | `Task<bool>`；关闭活动界面，或取消并等待该地址的加载清理 |
| `CloseAsync(ui, destroy = false, cancellationToken = default)` | 按已管理的实例关闭，未知或已关闭实例返回 `false` |
| `CloseTopAsync(destroy = false, cancellationToken = default)` | 关闭栈顶；空栈或栈顶已在关闭返回 `false` |
| `GetUI<TUI>(address)` | 查询尚未驱逐的实例，可能处于关闭缓存状态；不存在/类型不符为 `null` |
| `IsOpen(address)` / `TopUI` | 查询已提交的打开状态/当前栈顶；空栈顶为 `null` |
| `GetStackSnapshot()` | 从底到顶的快照，后续栈变化不修改旧快照 |
| `ClearAll()` | 取消加载和关闭准备，清空栈/缓存，归还资源 UI 并停用场景 UI |
| `Events` | 当前 Manager 独占的同步 `IEventBus` |

定义见 [UIManager](<Runtime/UIManager.cs>)、[UIBase](<Runtime/UIBase.cs>)、[参数接口](<Runtime/IUIParameterReceiver.cs>)、[UI 事件](<Runtime/UIEvents.cs>)。

## 生命周期与事件

正常打开顺序为：取得/验证实例 → 应用参数 → 激活并置于最后 sibling → 提交打开栈与 `IsOpen = true` → `OnOpened()` → 发布 `UIOpenedEvent`。资源实例的 Awake/OnEnable 可能早已发生，不能把上述顺序当成 Unity 回调顺序保证。

正常关闭顺序为：等待 `OnClosingAsync(cancellationToken)` → 提交 `IsOpen = false`、移出栈并决定是否驱逐 → `OnClosed()` → 发布 `UIClosedEvent` → 按来源归还需驱逐的资源实例。

- `OnClosingAsync` 可执行退场动画，应响应取消；取消或异常不会提交关闭，原界面保持打开。即使实现忽略取消，Manager 也会在准备完成后检查取消状态。
- `OnClosed` 在关闭提交后执行；其异常会记录，但不会回滚关闭结果。
- 事件观察到的是已提交状态；订阅者异常不会回滚 UI 操作。通过 `manager.Events.Subscribe<UIOpenedEvent>(...)` 等方式订阅，并按 [Common 事件总线说明](<../Common/README.md>) 管理订阅生命周期。
- `UIClosedEvent` 提供 `Address`、`UI`、`Destroyed`；**`Destroyed` 表示已从 Manager 缓存驱逐，不表示 Unity 对象一定已物理销毁**。

整体清理不是逐个播放关闭动画：`ClearAll` 和 Manager 销毁会取消未完成工作、直接清理记录。资源迟到结果仍会归还，场景 UI 停用。Manager 销毁还会释放专属事件总线并清除静态实例槽；模块不自动调用 `DontDestroyOnLoad`，不要跨 Manager 生命周期持有旧的事件总线。

## 加载、缓存与取消的约定

- **严格 FIFO**：不同地址的新加载按请求顺序串行处理，前一个结束后才开始后一个；前一个失败不会永久阻断后续队列。
- **重复请求不合并**：同地址正在加载或关闭时，再次打开立即返回 `null`，不会等待或共享首个请求。Key/address 区分大小写，不能用大小写变化规避唯一性。
- 已打开或关闭缓存的界面再次打开，会复用实例、更新本次参数与缓存策略、移到栈顶并执行打开回调，不是再实例化一份。
- `cache:true` 是默认值：普通关闭后停用并保留记录。`cache:false` 或关闭传 `destroy:true` 会驱逐；资源界面归还 ResourceManager，底层可能池化，**不是承诺调用 Unity Destroy**。
- 已关闭缓存对象不是活动关闭目标：再次 `CloseAsync(..., destroy:true)` 不会充当独立的缓存删除 API；需要重新打开后关闭驱逐，或用 `ClearAll` 整体清理。
- 打开请求的 token 用于取消尚未提交的打开；关闭准备的 token 用于取消退场准备。`OperationCanceledException` 应与真正加载/业务错误区分处理。
- 按地址关闭仍在加载的目标，会取消请求并等待活动加载的迟到实例完成清理；因此关闭任务不一定立即完成。
- 不要从外部直接 Destroy 或向资源层重复 Release 受 Manager 管理的 UI。虽然查询会清除外部销毁的失效记录，但这不代替正常关闭流程。

## SafeAreaFitter

将 [SafeAreaFitter](<Runtime/SafeAreaFitter.cs>) 挂在全屏 Screen Space Canvas 下、代表全屏范围的容器 RectTransform 上，再把需适配的内容放到容器内。它不依赖 UIManager，也无需调用初始化方法。

- 启用时立即适配，安全区、屏幕尺寸或顶部留白变化后更新，支持旋转与模拟器尺寸切换。
- 保留设备安全区的**顶部和左右边界，底部始终贴屏**，不是完整四边安全区适配器；底部交互需要额外避让时由业务布局处理。
- Inspector 的 **Top Padding** 默认 `24`，单位为 Canvas/UI 局部单位，会随 CanvasScaler 整体缩放；不是设备像素，`0` 表示仅避让顶部设备遮挡。
- 组件会重写当前容器的 anchors、offsetMin、offsetMax；不要让其他布局逻辑同时争夺这些值。
- 计算前提是父级代表全屏。任意局部嵌套矩形、局部 viewport 或 World Space Canvas 不在这里承诺的适配范围内。

## 常见排错与关联模块

| 现象 | 检查项 |
| --- | --- |
| `Instance` 报无 Manager | 场景是否挂载并启用 Manager、是否早于它的 Awake 调用 |
| 打开返回 `null` | 相同 key/address 是否正在加载/关闭，场景 key 与实例是否冲突 |
| 加载后抛根组件异常 | Prefab 根节点是否恰好一个 UIBase，泛型类型是否匹配 |
| 界面取得参数前已 OnEnable | 属正常 Unity 生命周期；把本次参数刷新移到 OnOpened |
| 关闭后对象仍存在 | 可能是默认 UI 缓存、底层池化或场景所有权，并非一定泄漏 |
| 点击无响应 | Canvas、GraphicRaycaster、EventSystem、输入模块和遮挡层是否正确 |
| 看不到 UI 日志 | 查看 LogConfig 的 UI Enabled |

关联：[Resource](<../Resource/README.md>) 说明实例获取/归还，[Pool](<../Pool/README.md>) 说明底层复用，[Common](<../Common/README.md>) 说明事件总线，[Log](<../Log/README.md>) 说明诊断配置。开发工程验证入口见 [开发与验证](<../../Documentation~/Development.md>)。
