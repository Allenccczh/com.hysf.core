using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Singletons;
using Core.Logging;
using Core.Pooling;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Core.Resources
{
    /// <summary>在 Unity 主线程上统一管理资源系统初始化、Single 场景、原始资源、Prefab 实例和对象池所有权。</summary>
    public sealed class ResourceManager : Singleton<ResourceManager>, IDisposable
    {
        /// <summary>执行原始资源加载与释放的内部访问器。</summary>
        private readonly IRawResourceAccess rawResourceAccess;

        /// <summary>按大小写敏感地址和精确类型保存共享加载条目。</summary>
        private readonly Dictionary<ResourceCacheKey, ResourceCacheEntry> entries;

        /// <summary>保存所有已经签发且尚未归还的普通资源占用。</summary>
        private readonly HashSet<TrackedResourceHandleState> handles;

        /// <summary>按 GameObject 托管引用保存 ResourceManager 创建实例的归属。</summary>
        private readonly Dictionary<GameObject, ManagedInstanceRecord> managedInstances;

        /// <summary>按大小写敏感资源地址保存活动或正在延迟注销的池登记。</summary>
        private readonly Dictionary<string, GameObjectPoolRegistration> poolRegistrations;

        /// <summary>保存当前会话唯一共享的底层初始化任务；失败时清空以允许重试。</summary>
        private Task<bool> initializationTask;

        /// <summary>保存当前唯一进行中的 Single 场景请求；为空时允许开始下一次切换。</summary>
        private SceneLoadRequest activeSceneRequest;

        /// <summary>记录管理器当前是否持有一个成功加载场景的所有权。</summary>
        private bool hasManagedScene;

        /// <summary>保存当前受管理场景；仅在 hasManagedScene 为 true 时有效。</summary>
        private Scene managedScene;

        /// <summary>保存当前受管理场景对应的大小写敏感 Addressables 地址。</summary>
        private string managedSceneAddress;

        /// <summary>保存当前受管理场景成功激活时的 Unity 名称，供卸载后的稳定诊断使用。</summary>
        private string managedSceneName;

        /// <summary>记录管理器是否已经关闭并拒绝新请求。</summary>
        private bool isDisposed;

        /// <summary>初始化使用生产 ResourceLoader 的资源管理器。</summary>
        private ResourceManager()
            : this(new ResourceLoaderAccess())
        {
        }

        /// <summary>初始化使用指定原始访问器的资源管理器。</summary>
        /// <param name="rawResourceAccess">原始资源访问器；不允许为 null。</param>
        private ResourceManager(IRawResourceAccess rawResourceAccess)
        {
            this.rawResourceAccess = rawResourceAccess ?? throw new ArgumentNullException(nameof(rawResourceAccess));
            entries = new Dictionary<ResourceCacheKey, ResourceCacheEntry>();
            handles = new HashSet<TrackedResourceHandleState>();
            managedInstances = new Dictionary<GameObject, ManagedInstanceRecord>(ReferenceEqualityComparer<GameObject>.Instance);
            poolRegistrations = new Dictionary<string, GameObjectPoolRegistration>(StringComparer.Ordinal);
            SceneManager.sceneUnloaded += HandleSceneUnloaded;
        }

        /// <summary>取得当前运行会话惰性创建的唯一 ResourceManager 实例。</summary>
        public static ResourceManager Instance => GetOrCreate(() => new ResourceManager());

        /// <summary>取得当前场景所有权计数；Single 模式下只可能为零或一。</summary>
        private int ManagedSceneCount => hasManagedScene ? 1 : 0;

        /// <summary>创建一个不进入全局单例槽的隔离资源管理器，仅供内部测试验证管理语义。</summary>
        /// <param name="rawResourceAccess">测试控制的原始资源访问器；不允许为 null。</param>
        /// <returns>使用指定访问器且由调用方负责释放的独立资源管理器。</returns>
        internal static ResourceManager CreateForTesting(IRawResourceAccess rawResourceAccess)
        {
            return new ResourceManager(rawResourceAccess);
        }

        /// <summary>幂等初始化底层资源系统，并合并全部并发调用方的共享初始化。</summary>
        /// <param name="cancellationToken">只取消当前调用方等待，不取消共享底层初始化。</param>
        /// <returns>底层资源系统成功初始化后的任务。</returns>
        /// <exception cref="ObjectDisposedException">管理器已经关闭时抛出。</exception>
        public async Task InitializeAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureNotDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            Task<bool> sharedTask = initializationTask;
            bool reusedSharedTask = sharedTask != null;
            TaskCompletionSource<bool> sharedCompletion = null;
            if (sharedTask == null)
            {
                sharedCompletion = new TaskCompletionSource<bool>();
                sharedTask = sharedCompletion.Task;
                initializationTask = sharedTask;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] InitializeRequested " +
                    $"shared={(reusedSharedTask ? "true" : "false")} " +
                    $"inFlight={(!sharedTask.IsCompleted ? "true" : "false")} " +
                    $"managedScenes={ManagedSceneCount}.");
            }

            if (sharedCompletion != null)
            {
                _ = CompleteInitializationAsync(sharedTask, sharedCompletion);
            }

            await WaitWithCancellationAsync(sharedTask, cancellationToken);
            EnsureNotDisposed();
        }

        /// <summary>通过内部资源适配器异步切换到一个 Single 场景，并持有唯一场景所有权。</summary>
        /// <param name="address">大小写敏感的 Addressables 场景地址；不能为空或只包含空白。</param>
        /// <param name="cancellationToken">在底层场景激活提交前取消本次切换的标记。</param>
        /// <returns>成功加载并激活的 Unity 场景。</returns>
        /// <exception cref="ArgumentException">地址无效时抛出。</exception>
        /// <exception cref="InvalidOperationException">已有另一个 Single 场景切换进行中时抛出。</exception>
        /// <exception cref="ObjectDisposedException">管理器已经关闭时抛出。</exception>
        public Task<Scene> LoadSceneAsync(
            string address,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return BeginSceneLoad(address, cancellationToken, null);
        }

        /// <summary>准备一个 Single 场景的依赖但不加载或激活场景；就绪后返回必须激活或释放的占用，期间继续独占场景加载入口。</summary>
        /// <param name="address">非空且大小写敏感的场景地址。</param>
        /// <param name="cancellationToken">在激活提交前取消预加载的标记。</param>
        /// <returns>场景依赖已就绪但尚未开始加载场景的占用，由调用方交给切换命令或释放。</returns>
        public async Task<ScenePreloadHandle> PreloadSceneAsync(
            string address,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            var prepared = new ScenePreloadHandle(this, address, cancellationToken);
            try
            {
                prepared.AttachCompletion(BeginSceneLoad(address, prepared.CancellationToken, prepared));
                await prepared.Preparation;
                cancellationToken.ThrowIfCancellationRequested();
                return prepared;
            }
            catch
            {
                prepared.Dispose();
                throw;
            }
        }

        /// <summary>显式激活由本 Manager 预加载的场景；取消仅在底层激活提交前生效。</summary>
        /// <param name="prepared">本 Manager 返回且尚未激活或释放的场景占用，不允许为空。</param>
        /// <param name="cancellationToken">取消本次激活请求的标记。</param>
        /// <returns>已经激活并由本 Manager 接管的场景。</returns>
        /// <exception cref="ArgumentException">占用属于另一个 Manager 时抛出。</exception>
        public async Task<Scene> ActivateSceneAsync(
            ScenePreloadHandle prepared,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (prepared == null)
            {
                throw new ArgumentNullException(nameof(prepared));
            }

            EnsureNotDisposed();
            if (!ReferenceEquals(prepared.Owner, this))
            {
                throw new ArgumentException("The prepared scene belongs to another ResourceManager.", nameof(prepared));
            }

            using (cancellationToken.Register(prepared.Dispose))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return await prepared.Activate();
            }
        }

        /// <summary>登记唯一场景请求，可选地在预加载完成后等待独立激活指令。</summary>
        /// <param name="address">要加载的场景地址。</param>
        /// <param name="cancellationToken">请求生命周期取消标记。</param>
        /// <param name="prepared">预加载占用；为空时保持原有加载后立即激活行为。</param>
        /// <returns>激活及所有权提交完成后的场景任务。</returns>
        private Task<Scene> BeginSceneLoad(
            string address, CancellationToken cancellationToken, ScenePreloadHandle prepared)
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            if (activeSceneRequest != null)
            {
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Warning(
                        LogCategory.Resource,
                        $"[ResourceManager] SceneLoadRejected address='{address}' mode=Single " +
                        $"reason='InFlight' inFlight=true managedScenes={ManagedSceneCount}.");
                }

                throw new InvalidOperationException(
                    "Only one ResourceManager Single scene load may run at a time.");
            }

            SceneLoadRequest request = new SceneLoadRequest(
                address,
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken),
                prepared);
            activeSceneRequest = request;
            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] SceneLoadRequested address='{address}' mode=Single " +
                    $"inFlight=true managedScenes={ManagedSceneCount}.");
            }

            _ = CompleteSceneLoadAsync(request);
            return request.Completion.Task;
        }

        /// <summary>异步取得一个普通资源的独立占用，并按配置记录底层加载和引用计数变化；GameObject Prefab 必须通过实例接口使用。</summary>
        /// <typeparam name="T">资源的 Unity 对象类型，但不能是 GameObject。</typeparam>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <param name="cancellationToken">仅取消当前调用方等待的取消标记，不取消共享底层加载。</param>
        /// <returns>必须由调用方释放的独立资源占用。</returns>
        /// <exception cref="ArgumentException">地址无效时抛出。</exception>
        /// <exception cref="InvalidOperationException">请求 GameObject 类型时抛出。</exception>
        /// <exception cref="ObjectDisposedException">管理器已经关闭时抛出。</exception>
        public async Task<ResourceHandle<T>> GetAssetAsync<T>(
            string address,
            CancellationToken cancellationToken = default(CancellationToken))
            where T : Object
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            if (typeof(T) == typeof(GameObject))
            {
                throw new InvalidOperationException(
                    "GameObject assets are managed through GetGameObjectAsync and Release(GameObject).");
            }

            ResourceHandle<T> handle = await AcquireResourceHandleAsync<T>(address, cancellationToken);
            if (handle.Asset is GameObject)
            {
                handle.Dispose();
                throw new InvalidOperationException(
                    "GameObject assets are managed through GetGameObjectAsync and Release(GameObject).");
            }

            return handle;
        }

        /// <summary>异步创建或从已注册池取得一个受管理的 GameObject 实例，并按配置记录资源或对象池变化。</summary>
        /// <param name="address">Prefab 的大小写敏感资源地址；不能为空或只包含空白。</param>
        /// <param name="parent">实例的新父节点；为 null 时实例位于当前活动场景根部。</param>
        /// <param name="cancellationToken">仅取消当前调用方等待的取消标记，不取消共享底层加载。</param>
        /// <returns>必须通过 Release(GameObject) 归还的活动实例。</returns>
        public async Task<GameObject> GetGameObjectAsync(
            string address,
            Transform parent = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            GameObjectPoolRegistration registration;
            if (poolRegistrations.TryGetValue(address, out registration))
            {
                if (registration.IsShuttingDown)
                {
                    throw new InvalidOperationException(
                        $"GameObject pool '{address}' is still completing its unregister operation.");
                }

                GameObjectPool pool = await EnsurePoolAsync(registration, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                GameObject pooledInstance = null;
                bool reusedInstance = pool.IdleCount > 0;
                try
                {
                    pooledInstance = pool.Acquire(parent);
                    TrackManagedInstance(
                        pooledInstance,
                        new ManagedInstanceRecord(pool, null, registration, address));
                    if (CoreLog.IsEnabled(LogCategory.Pool))
                    {
                        CoreLog.Log(
                            LogCategory.Pool,
                            $"[Pool] Acquire address='{address}' instanceId={pooledInstance.GetInstanceID()} " +
                            $"source={(reusedInstance ? "reused" : "created")} " +
                            $"active={pool.ActiveCount} idle={pool.IdleCount} " +
                            $"total={pool.ActiveCount + pool.IdleCount} " +
                            $"idleCapacity={registration.Options.Capacity} " +
                            $"managedInstances={managedInstances.Count} " +
                            $"registeredPools={poolRegistrations.Count}.");
                    }

                    return pooledInstance;
                }
                catch (Exception exception)
                {
                    if (!ReferenceEquals(pooledInstance, null) && pooledInstance != null)
                    {
                        pool.Release(pooledInstance);
                    }

                    CoreLog.Error(
                        LogCategory.Pool,
                        new InvalidOperationException(
                            $"[Pool] AcquireFailed address='{address}' " +
                            $"active={pool.ActiveCount} idle={pool.IdleCount} " +
                            $"total={pool.ActiveCount + pool.IdleCount} " +
                            $"idleCapacity={registration.Options.Capacity}.\n{exception}"),
                        pooledInstance);
                    throw;
                }
            }

            ResourceHandle<GameObject> prefabHandle =
                await AcquireResourceHandleAsync<GameObject>(address, cancellationToken);
            GameObject instanceObject = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                instanceObject = Object.Instantiate(prefabHandle.Asset, parent, false);
                TrackManagedInstance(
                    instanceObject,
                    new ManagedInstanceRecord(null, prefabHandle, null, address));
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] InstantiateSucceeded address='{address}' " +
                        $"instanceId={instanceObject.GetInstanceID()} pooled=false " +
                        $"managedInstances={managedInstances.Count} " +
                        $"cacheEntries={entries.Count} trackedHandles={handles.Count}.");
                }

                return instanceObject;
            }
            catch (Exception exception)
            {
                DestroyObject(instanceObject);
                prefabHandle.Dispose();
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] InstantiateFailed address='{address}'.\n{exception}"),
                    instanceObject);
                throw;
            }
        }

        /// <summary>归还一个由当前管理器创建的 GameObject 实例，并按配置记录资源引用或对象池归还结果。</summary>
        /// <param name="instanceObject">要归还的实例；允许传入未知或已归还实例。</param>
        /// <returns>实例属于当前管理器并进入归还流程时返回 true，否则返回 false。</returns>
        public bool Release(GameObject instanceObject)
        {
            if (ReferenceEquals(instanceObject, null))
            {
                return false;
            }

            ManagedInstanceRecord record;
            if (!managedInstances.TryGetValue(instanceObject, out record))
            {
                return false;
            }

            managedInstances.Remove(instanceObject);
            UnbindManagedInstance(instanceObject);
            if (record.Pool == null)
            {
                int standaloneInstanceId = instanceObject.GetInstanceID();
                DestroyObject(instanceObject);
                record.PrefabHandle.Dispose();
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] InstanceReleased address='{record.Address}' " +
                        $"instanceId={standaloneInstanceId} pooled=false " +
                        $"managedInstances={managedInstances.Count} " +
                        $"cacheEntries={entries.Count} trackedHandles={handles.Count}.");
                }

                return true;
            }

            string poolAddress = record.Registration.Address;
            int instanceId = instanceObject.GetInstanceID();
            bool cachesReturnedInstance =
                !record.Pool.IsShuttingDown &&
                record.Pool.IdleCount < record.Registration.Options.Capacity;
            try
            {
                bool released = record.Pool.Release(instanceObject);
                if (released && CoreLog.IsEnabled(LogCategory.Pool))
                {
                    CoreLog.Log(
                        LogCategory.Pool,
                        $"[Pool] Return address='{poolAddress}' instanceId={instanceId} " +
                        $"result={(cachesReturnedInstance ? "cached" : "destroyed")} " +
                        $"active={record.Pool.ActiveCount} idle={record.Pool.IdleCount} " +
                        $"total={record.Pool.ActiveCount + record.Pool.IdleCount} " +
                        $"idleCapacity={record.Registration.Options.Capacity} " +
                        $"managedInstances={managedInstances.Count} " +
                        $"registeredPools={poolRegistrations.Count}.");
                }
                else if (!released && CoreLog.IsEnabled(LogCategory.Pool))
                {
                    CoreLog.Warning(
                        LogCategory.Pool,
                        $"[Pool] ReturnRejected address='{poolAddress}' instanceId={instanceId} " +
                        $"active={record.Pool.ActiveCount} idle={record.Pool.IdleCount} " +
                        $"total={record.Pool.ActiveCount + record.Pool.IdleCount} " +
                        $"idleCapacity={record.Registration.Options.Capacity}.");
                }

                return released;
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Pool,
                    new InvalidOperationException(
                        $"[Pool] ReturnFailed address='{poolAddress}' instanceId={instanceId} " +
                        $"active={record.Pool.ActiveCount} idle={record.Pool.IdleCount} " +
                        $"total={record.Pool.ActiveCount + record.Pool.IdleCount} " +
                        $"idleCapacity={record.Registration.Options.Capacity}.\n{exception}"),
                    instanceObject);
                throw;
            }
            finally
            {
                TryFinalizePoolRegistration(record.Registration);
            }
        }

        /// <summary>登记一个按 Prefab 地址复用实例的池但不立即加载 Prefab，并按配置报告池容量。</summary>
        /// <param name="address">Prefab 的大小写敏感资源地址；不能为空或只包含空白。</param>
        /// <param name="options">池容量和回调配置；不允许为 null。</param>
        /// <exception cref="InvalidOperationException">地址已注册或尚在延迟注销时抛出。</exception>
        public void RegisterGameObjectPool(string address, GameObjectPoolOptions options)
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (poolRegistrations.ContainsKey(address))
            {
                throw new InvalidOperationException($"A GameObject pool is already registered for '{address}'.");
            }

            poolRegistrations.Add(address, new GameObjectPoolRegistration(address, options));
            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] Registered address='{address}' idleCapacity={options.Capacity} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }
        }

        /// <summary>判断指定地址当前是否存在允许获取实例的活动池登记。</summary>
        /// <param name="address">要查询的大小写敏感资源地址；不能为空或只包含空白。</param>
        /// <returns>地址存在活动且未开始注销的池登记时返回 true。</returns>
        public bool HasGameObjectPool(string address)
        {
            EnsureAddress(address);
            GameObjectPoolRegistration registration;
            return poolRegistrations.TryGetValue(address, out registration) && !registration.IsShuttingDown;
        }

        /// <summary>异步加载池 Prefab，把空闲实例数量补足到指定目标，并按配置报告预热后的池状态。</summary>
        /// <param name="address">已注册池的大小写敏感资源地址。</param>
        /// <param name="count">目标空闲实例数量；有效范围为零到池容量。</param>
        /// <param name="cancellationToken">仅取消当前调用方等待的取消标记。</param>
        /// <returns>表示预热完成的任务。</returns>
        public async Task PrewarmGameObjectPoolAsync(
            string address,
            int count,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureAddress(address);
            EnsureNotDisposed();
            GameObjectPoolRegistration registration = GetActivePoolRegistration(address);
            if (count < 0 || count > registration.Options.Capacity)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            GameObjectPool pool = await EnsurePoolAsync(registration, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            int idleBefore = pool.IdleCount;
            pool.Prewarm(count, cancellationToken);
            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] PrewarmSucceeded address='{address}' targetIdle={count} " +
                    $"created={pool.IdleCount - idleBefore} active={pool.ActiveCount} " +
                    $"idle={pool.IdleCount} total={pool.ActiveCount + pool.IdleCount} " +
                    $"idleCapacity={registration.Options.Capacity} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }
        }

        /// <summary>注销指定地址的池，销毁空闲实例、等待活动实例归还后释放 Prefab，并报告延迟注销状态。</summary>
        /// <param name="address">要注销的大小写敏感资源地址。</param>
        /// <returns>找到池登记并开始注销时返回 true，否则返回 false。</returns>
        public bool UnregisterGameObjectPool(string address)
        {
            EnsureAddress(address);
            GameObjectPoolRegistration registration;
            if (!poolRegistrations.TryGetValue(address, out registration) || registration.IsShuttingDown)
            {
                return false;
            }

            registration.IsShuttingDown = true;
            int activeBefore = registration.Pool == null ? 0 : registration.Pool.ActiveCount;
            int idleBefore = registration.Pool == null ? 0 : registration.Pool.IdleCount;
            bool loadPending = registration.LoadTask != null && !registration.LoadTask.IsCompleted;
            if (registration.Pool != null)
            {
                registration.Pool.BeginShutdown();
            }

            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] UnregisterStarted address='{address}' active={activeBefore} " +
                    $"destroyedIdle={idleBefore} idleCapacity={registration.Options.Capacity} " +
                    $"deferred={(activeBefore > 0 || loadPending ? "true" : "false")} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }

            TryFinalizePoolRegistration(registration);
            return true;
        }

        /// <summary>开始注销全部对象池，让仍在外部使用的活动实例在归还时销毁，并按配置报告清理数量。</summary>
        public void ClearGameObjectPools()
        {
            List<string> addresses = new List<string>(poolRegistrations.Keys);
            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] ClearStarted registeredPools={poolRegistrations.Count}.");
            }

            for (int index = 0; index < addresses.Count; index++)
            {
                UnregisterGameObjectPool(addresses[index]);
            }

            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] ClearRequested remainingRegistrations={poolRegistrations.Count}.");
            }
        }

        /// <summary>关闭当前管理器，取消场景切换、释放当前场景及全部资源和实例，并使存量 Handle 失效。</summary>
        public void Dispose()
        {
            if (isDisposed)
            {
                return;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] DisposeStarted cacheEntries={entries.Count} " +
                    $"trackedHandles={handles.Count} managedInstances={managedInstances.Count} " +
                    $"registeredPools={poolRegistrations.Count} managedScenes={ManagedSceneCount}.");
            }

            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] DisposeStarted registeredPools={poolRegistrations.Count} " +
                    $"managedInstances={managedInstances.Count}.");
            }

            isDisposed = true;
            List<Exception> failures = null;
            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            try
            {
                activeSceneRequest?.Preparation?.Dispose();
                activeSceneRequest?.Cancellation.Cancel();
            }
            catch (Exception exception)
            {
                AddFailure(ref failures, exception);
            }

            if (hasManagedScene)
            {
                string sceneAddress = managedSceneAddress;
                Scene scene = managedScene;
                string sceneName = managedSceneName;
                ClearManagedScene();
                try
                {
                    rawResourceAccess.ReleaseScene(scene);
                    LogManagedSceneReleased(sceneAddress, sceneName, "Dispose");
                }
                catch (Exception exception)
                {
                    CoreLog.Error(
                        LogCategory.Resource,
                        new InvalidOperationException(
                            $"[ResourceManager] SceneReleaseFailed address='{sceneAddress}' " +
                            $"scene='{sceneName}' reason='Dispose' " +
                            $"inFlight={(activeSceneRequest != null ? "true" : "false")} " +
                            $"managedScenes={ManagedSceneCount}.\n{exception}"));
                    AddFailure(ref failures, exception);
                }
            }

            try
            {
                foreach (GameObjectPoolRegistration registration in
                         new List<GameObjectPoolRegistration>(poolRegistrations.Values))
                {
                    registration.IsShuttingDown = true;
                    try
                    {
                        registration.Pool?.BeginShutdown();
                    }
                    catch (Exception exception)
                    {
                        AddFailure(ref failures, exception);
                    }
                }

                foreach (KeyValuePair<GameObject, ManagedInstanceRecord> pair in
                         new List<KeyValuePair<GameObject, ManagedInstanceRecord>>(managedInstances))
                {
                    managedInstances.Remove(pair.Key);
                    try
                    {
                        UnbindManagedInstance(pair.Key);
                        pair.Value.Pool?.ForgetDestroyedActive(pair.Key);
                        DestroyObject(pair.Key);
                    }
                    catch (Exception exception)
                    {
                        AddFailure(ref failures, exception);
                    }
                }

                managedInstances.Clear();
                poolRegistrations.Clear();

                foreach (TrackedResourceHandleState handle in new List<TrackedResourceHandleState>(handles))
                {
                    handle.IsReleased = true;
                }

                handles.Clear();
                foreach (ResourceCacheEntry entry in new List<ResourceCacheEntry>(entries.Values))
                {
                    int previousReferenceCount = entry.ReferenceCount;
                    entry.ReferenceCount = 0;
                    if (previousReferenceCount > 0 && CoreLog.IsEnabled(LogCategory.Resource))
                    {
                        CoreLog.Log(
                            LogCategory.Resource,
                            $"[ResourceManager] Release address='{entry.Key.Address}' " +
                            $"type='{entry.Key.AssetType.FullName}' " +
                            $"refCount={previousReferenceCount}->0 reason=Dispose " +
                            $"cacheEntries={entries.Count} trackedHandles={handles.Count} " +
                            $"managedInstances={managedInstances.Count} " +
                            $"registeredPools={poolRegistrations.Count}.");
                    }

                    if (entry.Asset == null)
                    {
                        continue;
                    }

                    try
                    {
                        RemoveAndReleaseEntry(entry);
                    }
                    catch (Exception exception)
                    {
                        AddFailure(ref failures, exception);
                    }
                }
            }
            finally
            {
                try
                {
                    GameObjectPool.ResetSharedRoot();
                }
                catch (Exception exception)
                {
                    AddFailure(ref failures, exception);
                }
                finally
                {
                    ClearInstance(this);
                }
            }

            if (failures != null)
            {
                AggregateException aggregateException = new AggregateException(
                    "ResourceManager cleanup reported one or more failures.",
                    failures);
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] DisposeFailed failureCount={failures.Count} " +
                        $"cacheEntries={entries.Count} trackedHandles={handles.Count} " +
                        $"managedInstances={managedInstances.Count} " +
                        $"registeredPools={poolRegistrations.Count} " +
                        $"managedScenes={ManagedSceneCount}.\n{aggregateException}"));
                throw aggregateException;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] DisposeSucceeded cacheEntries={entries.Count} " +
                    $"trackedHandles={handles.Count} managedInstances={managedInstances.Count} " +
                    $"registeredPools={poolRegistrations.Count} managedScenes={ManagedSceneCount}.");
            }

            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] DisposeSucceeded registeredPools={poolRegistrations.Count} " +
                    $"managedInstances={managedInstances.Count}.");
            }
        }

        /// <summary>从 Handle 的幂等释放入口递减一次业务引用，并按配置记录递减后的引用计数。</summary>
        /// <param name="handle">要标记为已释放的 Handle。</param>
        /// <param name="entry">Handle 对应的缓存条目。</param>
        internal void ReleaseHandle(TrackedResourceHandleState handle, ResourceCacheEntry entry)
        {
            if (!handles.Remove(handle))
            {
                handle.IsReleased = true;
                return;
            }

            handle.IsReleased = true;
            int previousReferenceCount = entry.ReferenceCount;
            if (entry.ReferenceCount > 0)
            {
                entry.ReferenceCount--;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                bool evictsEntry =
                    !entry.IsRemoved &&
                    entry.Asset != null &&
                    entry.WaiterCount == 0 &&
                    entry.ReferenceCount == 0;
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] Release address='{entry.Key.Address}' " +
                    $"type='{entry.Key.AssetType.FullName}' " +
                    $"refCount={previousReferenceCount}->{entry.ReferenceCount} " +
                    $"evict={(evictsEntry ? "true" : "false")} " +
                    $"cacheEntries={entries.Count} trackedHandles={handles.Count} " +
                    $"managedInstances={managedInstances.Count} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }

            ReleaseEntryIfUnused(entry);
        }

        /// <summary>处理受管理实例的外部销毁通知，幂等归还其 Prefab 或池活动计数，并按配置报告结果。</summary>
        /// <param name="instanceObject">已经进入销毁流程的受管理 GameObject 托管包装引用。</param>
        internal void NotifyManagedInstanceDestroyed(GameObject instanceObject)
        {
            if (ReferenceEquals(instanceObject, null))
            {
                return;
            }

            ManagedInstanceRecord record;
            if (!managedInstances.TryGetValue(instanceObject, out record))
            {
                return;
            }

            managedInstances.Remove(instanceObject);
            if (record.Pool == null)
            {
                record.PrefabHandle.Dispose();
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] InstanceDestroyedExternally address='{record.Address}' " +
                        $"instanceId={instanceObject.GetInstanceID()} pooled=false " +
                        $"managedInstances={managedInstances.Count} " +
                        $"cacheEntries={entries.Count} trackedHandles={handles.Count}.");
                }

                return;
            }

            bool forgotten = record.Pool.ForgetDestroyedActive(instanceObject);
            if (forgotten && CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] ActiveDestroyed address='{record.Address}' " +
                    $"instanceId={instanceObject.GetInstanceID()} " +
                    $"active={record.Pool.ActiveCount} idle={record.Pool.IdleCount} " +
                    $"total={record.Pool.ActiveCount + record.Pool.IdleCount} " +
                    $"idleCapacity={record.Registration.Options.Capacity} " +
                    $"managedInstances={managedInstances.Count} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }

            TryFinalizePoolRegistration(record.Registration);
        }

        /// <summary>执行一次共享底层初始化，并把成功或失败提交给全部等待调用方。</summary>
        /// <param name="sharedTask">已发布给调用方的确切共享任务。</param>
        /// <param name="completion">接收底层初始化终态的共享任务源。</param>
        /// <returns>表示底层初始化和终态提交完成的观察任务。</returns>
        private async Task CompleteInitializationAsync(
            Task<bool> sharedTask,
            TaskCompletionSource<bool> completion)
        {
            try
            {
                await rawResourceAccess.InitializeAsync();
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] InitializeSucceeded inFlight=false " +
                        $"managedScenes={ManagedSceneCount}.");
                }

                completion.TrySetResult(true);
            }
            catch (Exception exception)
            {
                if (ReferenceEquals(initializationTask, sharedTask))
                {
                    initializationTask = null;
                }

                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] InitializeFailed inFlight=false " +
                        $"managedScenes={ManagedSceneCount}.\n{exception}"));
                completion.TrySetException(exception);
            }
        }

        /// <summary>
        /// 执行一个已登记的 Single 场景切换；底层成功返回表示激活已提交，此后忽略调用方取消并采用场景所有权。
        /// </summary>
        /// <param name="request">已经登记为当前唯一进行中请求的状态。</param>
        /// <returns>表示底层切换及终态提交完成的观察任务。</returns>
        private async Task CompleteSceneLoadAsync(SceneLoadRequest request)
        {
            Scene loadedScene = default(Scene);
            bool receivedLoadedScene = false;
            bool adoptedLoadedScene = false;
            try
            {
                await InitializeAsync(request.Cancellation.Token);
                request.Cancellation.Token.ThrowIfCancellationRequested();
                loadedScene = await rawResourceAccess.LoadSceneAsync(
                    request.Address,
                    request.Cancellation.Token,
                    request.Preparation);
                receivedLoadedScene = true;
                EnsureNotDisposed();
                if (!loadedScene.IsValid() || !loadedScene.isLoaded)
                {
                    throw new InvalidOperationException(
                        $"Raw resource access returned no valid loaded scene for '{request.Address}'.");
                }

                AdoptManagedScene(request.Address, loadedScene);
                adoptedLoadedScene = true;
                ClearActiveSceneRequest(request);
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] SceneLoadSucceeded address='{request.Address}' " +
                        $"scene='{GetSceneName(loadedScene)}' mode=Single inFlight=false " +
                        $"managedScenes={ManagedSceneCount}.");
                }

                request.Completion.TrySetResult(loadedScene);
            }
            catch (OperationCanceledException)
            {
                if (receivedLoadedScene && !adoptedLoadedScene)
                {
                    TryReleaseUnownedScene(request.Address, loadedScene, "CanceledBeforeOwnership");
                }

                ClearActiveSceneRequest(request);
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Warning(
                        LogCategory.Resource,
                        $"[ResourceManager] SceneLoadCanceled address='{request.Address}' " +
                        $"mode=Single inFlight=false managedScenes={ManagedSceneCount}.");
                }

                request.Completion.TrySetCanceled();
            }
            catch (Exception exception)
            {
                if (receivedLoadedScene && !adoptedLoadedScene)
                {
                    TryReleaseUnownedScene(request.Address, loadedScene, "FailedBeforeOwnership");
                }

                ClearActiveSceneRequest(request);
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] SceneLoadFailed address='{request.Address}' " +
                        $"mode=Single inFlight=false managedScenes={ManagedSceneCount}.\n" +
                        exception));
                request.Completion.TrySetException(exception);
            }
        }

        /// <summary>把成功加载场景设为唯一当前所有权，并释放未被 Single 切换事件清理的旧记录。</summary>
        /// <param name="address">新场景对应的大小写敏感 Addressables 地址。</param>
        /// <param name="scene">已经成功激活且有效的新场景。</param>
        private void AdoptManagedScene(string address, Scene scene)
        {
            if (hasManagedScene && !managedScene.Equals(scene))
            {
                string previousAddress = managedSceneAddress;
                Scene previousScene = managedScene;
                string previousSceneName = managedSceneName;
                ClearManagedScene();
                rawResourceAccess.ReleaseScene(previousScene);
                LogManagedSceneReleased(previousAddress, previousSceneName, "Replaced");
            }

            managedSceneAddress = address;
            managedScene = scene;
            managedSceneName = GetSceneName(scene);
            hasManagedScene = true;
        }

        /// <summary>处理当前受管理场景被 Single 切换或外部流程卸载的通知并释放底层句柄记录。</summary>
        /// <param name="scene">Unity 已完成卸载的场景。</param>
        private void HandleSceneUnloaded(Scene scene)
        {
            if (!hasManagedScene || !managedScene.Equals(scene))
            {
                return;
            }

            string address = managedSceneAddress;
            Scene releasedScene = managedScene;
            string releasedSceneName = managedSceneName;
            ClearManagedScene();
            try
            {
                rawResourceAccess.ReleaseScene(releasedScene);
                LogManagedSceneReleased(address, releasedSceneName, "ObservedUnload");
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] SceneReleaseFailed address='{address}' " +
                        $"scene='{releasedSceneName}' reason='ObservedUnload' " +
                        $"inFlight={(activeSceneRequest != null ? "true" : "false")} " +
                        $"managedScenes={ManagedSceneCount}.\n{exception}"));
            }
        }

        /// <summary>释放已经返回但尚未成为 Manager 所有权的场景，不覆盖原始加载终态。</summary>
        /// <param name="address">场景加载使用的大小写敏感地址。</param>
        /// <param name="scene">底层访问器已经返回的场景。</param>
        /// <param name="reason">触发清理的稳定诊断原因。</param>
        private void TryReleaseUnownedScene(string address, Scene scene, string reason)
        {
            try
            {
                rawResourceAccess.ReleaseScene(scene);
                LogManagedSceneReleased(address, GetSceneName(scene), reason);
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] SceneReleaseFailed address='{address}' " +
                        $"scene='{GetSceneName(scene)}' reason='{reason}' " +
                        $"inFlight={(activeSceneRequest != null ? "true" : "false")} " +
                        $"managedScenes={ManagedSceneCount}.\n{exception}"));
            }
        }

        /// <summary>清空当前场景所有权字段，使后续卸载通知保持幂等。</summary>
        private void ClearManagedScene()
        {
            hasManagedScene = false;
            managedScene = default(Scene);
            managedSceneAddress = null;
            managedSceneName = null;
        }

        /// <summary>清除确切进行中请求并释放其取消源；不直接改变请求任务终态。</summary>
        /// <param name="request">要从活动槽移除的确切请求。</param>
        private void ClearActiveSceneRequest(SceneLoadRequest request)
        {
            if (ReferenceEquals(activeSceneRequest, request))
            {
                activeSceneRequest = null;
            }

            request.Cancellation.Dispose();
        }

        /// <summary>按统一字段记录 Manager 已放弃一个场景所有权。</summary>
        /// <param name="address">被释放场景原本对应的 Addressables 地址。</param>
        /// <param name="sceneName">场景成功激活时保存的 Unity 名称。</param>
        /// <param name="reason">释放发生的稳定诊断原因。</param>
        private void LogManagedSceneReleased(string address, string sceneName, string reason)
        {
            if (!CoreLog.IsEnabled(LogCategory.Resource))
            {
                return;
            }

            CoreLog.Log(
                LogCategory.Resource,
                $"[ResourceManager] SceneReleased address='{address}' scene='{sceneName}' " +
                $"reason='{reason}' " +
                $"inFlight={(activeSceneRequest != null ? "true" : "false")} " +
                $"managedScenes={ManagedSceneCount}.");
        }

        /// <summary>在新运行会话开始时清理禁用 Domain Reload 可能保留的静态资源管理状态。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSessionState()
        {
            ResourceManager previousInstance = GetExistingInstance();
            try
            {
                previousInstance?.Dispose();
            }
            finally
            {
                try
                {
                    if (previousInstance != null)
                    {
                        ClearInstance(previousInstance);
                    }
                }
                finally
                {
                    GameObjectPool.ResetSharedRoot();
                }
            }
        }

        /// <summary>取得普通或内部 Prefab 资源的一次独立引用，共享相同键的底层加载，并按配置记录递增后的引用计数。</summary>
        /// <typeparam name="T">资源的 Unity 对象类型。</typeparam>
        /// <param name="address">大小写敏感资源地址。</param>
        /// <param name="cancellationToken">仅取消当前调用方等待的取消标记。</param>
        /// <returns>必须释放的独立资源占用。</returns>
        private async Task<ResourceHandle<T>> AcquireResourceHandleAsync<T>(
            string address,
            CancellationToken cancellationToken)
            where T : Object
        {
            EnsureNotDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            ResourceCacheKey key = new ResourceCacheKey(address, typeof(T));
            ResourceCacheEntry entry;
            bool cacheHit = entries.TryGetValue(key, out entry);
            if (!cacheHit)
            {
                entry = new ResourceCacheEntry(key);
                entry.WaiterCount = 1;
                entries.Add(key, entry);
                entry.LoadTask = CompleteRawLoadAsync<T>(entry, address);
            }
            else
            {
                entry.WaiterCount++;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] Request address='{address}' type='{typeof(T).FullName}' " +
                    $"cacheHit={(cacheHit ? "true" : "false")} waiters={entry.WaiterCount} " +
                    $"cacheEntries={entries.Count} trackedHandles={handles.Count}.");
            }

            try
            {
                Object loadedAsset = await WaitWithCancellationAsync(entry.LoadTask, cancellationToken);
                EnsureNotDisposed();
                cancellationToken.ThrowIfCancellationRequested();
                int previousReferenceCount = entry.ReferenceCount;
                entry.ReferenceCount++;
                ResourceHandle<T> handle = new ResourceHandle<T>(this, entry, (T)loadedAsset);
                handles.Add(handle.State);
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] Retain address='{address}' " +
                        $"type='{typeof(T).FullName}' " +
                        $"refCount={previousReferenceCount}->{entry.ReferenceCount} " +
                        $"cacheHit={(cacheHit ? "true" : "false")} " +
                        $"cacheEntries={entries.Count} trackedHandles={handles.Count} " +
                        $"managedInstances={managedInstances.Count} " +
                        $"registeredPools={poolRegistrations.Count}.");
                }

                return handle;
            }
            finally
            {
                entry.WaiterCount--;
                ReleaseEntryIfUnused(entry);
            }
        }

        /// <summary>执行一次原始加载，把成功或失败状态提交到共享缓存条目，并按配置记录加载结果。</summary>
        /// <typeparam name="T">资源的 Unity 对象类型。</typeparam>
        /// <param name="entry">接收加载结果的缓存条目。</param>
        /// <param name="address">要加载的大小写敏感资源地址。</param>
        /// <returns>表示完成状态提交的共享任务。</returns>
        private async Task<Object> CompleteRawLoadAsync<T>(ResourceCacheEntry entry, string address)
            where T : Object
        {
            try
            {
                T loadedAsset = await rawResourceAccess.LoadAsync<T>(address);
                if (loadedAsset == null)
                {
                    throw new InvalidOperationException(
                        $"Raw resource access returned no '{typeof(T).FullName}' for '{address}'.");
                }

                entry.Asset = loadedAsset;
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceManager] CacheStored address='{address}' " +
                        $"type='{typeof(T).FullName}' cacheEntries={entries.Count} " +
                        $"waiters={entry.WaiterCount}.");
                }

                ReleaseEntryIfUnused(entry);
                return loadedAsset;
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceManager] CacheLoadFailed address='{address}' " +
                        $"type='{typeof(T).FullName}' cacheEntries={entries.Count}.\n" +
                        exception));
                RemoveFailedEntry(entry);
                throw;
            }
        }

        /// <summary>等待共享任务或当前调用方取消，且不把取消传播到底层任务。</summary>
        /// <typeparam name="T">共享任务结果类型。</typeparam>
        /// <param name="sharedTask">不能由当前调用方取消的共享任务。</param>
        /// <param name="cancellationToken">只控制当前等待的取消标记。</param>
        /// <returns>共享任务成功完成时的结果。</returns>
        private static async Task<T> WaitWithCancellationAsync<T>(
            Task<T> sharedTask,
            CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled || sharedTask.IsCompleted)
            {
                return await sharedTask;
            }

            TaskCompletionSource<bool> cancellation = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => cancellation.TrySetResult(true)))
            {
                Task completedTask = await Task.WhenAny(sharedTask, cancellation.Task);
                if (!ReferenceEquals(completedTask, sharedTask))
                {
                    throw new OperationCanceledException(cancellationToken);
                }
            }

            return await sharedTask;
        }

        /// <summary>异步创建池的长期 Prefab 占用和内部实例池，并按配置报告池就绪状态。</summary>
        /// <param name="registration">要完成加载的池登记。</param>
        /// <returns>加载完成并可供使用的内部池。</returns>
        private async Task<GameObjectPool> CreatePoolAsync(GameObjectPoolRegistration registration)
        {
            ResourceHandle<GameObject> prefabHandle = null;
            try
            {
                prefabHandle = await AcquireResourceHandleAsync<GameObject>(
                    registration.Address,
                    CancellationToken.None);
                if (registration.IsShuttingDown || isDisposed)
                {
                    prefabHandle.Dispose();
                    throw new InvalidOperationException(
                        $"GameObject pool '{registration.Address}' was unregistered while loading.");
                }

                registration.PrefabHandle = prefabHandle;
                registration.Pool = new GameObjectPool(prefabHandle.Asset, registration.Options);
                if (CoreLog.IsEnabled(LogCategory.Pool))
                {
                    CoreLog.Log(
                        LogCategory.Pool,
                        $"[Pool] Ready address='{registration.Address}' active=0 idle=0 total=0 " +
                        $"idleCapacity={registration.Options.Capacity} " +
                        $"registeredPools={poolRegistrations.Count}.");
                }

                return registration.Pool;
            }
            catch
            {
                if (registration.PrefabHandle == null)
                {
                    prefabHandle?.Dispose();
                }

                throw;
            }
        }

        /// <summary>取得已创建池或共享等待该登记首次加载。</summary>
        /// <param name="registration">要取得池的活动登记。</param>
        /// <param name="cancellationToken">仅取消当前等待的取消标记。</param>
        /// <returns>可供获取或预热实例的内部池。</returns>
        private async Task<GameObjectPool> EnsurePoolAsync(
            GameObjectPoolRegistration registration,
            CancellationToken cancellationToken)
        {
            if (registration.Pool != null)
            {
                return registration.Pool;
            }

            if (registration.LoadTask == null)
            {
                registration.LoadTask = CreatePoolAsync(registration);
                _ = ObservePoolLoadCompletionAsync(registration, registration.LoadTask);
            }

            return await WaitWithCancellationAsync(registration.LoadTask, cancellationToken);
        }

        /// <summary>观察池共享加载的最终状态，报告加载失败，并确保取消后仍能完成失败重试或延迟注销。</summary>
        /// <param name="registration">共享加载所属池登记。</param>
        /// <param name="loadTask">要观察的确切共享加载任务。</param>
        /// <returns>表示观察和最终清理已经完成的任务。</returns>
        private async Task ObservePoolLoadCompletionAsync(
            GameObjectPoolRegistration registration,
            Task<GameObjectPool> loadTask)
        {
            try
            {
                await loadTask;
            }
            catch (Exception exception)
            {
                if (ReferenceEquals(registration.LoadTask, loadTask))
                {
                    registration.LoadTask = null;
                }

                CoreLog.Error(
                    LogCategory.Pool,
                    new InvalidOperationException(
                        $"[Pool] ReadyFailed address='{registration.Address}' " +
                        $"idleCapacity={registration.Options.Capacity}.\n{exception}"));
            }
            finally
            {
                TryFinalizePoolRegistration(registration);
            }
        }

        /// <summary>取得可继续获取实例的池登记。</summary>
        /// <param name="address">已注册池的大小写敏感地址。</param>
        /// <returns>活动池登记。</returns>
        /// <exception cref="InvalidOperationException">地址未注册或正在注销时抛出。</exception>
        private GameObjectPoolRegistration GetActivePoolRegistration(string address)
        {
            GameObjectPoolRegistration registration;
            if (!poolRegistrations.TryGetValue(address, out registration) || registration.IsShuttingDown)
            {
                throw new InvalidOperationException($"No active GameObject pool is registered for '{address}'.");
            }

            return registration;
        }

        /// <summary>在池完成注销且没有活动实例或进行中加载时释放长期 Prefab 占用，并报告注销完成。</summary>
        /// <param name="registration">可能满足最终释放条件的池登记。</param>
        private void TryFinalizePoolRegistration(GameObjectPoolRegistration registration)
        {
            if (registration == null || !registration.IsShuttingDown)
            {
                return;
            }

            if (registration.LoadTask != null && !registration.LoadTask.IsCompleted)
            {
                return;
            }

            if (registration.Pool != null && registration.Pool.ActiveCount > 0)
            {
                return;
            }

            registration.PrefabHandle?.Dispose();
            registration.PrefabHandle = null;
            poolRegistrations.Remove(registration.Address);
            if (CoreLog.IsEnabled(LogCategory.Pool))
            {
                CoreLog.Log(
                    LogCategory.Pool,
                    $"[Pool] UnregisterCompleted address='{registration.Address}' " +
                    $"active=0 idle=0 total=0 idleCapacity={registration.Options.Capacity} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }
        }

        /// <summary>在共享资源没有等待者和业务占用时从缓存移除并释放原始资源。</summary>
        /// <param name="entry">要检查的缓存条目。</param>
        private void ReleaseEntryIfUnused(ResourceCacheEntry entry)
        {
            if (entry == null || entry.IsRemoved || entry.Asset == null ||
                entry.WaiterCount > 0 || entry.ReferenceCount > 0)
            {
                return;
            }

            RemoveAndReleaseEntry(entry);
        }

        /// <summary>从缓存移除一个成功条目，对称释放一次原始加载，并按配置报告移除后的管理器计数。</summary>
        /// <param name="entry">要移除和释放的成功条目。</param>
        private void RemoveAndReleaseEntry(ResourceCacheEntry entry)
        {
            if (entry.IsRemoved)
            {
                return;
            }

            ResourceCacheEntry current;
            if (entries.TryGetValue(entry.Key, out current) && ReferenceEquals(current, entry))
            {
                entries.Remove(entry.Key);
            }

            entry.IsRemoved = true;
            Object asset = entry.Asset;
            entry.Asset = null;
            rawResourceAccess.Release(asset);
            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceManager] CacheEvicted address='{entry.Key.Address}' " +
                    $"type='{entry.Key.AssetType.FullName}' cacheEntries={entries.Count} " +
                    $"trackedHandles={handles.Count} managedInstances={managedInstances.Count} " +
                    $"registeredPools={poolRegistrations.Count}.");
            }
        }

        /// <summary>移除失败的共享条目，使相同键的后续调用能够重新加载。</summary>
        /// <param name="entry">底层加载已经失败的条目。</param>
        private void RemoveFailedEntry(ResourceCacheEntry entry)
        {
            ResourceCacheEntry current;
            if (entries.TryGetValue(entry.Key, out current) && ReferenceEquals(current, entry))
            {
                entries.Remove(entry.Key);
            }

            entry.IsRemoved = true;
        }

        /// <summary>校验资源地址满足非空且不全为空白的最小要求。</summary>
        /// <param name="address">要校验的资源地址。</param>
        /// <exception cref="ArgumentException">地址为空或只包含空白时抛出。</exception>
        private static void EnsureAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("Resource address cannot be empty.", nameof(address));
            }
        }

        /// <summary>取得可安全写入诊断日志的场景名称，避免读取无效 Scene 的属性。</summary>
        /// <param name="scene">要描述的场景；允许为无效默认值。</param>
        /// <returns>有效场景的 Unity 名称；无效时返回固定占位文本。</returns>
        private static string GetSceneName(Scene scene)
        {
            return scene.IsValid() ? scene.name : "<invalid>";
        }

        /// <summary>登记一个新签出的 GameObject，并绑定用于处理外部销毁的运行时跟踪组件。</summary>
        /// <param name="instanceObject">要登记的活动实例；不允许为 null。</param>
        /// <param name="record">实例对应的 Prefab 或池所有权记录；不允许为 null。</param>
        private void TrackManagedInstance(GameObject instanceObject, ManagedInstanceRecord record)
        {
            managedInstances.Add(instanceObject, record);
            try
            {
                ManagedResourceInstance tracker = instanceObject.GetComponent<ManagedResourceInstance>();
                if (tracker == null)
                {
                    tracker = instanceObject.AddComponent<ManagedResourceInstance>();
                }

                tracker.Bind(this, instanceObject);
            }
            catch
            {
                managedInstances.Remove(instanceObject);
                throw;
            }
        }

        /// <summary>解除实例销毁跟踪，防止 Manager 主动归还、归池或关闭时发生重复回收。</summary>
        /// <param name="instanceObject">要解除跟踪的活动实例；允许为 null 或已销毁对象。</param>
        private static void UnbindManagedInstance(GameObject instanceObject)
        {
            if (ReferenceEquals(instanceObject, null) || instanceObject == null)
            {
                return;
            }

            ManagedResourceInstance tracker = instanceObject.GetComponent<ManagedResourceInstance>();
            tracker?.Unbind();
        }

        /// <summary>惰性创建清理失败集合并追加一个非空异常。</summary>
        /// <param name="failures">接收异常的集合引用；首次调用时允许为 null。</param>
        /// <param name="exception">要追加的清理异常；不允许为 null。</param>
        private static void AddFailure(ref List<Exception> failures, Exception exception)
        {
            if (failures == null)
            {
                failures = new List<Exception>();
            }

            failures.Add(exception);
        }

        /// <summary>确认当前资源管理器仍可接受新业务操作。</summary>
        /// <exception cref="ObjectDisposedException">管理器已经关闭时抛出。</exception>
        private void EnsureNotDisposed()
        {
            if (isDisposed)
            {
                throw new ObjectDisposedException(GetType().FullName);
            }
        }

        /// <summary>按当前运行状态销毁运行时或 EditMode 测试创建的 GameObject。</summary>
        /// <param name="instanceObject">要销毁的实例；允许为 null。</param>
        private static void DestroyObject(Object instanceObject)
        {
            if (ReferenceEquals(instanceObject, null))
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(instanceObject);
            }
            else
            {
                Object.DestroyImmediate(instanceObject);
            }
        }

        /// <summary>保存一次独占 Single 场景切换的地址、取消所有权和对外完成任务。</summary>
        private sealed class SceneLoadRequest
        {
            /// <summary>初始化一个尚未完成的场景切换请求。</summary>
            /// <param name="address">场景对应的大小写敏感 Addressables 地址。</param>
            /// <param name="cancellation">由 Manager 持有并可在 Dispose 时取消的链接取消源。</param>
            /// <param name="preparation">可选的预加载激活门；为空时加载后立即激活。</param>
            public SceneLoadRequest(string address, CancellationTokenSource cancellation, ScenePreloadHandle preparation)
            {
                Address = address;
                Cancellation = cancellation ?? throw new ArgumentNullException(nameof(cancellation));
                Completion = new TaskCompletionSource<Scene>();
                Preparation = preparation;
            }

            /// <summary>取得场景对应的大小写敏感 Addressables 地址。</summary>
            public string Address { get; }

            /// <summary>取得由 Manager 持有的场景切换取消源。</summary>
            public CancellationTokenSource Cancellation { get; }

            /// <summary>取得向业务调用方发布场景切换终态的任务源。</summary>
            public TaskCompletionSource<Scene> Completion { get; }

            /// <summary>取得本请求可选的显式激活控制占用。</summary>
            public ScenePreloadHandle Preparation { get; }
        }
    }

    /// <summary>保存一个受管理 GameObject 实例来自独立 Prefab 引用还是已注册池。</summary>
    internal sealed class ManagedInstanceRecord
    {
        /// <summary>初始化一个实例归属记录。</summary>
        /// <param name="pool">实例所属池；非池实例时为 null。</param>
        /// <param name="prefabHandle">非池实例独占的 Prefab 引用；池实例时为 null。</param>
        /// <param name="registration">实例所属池登记；非池实例时为 null。</param>
        /// <param name="address">创建实例时使用的大小写敏感 Prefab 地址。</param>
        public ManagedInstanceRecord(
            GameObjectPool pool,
            ResourceHandle<GameObject> prefabHandle,
            GameObjectPoolRegistration registration,
            string address)
        {
            Pool = pool;
            PrefabHandle = prefabHandle;
            Registration = registration;
            Address = address;
        }

        /// <summary>取得实例所属内部池；非池实例时为 null。</summary>
        public GameObjectPool Pool { get; }

        /// <summary>取得非池实例独占的 Prefab 引用；池实例时为 null。</summary>
        public ResourceHandle<GameObject> PrefabHandle { get; }

        /// <summary>取得实例所属池登记；非池实例时为 null。</summary>
        public GameObjectPoolRegistration Registration { get; }

        /// <summary>取得创建实例时使用的大小写敏感 Prefab 地址。</summary>
        public string Address { get; }
    }

    /// <summary>保存一个地址池从延迟加载到延迟注销的完整状态。</summary>
    internal sealed class GameObjectPoolRegistration
    {
        /// <summary>初始化一个尚未加载 Prefab 的活动池登记。</summary>
        /// <param name="address">池使用的大小写敏感 Prefab 地址。</param>
        /// <param name="options">池容量和生命周期回调配置。</param>
        public GameObjectPoolRegistration(string address, GameObjectPoolOptions options)
        {
            Address = address;
            Options = options;
        }

        /// <summary>取得池使用的大小写敏感 Prefab 地址。</summary>
        public string Address { get; }

        /// <summary>取得池容量和生命周期回调配置。</summary>
        public GameObjectPoolOptions Options { get; }

        /// <summary>取得或设置首次加载内部池的共享任务。</summary>
        public Task<GameObjectPool> LoadTask { get; set; }

        /// <summary>取得或设置已经创建的内部实例池。</summary>
        public GameObjectPool Pool { get; set; }

        /// <summary>取得或设置池长期持有的一次 Prefab 资源占用。</summary>
        public ResourceHandle<GameObject> PrefabHandle { get; set; }

        /// <summary>取得或设置池是否已经停止获取并等待活动实例归还。</summary>
        public bool IsShuttingDown { get; set; }
    }
}
