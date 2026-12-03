using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Core.Resources
{
    /// <summary>表示业务代码对一个受 ResourceManager 管理资源的独立占用，且必须在 Unity 主线程释放。</summary>
    /// <typeparam name="T">资源的 Unity 对象类型。</typeparam>
    public sealed class ResourceHandle<T> : IDisposable
        where T : Object
    {
        /// <summary>创建此占用的资源管理器。</summary>
        private ResourceManager owner;

        /// <summary>当前占用对应的内部缓存条目。</summary>
        private readonly ResourceCacheEntry entry;

        /// <summary>当前占用访问的资源实例。</summary>
        private readonly T asset;

        /// <summary>在不同泛型 Handle 之间统一跟踪释放状态的内部状态对象。</summary>
        private readonly TrackedResourceHandleState state;

        /// <summary>初始化一个由资源管理器跟踪的新资源占用。</summary>
        /// <param name="owner">负责引用计数的资源管理器；不允许为 null。</param>
        /// <param name="entry">资源所属缓存条目；不允许为 null。</param>
        /// <param name="asset">当前占用访问的资源；不允许为 null。</param>
        internal ResourceHandle(ResourceManager owner, ResourceCacheEntry entry, T asset)
        {
            this.owner = owner;
            this.entry = entry;
            this.asset = asset;
            state = new TrackedResourceHandleState();
        }

        /// <summary>取得当前占用的资源；占用释放后访问会抛出异常。</summary>
        /// <exception cref="ObjectDisposedException">当前占用已经释放时抛出。</exception>
        public T Asset
        {
            get
            {
                if (state.IsReleased)
                {
                    throw new ObjectDisposedException(GetType().FullName);
                }

                return asset;
            }
        }

        /// <summary>取得当前独立占用是否已经归还给资源管理器。</summary>
        public bool IsReleased => state.IsReleased;

        /// <summary>幂等归还当前资源占用，并在最后一次占用结束时触发底层释放。</summary>
        public void Dispose()
        {
            if (IsReleased)
            {
                return;
            }

            owner.ReleaseHandle(state, entry);
            owner = null;
        }

        /// <summary>取得供 ResourceManager 跟踪当前占用的内部状态。</summary>
        internal TrackedResourceHandleState State => state;
    }

    /// <summary>允许 ResourceManager 在关闭时统一使不同泛型 Handle 的存量占用失效。</summary>
    internal sealed class TrackedResourceHandleState
    {
        /// <summary>取得或设置当前占用是否已经释放。</summary>
        public bool IsReleased { get; set; }
    }
}
