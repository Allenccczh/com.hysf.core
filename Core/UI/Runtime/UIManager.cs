using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Events;
using Core.Logging;
using Core.Resources;
using UnityEngine;

namespace Core.UI
{
    /// <summary>在单个场景 Canvas 根节点上统一串行加载、打开、关闭、缓存和查询业务界面。</summary>
    [DisallowMultipleComponent]
    public sealed class UIManager : MonoBehaviour
    {
        /// <summary>保存当前运行会话中可由业务访问的场景 UIManager。</summary>
        private static UIManager instance;

        /// <summary>按 Inspector 中的顺序保存由场景预置并在 Awake 时接管的界面。</summary>
        [SerializeField]
        [Tooltip("按顺序配置由当前 UIManager 在 Awake 时接管并打开的场景预置界面；数组为空时不执行任何操作。")]
        private InitialSceneUIEntry[] initialSceneUIs = Array.Empty<InitialSceneUIEntry>();

        /// <summary>按大小写敏感唯一键保存已接管且尚未驱逐的资源或场景界面记录。</summary>
        private readonly Dictionary<string, UIRecord> records =
            new Dictionary<string, UIRecord>(StringComparer.Ordinal);

        /// <summary>按从底到顶顺序保存当前打开的界面记录。</summary>
        private readonly List<UIRecord> openStack = new List<UIRecord>();

        /// <summary>保存尚未开始或正在执行的严格 FIFO 加载请求。</summary>
        private readonly Queue<OpenRequest> loadQueue = new Queue<OpenRequest>();

        /// <summary>按地址保存唯一的待处理加载请求，用于拒绝相同地址的并发打开。</summary>
        private readonly Dictionary<string, OpenRequest> pendingRequests =
            new Dictionary<string, OpenRequest>(StringComparer.Ordinal);

        /// <summary>按地址保存正在执行关闭准备的操作，用于拒绝冲突操作并支持整体清理。</summary>
        private readonly Dictionary<string, CloseOperation> closingOperations =
            new Dictionary<string, CloseOperation>(StringComparer.Ordinal);

        /// <summary>复用的地址缓冲区，用于在遍历期间安全移除被 Unity 外部销毁的记录。</summary>
        private readonly List<string> staleAddressBuffer = new List<string>();

        /// <summary>在 Manager 销毁时取消其仍持有的异步操作。</summary>
        private readonly CancellationTokenSource lifetimeCancellation =
            new CancellationTokenSource();

        /// <summary>保存本实例独占的同步事件总线。</summary>
        private EventBus eventBus;

        /// <summary>延迟捕获生产环境 ResourceManager，确保加载和归还始终使用同一实例。</summary>
        private ResourceManager capturedResourceManager;

        /// <summary>保存仅供 EditMode 测试替换的实例加载入口；生产环境为 null。</summary>
        private Func<string, Transform, CancellationToken, Task<GameObject>> resourceLoaderOverride;

        /// <summary>保存仅供 EditMode 测试替换的实例归还入口；生产环境为 null。</summary>
        private Func<GameObject, bool> resourceReleaserOverride;

        /// <summary>标识当前正在驱动加载队列的代次；-1 表示当前代次没有驱动器。</summary>
        private int processingGeneration = -1;

        /// <summary>标识加载队列代次；ClearAll 会推进代次以隔离迟到结果。</summary>
        private int queueGeneration;

        /// <summary>记录当前组件是否已进入销毁清理阶段。</summary>
        private bool isDestroyed;

        /// <summary>获取当前场景注册的 UIManager；不存在有效实例时抛出异常。</summary>
        /// <exception cref="InvalidOperationException">当前没有有效 UIManager 时抛出。</exception>
        public static UIManager Instance
        {
            get
            {
                if (instance == null)
                {
                    instance = null;
                    throw new InvalidOperationException(
                        "No active Core.UI.UIManager is registered for the current scene.");
                }

                return instance;
            }
        }

        /// <summary>获取本 Manager 独占的同步 UI 生命周期事件总线。</summary>
        /// <exception cref="InvalidOperationException">组件尚未初始化或已经销毁时抛出。</exception>
        public IEventBus Events
        {
            get
            {
                EnsureOperational();
                return eventBus;
            }
        }

        /// <summary>获取当前打开栈顶界面；没有打开界面时返回 null。</summary>
        public UIBase TopUI
        {
            get
            {
                EnsureOperational();
                CleanupDestroyedRecords();
                return openStack.Count == 0 ? null : openStack[openStack.Count - 1].UI;
            }
        }

        /// <summary>尝试获取当前场景注册且仍有效的 UIManager。</summary>
        /// <param name="manager">成功时接收有效 Manager；失败时为 null。</param>
        /// <returns>存在有效 Manager 时返回 true，否则返回 false。</returns>
        public static bool TryGetInstance(out UIManager manager)
        {
            if (instance == null)
            {
                instance = null;
                manager = null;
                return false;
            }

            manager = instance;
            return true;
        }

        /// <summary>同步接管并打开一个由场景持有生命周期的预置界面。</summary>
        /// <typeparam name="TUI">场景对象根节点上的 UIBase 派生类型。</typeparam>
        /// <param name="key">大小写敏感的界面唯一键；不能为空或只包含空白。</param>
        /// <param name="ui">要交由当前 Manager 控制显隐、栈和生命周期的场景界面。</param>
        /// <returns>成功时返回被接管或重新打开的实例；键、加载或关闭状态冲突时返回 null。</returns>
        /// <exception cref="ArgumentException">键无效，或界面不满足场景根节点合同时抛出。</exception>
        /// <exception cref="ArgumentNullException">界面为真正的 null 时抛出。</exception>
        public TUI OpenSceneUI<TUI>(string key, TUI ui)
            where TUI : UIBase
        {
            return OpenSceneUIInternal(key, ui, null, false);
        }

        /// <summary>同步接管并打开一个场景预置界面，并在打开回调前写入强类型参数。</summary>
        /// <typeparam name="TUI">场景对象根节点上可接收参数的 UIBase 派生类型。</typeparam>
        /// <typeparam name="TParameters">本次打开参数的类型。</typeparam>
        /// <param name="key">大小写敏感的界面唯一键；不能为空或只包含空白。</param>
        /// <param name="ui">要交由当前 Manager 控制显隐、栈和生命周期的场景界面。</param>
        /// <param name="parameters">在 OnOpened 前写入界面的本次参数。</param>
        /// <returns>成功时返回被接管或重新打开的实例；键、加载或关闭状态冲突时返回 null。</returns>
        /// <exception cref="ArgumentException">键无效，或界面不满足场景根节点合同时抛出。</exception>
        /// <exception cref="ArgumentNullException">界面为真正的 null 时抛出。</exception>
        public TUI OpenSceneUI<TUI, TParameters>(
            string key,
            TUI ui,
            TParameters parameters)
            where TUI : UIBase, IUIParameterReceiver<TParameters>
        {
            return OpenSceneUIInternal(
                key,
                ui,
                openedUI => ((IUIParameterReceiver<TParameters>)openedUI)
                    .SetParameters(parameters),
                false);
        }

