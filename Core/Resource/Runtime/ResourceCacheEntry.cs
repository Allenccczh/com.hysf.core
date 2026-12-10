using System;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Core.Resources
{
    /// <summary>表示资源地址与资源类型共同确定的缓存键。</summary>
    internal struct ResourceCacheKey : IEquatable<ResourceCacheKey>
    {
        /// <summary>资源的大小写敏感地址。</summary>
        public readonly string Address;

        /// <summary>请求的精确 Unity 对象类型。</summary>
        public readonly Type AssetType;

        /// <summary>初始化一个资源缓存键。</summary>
        /// <param name="address">资源的大小写敏感地址。</param>
        /// <param name="assetType">请求的精确资源类型。</param>
        public ResourceCacheKey(string address, Type assetType)
        {
            Address = address;
            AssetType = assetType;
        }

        /// <summary>判断两个缓存键是否包含相同地址和精确类型。</summary>
        /// <param name="other">要比较的另一个缓存键。</param>
        /// <returns>地址和类型均相同时返回 true。</returns>
        public bool Equals(ResourceCacheKey other)
        {
            return string.Equals(Address, other.Address, StringComparison.Ordinal) && AssetType == other.AssetType;
        }

        /// <inheritdoc/>
        public override bool Equals(object obj)
        {
            return obj is ResourceCacheKey && Equals((ResourceCacheKey)obj);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            unchecked
            {
                return ((Address != null ? StringComparer.Ordinal.GetHashCode(Address) : 0) * 397) ^
                    (AssetType != null ? AssetType.GetHashCode() : 0);
            }
        }
    }

    /// <summary>保存一次共享原始加载及其业务等待者和占用计数。</summary>
    internal sealed class ResourceCacheEntry
    {
        /// <summary>初始化尚未完成的共享资源缓存条目。</summary>
        /// <param name="key">条目对应的地址和类型键。</param>
        public ResourceCacheEntry(ResourceCacheKey key)
        {
            Key = key;
        }

        /// <summary>取得条目对应的缓存键。</summary>
        public ResourceCacheKey Key { get; }

        /// <summary>取得或设置完成底层加载和条目状态提交的共享任务。</summary>
        public Task<Object> LoadTask { get; set; }

        /// <summary>取得或设置成功加载的原始资源。</summary>
        public Object Asset { get; set; }

        /// <summary>取得或设置正在等待共享加载结果的调用方数量。</summary>
        public int WaiterCount { get; set; }

        /// <summary>取得或设置已经签发且尚未释放的业务占用数量。</summary>
        public int ReferenceCount { get; set; }

        /// <summary>取得或设置条目是否已经从管理器缓存移除。</summary>
        public bool IsRemoved { get; set; }
    }
}
