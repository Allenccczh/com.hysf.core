using System;

namespace Core.Common.Singletons
{
    /// <summary>
    /// 为普通 C# 服务提供无反射且 AOT 安全的类型级单例存储；派生类型负责公开访问入口和私有生产构造函数。
    /// </summary>
    /// <typeparam name="T">使用独立静态实例槽的具体单例服务类型。</typeparam>
    public abstract class Singleton<T>
        where T : Singleton<T>
    {
        /// <summary>保护当前封闭泛型类型实例槽的同步锁。</summary>
        private static readonly object syncRoot = new object();

        /// <summary>保存当前封闭泛型类型已经创建的唯一实例；尚未创建或已清理时为 <see langword="null"/>。</summary>
        private static T instance;

        /// <summary>允许普通 C# 服务继承单例存储，但不负责创建具体服务。</summary>
        protected Singleton()
        {
        }

        /// <summary>取得已有实例，或在同步锁内调用显式工厂创建并保存唯一实例。</summary>
        /// <param name="factory">创建具体服务的工厂；不允许为 <see langword="null"/>，也不能返回 <see langword="null"/>。</param>
        /// <returns>当前封闭泛型类型保存的唯一实例。</returns>
        /// <exception cref="ArgumentNullException">工厂或工厂返回值为 <see langword="null"/> 时抛出。</exception>
        protected static T GetOrCreate(Func<T> factory)
        {
            if (factory == null)
            {
                throw new ArgumentNullException(nameof(factory));
            }

            lock (syncRoot)
            {
                if (!ReferenceEquals(instance, null))
                {
                    return instance;
                }

                T createdInstance = factory();
                if (ReferenceEquals(createdInstance, null))
                {
                    throw new ArgumentNullException(
                        nameof(factory),
                        "The singleton factory returned null.");
                }

                instance = createdInstance;
                return instance;
            }
        }

        /// <summary>查询当前封闭泛型类型已经保存的实例，不会触发实例创建。</summary>
        /// <returns>已有实例；尚未创建或已经清理时为 <see langword="null"/>。</returns>
        protected static T GetExistingInstance()
        {
            lock (syncRoot)
            {
                return instance;
            }
        }

        /// <summary>仅在实例槽仍指向预期对象时清理它，避免旧对象误清新实例。</summary>
        /// <param name="expectedInstance">预期由当前实例槽持有的对象；不允许为 <see langword="null"/>。</param>
        /// <returns>实例槽与预期对象引用相同且已经清理时为 <see langword="true"/>；否则为 <see langword="false"/>。</returns>
        /// <exception cref="ArgumentNullException">预期实例为 <see langword="null"/> 时抛出。</exception>
        protected static bool ClearInstance(T expectedInstance)
        {
            if (ReferenceEquals(expectedInstance, null))
            {
                throw new ArgumentNullException(nameof(expectedInstance));
            }

            lock (syncRoot)
            {
                if (!ReferenceEquals(instance, expectedInstance))
                {
                    return false;
                }

                instance = null;
                return true;
            }
        }
    }
}
