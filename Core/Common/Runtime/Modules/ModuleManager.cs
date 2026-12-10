using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using Core.Common.Singletons;
using UnityEngine;

namespace Core.Common.Modules
{
    /// <summary>按自动登记顺序管理唯一生产模块及测试替身的启动、帧更新、停止与会话清理。</summary>
    public sealed class ModuleManager : Singleton<ModuleManager>
    {
        /// <summary>描述一个已登记模块及其可选单例清理操作。</summary>
        private sealed class ModuleRegistration
        {
            /// <summary>初始化一个模块登记项。</summary>
            /// <param name="module">要受管理的模块实例。</param>
            /// <param name="clearSingleton">会话结束时清理模块单例槽的操作；测试替身允许为空。</param>
            public ModuleRegistration(IModule module, Action clearSingleton)
            {
                Module = module;
                ClearSingleton = clearSingleton;
            }

            /// <summary>获取受管理的模块实例。</summary>
            public IModule Module { get; }

            /// <summary>获取会话结束时清理模块单例槽的操作；测试替身没有该操作。</summary>
            public Action ClearSingleton { get; }
        }

        /// <summary>标识管理器当前执行的生命周期阶段，用于稳定当前遍历并延迟新登记模块。</summary>
        private enum LifecyclePhase
        {
            /// <summary>当前没有模块生命周期回调。</summary>
            Idle,

            /// <summary>正在启动初始模块。</summary>
            Starting,

            /// <summary>正在启动迟登记模块或逐帧更新已启动模块。</summary>
            Ticking,

            /// <summary>正在停止已启动模块。</summary>
            Stopping,

            /// <summary>启动失败后正在逆序回滚已启动模块。</summary>
            RollingBack
        }

        /// <summary>保存模块的稳定登记顺序。</summary>
        private readonly List<ModuleRegistration> registrations;

        /// <summary>保存具体运行时类型到唯一登记项的映射。</summary>
        private readonly Dictionary<Type, ModuleRegistration> registrationsByType;

        /// <summary>保存当前运行周期内已经成功启动的模块顺序。</summary>
        private readonly List<ModuleRegistration> startedRegistrations;

        /// <summary>保存 Manager 启动后新登记、等待下一次 Tick 开头启动的模块。</summary>
        private readonly List<ModuleRegistration> pendingRegistrations;

        /// <summary>保存当前生命周期阶段。</summary>
        private LifecyclePhase phase;

        /// <summary>初始化一个尚未启动且没有登记模块的生产管理器。</summary>
        private ModuleManager()
        {
            registrations = new List<ModuleRegistration>();
            registrationsByType = new Dictionary<Type, ModuleRegistration>();
            startedRegistrations = new List<ModuleRegistration>();
            pendingRegistrations = new List<ModuleRegistration>();
            phase = LifecyclePhase.Idle;
        }

        /// <summary>获取当前运行会话惰性创建的唯一模块管理器。</summary>
        public static ModuleManager Instance => GetOrCreate(() => new ModuleManager());

        /// <summary>获取管理器是否已经成功启动且尚未停止。</summary>
        public bool IsStarted { get; private set; }

        /// <summary>尝试取得指定具体模块类型已经登记的实例。</summary>
        /// <typeparam name="TModule">要查询的具体模块类型。</typeparam>
        /// <param name="module">查询成功时返回模块实例；失败时返回空。</param>
        /// <returns>找到精确具体类型的模块时为 <see langword="true"/>。</returns>
        public bool TryGet<TModule>(out TModule module)
            where TModule : class, IModule
        {
            ModuleRegistration registration;
            if (registrationsByType.TryGetValue(typeof(TModule), out registration))
            {
                module = (TModule)registration.Module;
                return true;
            }

            module = null;
            return false;
        }

        /// <summary>取得指定具体模块类型已经登记的实例。</summary>
        /// <typeparam name="TModule">要查询的具体模块类型。</typeparam>
        /// <returns>已登记的模块实例。</returns>
        /// <exception cref="InvalidOperationException">指定具体类型尚未登记时抛出。</exception>
        public TModule GetRequired<TModule>()
            where TModule : class, IModule
        {
            TModule module;
            if (TryGet(out module))
            {
                return module;
            }

            throw new InvalidOperationException(
                $"No module is registered for concrete type '{typeof(TModule).FullName}'.");
        }

