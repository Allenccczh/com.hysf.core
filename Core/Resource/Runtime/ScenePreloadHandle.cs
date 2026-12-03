using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.SceneManagement;

namespace Core.Resources
{
    /// <summary>持有一个场景依赖准备请求；准备完成后交给切换命令提交Single场景加载，放弃时必须释放。</summary>
    /// <remarks>准备阶段只准备依赖，不创建阻塞异步队列的未激活场景；显式提交场景加载后遵循提交后成功语义。</remarks>
    public sealed class ScenePreloadHandle : IDisposable
    {
        /// <summary>拥有本次场景请求的资源管理器，不随全局单例替换而改变。</summary>
        internal ResourceManager Owner { get; }

        /// <summary>取得本次预加载场景的资源地址。</summary>
        public string Address { get; }

        /// <summary>控制未提交激活的预加载和等待过程。</summary>
        private readonly CancellationTokenSource cancellation;

        /// <summary>底层场景依赖准备好后完成，失败或取消时传播对应终态。</summary>
        private readonly TaskCompletionSource<bool> preparation = new TaskCompletionSource<bool>();

        /// <summary>只有显式场景切换请求才能打开的激活门。</summary>
        private readonly TaskCompletionSource<bool> activation = new TaskCompletionSource<bool>();

        /// <summary>保存从预加载到激活及资源所有权提交的完整任务。</summary>
        private Task<Scene> completion;

        /// <summary>记录是否已受理激活，防止同一预加载被重复使用。</summary>
        private bool activationRequested;

        /// <summary>以原子标记保证取消和正常释放不会重复处理取消源。</summary>
        private int disposed;

        /// <summary>创建由指定 Manager 拥有的场景预加载占用。</summary>
        /// <param name="owner">本次请求的资源所有者，不允许为空。</param>
        /// <param name="address">已校验的非空场景地址。</param>
        /// <param name="cancellationToken">在激活提交前取消本次预加载的标记。</param>
        internal ScenePreloadHandle(ResourceManager owner, string address, CancellationToken cancellationToken)
        {
            Owner = owner;
            Address = address;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        /// <summary>取得底层请求使用的生命周期取消标记。</summary>
        internal CancellationToken CancellationToken => cancellation.Token;

        /// <summary>取得仅表示场景依赖准备就绪的任务，不包含激活。</summary>
        internal Task Preparation => preparation.Task;

        /// <summary>关联 Manager 的完整场景任务，并观察失败以结束尚未完成的预加载等待。</summary>
        /// <param name="operation">从预加载到所有权提交的任务，不允许为空。</param>
        internal void AttachCompletion(Task<Scene> operation)
        {
            completion = operation;
            _ = ObserveCompletionAsync(operation);
        }

        /// <summary>由底层报告场景依赖就绪，并等待显式激活请求；取消时不打开激活门。</summary>
        /// <param name="cancellationToken">Manager 传给底层请求的取消标记。</param>
        /// <returns>允许激活后完成；等待被取消时抛出取消异常。</returns>
        internal async Task WaitForActivationAsync(CancellationToken cancellationToken)
        {
            using (cancellationToken.Register(() => activation.TrySetCanceled()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                preparation.TrySetResult(true);
                await activation.Task;
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        /// <summary>受理一次显式激活并返回完整场景任务；实际激活仍由底层资源适配器执行。</summary>
        /// <returns>场景已经激活并由 Manager 接管后的结果。</returns>
        /// <exception cref="ObjectDisposedException">预加载占用已被释放时抛出。</exception>
        /// <exception cref="InvalidOperationException">预加载尚未就绪或已请求过激活时抛出。</exception>
        internal Task<Scene> Activate()
        {
            if (disposed != 0)
            {
                throw new ObjectDisposedException(nameof(ScenePreloadHandle));
            }

            if (preparation.Task.Status != TaskStatus.RanToCompletion || activationRequested)
            {
                throw new InvalidOperationException("A prepared scene can only be activated once after preparation.");
            }

            activationRequested = true;
            activation.TrySetResult(true);
            return completion;
        }

        /// <summary>取消尚未完成的场景请求并释放本占用；已提交激活遵循 Manager 的提交后成功语义，不卸载活动场景。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            try
            {
                if (completion == null || !completion.IsCompleted)
                {
                    cancellation.Cancel();
                }
            }
            finally
            {
                cancellation.Dispose();
            }
        }

        /// <summary>观察完整请求的异常，确保预加载阶段失败不会留下未完成或未观察的任务。</summary>
        /// <param name="operation">Manager 持有的完整场景任务。</param>
        /// <returns>完整请求结束后完成，异常转交预加载任务而不再次抛出。</returns>
        private async Task ObserveCompletionAsync(Task<Scene> operation)
        {
            try
            {
                await operation;
            }
            catch (OperationCanceledException)
            {
                preparation.TrySetCanceled();
            }
            catch (Exception exception)
            {
                preparation.TrySetException(exception);
            }
        }
    }
}
