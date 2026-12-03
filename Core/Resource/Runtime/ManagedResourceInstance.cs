using System;
using UnityEngine;

namespace Core.Resources
{
    /// <summary>跟踪 ResourceManager 签出的 GameObject，并在运行时或 EditMode 销毁时归还非序列化资源所有权。</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    internal sealed class ManagedResourceInstance : MonoBehaviour
    {
        /// <summary>保存当前实例所属管理器；不序列化且归还对象池时清空。</summary>
        [NonSerialized]
        private ResourceManager owner;

        /// <summary>保存 Manager 签出时用于字典键的确切 GameObject 托管引用，避免销毁回调重新取得不同包装对象。</summary>
        [NonSerialized]
        private GameObject managedInstance;

        /// <summary>把当前 GameObject 绑定到负责其资源所有权的管理器。</summary>
        /// <param name="resourceManager">接收销毁通知的管理器；不允许为 null。</param>
        /// <param name="instanceObject">Manager 签出并作为追踪键保存的确切 GameObject 托管引用；不允许为 null。</param>
        /// <exception cref="ArgumentNullException">管理器或实例引用为 null 时抛出。</exception>
        public void Bind(ResourceManager resourceManager, GameObject instanceObject)
        {
            owner = resourceManager ?? throw new ArgumentNullException(nameof(resourceManager));
            managedInstance = instanceObject ?? throw new ArgumentNullException(nameof(instanceObject));
        }

        /// <summary>解除当前实例与管理器的绑定，使正常归还或管理器关闭时的销毁不重复通知。</summary>
        public void Unbind()
        {
            owner = null;
            managedInstance = null;
        }

        /// <summary>在运行时场景卸载、外部销毁或 EditMode 立即销毁时通知原管理器回收非序列化所有权。</summary>
        private void OnDestroy()
        {
            ResourceManager currentOwner = owner;
            GameObject currentInstance = managedInstance;
            owner = null;
            managedInstance = null;
            if (currentOwner != null && !ReferenceEquals(currentInstance, null))
            {
                currentOwner.NotifyManagedInstanceDestroyed(currentInstance);
            }
        }
    }
}