        /// <summary>
        /// 按登记顺序启动调用前已经存在的全部模块；启动回调中新登记的模块延迟到下一次 Tick。
        /// 任一启动失败时逆序回滚本次已启动模块并回到未启动状态。
        /// </summary>
        public void Start()
        {
            if (IsStarted)
            {
                return;
            }

            EnsureIdle();
            pendingRegistrations.Clear();
            startedRegistrations.Clear();
            int registrationCount = registrations.Count;
            phase = LifecyclePhase.Starting;
            try
            {
                for (int index = 0; index < registrationCount; index++)
                {
                    ModuleRegistration registration = registrations[index];
                    registration.Module.Start();
                    startedRegistrations.Add(registration);
                }

                IsStarted = true;
            }
            catch (Exception startException)
            {
                ThrowAfterRollback(startException);
            }
            finally
            {
                phase = LifecyclePhase.Idle;
            }
        }

        /// <summary>
        /// 在 Tick 开始时启动此前迟登记的模块，随后按启动顺序推进全部模块；本次回调中新登记的
        /// 模块保留到下一次 Tick。迟启动失败会逆序停止全部已启动模块并使管理器回到未启动状态。
        /// </summary>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        /// <exception cref="InvalidOperationException">管理器尚未启动或正处于其他生命周期操作时抛出。</exception>
        public void Tick(float deltaTime)
        {
            if (!IsStarted)
            {
                throw new InvalidOperationException(
                    "The module manager must be started before it can tick.");
            }

            EnsureIdle();
            int pendingCount = pendingRegistrations.Count;
            bool startingPending = true;
            phase = LifecyclePhase.Ticking;
            try
            {
                for (int index = 0; index < pendingCount; index++)
                {
                    ModuleRegistration registration = pendingRegistrations[index];
                    registration.Module.Start();
                    startedRegistrations.Add(registration);
                }

                if (pendingCount > 0)
                {
                    pendingRegistrations.RemoveRange(0, pendingCount);
                }

                startingPending = false;
                int startedCount = startedRegistrations.Count;
                for (int index = 0; index < startedCount; index++)
                {
                    startedRegistrations[index].Module.Tick(deltaTime);
                }
            }
            catch (Exception exception)
            {
                if (startingPending)
                {
                    ThrowAfterRollback(exception);
                }

                ExceptionDispatchInfo.Capture(exception).Throw();
            }
            finally
            {
                phase = LifecyclePhase.Idle;
            }
        }

        /// <summary>逆序停止全部成功启动的模块；尚未启动的待处理模块不会收到 Stop。</summary>
        /// <exception cref="AggregateException">一个或多个模块停止失败时抛出。</exception>
        public void Stop()
        {
            if (!IsStarted)
            {
                return;
            }

            EnsureIdle();
            IsStarted = false;
            phase = LifecyclePhase.Stopping;
            List<Exception> failures = StopStartedModules();
            pendingRegistrations.Clear();
            phase = LifecyclePhase.Idle;

            if (failures != null)
            {
                throw new AggregateException(
                    "One or more modules failed to stop.",
                    failures);
            }
        }

        /// <summary>由 <see cref="Module{TSelf}"/> 构造函数登记唯一具体生产模块。</summary>
        /// <param name="module">刚进入基类构造的具体模块实例。</param>
        /// <param name="clearSingleton">会话结束时按引用清理其泛型单例槽的操作。</param>
        /// <exception cref="ArgumentNullException">模块或单例清理操作为空时抛出。</exception>
        /// <exception cref="InvalidOperationException">同一具体运行时类型已经登记时抛出。</exception>
        internal void RegisterModule(IModule module, Action clearSingleton)
        {
            if (clearSingleton == null)
            {
                throw new ArgumentNullException(nameof(clearSingleton));
            }

            Register(module, clearSingleton);
        }

        /// <summary>创建一个不写入全局单例槽的隔离管理器，仅供 EditMode 测试替身使用。</summary>
        /// <returns>由测试负责生命周期与清理的空管理器。</returns>
        internal static ModuleManager CreateForTesting()
        {
            return new ModuleManager();
        }

        /// <summary>向隔离测试管理器登记一个直接实现 IModule 的替身。</summary>
        /// <param name="module">测试控制的模块替身；不允许为空。</param>
        internal void RegisterForTesting(IModule module)
        {
            Register(module, null);
        }

