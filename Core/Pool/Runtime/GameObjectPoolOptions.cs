using System;
using UnityEngine;

namespace Core.Pooling
{
    /// <summary>定义按 Prefab 地址管理的 GameObject 池容量和实例生命周期回调。</summary>
    public sealed class GameObjectPoolOptions
    {
        /// <summary>初始化一个对象池配置。</summary>
        /// <param name="capacity">最多保留的空闲实例数量；必须大于零。</param>
        /// <param name="onAcquire">实例完成父节点设置并激活后调用的可选回调。</param>
        /// <param name="onRelease">实例停用或销毁前调用的可选回调。</param>
        /// <exception cref="ArgumentOutOfRangeException">容量不大于零时抛出。</exception>
        public GameObjectPoolOptions(
            int capacity,
            Action<GameObject> onAcquire = null,
            Action<GameObject> onRelease = null)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Pool capacity must be greater than zero.");
            }

            Capacity = capacity;
            OnAcquire = onAcquire;
            OnRelease = onRelease;
        }

        /// <summary>取得池允许保留的最大空闲实例数量；不限制同时活动实例数量。</summary>
        public int Capacity { get; }

        /// <summary>取得实例完成父节点设置并激活后执行的可选回调。</summary>
        public Action<GameObject> OnAcquire { get; }

        /// <summary>取得实例停用或销毁前执行的可选回调。</summary>
        public Action<GameObject> OnRelease { get; }
    }
}
