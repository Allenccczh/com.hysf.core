using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Commands;
using UnityEngine.SceneManagement;

namespace Core.Resources
{
    /// <summary>独立执行 Single 场景切换的普通命令；支持直接加载地址或激活已预加载场景，不参与加载进度计权。</summary>
    public sealed class SwitchSceneCommand : Command
    {
        /// <summary>直接切换时使用的场景地址。</summary>
        private readonly string address;

        /// <summary>可选的已就绪场景占用；命令接管其释放责任。</summary>
        private readonly ScenePreloadHandle preparedScene;

        /// <summary>本次切换在激活提交前使用的取消源。</summary>
        private CancellationTokenSource cancellation;

        /// <summary>等待资源管理器提交场景所有权的任务。</summary>
        private Task<Scene> operation;

        /// <summary>创建按地址加载并切换场景的普通命令。</summary>
        /// <param name="address">非空且大小写敏感的 Addressables 场景地址。</param>
        /// <exception cref="ArgumentException">地址为空时抛出。</exception>
        public SwitchSceneCommand(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("Scene address cannot be empty.", nameof(address));
            }

            this.address = address;
        }

        /// <summary>创建只激活已就绪场景的普通命令，并接管预加载占用。</summary>
        /// <param name="preparedScene">由 ResourceManager 预加载完成的场景占用，不允许为空。</param>
        /// <exception cref="ArgumentNullException">占用为空时抛出。</exception>
        public SwitchSceneCommand(ScenePreloadHandle preparedScene)
        {
            this.preparedScene = preparedScene ?? throw new ArgumentNullException(nameof(preparedScene));
            address = preparedScene.Address;
        }

        /// <summary>向捕获的资源所有者提交激活，或通过当前 Manager 发起直接场景切换。</summary>
        /// <param name="context">命令上下文；本命令不添加子命令。</param>
        protected override void OnStart(CommandContext context)
        {
            cancellation = new CancellationTokenSource();
            operation = preparedScene != null
                ? preparedScene.Owner.ActivateSceneAsync(preparedScene, cancellation.Token)
                : ResourceManager.Instance.LoadSceneAsync(address, cancellation.Token);
        }

        /// <summary>等待激活结果；取消或失败终止命令，成功时确认场景已经可用。</summary>
        /// <param name="context">命令上下文。</param>
        /// <param name="deltaTime">帧间隔，单位为秒；本命令不依赖该值。</param>
        /// <returns>切换进入终态时为 true，仍在等待时为 false。</returns>
        protected override bool OnTick(CommandContext context, float deltaTime)
        {
            if (!operation.IsCompleted)
            {
                return false;
            }

            if (operation.IsCanceled)
            {
                Fail(new OperationCanceledException($"Scene switch for '{address}' was canceled."));
            }
            else if (operation.IsFaulted)
            {
                Fail(operation.Exception.GetBaseException());
            }
            else
            {
                Scene scene = operation.GetAwaiter().GetResult();
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    Fail(new InvalidOperationException($"Scene switch for '{address}' returned no loaded scene."));
                }
            }

            return true;
        }

        /// <summary>切换成功后释放请求占用，活动场景继续由 ResourceManager 持有。</summary>
        protected override void OnSucceeded()
        {
            Cleanup(false);
        }

        /// <summary>失败时取消未提交激活的操作，并释放预加载占用。</summary>
        /// <param name="exception">导致切换失败的异常。</param>
        protected override void OnFailed(Exception exception)
        {
            Cleanup(true);
        }

        /// <summary>排队或执行中取消时通知资源管理器清理请求，并释放预加载占用。</summary>
        protected override void OnCanceled()
        {
            Cleanup(true);
        }

        /// <summary>幂等清理本命令的取消源和预加载占用。</summary>
        /// <param name="cancel">是否取消尚未完成的切换操作。</param>
        private void Cleanup(bool cancel)
        {
            CancellationTokenSource source = cancellation;
            cancellation = null;
            try
            {
                if (cancel)
                {
                    source?.Cancel();
                }
            }
            finally
            {
                source?.Dispose();
                preparedScene?.Dispose();
            }
        }
    }
}
