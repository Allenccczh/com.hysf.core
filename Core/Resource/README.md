# Resource：资源、实例与场景

[返回使用导航](<../../README.md>) · [对象池](<../Pool/README.md>) · [UI](<../UI/README.md>) · [音频](<../Audio/README.md>)

## 作用与接入条件

本模块统一管理 Addressables 资源、由 Prefab 创建的实例、按地址注册的对象池及 **Single 场景**。业务入口为 [ResourceManager](<Runtime/ResourceManager.cs>)，命名空间 **`Core.Resources`**，程序集 **`Core.Runtime`**。它是纯 C# 单例，不是场景组件，也不依赖 ModuleManager 的 Tick。

使用前由业务工程完成：

1. 创建 **Addressables Settings**，将资源或场景加入分组并设置地址；准备当前运行模式所需的内容构建、远端路径及目录。包不会替业务创建这些配置。
2. 资源地址不能为空或纯空白，且**大小写敏感**；请求的资源类型必须与实际资源相符。
3. 按[日志说明](<../Log/README.md>)先配置 CoreLog。资源和池诊断分别使用 `LogCategory.Resource`、`LogCategory.Pool`，默认关闭。
4. 所有管理器、句柄和实例操作在 **Unity 主线程**执行；异步调用保留 Unity 同步上下文，不把后续释放放进 `Task.Run` 或 `ConfigureAwait(false)` 后的线程池回调。

推荐在业务资源入口 `await ResourceManager.Instance.InitializeAsync(token)` 后再开放资源功能。初始化并发共享同一任务；某个调用方取消只停止自己的等待，初始化失败后可再次调用重试。场景加载入口也会等待此初始化；普通资源或实例加载前，建议由业务显式完成初始化。

## 选择正确的对象与释放方式

| 取得方式 | 获得对象 | 使用结束后 |
| --- | --- | --- |
| `GetAssetAsync<T>` | `ResourceHandle<T>`，通过 `Asset` 访问资源 | `handle.Dispose()` |
| `GetGameObjectAsync` | 已激活的受管理实例 | `manager.Release(instance)` |
| `PreloadSceneAsync` | `ScenePreloadHandle`，只准备依赖 | 激活，或 `Dispose()` 放弃；用完也应释放句柄 |
| `LoadSceneAsync` | 已加载、激活的 `Scene` | 由同一 Manager 后续切换或最终关闭，不是普通资源句柄 |

`GetAssetAsync<T>` 不接受 `GameObject` Prefab；请改用实例接口。不要对 `handle.Asset` 或受管理实例直接调用 Addressables 的 Release，也不要把实例当成资源句柄释放。不要以 `Destroy(instance)` 代替正常归还；外部销毁补偿不是业务推荐生命周期。

## 普通资源：句柄覆盖使用期

同一个**地址 + 精确泛型类型**的并发加载可共享底层加载，但**每次成功请求都有独立句柄和引用**。释放一个句柄不影响其他有效占用；最后一份占用释放后才释放底层资源。

下面仅在句柄有效期内读取贴图尺寸，不把已释放的 Texture2D 传出：

```csharp
using System.Threading;
using System.Threading.Tasks;
using Core.Resources;
using UnityEngine;

// 在资源有效期内读取贴图信息。
public static class TextureInfoExample
{
    // 读取尺寸；加载失败和取消交给调用方处理。
    public static async Task<Vector2Int> readSizeAsync(
        string address, CancellationToken token)
    {
        ResourceManager manager = ResourceManager.Instance;
        await manager.InitializeAsync(token);
        using (ResourceHandle<Texture2D> handle =
               await manager.GetAssetAsync<Texture2D>(address, token))
        {
            return new Vector2Int(handle.Asset.width, handle.Asset.height);
        }
    }
}
```

把 Sprite、材质等赋给长期存在的组件时，应将句柄保存在业务宿主中，直到组件不再引用该资源再释放，**不能赋值后立刻退出 using**。句柄 `Dispose()` 幂等；释放后 `IsReleased` 为 `true`，再访问 `Asset` 抛出 `ObjectDisposedException`。句柄本身不保证其资源永远有效，Manager 整体关闭也会使旧句柄失效，详见 [ResourceHandle](<Runtime/ResourceHandle.cs>)。

