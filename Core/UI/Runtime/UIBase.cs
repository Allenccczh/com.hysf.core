using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Core.UI
{
    /// <summary>作为一个完整 UI Prefab 根节点的生命周期基类，由 UIManager 统一打开、关闭、缓存和释放。</summary>
    public abstract class UIBase : MonoBehaviour
    {
        /// <summary>记录当前界面是否已经由 UIManager 提交为打开状态。</summary>
        private bool isOpen;

        /// <summary>获取当前界面是否已经由 UIManager 提交为打开状态。</summary>
        public bool IsOpen => isOpen;

        /// <summary>在界面状态已提交为打开后执行界面的打开回调。</summary>
        /// <remarks>打开参数只保证在本回调前写入，不保证早于 Awake 或 OnEnable。</remarks>
        protected internal virtual void OnOpened()
        {
        }

        /// <summary>在关闭状态提交前异步执行可取消的关闭准备，例如播放退场动画。</summary>
        /// <param name="cancellationToken">取消本次关闭准备的标记；取消或异常会保留原打开状态。</param>
        /// <returns>关闭准备完成时结束的任务。</returns>
        protected internal virtual Task OnClosingAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        /// <summary>在界面关闭状态已经提交后执行收尾回调；异常不会回滚关闭结果。</summary>
        protected internal virtual void OnClosed()
        {
        }

        /// <summary>仅供 UIManager 在提交打开或关闭状态时更新只读状态。</summary>
        /// <param name="value">界面已经打开时为 true，否则为 false。</param>
        internal void SetOpenState(bool value)
        {
            isOpen = value;
        }
    }
}
