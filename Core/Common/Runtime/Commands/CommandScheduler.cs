using System;
using Core.Common.Modules;
using Core.Logging;

namespace Core.Common.Commands
{
    /// <summary>作为自动登记的全局模块逐帧推进根命令，并把回调内新增命令归属到当前栈顶命令。</summary>
    public sealed class CommandScheduler : Module<CommandScheduler>
    {
        /// <summary>保存全部根级顺序与并发命令。</summary>
        private readonly CommandQueue rootCommands;

        /// <summary>保存本调度器用于隐式子命令归属的执行上下文。</summary>
        private readonly CommandContext context;

        /// <summary>记录调度器是否正处于 Tick，用于拒绝执行栈之外的根队列并发修改。</summary>
        private bool isTicking;

        /// <summary>初始化一个尚未启动且没有根命令的调度器；Module 基类会自动登记当前实例。</summary>
        private CommandScheduler()
        {
            rootCommands = new CommandQueue();
            context = new CommandContext();
        }

        /// <summary>获取当前运行会话惰性创建且自动登记的唯一命令调度器。</summary>
        public static CommandScheduler Instance =>
            GetOrCreate(() => new CommandScheduler());

        /// <summary>获取调度器是否已经启动并允许接受、推进命令。</summary>
        public bool IsStarted { get; private set; }

        /// <summary>获取当前是否仍有等待或正在执行的根命令。</summary>
        public bool HasPendingCommands => rootCommands.HasPendingCommands;

        /// <summary>
        /// 添加一个全新命令；命令回调外加入根队列，回调内自动成为当前栈顶命令的子命令。
        /// </summary>
        /// <param name="command">要加入的命令；不允许为空，也不能已经调度。</param>
        /// <param name="mode">命令相对于同一父级其他命令的顺序或并发方式。</param>
        /// <returns>调度器已经启动并接受命令时为 <see langword="true"/>；未启动时为 <see langword="false"/>。</returns>
        /// <exception cref="ArgumentNullException">命令为空时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">调度方式不是已定义值时抛出。</exception>
        /// <exception cref="InvalidOperationException">命令已调度，或 Tick 期间在执行栈之外修改根队列时抛出。</exception>
        public bool AddCommand(
            Command command,
            CommandQueueMode mode = CommandQueueMode.Sequential)
        {
            ValidateCommand(command, mode);
            if (!IsStarted)
            {
                CoreLog.Warning(
                    LogCategory.Command,
                    $"[CommandScheduler] Rejected command type='{command.GetType().FullName}' " +
                    "because the scheduler is not started.");
                return false;
            }

            if (context.HasActiveCommand)
            {
                context.Enqueue(command, mode);
                return true;
            }

            EnsureNotTicking();
            rootCommands.Enqueue(command, mode);
            return true;
        }

        /// <summary>启动调度器；已经接受的命令会从后续 Tick 开始执行。</summary>
        public override void Start()
        {
            EnsureNotTicking();
            IsStarted = true;
        }

        /// <summary>推进根级命令队列一次；预期失败终止当前队列，未处理异常继续抛给模块宿主。</summary>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        /// <exception cref="InvalidOperationException">调度器尚未启动或已经处于 Tick 时抛出。</exception>
        public override void Tick(float deltaTime)
        {
            if (!IsStarted)
            {
                throw new InvalidOperationException(
                    "The command scheduler must be started before it can tick.");
            }

            EnsureNotTicking();
            isTicking = true;
            try
            {
                Exception ignoredFailure;
                rootCommands.Tick(context, deltaTime, out ignoredFailure);
            }
            finally
            {
                isTicking = false;
            }
        }

        /// <summary>停止调度器并取消全部未完成命令；重复调用保持安全。</summary>
        public override void Stop()
        {
            EnsureNotTicking();
            IsStarted = false;
            rootCommands.Cancel();
        }

        /// <summary>校验公开入口参数且不改变命令的单次调度状态。</summary>
        /// <param name="command">要校验的命令。</param>
        /// <param name="mode">要校验的调度方式。</param>
        private static void ValidateCommand(Command command, CommandQueueMode mode)
        {
            if (command == null)
            {
                throw new ArgumentNullException(nameof(command));
            }

            if (mode != CommandQueueMode.Sequential &&
                mode != CommandQueueMode.Concurrent)
            {
                throw new ArgumentOutOfRangeException(nameof(mode));
            }

            command.EnsureCanSchedule();
        }

        /// <summary>确认调度器当前没有执行 Tick，从而允许根队列或生命周期变化。</summary>
        /// <exception cref="InvalidOperationException">调度器正在 Tick 时抛出。</exception>
        private void EnsureNotTicking()
        {
            if (isTicking)
            {
                throw new InvalidOperationException(
                    "The root command queue cannot be changed while the scheduler is ticking.");
            }
        }
    }
}
