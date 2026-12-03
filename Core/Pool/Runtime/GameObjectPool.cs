using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Core.Pooling
{
    /// <summary>在 Unity 主线程复用已持有的 Prefab 实例；不加载资源或持有 Handle，调用方负责保持 Prefab 有效并关闭池、归还活动实例。</summary>
    public sealed class GameObjectPool
    {
        /// <summary>所有池共享且跨场景保留的空闲实例根节点。</summary>
        private static GameObject poolRoot;

        /// <summary>池用于创建新实例的原始 Prefab。</summary>
        private readonly GameObject prefab;

        /// <summary>池容量和实例回调配置。</summary>
        private readonly GameObjectPoolOptions options;

        /// <summary>按后进先出顺序保存可复用的空闲实例。</summary>
        private readonly Stack<GameObject> idleInstances;

        /// <summary>按引用保存当前已经签出的活动实例。</summary>
        private readonly HashSet<GameObject> activeInstances;

        /// <summary>初始化一个尚未预热、借用原始 Prefab 引用的 GameObject 池。</summary>
        /// <param name="prefab">用于创建实例的原始 Prefab；不允许为 null。</param>
        /// <param name="options">池容量和回调配置；不允许为 null。</param>
        public GameObjectPool(GameObject prefab, GameObjectPoolOptions options)
        {
            this.prefab = prefab ?? throw new ArgumentNullException(nameof(prefab));
            this.options = options ?? throw new ArgumentNullException(nameof(options));
            idleInstances = new Stack<GameObject>();
            activeInstances = new HashSet<GameObject>(GameObjectReferenceComparer.Instance);
        }

        /// <summary>取得当前可直接复用的空闲实例数量。</summary>
        public int IdleCount => idleInstances.Count;

        /// <summary>取得当前已经签出且尚未归还的活动实例数量。</summary>
        public int ActiveCount => activeInstances.Count;

        /// <summary>取得池是否已经进入只接收归还并销毁实例的关闭状态。</summary>
        public bool IsShuttingDown { get; private set; }

        /// <summary>跳过已被外部销毁的空闲项，优先复用有效实例，否则从原始 Prefab 创建。</summary>
        /// <param name="parent">实例的新父节点；为 null 时将实例移入当前活动场景。</param>
        /// <returns>已经完成父节点设置、激活和获取回调的实例。</returns>
        /// <exception cref="InvalidOperationException">池已经开始关闭时抛出。</exception>
        public GameObject Acquire(Transform parent)
        {
            if (IsShuttingDown)
            {
                throw new InvalidOperationException("A shutting-down pool cannot acquire new instances.");
            }

            GameObject instance = null;
            while (idleInstances.Count > 0 && instance == null)
                instance = idleInstances.Pop();
            if (instance == null) instance = Object.Instantiate(prefab);
            activeInstances.Add(instance);

            try
            {
                PlaceForUse(instance, parent);
                instance.SetActive(true);
                options.OnAcquire?.Invoke(instance);
                return instance;
            }
            catch
            {
                activeInstances.Remove(instance);
                DestroyObject(instance);
                throw;
            }
        }

        /// <summary>将当前池的空闲数量补足到指定目标值，不改变活动实例。</summary>
        /// <param name="targetCount">目标空闲数量；有效范围为零到池容量。</param>
        /// <param name="cancellationToken">用于在逐个创建预热实例之间终止当前预热操作的取消标记。</param>
        /// <exception cref="ArgumentOutOfRangeException">目标值超出有效范围时抛出。</exception>
        /// <exception cref="InvalidOperationException">池已经开始关闭时抛出。</exception>
        public void Prewarm(int targetCount, CancellationToken cancellationToken)
        {
            if (targetCount < 0 || targetCount > options.Capacity)
            {
                throw new ArgumentOutOfRangeException(nameof(targetCount));
            }

            if (IsShuttingDown)
            {
                throw new InvalidOperationException("A shutting-down pool cannot be prewarmed.");
            }

            while (idleInstances.Count < targetCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                GameObject instance = Object.Instantiate(prefab);
                instance.SetActive(false);
                MoveToPoolRoot(instance);
                idleInstances.Push(instance);
            }
        }

        /// <summary>归还活动实例并按容量缓存或销毁；已销毁实例仅解除跟踪，不调用实例回调。</summary>
        /// <param name="instance">要归还的实例；必须由当前池签出。</param>
        /// <returns>实例属于当前池并成功进入归还流程时返回 true。</returns>
        public bool Release(GameObject instance)
        {
            if (ReferenceEquals(instance, null) || !activeInstances.Remove(instance))
            {
                return false;
            }

            if (instance == null) return true;

            Exception callbackFailure = null;
            try
            {
                options.OnRelease?.Invoke(instance);
            }
            catch (Exception exception)
            {
                callbackFailure = exception;
            }

            if (IsShuttingDown || idleInstances.Count >= options.Capacity)
            {
                DestroyObject(instance);
            }
            else
            {
                instance.SetActive(false);
                MoveToPoolRoot(instance);
                idleInstances.Push(instance);
            }

            if (callbackFailure != null)
            {
                throw callbackFailure;
            }

            return true;
        }

        /// <summary>开始关闭池并立即销毁全部空闲实例；活动实例将在归还时销毁。</summary>
        public void BeginShutdown()
        {
            if (IsShuttingDown)
            {
                return;
            }

            IsShuttingDown = true;
            while (idleInstances.Count > 0)
            {
                DestroyObject(idleInstances.Pop());
            }
        }

        /// <summary>在实例的销毁回调或外部销毁后解除活动跟踪，不再操作 Unity 对象，也不调用获取或归还回调。</summary>
        /// <param name="instance">正在销毁或已销毁实例的托管包装引用；null 返回 false。</param>
        /// <returns>实例此前由当前池作为活动实例跟踪时返回 true。</returns>
        public bool ForgetDestroyedActive(GameObject instance)
        {
            return !ReferenceEquals(instance, null) && activeInstances.Remove(instance);
        }

        /// <summary>销毁跨场景池根节点并清理静态状态。</summary>
        internal static void ResetSharedRoot()
        {
            GameObject rootToDestroy = poolRoot;
            poolRoot = null;
            if (!ReferenceEquals(rootToDestroy, null))
            {
                DestroyObject(rootToDestroy);
            }
        }

        /// <summary>将实例设置到业务请求的父节点或当前活动场景。</summary>
        /// <param name="instance">要重新放置的实例。</param>
        /// <param name="parent">目标父节点；允许为 null。</param>
        private static void PlaceForUse(GameObject instance, Transform parent)
        {
            instance.transform.SetParent(parent, false);
            if (parent == null)
            {
                Scene activeScene = SceneManager.GetActiveScene();
                if (activeScene.IsValid() && activeScene.isLoaded)
                {
                    SceneManager.MoveGameObjectToScene(instance, activeScene);
                }
            }
        }

        /// <summary>将空闲实例停放到惰性创建的共享根节点下。</summary>
        /// <param name="instance">要停放的空闲实例。</param>
        private static void MoveToPoolRoot(GameObject instance)
        {
            instance.transform.SetParent(GetPoolRoot().transform, false);
        }

        /// <summary>取得空闲实例共享根节点，首次使用时创建。</summary>
        /// <returns>用于保存空闲实例的共享根节点。</returns>
        private static GameObject GetPoolRoot()
        {
            if (poolRoot != null)
            {
                return poolRoot;
            }

            poolRoot = new GameObject("__CoreGameObjectPool");
            poolRoot.SetActive(false);
            if (Application.isPlaying)
            {
                Object.DontDestroyOnLoad(poolRoot);
            }

            return poolRoot;
        }

        /// <summary>按当前运行状态安全销毁运行时或 EditMode 测试对象。</summary>
        /// <param name="instance">要销毁的 Unity 对象；允许为 null。</param>
        private static void DestroyObject(Object instance)
        {
            if (ReferenceEquals(instance, null))
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(instance);
            }
            else
            {
                Object.DestroyImmediate(instance);
            }
        }

        /// <summary>按托管引用比较 GameObject，避免 Unity 销毁语义影响追踪集合。</summary>
        private sealed class GameObjectReferenceComparer : IEqualityComparer<GameObject>
        {
            /// <summary>保存无状态比较器的共享实例。</summary>
            public static readonly GameObjectReferenceComparer Instance = new GameObjectReferenceComparer();

            /// <summary>阻止创建重复的无状态比较器。</summary>
            private GameObjectReferenceComparer()
            {
            }

            /// <summary>判断两个参数是否指向同一个托管包装对象。</summary>
            /// <param name="x">第一个实例；允许为 null。</param>
            /// <param name="y">第二个实例；允许为 null。</param>
            /// <returns>托管引用相同时返回 true。</returns>
            public bool Equals(GameObject x, GameObject y)
            {
                return ReferenceEquals(x, y);
            }

            /// <summary>取得实例的托管引用哈希码。</summary>
            /// <param name="obj">要计算的实例；不允许为 null。</param>
            /// <returns>托管引用哈希码。</returns>
            public int GetHashCode(GameObject obj)
            {
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
            }
        }
    }
}