        /// <summary>按地址打开一个不接收本次参数的界面。</summary>
        /// <typeparam name="TUI">Prefab 根节点上预期的 UIBase 派生类型。</typeparam>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <param name="cache">关闭后是否保留当前实例供后续复用。</param>
        /// <param name="cancellationToken">取消本次尚未提交的打开请求的标记。</param>
        /// <returns>成功时返回打开的界面；同地址正在加载或关闭时返回 null。</returns>
        public Task<TUI> OpenAsync<TUI>(
            string address,
            bool cache = true,
            CancellationToken cancellationToken = default(CancellationToken))
            where TUI : UIBase
        {
            return OpenInternalAsync<TUI>(address, cache, null, cancellationToken);
        }

        /// <summary>按地址打开一个接收强类型本次参数的界面。</summary>
        /// <typeparam name="TUI">Prefab 根节点上预期且能消费参数的 UIBase 派生类型。</typeparam>
        /// <typeparam name="TParameters">本次打开参数的类型。</typeparam>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <param name="parameters">在 OnOpened 前写入界面的本次参数。</param>
        /// <param name="cache">关闭后是否保留当前实例供后续复用。</param>
        /// <param name="cancellationToken">取消本次尚未提交的打开请求的标记。</param>
        /// <returns>成功时返回打开的界面；同地址正在加载或关闭时返回 null。</returns>
        public Task<TUI> OpenAsync<TUI, TParameters>(
            string address,
            TParameters parameters,
            bool cache = true,
            CancellationToken cancellationToken = default(CancellationToken))
            where TUI : UIBase, IUIParameterReceiver<TParameters>
        {
            return OpenInternalAsync<TUI>(
                address,
                cache,
                ui => ((IUIParameterReceiver<TParameters>)ui).SetParameters(parameters),
                cancellationToken);
        }

        /// <summary>按地址关闭当前打开的界面，或取消并等待该地址的加载请求完成清理。</summary>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <param name="destroy">为 true 时驱逐 UIManager 缓存；资源界面同时归还 ResourceManager，场景界面仅停用。</param>
        /// <param name="cancellationToken">取消关闭准备的标记；取消时保持原打开状态。</param>
        /// <returns>找到并完成关闭或加载取消时为 true；没有可关闭目标或存在重复关闭时为 false。</returns>
        public Task<bool> CloseAsync(
            string address,
            bool destroy = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureAddress(address);
            EnsureOperational();
            cancellationToken.ThrowIfCancellationRequested();
            CleanupDestroyedRecords();

            UIRecord record;
            if (records.TryGetValue(address, out record) && record.UI.IsOpen)
            {
                return CloseRecordAsync(record, destroy, cancellationToken);
            }

            OpenRequest request;
            if (pendingRequests.TryGetValue(address, out request))
            {
                return CancelPendingAndWaitAsync(request);
            }

            Warn(address, "CloseRejected", "MissingOrAlreadyClosed");
            return Task.FromResult(false);
        }

        /// <summary>按界面实例关闭当前打开的记录。</summary>
        /// <param name="ui">必须由当前 Manager 持有的界面实例；不允许为真正的 null。</param>
        /// <param name="destroy">为 true 时驱逐 UIManager 缓存；资源界面同时归还 ResourceManager，场景界面仅停用。</param>
        /// <param name="cancellationToken">取消关闭准备的标记；取消时保持原打开状态。</param>
        /// <returns>找到并完成关闭时为 true；实例不受管理、已关闭或正在关闭时为 false。</returns>
        /// <exception cref="ArgumentNullException">传入真正的 null 时抛出。</exception>
        public Task<bool> CloseAsync(
            UIBase ui,
            bool destroy = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (ReferenceEquals(ui, null))
            {
                throw new ArgumentNullException(nameof(ui));
            }

            EnsureOperational();
            cancellationToken.ThrowIfCancellationRequested();
            CleanupDestroyedRecords();

            UIRecord record = FindRecord(ui);
            if (record == null || !record.UI.IsOpen)
            {
                Warn(string.Empty, "CloseRejected", "UnknownOrAlreadyClosedInstance");
                return Task.FromResult(false);
            }

            return CloseRecordAsync(record, destroy, cancellationToken);
        }

        /// <summary>关闭当前打开栈顶界面。</summary>
        /// <param name="destroy">为 true 时驱逐 UIManager 缓存；资源界面同时归还 ResourceManager，场景界面仅停用。</param>
        /// <param name="cancellationToken">取消关闭准备的标记；取消时保持原打开状态。</param>
        /// <returns>存在栈顶并完成关闭时为 true；栈为空或栈顶正在关闭时为 false。</returns>
        public Task<bool> CloseTopAsync(
            bool destroy = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            EnsureOperational();
            cancellationToken.ThrowIfCancellationRequested();
            CleanupDestroyedRecords();
            if (openStack.Count == 0)
            {
                Warn(string.Empty, "CloseTopRejected", "EmptyStack");
                return Task.FromResult(false);
            }

            return CloseRecordAsync(openStack[openStack.Count - 1], destroy, cancellationToken);
        }

        /// <summary>按地址查询当前 Manager 尚未驱逐的界面实例。</summary>
        /// <typeparam name="TUI">期望取得的 UIBase 派生类型。</typeparam>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <returns>记录存在且类型匹配时返回实例，否则返回 null。</returns>
        public TUI GetUI<TUI>(string address)
            where TUI : UIBase
        {
            EnsureAddress(address);
            EnsureOperational();
            CleanupDestroyedRecords();
            UIRecord record;
            return records.TryGetValue(address, out record) ? record.UI as TUI : null;
        }

        /// <summary>判断指定地址的界面是否处于已提交的打开状态。</summary>
        /// <param name="address">大小写敏感的资源地址；不能为空或只包含空白。</param>
        /// <returns>记录存在且已打开时返回 true，否则返回 false。</returns>
        public bool IsOpen(string address)
        {
            EnsureAddress(address);
            EnsureOperational();
            CleanupDestroyedRecords();
            UIRecord record;
            return records.TryGetValue(address, out record) && record.UI.IsOpen;
        }

        /// <summary>取得当前从底到顶的打开栈快照；后续栈变化不会修改该快照。</summary>
        /// <returns>只读语义的 UIBase 数组快照。</returns>
        public IReadOnlyList<UIBase> GetStackSnapshot()
        {
            EnsureOperational();
            CleanupDestroyedRecords();
            UIBase[] snapshot = new UIBase[openStack.Count];
            for (int index = 0; index < openStack.Count; index++)
            {
                snapshot[index] = openStack[index].UI;
            }

            return snapshot;
        }

        /// <summary>取消全部加载与关闭准备，清空栈和缓存，归还资源实例并停用场景实例。</summary>
        public void ClearAll()
        {
            EnsureOperational();
            ClearAllInternal();
        }

        /// <summary>为纯 EditMode 测试替换实例加载和归还入口；不得在存在 UI 请求或记录时调用。</summary>
        /// <param name="loader">接收地址、父节点和取消标记并返回测试实例的加载函数。</param>
        /// <param name="releaser">接收测试实例并报告是否受其管理的归还函数。</param>
        /// <exception cref="ArgumentNullException">任一入口为 null 时抛出。</exception>
        /// <exception cref="InvalidOperationException">已经捕获生产 ResourceManager 或存在 UI 状态时抛出。</exception>
        internal void ConfigureResourceAccessForTesting(
            Func<string, Transform, CancellationToken, Task<GameObject>> loader,
            Func<GameObject, bool> releaser)
        {
            if (loader == null)
            {
                throw new ArgumentNullException(nameof(loader));
            }

            if (releaser == null)
            {
                throw new ArgumentNullException(nameof(releaser));
            }

            EnsureOperational();
            if (capturedResourceManager != null || pendingRequests.Count != 0 || records.Count != 0)
            {
                throw new InvalidOperationException(
                    "UI resource access can only be replaced before the Manager handles any UI.");
            }

            resourceLoaderOverride = loader;
            resourceReleaserOverride = releaser;
        }

