using System;
using Core.Common.Singletons;

namespace Core.Common.Modules
{
    /// <summary>为生产模块统一提供 AOT 安全的类型级单例存储，并在构造时自动登记到全局模块管理器。</summary>
    /// <typeparam name="TSelf">继承本基类的具体模块类型，必须与运行时类型完全一致。</typeparam>
    public abstract class Module<TSelf> : Singleton<TSelf>, IModule
        where TSelf : Module<TSelf>
    {
        /// <summary>
        /// 登记正在构造的具体模块实例；不会调用任何派生生命周期方法，业务初始化必须留在
        /// <see cref="Start"/> 中。
        /// </summary>
        /// <exception cref="InvalidOperationException">派生类型没有把自身作为泛型参数时抛出。</exception>
        protected Module()
        {
            if (GetType() != typeof(TSelf))
            {
                throw new InvalidOperationException(
                    $"Module type '{GetType().FullName}' must use itself as TSelf.");
            }

            ModuleManager.Instance.RegisterModule(
                (TSelf)this,
                ClearRegisteredSingleton);
        }

        /// <summary>启动模块并建立其运行期状态。</summary>
        public abstract void Start();

        /// <summary>驱动模块执行一次帧更新。</summary>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        public abstract void Tick(float deltaTime);

        /// <summary>停止模块并释放本次运行期状态。</summary>
        public abstract void Stop();

        /// <summary>仅在单例槽仍指向当前登记对象时清理它，供模块管理器重置运行会话。</summary>
        private void ClearRegisteredSingleton()
        {
            ClearInstance((TSelf)this);
        }
    }
}