## Prefab 实例：始终对称归还

`GetGameObjectAsync(address, parent, token)` 返回受管理实例：地址有活动池时从池取得，否则创建独立实例。`parent: null` 表示当前活动场景根节点。使用结束统一调用 `Release`，不需要由业务分辨是否来自池。

下面在当前 Unity 同步上下文中展示实例一秒，取消也走归还路径。调用前配置实际的 `Prefabs/Enemy` 地址，并传入业务宿主的生命周期 token；示例本身不接管宿主生命周期。

```csharp
using System.Threading;
using System.Threading.Tasks;
using Core.Resources;
using UnityEngine;

// 演示在异步业务结束时归还实例。
public static class EnemyPreviewExample
{
    // 展示一秒；所有权始终在此方法内，不将实例传给其他持有者。
    public static async Task showForOneSecondAsync(
        Transform parent, CancellationToken token)
    {
        ResourceManager manager = ResourceManager.Instance;
        GameObject instance = await manager.GetGameObjectAsync(
            "Prefabs/Enemy", parent, token);
        try
        {
            await Task.Delay(1000, token);
        }
        finally
        {
            manager.Release(instance);
        }
    }
}
```

`Release` 对不属于当前管理器、空引用或已经归还的实例返回 `false`。非池实例被销毁；池实例通常回到空闲缓存，池已关闭或空闲容量已满时销毁。池回调可能抛出异常，业务应在异步入口统一处理错误；不要在异常后盲目重复获取／归还同一实例。

## 资源托管对象池

已有 Addressables 地址时优先使用 Manager 的池登记，而非自行拼接 Prefab 句柄与独立池。配置类型在 **`Core.Pooling`**：

```csharp
using System.Threading;
using System.Threading.Tasks;
using Core.Pooling;
using Core.Resources;

// 在开始生成敌人前准备一个按地址复用的池。
public static class EnemyPoolSetupExample
{
    // 由单一业务所有者调用一次；不要在每次生成时重复登记。
    public static async Task prepareAsync(CancellationToken token)
    {
        ResourceManager manager = ResourceManager.Instance;
        manager.RegisterGameObjectPool("Prefabs/Enemy",
            new GameObjectPoolOptions(capacity: 20));
        await manager.PrewarmGameObjectPoolAsync("Prefabs/Enemy", 10, token);
    }
}
```

- 登记不立即加载 Prefab；首次获取或预热才加载。预热的 `count` 是**目标空闲数量**，须在 `0..Capacity` 之间。Capacity 是最大空闲数量，不限制同时活动的数量。
- `HasGameObjectPool` 只反映允许获取的活动登记。重复登记同一地址抛出异常，业务应明确由谁登记、谁注销。
- `UnregisterGameObjectPool(address)` 销毁空闲实例，活动实例归还时销毁；等待活动实例及在途加载结束后才释放 Prefab。此期间同地址不能重新登记，`GetGameObjectAsync` 也会拒绝该地址的请求。注销完成后，如果未重新登记，后续获取会创建非池实例。
- `ClearGameObjectPools()` 是对全部池发起上述延迟注销，**不等于所有外部活动实例已立即销毁**。业务应先停止生成，再归还活动实例。
- 预热取消不自动撤销已有登记，业务决定保留还是注销。若创建回调，请遵循[独立池回调与容量约定](<../Pool/README.md>)。

## Single 场景切换与预加载

本模块目前只提供 Single 切换，不是 Additive 多场景管理器。同一 Manager 同时只允许一个场景请求；重叠请求抛出 `InvalidOperationException`，不会自动排队。

