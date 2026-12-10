# Pool：Prefab 实例复用

[返回使用导航](<../../README.md>) · [Addressables 托管池](<../Resource/README.md>)

[GameObjectPool](<Runtime/GameObjectPool.cs>) 是在 Unity 主线程使用的独立实例池。命名空间为 **`Core.Pooling`**，程序集为 **`Core.Runtime`**。它借用已持有的 Prefab，不加载资源，也不持有资源句柄。若业务只有 Addressables 地址，请优先使用 ResourceManager 的托管池，让管理器负责 Prefab 生命周期。

## 最小示例

从 Unity 主线程调用下面的方法，并传入 Inspector 已绑定的 Prefab。这里用 `try/finally` 展示归还与关闭；实际跨帧使用时，应由业务对象保存池与实例，直到使用结束。

```csharp
using System.Threading;
using Core.Pooling;
using UnityEngine;

// 演示预热、借用、归还和关闭独立池。
public static class PoolExample
{
    // 使用调用方已持有的 Prefab，不接管它的资源所有权。
    public static void useInstanceOnce(GameObject prefab, Transform parent)
    {
        var pool = new GameObjectPool(prefab, new GameObjectPoolOptions(capacity: 8));
        try
        {
            pool.Prewarm(4, CancellationToken.None);
            GameObject instance = pool.Acquire(parent);
            try
            {
                instance.transform.localPosition = Vector3.zero;
            }
            finally
            {
                pool.Release(instance);
            }
        }
        finally
        {
            pool.BeginShutdown();
        }
    }
}
```

## 入口与所有权

| API | 约定 |
| --- | --- |
| `GameObjectPool(prefab, options)` | 构造未预热的池；调用方保持 Prefab 有效直到池关闭且活动实例归还。 |
| `Prewarm(targetCount, token)` | 将空闲数量补足到目标，不减少已有空闲实例。范围为 `0..Capacity`；可在创建各实例之间取消，已创建项仍留在池中。 |
| `Acquire(parent)` | 优先复用空闲实例，否则创建新实例；设置父节点并激活后再调用 `onAcquire`。`parent` 为 `null` 时放到活动场景根部。 |
| `Release(instance)` | 只归还从本池获取的实例；未知或已归还的实例返回 `false`。`onRelease` 在停用、缓存或销毁前调用。 |
| `BeginShutdown()` | 停止获取与预热并销毁空闲实例；活动实例仍须归还，归还时销毁。可重复调用。 |
| `IdleCount` / `ActiveCount` / `IsShuttingDown` | 查看池的跟踪状态。 |
| `ForgetDestroyedActive(instance)` | 处理活动实例已被外部销毁的补偿路径；只解除跟踪，不调用回调，不能代替正常归还。 |

[GameObjectPoolOptions](<Runtime/GameObjectPoolOptions.cs>) 的 `capacity` 必须为正数，限制的是**最大空闲缓存数量**，不限制同时存在的活动实例数。空闲已满时，后续归还的实例被销毁。预热不会调用 `onAcquire` 或 `onRelease`；Unity 自身的实例化、启用和停用回调仍按组件状态执行。

## 重置状态与关闭

- 复用不会自动重置血量、计时器、事件订阅或业务 Transform。可用 `onAcquire`、`onRelease` 配置业务重置；由于 `onAcquire` 晚于激活，不要让 `OnEnable` 依赖它刚写入的数据。
- `onAcquire` 抛异常时，池销毁该实例并传出异常；`onRelease` 抛异常时，池仍完成缓存或销毁再传出异常。不要因此重复归还或继续使用已归还对象。
- 推荐关闭顺序：停止产生新请求 → `BeginShutdown()` → 归还仍借出的实例 → 确认活动跟踪已清空后再释放 Prefab 的外部占用。不要将池的内部共享根节点当作业务层级或任意销毁。
- 不要混用所有权：从独立池签出的实例交还该池；从 ResourceManager 获取的实例交还 ResourceManager。遇到池相关问题，先核对签出和归还是否成对，再检查回调与[日志配置](<../Log/README.md>)。