        /// <summary>在组件进入场景时注册单例槽、建立事件总线并按配置接管初始场景界面。</summary>
        /// <exception cref="InvalidOperationException">场景中已经存在另一个有效 UIManager 时抛出。</exception>
        private void Awake()
        {
            if (instance != null && !ReferenceEquals(instance, this))
            {
                throw new InvalidOperationException(
                    "Only one Core.UI.UIManager may be active in a scene.");
            }

            instance = this;
            eventBus = new EventBus();
            try
            {
                OpenInitialSceneUIs();
            }
            catch
            {
                ClearAllInternal();
                eventBus.Dispose();
                eventBus = null;
                if (ReferenceEquals(instance, this))
                {
                    instance = null;
                }

                throw;
            }
        }

        /// <summary>在组件销毁时取消异步工作、归还实例、释放事件总线并清除静态槽。</summary>
        private void OnDestroy()
        {
            if (isDestroyed)
            {
                return;
            }

            isDestroyed = true;
            ClearAllInternal();
            lifetimeCancellation.Cancel();
            lifetimeCancellation.Dispose();
            if (eventBus != null)
            {
                eventBus.Dispose();
                eventBus = null;
            }

            if (ReferenceEquals(instance, this))
            {
                instance = null;
            }
        }

        /// <summary>在新运行子系统建立时清除禁用 Domain Reload 可能遗留的静态 Manager 引用。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetSessionState()
        {
            instance = null;
        }

        /// <summary>校验并按 Inspector 顺序接管全部初始场景界面。</summary>
        /// <exception cref="InvalidOperationException">任一配置项无效、重复或打开失败时抛出。</exception>
        private void OpenInitialSceneUIs()
        {
            if (initialSceneUIs == null || initialSceneUIs.Length == 0)
            {
                return;
            }

            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            List<UIBase> sceneInstances = new List<UIBase>(initialSceneUIs.Length);
            for (int index = 0; index < initialSceneUIs.Length; index++)
            {
                InitialSceneUIEntry entry = initialSceneUIs[index];
                if (entry == null)
                {
                    throw new InvalidOperationException(
                        $"Initial scene UI entry at index {index} cannot be null.");
                }

                try
                {
                    ValidateSceneUIContract(entry.Key, entry.UI);
                }
                catch (Exception exception)
                {
                    throw new InvalidOperationException(
                        $"Initial scene UI entry at index {index} is invalid.",
                        exception);
                }

                if (!keys.Add(entry.Key))
                {
                    throw new InvalidOperationException(
                        $"Initial scene UI key '{entry.Key}' is configured more than once.");
                }

                for (int instanceIndex = 0; instanceIndex < sceneInstances.Count; instanceIndex++)
                {
                    if (ReferenceEquals(sceneInstances[instanceIndex], entry.UI))
                    {
                        throw new InvalidOperationException(
                            $"Initial scene UI '{entry.UI.name}' is configured more than once.");
                    }
                }

                sceneInstances.Add(entry.UI);
            }

            for (int index = 0; index < initialSceneUIs.Length; index++)
            {
                InitialSceneUIEntry entry = initialSceneUIs[index];
                OpenSceneUIInternal<UIBase>(entry.Key, entry.UI, null, true);
            }
        }

        /// <summary>执行同步场景界面接管，并与已有记录、加载及关闭状态进行冲突仲裁。</summary>
        /// <typeparam name="TUI">调用方传入的 UIBase 派生类型。</typeparam>
        /// <param name="key">大小写敏感的界面唯一键。</param>
        /// <param name="ui">由场景持有生命周期的界面实例。</param>
        /// <param name="applyParameters">可选的强类型参数写入动作。</param>
        /// <param name="throwOnConflict">冲突时是否按初始场景配置错误抛出异常。</param>
        /// <returns>成功接管或重新打开的实例；普通调用遇到状态冲突时返回 null。</returns>
        private TUI OpenSceneUIInternal<TUI>(
            string key,
            TUI ui,
            Action<UIBase> applyParameters,
            bool throwOnConflict)
            where TUI : UIBase
        {
            ValidateSceneUIContract(key, ui);
            EnsureOperational();
            CleanupDestroyedRecords();

            if (closingOperations.ContainsKey(key))
            {
                return RejectSceneOpen<TUI>(key, "Closing", throwOnConflict);
            }

            if (pendingRequests.ContainsKey(key))
            {
                return RejectSceneOpen<TUI>(key, "Loading", throwOnConflict);
            }

            UIRecord existingRecord;
            if (records.TryGetValue(key, out existingRecord))
            {
                if (!ReferenceEquals(existingRecord.UI, ui))
                {
                    return RejectSceneOpen<TUI>(
                        key,
                        "KeyBoundToDifferentInstance",
                        throwOnConflict);
                }

                try
                {
                    return OpenExisting<TUI>(existingRecord, true, applyParameters);
                }
                catch (Exception exception)
                {
                    LogFailure(key, "OpenSceneExistingFailed", exception);
                    throw;
                }
            }

            UIRecord instanceRecord = FindRecord(ui);
            if (instanceRecord != null)
            {
                return RejectSceneOpen<TUI>(
                    key,
                    $"InstanceBoundToKey:{instanceRecord.Address}",
                    throwOnConflict);
            }

            if (ui.IsOpen)
            {
                throw new InvalidOperationException(
                    $"Scene UI '{ui.name}' is marked open but is not owned by this UIManager.");
            }

            GameObject instanceObject = ui.gameObject;
            Transform instanceTransform = instanceObject.transform;
            Transform previousParent = instanceTransform.parent;
            int previousSiblingIndex = instanceTransform.GetSiblingIndex();
            bool previousActive = instanceObject.activeSelf;
            bool previousOpen = ui.IsOpen;
            UIRecord record = null;
            try
            {
                if (previousParent != transform)
                {
                    instanceTransform.SetParent(transform, false);
                }

                applyParameters?.Invoke(ui);
                instanceObject.SetActive(true);
                instanceTransform.SetAsLastSibling();
                record = new UIRecord(
                    key,
                    true,
                    instanceObject,
                    ui,
                    UIRecordSource.Scene);
                records.Add(key, record);
                openStack.Add(record);
                ui.SetOpenState(true);
                ui.OnOpened();
            }
            catch (Exception exception)
            {
                if (record != null && IsCurrentRecord(record))
                {
                    records.Remove(key);
                }

                if (record != null)
                {
                    openStack.Remove(record);
                }

                if (ui != null)
                {
                    ui.SetOpenState(previousOpen);
                }

                if (instanceObject != null)
                {
                    instanceTransform.SetParent(previousParent, false);
                    instanceTransform.SetSiblingIndex(previousSiblingIndex);
                    instanceObject.SetActive(previousActive);
                }

                LogFailure(key, "OpenSceneFailed", exception);
                throw;
            }

            PublishOpened(record);
            return ui;
        }