- **直接切换**：`await manager.LoadSceneAsync(address, token)` 返回已激活的场景，新场景提交后交接前一个受管理场景的占用。
- **先准备依赖**：`await manager.PreloadSceneAsync(address, token)` 得到 [ScenePreloadHandle](<Runtime/ScenePreloadHandle.cs>)。这是依赖准备，不是已经加载但 `allowSceneActivation=false` 的场景；不会用挂起的场景加载阻塞 Unity 异步队列。
- **显式激活**：`await manager.ActivateSceneAsync(prepared, token)`。句柄只属于创建它的 Manager，只能激活一次；准备好后仍占用场景请求入口，未激活时不应另开场景请求。
- **放弃准备**：`prepared.Dispose()` 取消尚未提交的工作并释放准备占用。已提交激活后再 Dispose 不会卸载已经激活的场景。

```csharp
using System.Threading;
using System.Threading.Tasks;
using Core.Resources;

// 把依赖准备与显式激活分成两个阶段。
public static class SceneTransitionExample
{
    // 此示例准备好后立即激活；实际可在 using 范围内等待业务确认。
    public static async Task switchAsync(string address, CancellationToken token)
    {
        ResourceManager manager = ResourceManager.Instance;
        using (ScenePreloadHandle prepared =
               await manager.PreloadSceneAsync(address, token))
        {
            await manager.ActivateSceneAsync(prepared, token);
        }
    }
}
```

**取消不等于回滚场景。** 取消在底层激活提交前生效；一旦提交，任务可能仍成功完成切换。不要在提交后仅凭 token 已取消就认定旧场景仍在。也不要让仅属于即将卸载场景的脚本无条件把“自己销毁”解释为“全局场景切换失败”。

[SwitchSceneCommand](<Runtime/SwitchSceneCommand.cs>) 可用地址或已准备的句柄构造，交给 [CommandScheduler](<../Common/README.md#commands>)执行。命令成功入队后负责在终态清理准备句柄，调用方不能再并发激活或释放它；如果提交未被接受且不再重试，由调用方释放句柄。它继承普通 `Command`，**不是加权 `LoadCommand`**；需要综合加载进度时参考[加载进度模块](<../Load/README.md>)，不要假设切场景会自动登记权重。

## 主要入口速查

| 入口 | 用途 |
| --- | --- |
| `Instance` / `InitializeAsync(token)` | 获取当前单例，初始化底层资源系统 |
| `GetAssetAsync<T>(address, token)` | 请求一份独立资源占用 |
| `GetGameObjectAsync(address, parent, token)` / `Release(instance)` | 获取／归还实例 |
| `RegisterGameObjectPool` / `HasGameObjectPool` | 登记及查询活动池 |
| `PrewarmGameObjectPoolAsync` / `UnregisterGameObjectPool` / `ClearGameObjectPools` | 预热、注销与全部注销 |
| `LoadSceneAsync` / `PreloadSceneAsync` / `ActivateSceneAsync` | Single 场景直接加载、准备及激活 |
| `Dispose()` | 关闭当前 Manager、清理资源和实例，并使旧占用失效 |

具体重载、参数及异常以 [ResourceManager](<Runtime/ResourceManager.cs>) 和各句柄源码为准；底层加载适配器不是业务 API。

## 失败、取消与最终关闭

- 加载失败以异常传播；取消通常为 `OperationCanceledException`。在业务异步入口区分取消与错误，错误使用 [CoreLog](<../Log/README.md>)记录，不吞异常后继续访问空资源。
- 资源加载取消只取消当前调用方的等待，不中止其他使用者共享的加载；某个调用方不能释放别人的句柄。
- `Dispose()` 是全局所有者的最终关闭操作，不是某个页面／音效用完后的清理捷径。先关闭依赖它的 [UI](<../UI/README.md>)、[音频](<../Audio/README.md>)及业务，再清理剩余实例／句柄，最后关闭 Manager；旧引用不可继续使用。清理异常可能汇总为 `AggregateException`。
- 排错顺序：日志配置与分类 → Addressables 内容及地址／类型 → 调用线程 → 句柄／实例持有者 → 场景并发与取消时机。复现及源码测试流程见[开发说明](<../../Documentation~/Development.md>)。
