using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Threading;
using Core.Logging;

namespace Core.Common.Commands
{
    /// <summary>封装一次可逐帧推进、可包含隐式子命令且只能调度一次的工作。</summary>
    public abstract class Command
    {
        /// <summary>保存下一个命令实例使用的诊断编号；仅保证当前进程内按创建顺序递增。</summary>
        private static long nextDiagnosticId;

        /// <summary>保存本命令拥有的顺序与并发子命令。</summary>
        private readonly CommandQueue childCommands;

        /// <summary>保存本命令实例在当前进程内唯一的诊断编号。</summary>
        private readonly long diagnosticId;

        /// <summary>记录命令是否已经加入任意命令队列，防止同一实例被重复调度。</summary>
        private bool isScheduled;

        /// <summary>记录命令自身的帧更新逻辑是否已经完成。</summary>
        private bool isSelfCompleted;

        /// <summary>记录失败清理和失败回调是否已经执行。</summary>
        private bool isFailureFinalized;

        /// <summary>记录本命令是否已经开始执行，用于区分运行中取消和排队取消。</summary>
        private bool hasStarted;

        /// <summary>记录本命令是否已经尝试输出终态日志，确保每个实例最多输出一次终态。</summary>
        private bool isTerminalLogWritten;

        /// <summary>保存命令进入 Running 状态时的单调时钟刻度；未启动时为零。</summary>
        private long startedTimestamp;

        /// <summary>保存命令失败的原因；非失败状态下为 null。</summary>
        private Exception failure;

        /// <summary>初始化一个尚未调度且没有子命令的命令。</summary>
        protected Command()
        {
            childCommands = new CommandQueue();
            diagnosticId = Interlocked.Increment(ref nextDiagnosticId);
            State = CommandState.Created;
        }

        /// <summary>获取命令当前执行状态。</summary>
        public CommandState State { get; private set; }

        /// <summary>获取命令失败原因；仅在 Failed 状态下保证非空。</summary>
        public Exception Failure => failure;

        /// <summary>在命令首次执行时调用，可通过上下文添加顺序或并发子命令。</summary>
        /// <param name="context">当前命令执行上下文，仅在本回调期间可用于加入子命令。</param>
        protected virtual void OnStart(CommandContext context)
        {
        }

        /// <summary>逐帧推进命令自身逻辑，首次返回 true 后不再重复调用。</summary>
        /// <param name="context">当前命令执行上下文，可用于加入本命令的子命令。</param>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        /// <returns>命令自身逻辑已完成时为 true；仍需后续帧推进时为 false。</returns>
        protected abstract bool OnTick(CommandContext context, float deltaTime);

        /// <summary>在命令自身及全部子命令成功完成后调用一次。</summary>
        protected virtual void OnSucceeded()
        {
        }

        /// <summary>在命令失败并取消其剩余子命令后调用一次。</summary>
        /// <param name="exception">导致本命令失败的异常。</param>
        protected virtual void OnFailed(Exception exception)
        {
        }

        /// <summary>在命令完成前被调度器或父命令取消时调用一次。</summary>
        protected virtual void OnCanceled()
        {
        }

        /// <summary>把运行中的命令标记为预期失败；调度器将终止其父级流程。</summary>
        /// <param name="exception">描述失败原因的异常；不允许为 null。</param>
        /// <exception cref="ArgumentNullException">失败原因为 null 时抛出。</exception>
        /// <exception cref="InvalidOperationException">命令当前不在 Running 状态时抛出。</exception>
        protected void Fail(Exception exception)
        {
            if (exception == null)
            {
                throw new ArgumentNullException(nameof(exception));
            }

            if (State != CommandState.Running)
            {
                throw new InvalidOperationException(
                    "Only a running command can be marked as failed.");
            }

            TransitionToFailure(exception);
        }

        /// <summary>把一个子命令加入本命令拥有的队列。</summary>
        /// <param name="command">要加入的全新命令。</param>
        /// <param name="mode">子命令的调度方式。</param>
        internal void AddChild(Command command, CommandQueueMode mode)
        {
            if (State != CommandState.Running)
            {
                throw new InvalidOperationException(
                    "Child commands can only be added while their parent is running.");
            }

            childCommands.Enqueue(command, mode);
        }

        /// <summary>标记本命令已经加入队列，保证命令实例只能执行一次。</summary>
        /// <exception cref="InvalidOperationException">命令已经加入其他队列时抛出。</exception>
        internal void MarkScheduled()
        {
            EnsureCanSchedule();
            isScheduled = true;
        }