        /// <summary>校验场景界面键、引用、挂载边界和唯一根组件合同。</summary>
        /// <param name="key">要验证的大小写敏感界面键。</param>
        /// <param name="ui">要验证的场景界面根组件。</param>
        /// <exception cref="ArgumentException">键无效、引用已销毁或根组件合同不满足时抛出。</exception>
        /// <exception cref="ArgumentNullException">界面为真正的 null 时抛出。</exception>
        private void ValidateSceneUIContract(string key, UIBase ui)
        {
            EnsureAddress(key);
            if (ReferenceEquals(ui, null))
            {
                throw new ArgumentNullException(nameof(ui));
            }

            if (ui == null)
            {
                throw new ArgumentException(
                    "A destroyed UI component cannot be registered as a scene UI.",
                    nameof(ui));
            }

            if (ui.gameObject == gameObject)
            {
                throw new ArgumentException(
                    "A scene UI cannot share the UIManager GameObject.",
                    nameof(ui));
            }

            UIBase[] rootComponents = ui.gameObject.GetComponents<UIBase>();
            if (rootComponents.Length != 1 || !ReferenceEquals(rootComponents[0], ui))
            {
                throw new ArgumentException(
                    "A scene UI root must contain exactly the supplied UIBase component.",
                    nameof(ui));
            }
        }

        /// <summary>按普通调用或初始配置语义处理场景界面接管冲突。</summary>
        /// <typeparam name="TUI">调用方期望的 UIBase 派生类型。</typeparam>
        /// <param name="key">发生冲突的界面键。</param>
        /// <param name="reason">稳定的冲突原因。</param>
        /// <param name="throwOnConflict">是否把冲突升级为配置异常。</param>
        /// <returns>普通冲突路径恒为 null。</returns>
        /// <exception cref="InvalidOperationException">配置路径发生冲突时抛出。</exception>
        private TUI RejectSceneOpen<TUI>(
            string key,
            string reason,
            bool throwOnConflict)
            where TUI : UIBase
        {
            if (throwOnConflict)
            {
                throw new InvalidOperationException(
                    $"Initial scene UI key '{key}' cannot be opened because '{reason}'.");
            }

            Warn(key, "OpenSceneRejected", reason);
            return null;
        }

        /// <summary>执行通用打开入口，并在当前记录、冲突或新加载三种路径间分派。</summary>
        /// <typeparam name="TUI">Prefab 根节点上预期的 UIBase 派生类型。</typeparam>
        /// <param name="address">大小写敏感的资源地址。</param>
        /// <param name="cache">本次打开提交后使用的缓存策略。</param>
        /// <param name="applyParameters">可选的强类型参数写入动作；无参打开时为 null。</param>
        /// <param name="cancellationToken">取消尚未提交打开请求的标记。</param>
        /// <returns>成功打开的界面、冲突时的 null，或保留根因的失败任务。</returns>
        private Task<TUI> OpenInternalAsync<TUI>(
            string address,
            bool cache,
            Action<UIBase> applyParameters,
            CancellationToken cancellationToken)
            where TUI : UIBase
        {
            EnsureAddress(address);
            EnsureOperational();
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled<TUI>(cancellationToken);
            }

            CleanupDestroyedRecords();
            if (closingOperations.ContainsKey(address))
            {
                Warn(address, "OpenRejected", "Closing");
                return Task.FromResult<TUI>(null);
            }

            if (pendingRequests.ContainsKey(address))
            {
                Warn(address, "OpenRejected", "Loading");
                return Task.FromResult<TUI>(null);
            }

            UIRecord existingRecord;
            if (records.TryGetValue(address, out existingRecord))
            {
                try
                {
                    return Task.FromResult(OpenExisting<TUI>(
                        existingRecord,
                        cache,
                        applyParameters));
                }
                catch (Exception exception)
                {
                    LogFailure(address, "OpenExistingFailed", exception);
                    return Task.FromException<TUI>(exception);
                }
            }

            OpenRequest request = new OpenRequest(
                address,
                typeof(TUI),
                cache,
                applyParameters,
                cancellationToken,
                lifetimeCancellation.Token,
                queueGeneration);
            pendingRequests.Add(address, request);
            loadQueue.Enqueue(request);
            StartQueueProcessorIfNeeded();
            return AwaitTypedResultAsync<TUI>(request.Completion.Task);
        }

        /// <summary>等待非泛型请求完成并保持原始异常或取消语义转换为请求的界面类型。</summary>
        /// <typeparam name="TUI">调用方期望的 UIBase 派生类型。</typeparam>
        /// <param name="task">内部非泛型 UI 完成任务。</param>
        /// <returns>转换为请求类型的界面任务。</returns>
        private static async Task<TUI> AwaitTypedResultAsync<TUI>(Task<UIBase> task)
            where TUI : UIBase
        {
            UIBase ui = await task;
            return (TUI)ui;
        }

        /// <summary>复用现有活动或缓存记录，并在生命周期成功时将其移动到栈顶。</summary>
        /// <typeparam name="TUI">调用方预期的 UIBase 派生类型。</typeparam>
        /// <param name="record">当前地址已有的实例记录。</param>
        /// <param name="cache">本次打开提交后使用的缓存策略。</param>
        /// <param name="applyParameters">可选的强类型参数写入动作。</param>
        /// <returns>重新打开并置顶的同一个界面实例。</returns>
        /// <exception cref="InvalidOperationException">实例类型与请求类型不匹配时抛出。</exception>
        private TUI OpenExisting<TUI>(
            UIRecord record,
            bool cache,
            Action<UIBase> applyParameters)
            where TUI : UIBase
        {
            TUI typedUI = record.UI as TUI;
            if (typedUI == null)
            {
                throw new InvalidOperationException(
                    $"UI address '{record.Address}' is already bound to " +
                    $"'{record.UI.GetType().FullName}', not '{typeof(TUI).FullName}'.");
            }

            bool previousOpen = record.UI.IsOpen;
            bool previousActive = record.Instance.activeSelf;
            bool previousCache = record.Cache;
            int previousStackIndex = openStack.IndexOf(record);
            int previousSiblingIndex = record.Instance.transform.GetSiblingIndex();
            try
            {
                applyParameters?.Invoke(record.UI);
                record.Cache = cache;
                record.Instance.SetActive(true);
                record.Instance.transform.SetAsLastSibling();
                openStack.Remove(record);
                openStack.Add(record);
                record.UI.SetOpenState(true);
                record.UI.OnOpened();
            }
            catch
            {
                record.Cache = previousCache;
                record.UI.SetOpenState(previousOpen);
                openStack.Remove(record);
                if (previousStackIndex >= 0)
                {
                    openStack.Insert(Math.Min(previousStackIndex, openStack.Count), record);
                }

                if (record.Instance != null)
                {
                    record.Instance.SetActive(previousActive);
                    record.Instance.transform.SetSiblingIndex(previousSiblingIndex);
                }

                throw;
            }

            PublishOpened(record);
            return typedUI;
        }

