using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Commands;
using Core.Logging;

namespace Core.Loading
{
    /// <summary>按帧等待异步加载步骤，成功后才公开结果。</summary>
    public abstract class ResultLoadCommand<T> : LoadCommand where T : class
    {
        private readonly LogCategory m_category;
        private readonly string m_label;
        private CancellationTokenSource m_cancellation;
        private Task<T> m_task;

        /// <summary>登记权重并保存当前步骤的日志分类。</summary>
        internal ResultLoadCommand(float weight, LogCategory category, string label) : base(weight)
        {
            m_category = category;
            m_label = label;
        }

        public T result => State == CommandState.Succeeded ? m_task.Result : null;

        /// <summary>在调度到本步骤时读取参数并执行异步操作。</summary>
        protected abstract Task<T> executeAsync(CancellationToken cancellation);

        /// <summary>启动一次任务，将同步的参数解析异常交给调度器。</summary>
        protected sealed override void OnStart(CommandContext context)
        {
            CoreLog.Log(m_category, $"[{GetType().Name}] 开始{m_label}。");
            m_cancellation = new CancellationTokenSource();
            try { m_task = executeAsync(m_cancellation.Token); }
            catch (Exception error)
            {
                m_cancellation.Dispose();
                Fail(error);
            }
        }

        /// <summary>将失败与完成状态同步给命令调度器。</summary>
        protected sealed override bool OnTick(CommandContext context, float deltaTime)
        {
            if (!m_task.IsCompleted) return false;
            m_cancellation.Dispose();
            if (m_task.IsFaulted) Fail(m_task.Exception.GetBaseException());
            else if (m_task.IsCanceled) Fail(new OperationCanceledException());
            else CoreLog.Log(m_category, $"[{GetType().Name}] {m_label}完成。");
            return true;
        }

        /// <summary>记录失败类型，不输出响应正文。</summary>
        protected override void OnFailed(Exception exception) =>
            CoreLog.Warning(m_category, $"[{GetType().Name}] {m_label}失败，{exception.GetType().Name}。");

        /// <summary>阻止后续阶段并观察在途任务，不发布迟到结果。</summary>
        protected sealed override void OnCanceled()
        {
            CoreLog.Log(m_category, $"[{GetType().Name}] {m_label}已取消。");
            if (m_cancellation == null) return;
            m_cancellation.Cancel();
            m_cancellation.Dispose();
            _ = observeCanceledAsync(m_task);
        }

        /// <summary>命令取消后只观察任务终态，避免未观察到的异常。</summary>
        private static async Task observeCanceledAsync(Task<T> task)
        {
            try { await task; }
            catch (Exception) { /* 已取消的步骤不再交付结果。 */ }
        }
    }
}