        /// <summary>确认命令仍是从未加入过任何队列的新实例，但不改变其调度状态。</summary>
        /// <exception cref="InvalidOperationException">命令已经加入过任意队列时抛出。</exception>
        internal void EnsureCanSchedule()
        {
            if (isScheduled)
            {
                throw new InvalidOperationException(
                    "A command instance can only be scheduled once.");
            }
        }

        /// <summary>推进命令自身及其子命令一次，并处理成功或失败状态转换。</summary>
        /// <param name="context">所属调度器的命令执行上下文。</param>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        /// <returns>命令已经进入任一终态时为 true，否则为 false。</returns>
        internal bool TickInternal(CommandContext context, float deltaTime)
        {
            if (IsTerminal(State))
            {
                return true;
            }

            try
            {
                if (State == CommandState.Created)
                {
                    State = CommandState.Running;
                    RecordStarted();
                    context.Invoke(this, () => OnStart(context));
                }

                if (State == CommandState.Running && !isSelfCompleted)
                {
                    isSelfCompleted = context.Invoke(
                        this,
                        () => OnTick(context, deltaTime));
                }

                if (State == CommandState.Running)
                {
                    Exception childFailure;
                    bool childrenCompleted = childCommands.Tick(
                        context,
                        deltaTime,
                        out childFailure);

                    if (childFailure != null)
                    {
                        TransitionToFailure(childFailure);
                    }
                    else if (isSelfCompleted && childrenCompleted)
                    {
                        State = CommandState.Succeeded;
                        OnSucceeded();
                        WriteTerminalLog(CommandState.Succeeded, null, true);
                    }
                }
            }
            catch (Exception exception)
            {
                HandleUnexpectedException(exception);
            }

            if (State == CommandState.Failed)
            {
                FinalizeFailure();
            }

            return IsTerminal(State);
        }

        /// <summary>取消尚未完成的命令、它拥有的全部子命令及其取消回调。</summary>
        internal void CancelInternal()
        {
            if (IsTerminal(State))
            {
                return;
            }

            State = CommandState.Canceled;
            List<Exception> failures = null;

            try
            {
                childCommands.Cancel();
            }
            catch (Exception exception)
            {
                failures = new List<Exception> { exception };
            }

            try
            {
                OnCanceled();
            }
            catch (Exception exception)
            {
                if (failures == null)
                {
                    failures = new List<Exception>();
                }

                failures.Add(exception);
            }

            WriteTerminalLog(CommandState.Canceled, null, hasStarted);

            if (failures != null)
            {
                throw new AggregateException(
                    "Command cancellation reported one or more errors.",
                    failures);
            }
        }

        /// <summary>判断指定命令状态是否已经结束且不可再次推进。</summary>
        /// <param name="state">要判断的命令状态。</param>
        /// <returns>状态为成功、失败或取消时为 true，否则为 false。</returns>
        private static bool IsTerminal(CommandState state)
        {
            return state == CommandState.Succeeded ||
                   state == CommandState.Failed ||
                   state == CommandState.Canceled;
        }

        /// <summary>把命令切换为失败状态，并保留此前已经记录的失败原因。</summary>
        /// <param name="exception">本次观察到的失败异常。</param>
        private void TransitionToFailure(Exception exception)
        {
            if (failure == null)
            {
                failure = exception;
            }
            else if (!ReferenceEquals(failure, exception))
            {
                failure = new AggregateException(failure, exception);
            }

            State = CommandState.Failed;
        }

        /// <summary>取消失败命令的剩余子命令并调用一次失败回调。</summary>
        /// <exception cref="AggregateException">子命令取消或失败回调产生异常时抛出。</exception>
        private void FinalizeFailure()
        {
            if (isFailureFinalized)
            {
                return;
            }

            isFailureFinalized = true;
            List<Exception> cleanupFailures = null;

            try
            {
                childCommands.Cancel();
            }
            catch (Exception exception)
            {
                cleanupFailures = new List<Exception> { exception };
            }

            try
            {
                OnFailed(failure);
            }
            catch (Exception exception)
            {
                if (cleanupFailures == null)
                {
                    cleanupFailures = new List<Exception>();
                }

                cleanupFailures.Add(exception);
            }

            WriteTerminalLog(CommandState.Failed, failure, true);

            if (cleanupFailures != null)
            {
                throw new AggregateException(
                    "Command failure cleanup reported one or more errors.",
                    cleanupFailures);
            }
        }

        /// <summary>记录未处理异常、完成失败清理并将原异常继续抛给调度器。</summary>
        /// <param name="exception">命令回调或子命令执行抛出的未处理异常。</param>
        private void HandleUnexpectedException(Exception exception)
        {
            TransitionToFailure(exception);

            try
            {
                FinalizeFailure();
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "Command execution and failure cleanup both reported errors.",
                    failure,
                    cleanupException);
            }