        /// <summary>在当前队列代次尚无驱动器时启动唯一的 FIFO 加载循环。</summary>
        private void StartQueueProcessorIfNeeded()
        {
            int generation = queueGeneration;
            if (processingGeneration == generation)
            {
                return;
            }

            processingGeneration = generation;
            _ = ProcessLoadQueueAsync(generation);
        }

        /// <summary>按入队顺序逐个完成指定代次的 UI 加载，单个失败不会阻断后续请求。</summary>
        /// <param name="generation">本加载循环负责的队列代次。</param>
        /// <returns>本代次队列耗尽或被整体清理时完成的任务。</returns>
        private async Task ProcessLoadQueueAsync(int generation)
        {
            try
            {
                while (generation == queueGeneration && loadQueue.Count > 0)
                {
                    OpenRequest request = loadQueue.Dequeue();
                    if (request.CleanupCompletion.Task.IsCompleted)
                    {
                        continue;
                    }

                    if (request.Cancellation.IsCancellationRequested)
                    {
                        CompleteCanceledRequestWithoutLoad(request);
                        continue;
                    }

                    await ProcessLoadRequestAsync(request);
                }
            }
            catch (Exception exception)
            {
                LogFailure(string.Empty, "QueueProcessorFailed", exception);
            }
            finally
            {
                if (processingGeneration == generation)
                {
                    processingGeneration = -1;
                }

                if (!isDestroyed && generation == queueGeneration && loadQueue.Count > 0)
                {
                    StartQueueProcessorIfNeeded();
                }
            }
        }

        /// <summary>加载、校验并提交一个请求，且在取消、失败和迟到结果路径集中归还实例。</summary>
        /// <param name="request">当前已从 FIFO 队列取出的请求。</param>
        /// <returns>请求实例所有权完成提交或清理时结束的任务。</returns>
        private async Task ProcessLoadRequestAsync(OpenRequest request)
        {
            request.HasStarted = true;
            try
            {
                GameObject loadedInstance = await LoadResourceAsync(
                    request.Address,
                    transform,
                    request.Cancellation.Token);
                request.LoadedInstance = loadedInstance;

                if (!IsCurrentRequest(request) || request.Cancellation.IsCancellationRequested)
                {
                    ReleaseRequestInstance(request);
                    request.Completion.TrySetCanceled();
                    return;
                }

                UIBase ui = ValidateLoadedInstance(request, loadedInstance);
                request.ApplyParameters?.Invoke(ui);

                UIRecord record = new UIRecord(
                    request.Address,
                    request.Cache,
                    loadedInstance,
                    ui,
                    UIRecordSource.Resource);
                request.Record = record;
                request.OwnershipTransferred = true;
                loadedInstance.SetActive(true);
                loadedInstance.transform.SetAsLastSibling();
                records.Add(request.Address, record);
                openStack.Add(record);
                ui.SetOpenState(true);

                try
                {
                    ui.OnOpened();
                }
                catch
                {
                    RollbackLoadedRecord(request, record);
                    throw;
                }

                if (!IsCurrentRequest(request) || request.Cancellation.IsCancellationRequested ||
                    !IsCurrentRecord(record))
                {
                    RollbackLoadedRecord(request, record);
                    request.Completion.TrySetCanceled();
                    return;
                }

                RemovePendingRequestIfCurrent(request);
                PublishOpened(record);
                request.Completion.TrySetResult(ui);
            }
            catch (OperationCanceledException)
            {
                ReleaseRequestOwnership(request);
                request.Completion.TrySetCanceled();
            }
            catch (Exception exception)
            {
                ReleaseRequestOwnership(request);
                if (!request.Cancellation.IsCancellationRequested)
                {
                    LogFailure(request.Address, "OpenFailed", exception);
                    request.Completion.TrySetException(exception);
                }
                else
                {
                    request.Completion.TrySetCanceled();
                }
            }
            finally
            {
                RemovePendingRequestIfCurrent(request);
                request.DisposeCancellation();
                request.CleanupCompletion.TrySetResult(true);
            }
        }

        /// <summary>校验加载结果必须是带有唯一根 UIBase 且类型匹配的有效实例。</summary>
        /// <param name="request">声明预期根组件类型的打开请求。</param>
        /// <param name="loadedInstance">资源入口返回的实例；允许为 null 并产生校验失败。</param>
        /// <returns>唯一且类型匹配的根 UIBase。</returns>
        /// <exception cref="InvalidOperationException">实例为空、根组件数量不为一或类型不匹配时抛出。</exception>
        private static UIBase ValidateLoadedInstance(OpenRequest request, GameObject loadedInstance)
        {
            if (loadedInstance == null)
            {
                throw new InvalidOperationException(
                    $"UI address '{request.Address}' returned no valid GameObject instance.");
            }

            UIBase[] rootComponents = loadedInstance.GetComponents<UIBase>();
            if (rootComponents.Length != 1)
            {
                throw new InvalidOperationException(
                    $"UI address '{request.Address}' must contain exactly one UIBase on its root, " +
                    $"but found {rootComponents.Length}.");
            }

            UIBase ui = rootComponents[0];
            if (!request.RequestedType.IsInstanceOfType(ui))
            {
                throw new InvalidOperationException(
                    $"UI address '{request.Address}' contains '{ui.GetType().FullName}', " +
                    $"not requested '{request.RequestedType.FullName}'.");
            }

            return ui;
        }

        /// <summary>关闭一个确定存在的活动记录，并保护关闭准备失败时的原状态。</summary>
        /// <param name="record">要关闭的当前记录。</param>
        /// <param name="destroy">是否驱逐缓存；资源界面同时归还 ResourceManager，场景界面仅停用。</param>
        /// <param name="cancellationToken">取消关闭准备的调用方标记。</param>
        /// <returns>成功提交关闭时为 true；重复或被整体清理取代时为 false。</returns>
        private async Task<bool> CloseRecordAsync(
            UIRecord record,
            bool destroy,
            CancellationToken cancellationToken)
        {
            if (closingOperations.ContainsKey(record.Address))
            {
                Warn(record.Address, "CloseRejected", "Closing");
                return false;
            }

            CloseOperation operation = new CloseOperation(
                record,
                cancellationToken,
                lifetimeCancellation.Token);
            closingOperations.Add(record.Address, operation);
            try
            {
                await record.UI.OnClosingAsync(operation.Cancellation.Token);
                operation.Cancellation.Token.ThrowIfCancellationRequested();
                if (!IsCurrentCloseOperation(operation) || !IsCurrentRecord(record))
                {
                    return false;
                }

                openStack.Remove(record);
                record.UI.SetOpenState(false);
                bool evict = destroy || !record.Cache;
                if (evict)
                {
                    records.Remove(record.Address);
                }

                if ((!evict || record.Source == UIRecordSource.Scene) && record.Instance != null)
                {
                    record.Instance.SetActive(false);
                }

                InvokeClosed(record);
                PublishClosed(record, evict);
                if (evict)
                {
                    ReleaseRecord(record);
                }

                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogFailure(record.Address, "CloseFailed", exception);
                throw;
            }
            finally
            {
                CloseOperation current;
                if (closingOperations.TryGetValue(record.Address, out current) &&
                    ReferenceEquals(current, operation))
                {
                    closingOperations.Remove(record.Address);
                }

                operation.Dispose();
            }
        }