        /// <summary>停止并清理当前全局 Manager 与生产 Module 单例，供 EditMode 测试隔离。</summary>
        internal static void ResetForTesting()
        {
            ResetSessionState();
        }

        /// <summary>登记精确运行时类型唯一的模块，并根据当前阶段决定是否等待下一次 Tick 启动。</summary>
        /// <param name="module">要登记的模块实例。</param>
        /// <param name="clearSingleton">可选的模块单例清理操作。</param>
        private void Register(IModule module, Action clearSingleton)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            Type moduleType = module.GetType();
            if (registrationsByType.ContainsKey(moduleType))
            {
                throw new InvalidOperationException(
                    $"A module is already registered for concrete type '{moduleType.FullName}'.");
            }

            ModuleRegistration registration = new ModuleRegistration(module, clearSingleton);
            registrations.Add(registration);
            registrationsByType.Add(moduleType, registration);
            if (IsStarted || phase == LifecyclePhase.Starting || phase == LifecyclePhase.Ticking)
            {
                pendingRegistrations.Add(registration);
            }
        }

        /// <summary>逆序停止并移除当前运行周期内全部成功启动的模块。</summary>
        /// <returns>停止期间收集的异常；全部成功时为空。</returns>
        private List<Exception> StopStartedModules()
        {
            List<Exception> failures = null;
            for (int index = startedRegistrations.Count - 1; index >= 0; index--)
            {
                try
                {
                    startedRegistrations[index].Module.Stop();
                }
                catch (Exception exception)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(exception);
                }
            }

            startedRegistrations.Clear();
            return failures;
        }

        /// <summary>在启动失败后回滚全部已启动模块，使管理器恢复为可再次 Start 的未启动状态。</summary>
        /// <param name="startException">触发回滚的原始启动异常。</param>
        private void ThrowAfterRollback(Exception startException)
        {
            IsStarted = false;
            phase = LifecyclePhase.RollingBack;
            List<Exception> failures = StopStartedModules();
            pendingRegistrations.Clear();
            if (failures != null)
            {
                failures.Insert(0, startException);
                throw new AggregateException(
                    "Module startup failed and rollback reported additional errors.",
                    failures);
            }

            ExceptionDispatchInfo.Capture(startException).Throw();
        }

        /// <summary>确认当前没有另一项顶层生命周期操作正在执行。</summary>
        /// <exception cref="InvalidOperationException">生命周期操作被嵌套调用时抛出。</exception>
        private void EnsureIdle()
        {
            if (phase != LifecyclePhase.Idle)
            {
                throw new InvalidOperationException(
                    "Module lifecycle operations cannot be nested.");
            }
        }

        /// <summary>停止旧会话并清理 Manager、登记集合及全部生产 Module 的单例槽。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSessionState()
        {
            ModuleManager previousInstance = GetExistingInstance();
            if (previousInstance == null)
            {
                return;
            }

            Exception stopFailure = null;
            try
            {
                previousInstance.Stop();
            }
            catch (Exception exception)
            {
                stopFailure = exception;
            }

            List<Exception> resetFailures = previousInstance.ClearRegistrations();
            ClearInstance(previousInstance);
            if (stopFailure != null || resetFailures != null)
            {
                List<Exception> failures = resetFailures ?? new List<Exception>();
                if (stopFailure != null)
                {
                    failures.Insert(0, stopFailure);
                }

                throw new AggregateException(
                    "Module session reset reported one or more errors.",
                    failures);
            }
        }

        /// <summary>逆序清理生产 Module 单例槽并清空全部登记状态。</summary>
        /// <returns>单例清理期间收集的异常；全部成功时为空。</returns>
        private List<Exception> ClearRegistrations()
        {
            List<Exception> failures = null;
            for (int index = registrations.Count - 1; index >= 0; index--)
            {
                Action clearSingleton = registrations[index].ClearSingleton;
                if (clearSingleton == null)
                {
                    continue;
                }

                try
                {
                    clearSingleton();
                }
                catch (Exception exception)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(exception);
                }
            }

            registrations.Clear();
            registrationsByType.Clear();
            startedRegistrations.Clear();
            pendingRegistrations.Clear();
            IsStarted = false;
            phase = LifecyclePhase.Idle;
            return failures;
        }
    }
}