            ExceptionDispatchInfo.Capture(exception).Throw();
        }

        /// <summary>记录命令开始时刻，并在命令日志分类开启时输出一次 Started 日志。</summary>
        private void RecordStarted()
        {
            hasStarted = true;
            startedTimestamp = Stopwatch.GetTimestamp();

            if (!CoreLog.IsEnabled(LogCategory.Command))
            {
                return;
            }

            Type commandType = GetType();
            string typeName = commandType.FullName ?? commandType.Name;
            CoreLog.Log(
                LogCategory.Command,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "[Command] Started id={0} type='{1}'.",
                    diagnosticId,
                    typeName));
        }

        /// <summary>在命令日志分类开启时输出一次带耗时的终态日志。</summary>
        /// <param name="terminalState">要记录的成功、失败或取消终态。</param>
        /// <param name="exception">失败终态对应的原始异常；非失败终态为 null。</param>
        /// <param name="started">命令进入终态前是否已经开始执行。</param>
        private void WriteTerminalLog(
            CommandState terminalState,
            Exception exception,
            bool started)
        {
            if (isTerminalLogWritten)
            {
                return;
            }

            isTerminalLogWritten = true;
            if (!CoreLog.IsEnabled(LogCategory.Command))
            {
                return;
            }

            Type commandType = GetType();
            string typeName = commandType.FullName ?? commandType.Name;
            double durationMilliseconds = GetDurationMilliseconds();
            switch (terminalState)
            {
                case CommandState.Succeeded:
                    CoreLog.Log(
                        LogCategory.Command,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "[Command] Succeeded id={0} type='{1}' durationMs={2:0.###}.",
                            diagnosticId,
                            typeName,
                            durationMilliseconds));
                    break;
                case CommandState.Failed:
                    CoreLog.Error(
                        LogCategory.Command,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "[Command] Failed id={0} type='{1}' durationMs={2:0.###} exception={3}.",
                            diagnosticId,
                            typeName,
                            durationMilliseconds,
                            exception));
                    break;
                case CommandState.Canceled:
                    CoreLog.Warning(
                        LogCategory.Command,
                        string.Format(
                            CultureInfo.InvariantCulture,
                            "[Command] Canceled id={0} type='{1}' durationMs={2:0.###} started={3}.",
                            diagnosticId,
                            typeName,
                            durationMilliseconds,
                            started ? "true" : "false"));
                    break;
            }
        }

        /// <summary>计算命令从开始执行到当前时刻的单调时钟耗时。</summary>
        /// <returns>已启动命令经过的毫秒数；未启动命令返回零。</returns>
        private double GetDurationMilliseconds()
        {
            if (!hasStarted)
            {
                return 0d;
            }

            long elapsedTicks = Stopwatch.GetTimestamp() - startedTimestamp;
            return elapsedTicks * 1000d / Stopwatch.Frequency;
        }
    }

    /// <summary>保存同一父级下的顺序与并发命令，并统一处理失败后的剩余命令取消。</summary>
    internal sealed class CommandQueue
    {
        /// <summary>保存必须依次完成的命令。</summary>
        private readonly Queue<Command> sequentialCommands;

        /// <summary>保存每帧共同推进的命令。</summary>
        private readonly List<Command> concurrentCommands;

        /// <summary>初始化一个不包含任何命令的队列。</summary>
        public CommandQueue()
        {
            sequentialCommands = new Queue<Command>();
            concurrentCommands = new List<Command>();
        }

        /// <summary>获取当前是否仍有等待或正在执行的命令。</summary>
        public bool HasPendingCommands =>
            sequentialCommands.Count > 0 || concurrentCommands.Count > 0;

        /// <summary>把一个全新命令加入指定队列。</summary>
        /// <param name="command">要加入的命令；不允许为 null，也不能已被调度。</param>
        /// <param name="mode">命令的顺序或并发调度方式。</param>
        public void Enqueue(Command command, CommandQueueMode mode)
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

            command.MarkScheduled();
            if (mode == CommandQueueMode.Sequential)
            {
                sequentialCommands.Enqueue(command);
            }
            else
            {
                concurrentCommands.Add(command);
            }
        }

        /// <summary>推进当前并发集合和顺序队首，并在检测失败时取消其余命令。</summary>
        /// <param name="context">所属调度器的命令执行上下文。</param>
        /// <param name="deltaTime">自上一帧起经过的秒数，允许为零。</param>
        /// <param name="failure">任一命令失败时返回失败原因；成功或未完成时为 null。</param>
        /// <returns>队列已经成功清空或因失败终止时为 true；仍有运行中命令时为 false。</returns>
        public bool Tick(
            CommandContext context,
            float deltaTime,
            out Exception failure)
        {
            failure = null;

            try
            {
                failure = TickConcurrent(context, deltaTime);
                if (failure == null)
                {
                    failure = TickSequential(context, deltaTime);
                }
            }
            catch (Exception executionException)
            {
                RethrowAfterCancel(executionException);
            }

            if (failure != null)
            {
                try
                {
                    Cancel();
                }
                catch (Exception cancellationException)
                {
                    throw new AggregateException(
                        "A command failed and cancellation of the remaining queue also failed.",
                        failure,
                        cancellationException);
                }

                return true;
            }

            return !HasPendingCommands;
        }

        /// <summary>取消并移除当前队列中的全部命令，完整收集各命令的取消异常。</summary>
        /// <exception cref="AggregateException">一个或多个命令取消失败时抛出。</exception>
        public void Cancel()
        {
            Command[] sequentialSnapshot = sequentialCommands.ToArray();
            Command[] concurrentSnapshot = concurrentCommands.ToArray();
            sequentialCommands.Clear();
            concurrentCommands.Clear();

            List<Exception> failures = null;
            CancelSnapshot(concurrentSnapshot, ref failures);
            CancelSnapshot(sequentialSnapshot, ref failures);

            if (failures != null)
            {
                throw new AggregateException(
                    "One or more queued commands failed to cancel.",
                    failures);
            }
        }

        /// <summary>逐一推进全部并发命令并移除已经结束的命令。</summary>
        /// <param name="context">所属调度器的命令执行上下文。</param>
        /// <param name="deltaTime">自上一帧起经过的秒数。</param>
        /// <returns>首个失败或取消原因；没有失败时为 null。</returns>
        private Exception TickConcurrent(CommandContext context, float deltaTime)
        {
            for (int index = 0; index < concurrentCommands.Count;)
            {
                Command command = concurrentCommands[index];
                if (!command.TickInternal(context, deltaTime))
                {
                    index++;
                    continue;
                }

                concurrentCommands.RemoveAt(index);
                Exception terminalFailure = GetTerminalFailure(command);
                if (terminalFailure != null)
                {
                    return terminalFailure;
                }
            }

            return null;
        }

        /// <summary>推进顺序队首，并在同一帧继续处理立即成功的后续命令。</summary>
        /// <param name="context">所属调度器的命令执行上下文。</param>
        /// <param name="deltaTime">自上一帧起经过的秒数。</param>
        /// <returns>首个失败或取消原因；没有失败时为 null。</returns>
        private Exception TickSequential(CommandContext context, float deltaTime)
        {
            while (sequentialCommands.Count > 0)
            {
                Command command = sequentialCommands.Peek();
                if (!command.TickInternal(context, deltaTime))
                {
                    return null;
                }

                sequentialCommands.Dequeue();
                Exception terminalFailure = GetTerminalFailure(command);
                if (terminalFailure != null)
                {
                    return terminalFailure;
                }
            }

            return null;
        }

        /// <summary>把命令的失败或取消终态转换为父队列使用的失败原因。</summary>
        /// <param name="command">已经进入终态的命令。</param>
        /// <returns>失败或取消原因；命令成功时为 null。</returns>
        private static Exception GetTerminalFailure(Command command)
        {
            if (command.State == CommandState.Failed)
            {
                return command.Failure ?? new InvalidOperationException(
                    "A failed command did not provide a failure reason.");
            }

            if (command.State == CommandState.Canceled)
            {
                return new OperationCanceledException(
                    "A queued command was canceled before its parent completed.");
            }

            return null;
        }

        /// <summary>取消快照内尚未结束的每个命令，并把异常追加到共享集合。</summary>
        /// <param name="commands">要取消的稳定命令快照。</param>
        /// <param name="failures">用于累积取消异常的集合；没有异常时允许为 null。</param>
        private static void CancelSnapshot(
            Command[] commands,
            ref List<Exception> failures)
        {
            for (int index = commands.Length - 1; index >= 0; index--)
            {
                try
                {
                    commands[index].CancelInternal();
                }
                catch (Exception exception)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(exception);
                }
            }
        }

        /// <summary>在未处理异常后取消剩余队列，并保留原执行异常。</summary>
        /// <param name="executionException">命令执行期间抛出的原始异常。</param>
        private void RethrowAfterCancel(Exception executionException)
        {
            try
            {
                Cancel();
            }
            catch (Exception cancellationException)
            {
                throw new AggregateException(
                    "Command execution and cancellation both reported errors.",
                    executionException,
                    cancellationException);
            }

            ExceptionDispatchInfo.Capture(executionException).Throw();
        }
    }
}