        /// <summary>取消指定加载请求，并等待活动加载的迟到结果完成归还。</summary>
        /// <param name="request">要取消的排队或活动请求。</param>
        /// <returns>请求完成清理后恒为 true。</returns>
        private async Task<bool> CancelPendingAndWaitAsync(OpenRequest request)
        {
            request.Cancel();
            request.Completion.TrySetCanceled();
            if (!request.HasStarted)
            {
                RemovePendingRequestIfCurrent(request);
                request.DisposeCancellation();
                request.CleanupCompletion.TrySetResult(true);
            }

            await request.CleanupCompletion.Task;
            return true;
        }

        /// <summary>整体取消全部异步请求，清空已提交状态，归还资源实例并停用场景实例。</summary>
        private void ClearAllInternal()
        {
            queueGeneration++;
            processingGeneration = -1;
            loadQueue.Clear();

            OpenRequest[] requests = new OpenRequest[pendingRequests.Count];
            pendingRequests.Values.CopyTo(requests, 0);
            pendingRequests.Clear();
            for (int index = 0; index < requests.Length; index++)
            {
                OpenRequest request = requests[index];
                request.Cancel();
                request.Completion.TrySetCanceled();
                if (!request.HasStarted)
                {
                    request.DisposeCancellation();
                    request.CleanupCompletion.TrySetResult(true);
                }
            }

            CloseOperation[] closeOperations = new CloseOperation[closingOperations.Count];
            closingOperations.Values.CopyTo(closeOperations, 0);
            closingOperations.Clear();
            for (int index = 0; index < closeOperations.Length; index++)
            {
                closeOperations[index].Cancel();
            }

            UIRecord[] existingRecords = new UIRecord[records.Count];
            records.Values.CopyTo(existingRecords, 0);
            records.Clear();
            openStack.Clear();
            for (int index = 0; index < existingRecords.Length; index++)
            {
                UIRecord record = existingRecords[index];
                if (record.UI != null)
                {
                    record.UI.SetOpenState(false);
                    InvokeClosed(record);
                }

                if (record.Source == UIRecordSource.Scene && record.Instance != null)
                {
                    record.Instance.SetActive(false);
                }

                PublishClosed(record, true);
                ReleaseRecord(record);
            }
        }

        /// <summary>清理被外部销毁的根实例或 UI 组件，并仅归还仍存活的资源来源根对象。</summary>
        private void CleanupDestroyedRecords()
        {
            staleAddressBuffer.Clear();
            foreach (KeyValuePair<string, UIRecord> pair in records)
            {
                if (pair.Value.Instance == null || pair.Value.UI == null)
                {
                    staleAddressBuffer.Add(pair.Key);
                }
            }

            for (int index = 0; index < staleAddressBuffer.Count; index++)
            {
                string address = staleAddressBuffer[index];
                UIRecord record;
                if (!records.TryGetValue(address, out record))
                {
                    continue;
                }

                bool instanceDestroyed = record.Instance == null;
                bool uiDestroyed = record.UI == null;
                CloseOperation operation;
                if (closingOperations.TryGetValue(address, out operation) &&
                    ReferenceEquals(operation.Record, record))
                {
                    closingOperations.Remove(address);
                    operation.Cancel();
                }

                records.Remove(address);
                openStack.Remove(record);
                if (!instanceDestroyed && uiDestroyed)
                {
                    if (record.Source == UIRecordSource.Scene)
                    {
                        record.Instance.SetActive(false);
                    }

                    ReleaseRecord(record);
                }
            }

            staleAddressBuffer.Clear();
        }

        /// <summary>查找由当前 Manager 持有且与给定组件具有相同托管身份的记录。</summary>
        /// <param name="ui">要按引用身份查找的 UIBase。</param>
        /// <returns>找到时返回记录，否则返回 null。</returns>
        private UIRecord FindRecord(UIBase ui)
        {
            foreach (UIRecord record in records.Values)
            {
                if (ReferenceEquals(record.UI, ui))
                {
                    return record;
                }
            }

            return null;
        }

        /// <summary>判断请求仍属于当前队列代次且仍是对应地址的唯一请求。</summary>
        /// <param name="request">要验证身份的请求。</param>
        /// <returns>请求仍有效时返回 true，否则返回 false。</returns>
        private bool IsCurrentRequest(OpenRequest request)
        {
            OpenRequest current;
            return !isDestroyed && request.Generation == queueGeneration &&
                pendingRequests.TryGetValue(request.Address, out current) &&
                ReferenceEquals(current, request);
        }

        /// <summary>判断记录仍是其地址当前由 Manager 持有的记录。</summary>
        /// <param name="record">要验证身份的记录。</param>
        /// <returns>记录仍有效且身份相同时返回 true，否则返回 false。</returns>
        private bool IsCurrentRecord(UIRecord record)
        {
            UIRecord current;
            return records.TryGetValue(record.Address, out current) &&
                ReferenceEquals(current, record);
        }

        /// <summary>判断关闭操作仍是对应地址的当前操作。</summary>
        /// <param name="operation">要验证身份的关闭操作。</param>
        /// <returns>操作仍有效且身份相同时返回 true，否则返回 false。</returns>
        private bool IsCurrentCloseOperation(CloseOperation operation)
        {
            CloseOperation current;
            return closingOperations.TryGetValue(operation.Record.Address, out current) &&
                ReferenceEquals(current, operation);
        }

        /// <summary>在请求仍占据对应地址时移除其待处理索引。</summary>
        /// <param name="request">要按身份移除的请求。</param>
        private void RemovePendingRequestIfCurrent(OpenRequest request)
        {
            OpenRequest current;
            if (pendingRequests.TryGetValue(request.Address, out current) &&
                ReferenceEquals(current, request))
            {
                pendingRequests.Remove(request.Address);
            }
        }

        /// <summary>完成尚未开始加载的取消请求并释放其取消资源。</summary>
        /// <param name="request">已取消且尚未调用加载入口的请求。</param>
        private void CompleteCanceledRequestWithoutLoad(OpenRequest request)
        {
            RemovePendingRequestIfCurrent(request);
            request.Completion.TrySetCanceled();
            request.DisposeCancellation();
            request.CleanupCompletion.TrySetResult(true);
        }

        /// <summary>回滚尚在当前映射中的新加载记录，并归还其资源所有权。</summary>
        /// <param name="request">创建该记录的加载请求。</param>
        /// <param name="record">要回滚的记录。</param>
        private void RollbackLoadedRecord(OpenRequest request, UIRecord record)
        {
            if (IsCurrentRecord(record))
            {
                records.Remove(record.Address);
                openStack.Remove(record);
                if (record.UI != null)
                {
                    record.UI.SetOpenState(false);
                }
            }

            ReleaseRecord(record);
            request.OwnershipTransferred = true;
        }

        /// <summary>根据请求当前的所有权阶段，集中归还尚未提交或已建档的实例。</summary>
        /// <param name="request">可能持有加载结果或 UI 记录的请求。</param>
        private void ReleaseRequestOwnership(OpenRequest request)
        {
            if (request.OwnershipTransferred)
            {
                if (request.Record != null)
                {
                    RollbackLoadedRecord(request, request.Record);
                }

                return;
            }

            ReleaseRequestInstance(request);
        }

        /// <summary>至多一次归还仍由加载请求直接持有的迟到或无效实例。</summary>
        /// <param name="request">直接持有加载结果的请求。</param>
        private void ReleaseRequestInstance(OpenRequest request)
        {
            if (request.InstanceReleased || request.OwnershipTransferred)
            {
                return;
            }

            request.InstanceReleased = true;
            GameObject loadedInstance = request.LoadedInstance;
            if (loadedInstance != null)
            {
                TryRelease(loadedInstance, request.Address);
            }
        }

        /// <summary>至多一次归还由正式资源记录持有且仍有效的实例；场景记录不进入资源归还入口。</summary>
        /// <param name="record">要驱逐并按来源清理所有权的 UI 记录。</param>
        private void ReleaseRecord(UIRecord record)
        {
            if (record.Source != UIRecordSource.Resource || record.Released)
            {
                return;
            }

            record.Released = true;
            if (record.Instance != null)
            {
                TryRelease(record.Instance, record.Address);
            }
        }

        /// <summary>调用资源归还入口并记录异常；返回 false 仅表示资源入口已自行判定无需处理。</summary>
        /// <param name="instanceObject">要归还的仍有效 GameObject。</param>
        /// <param name="address">用于诊断的资源地址。</param>
        private void TryRelease(GameObject instanceObject, string address)
        {
            try
            {
                ReleaseResource(instanceObject);
            }
            catch (Exception exception)
            {
                LogFailure(address, "ReleaseFailed", exception);
            }
        }

        /// <summary>调用 UI 关闭收尾并隔离其异常，保证已提交的关闭状态不被回滚。</summary>
        /// <param name="record">已经提交为关闭的记录。</param>
        private void InvokeClosed(UIRecord record)
        {
            if (record.UI == null)
            {
                return;
            }

            try
            {
                record.UI.OnClosed();
            }
            catch (Exception exception)
            {
                LogFailure(record.Address, "OnClosedFailed", exception);
            }
        }

        /// <summary>在打开状态已提交后发布事件，并隔离同步订阅者异常。</summary>
        /// <param name="record">已经完成打开回调的记录。</param>
        private void PublishOpened(UIRecord record)
        {
            if (eventBus == null)
            {
                return;
            }

            try
            {
                eventBus.Publish(new UIOpenedEvent(record.Address, record.UI));
            }
            catch (Exception exception)
            {
                LogFailure(record.Address, "OpenedEventFailed", exception);
            }
        }

        /// <summary>在关闭状态已提交后发布事件，并隔离同步订阅者异常。</summary>
        /// <param name="record">已经完成关闭提交的记录。</param>
        /// <param name="destroyed">是否已驱逐缓存；资源来源同时请求归还 ResourceManager。</param>
        private void PublishClosed(UIRecord record, bool destroyed)
        {
            if (eventBus == null)
            {
                return;
            }

            try
            {
                eventBus.Publish(new UIClosedEvent(record.Address, record.UI, destroyed));
            }
            catch (Exception exception)
            {
                LogFailure(record.Address, "ClosedEventFailed", exception);
            }
        }

        /// <summary>通过测试替身或延迟捕获的生产 ResourceManager 创建 UI 实例。</summary>
        /// <param name="address">大小写敏感的资源地址。</param>
        /// <param name="parent">实例应挂载到的 Manager 根 Transform。</param>
        /// <param name="cancellationToken">取消本次加载等待的标记。</param>
        /// <returns>由对应资源入口创建且必须归还的 GameObject。</returns>
        private Task<GameObject> LoadResourceAsync(
            string address,
            Transform parent,
            CancellationToken cancellationToken)
        {
            if (resourceLoaderOverride != null)
            {
                return resourceLoaderOverride(address, parent, cancellationToken);
            }

            ResourceManager manager = GetOrCaptureResourceManager();
            return manager.GetGameObjectAsync(address, parent, cancellationToken);
        }

        /// <summary>通过与加载配对的测试替身或生产 ResourceManager 归还 UI 实例。</summary>
        /// <param name="instanceObject">要归还的有效 GameObject。</param>
        /// <returns>资源入口确认实例进入归还流程时为 true，否则为 false。</returns>
        private bool ReleaseResource(GameObject instanceObject)
        {
            if (resourceReleaserOverride != null)
            {
                return resourceReleaserOverride(instanceObject);
            }

            ResourceManager manager = GetOrCaptureResourceManager();
            return manager.Release(instanceObject);
        }

        /// <summary>首次生产资源操作时捕获并持续复用同一个 ResourceManager。</summary>
        /// <returns>当前 UIManager 独占捕获的 ResourceManager。</returns>
        private ResourceManager GetOrCaptureResourceManager()
        {
            if (capturedResourceManager == null)
            {
                capturedResourceManager = ResourceManager.Instance;
            }

            return capturedResourceManager;
        }

        /// <summary>确保地址满足 UI 唯一键合同。</summary>
        /// <param name="address">要验证的大小写敏感地址。</param>
        /// <exception cref="ArgumentException">地址为 null、空或只含空白时抛出。</exception>
        private static void EnsureAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException(
                    "A UI address cannot be null, empty, or whitespace.",
                    nameof(address));
            }
        }

        /// <summary>确保组件已完成初始化且尚未进入销毁清理。</summary>
        /// <exception cref="InvalidOperationException">组件尚未初始化或已经销毁时抛出。</exception>
        private void EnsureOperational()
        {
            if (isDestroyed || eventBus == null)
            {
                throw new InvalidOperationException(
                    "The Core.UI.UIManager is not initialized or has already been destroyed.");
            }
        }

        /// <summary>在 UI 日志分类开启时记录预期冲突或无目标操作。</summary>
        /// <param name="address">相关资源地址；无地址时为空字符串。</param>
        /// <param name="operation">被拒绝的操作名称。</param>
        /// <param name="reason">稳定的拒绝原因。</param>
        private void Warn(string address, string operation, string reason)
        {
            if (!CoreLog.IsEnabled(LogCategory.UI))
            {
                return;
            }

            CoreLog.Warning(
                LogCategory.UI,
                $"[UIManager] {operation} address='{address}' reason='{reason}'.",
                this);
        }

        /// <summary>在 UI 日志分类开启时记录保留原始异常对象的失败。</summary>
        /// <param name="address">相关资源地址；队列级失败时为空字符串。</param>
        /// <param name="operation">失败的操作名称。</param>
        /// <param name="exception">要保留堆栈记录的根因异常。</param>
        private void LogFailure(string address, string operation, Exception exception)
        {
            if (!CoreLog.IsEnabled(LogCategory.UI))
            {
                return;
            }

            CoreLog.Error(
                LogCategory.UI,
                new InvalidOperationException(
                    $"[UIManager] {operation} address='{address}'.",
                    exception),
                this);
        }

        /// <summary>保存一个由 Inspector 配置并在 Awake 时接管的场景界面条目。</summary>
        [Serializable]
        private sealed class InitialSceneUIEntry
        {
            /// <summary>保存该场景界面的大小写敏感唯一键。</summary>
            [SerializeField]
            [Tooltip("场景界面的大小写敏感唯一键；不能为空或只包含空白。")]
            private string key;

            /// <summary>保存由场景持有生命周期且根节点带有唯一 UIBase 的界面引用。</summary>
            [SerializeField]
            [Tooltip("由当前 UIManager 接管的场景界面根组件；不能为空，且不能与 UIManager 位于同一节点。")]
            private UIBase ui;

            /// <summary>获取该场景界面的大小写敏感唯一键。</summary>
            public string Key => key;

            /// <summary>获取由场景持有生命周期的界面根组件。</summary>
            public UIBase UI => ui;
        }

        /// <summary>区分 UI 实例由资源系统创建还是由场景直接持有。</summary>
        private enum UIRecordSource
        {
            /// <summary>实例由 ResourceManager 创建，驱逐时必须至多归还一次。</summary>
            Resource,

            /// <summary>实例由场景持有，UIManager 只能控制显隐和记录，不得归还或销毁。</summary>
            Scene
        }

        /// <summary>保存一个已创建 UI 的键、缓存策略、来源、Unity 实例和生命周期组件。</summary>
        private sealed class UIRecord
        {
            /// <summary>初始化一个由 UIManager 接管所有权的界面记录。</summary>
            /// <param name="address">界面的大小写敏感唯一键。</param>
            /// <param name="cache">关闭后是否保留实例。</param>
            /// <param name="instanceObject">界面的根 GameObject。</param>
            /// <param name="ui">根节点唯一的 UIBase 组件。</param>
            /// <param name="source">实例的生命周期所有权来源。</param>
            public UIRecord(
                string address,
                bool cache,
                GameObject instanceObject,
                UIBase ui,
                UIRecordSource source)
            {
                Address = address;
                Cache = cache;
                Instance = instanceObject;
                UI = ui;
                Source = source;
            }

            /// <summary>获取界面的大小写敏感唯一键。</summary>
            public string Address { get; }

            /// <summary>获取或设置下次普通关闭后是否保留实例。</summary>
            public bool Cache { get; set; }

            /// <summary>获取界面的根 GameObject。</summary>
            public GameObject Instance { get; }

            /// <summary>获取根节点唯一的 UIBase 生命周期组件。</summary>
            public UIBase UI { get; }

            /// <summary>获取实例的生命周期所有权来源。</summary>
            public UIRecordSource Source { get; }

            /// <summary>获取或设置资源实例是否已经请求归还，防止重复归还。</summary>
            public bool Released { get; set; }
        }

        /// <summary>保存一个地址唯一、可取消且带资源所有权状态的打开请求。</summary>
        private sealed class OpenRequest
        {
            /// <summary>记录取消资源是否已经释放。</summary>
            private bool cancellationDisposed;

            /// <summary>初始化一个打开请求并链接调用方与 Manager 生命周期取消标记。</summary>
            /// <param name="address">请求的大小写敏感资源地址。</param>
            /// <param name="requestedType">Prefab 根节点预期的 UIBase 类型。</param>
            /// <param name="cache">本次打开成功后的缓存策略。</param>
            /// <param name="applyParameters">可选的强类型参数写入动作。</param>
            /// <param name="callerToken">调用方取消标记。</param>
            /// <param name="managerToken">Manager 生命周期取消标记。</param>
            /// <param name="generation">请求加入时的队列代次。</param>
            public OpenRequest(
                string address,
                Type requestedType,
                bool cache,
                Action<UIBase> applyParameters,
                CancellationToken callerToken,
                CancellationToken managerToken,
                int generation)
            {
                Address = address;
                RequestedType = requestedType;
                Cache = cache;
                ApplyParameters = applyParameters;
                Generation = generation;
                Cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    callerToken,
                    managerToken);
                Completion = new TaskCompletionSource<UIBase>();
                CleanupCompletion = new TaskCompletionSource<bool>();
                CancellationRegistration = Cancellation.Token.Register(
                    () => Completion.TrySetCanceled());
            }

            /// <summary>获取请求的大小写敏感资源地址。</summary>
            public string Address { get; }

            /// <summary>获取 Prefab 根节点预期的 UIBase 类型。</summary>
            public Type RequestedType { get; }

            /// <summary>获取本次打开成功后的缓存策略。</summary>
            public bool Cache { get; }

            /// <summary>获取可选的强类型参数写入动作。</summary>
            public Action<UIBase> ApplyParameters { get; }

            /// <summary>获取请求加入时的加载队列代次。</summary>
            public int Generation { get; }

            /// <summary>获取链接调用方和 Manager 生命周期的取消源。</summary>
            public CancellationTokenSource Cancellation { get; }

            /// <summary>获取向 OpenAsync 调用方提交界面结果的任务源。</summary>
            public TaskCompletionSource<UIBase> Completion { get; }

            /// <summary>获取表示迟到实例也已处理完毕的内部清理任务源。</summary>
            public TaskCompletionSource<bool> CleanupCompletion { get; }

            /// <summary>获取取消时立即完成调用方任务的注册。</summary>
            public CancellationTokenRegistration CancellationRegistration { get; }

            /// <summary>获取或设置加载入口是否已经被调用。</summary>
            public bool HasStarted { get; set; }

            /// <summary>获取或设置加载入口返回的实例；返回前为 null。</summary>
            public GameObject LoadedInstance { get; set; }

            /// <summary>获取或设置直接加载所有权是否已经至多一次归还。</summary>
            public bool InstanceReleased { get; set; }

            /// <summary>获取或设置加载所有权是否已经转交给正式 UI 记录。</summary>
            public bool OwnershipTransferred { get; set; }

            /// <summary>获取或设置由本请求创建的正式 UI 记录。</summary>
            public UIRecord Record { get; set; }

            /// <summary>取消请求；重复调用不会改变已完成结果。</summary>
            public void Cancel()
            {
                if (!cancellationDisposed)
                {
                    Cancellation.Cancel();
                }
            }

            /// <summary>至多一次释放取消注册和链接取消源。</summary>
            public void DisposeCancellation()
            {
                if (cancellationDisposed)
                {
                    return;
                }

                cancellationDisposed = true;
                CancellationRegistration.Dispose();
                Cancellation.Dispose();
            }
        }

        /// <summary>保存一个界面关闭准备及其调用方和 Manager 生命周期取消源。</summary>
        private sealed class CloseOperation : IDisposable
        {
            /// <summary>记录取消资源是否已经释放。</summary>
            private bool isDisposed;

            /// <summary>初始化指定记录的关闭操作。</summary>
            /// <param name="record">要关闭的活动界面记录。</param>
            /// <param name="callerToken">调用方取消标记。</param>
            /// <param name="managerToken">Manager 生命周期取消标记。</param>
            public CloseOperation(
                UIRecord record,
                CancellationToken callerToken,
                CancellationToken managerToken)
            {
                Record = record;
                Cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    callerToken,
                    managerToken);
            }

            /// <summary>获取要关闭的活动界面记录。</summary>
            public UIRecord Record { get; }

            /// <summary>获取链接调用方和 Manager 生命周期的取消源。</summary>
            public CancellationTokenSource Cancellation { get; }

            /// <summary>取消关闭准备；重复调用不会产生附加状态变化。</summary>
            public void Cancel()
            {
                if (!isDisposed)
                {
                    Cancellation.Cancel();
                }
            }

            /// <summary>释放链接取消源；重复调用安全。</summary>
            public void Dispose()
            {
                if (isDisposed)
                {
                    return;
                }

                isDisposed = true;
                Cancellation.Dispose();
            }
        }
    }
}
