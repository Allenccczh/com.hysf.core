using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证 Tick Command 的根队列、隐式子命令、失败传播和取消行为。</summary>
    public sealed class CommandSchedulerEditModeTests
    {
        /// <summary>保存当前测试使用的临时日志配置，默认关闭命令诊断日志。</summary>
        private LogConfig logConfig;

        /// <summary>为每个测试注入采用字段默认值的日志配置，避免未配置日志入口产生额外错误。</summary>
        [SetUp]
        public void SetUp()
        {
            ModuleManager.ResetForTesting();
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            CoreLog.Configure(logConfig);
        }

        /// <summary>清除日志配置并销毁当前测试创建的临时配置对象。</summary>
        [TearDown]
        public void TearDown()
        {
            try
            {
                ModuleManager.ResetForTesting();
            }
            finally
            {
                CoreLog.Configure(null);
                UnityEngine.Object.DestroyImmediate(logConfig);
            }
        }

        /// <summary>验证顺序根命令逐个执行，并在同帧继续处理立即完成的后续命令。</summary>
        [Test]
        public void SequentialRoots_RunInFifoOrder()
        {
            List<string> trace = new List<string>();
            CommandScheduler scheduler = CommandScheduler.Instance;
            ProbeCommand first = new ProbeCommand("first", trace, ticksToComplete: 2);
            ProbeCommand second = new ProbeCommand("second", trace);
            ModuleManager.Instance.Start();
            scheduler.AddCommand(first);
            scheduler.AddCommand(second);

            scheduler.Tick(0f);
            Assert.That(first.State, Is.EqualTo(CommandState.Running));
            Assert.That(second.State, Is.EqualTo(CommandState.Created));

            scheduler.Tick(0f);

            Assert.That(first.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(second.State, Is.EqualTo(CommandState.Succeeded));
            CollectionAssert.AreEqual(
                new[]
                {
                    "first:start",
                    "first:tick",
                    "first:tick",
                    "first:succeeded",
                    "second:start",
                    "second:tick",
                    "second:succeeded"
                },
                trace);
        }

        /// <summary>验证未启动 Scheduler 拒绝且不标记命令，启动后同一实例仍可成功加入。</summary>
        [Test]
        public void AddCommand_BeforeStartWarnsAndLeavesCommandUnscheduled()
        {
            EnableCommandLogging();
            LogAssert.Expect(
                LogType.Warning,
                new Regex(
                    "^\\[CommandScheduler\\] Rejected command type='" +
                    Regex.Escape(typeof(ProbeCommand).FullName) +
                    "' because the scheduler is not started\\.$"));
            CommandScheduler scheduler = CommandScheduler.Instance;
            ProbeCommand command = new ProbeCommand("command", new List<string>());

            Assert.That(scheduler.AddCommand(command), Is.False);
            Assert.That(command.State, Is.EqualTo(CommandState.Created));

            SetCommandLogging(false);
            ModuleManager.Instance.Start();
            Assert.That(scheduler.AddCommand(command), Is.True);
            scheduler.Tick(0f);
            Assert.That(command.State, Is.EqualTo(CommandState.Succeeded));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证空命令、非法模式和已经接受的命令仍作为编程错误抛出。</summary>
        [Test]
        public void AddCommand_RejectsInvalidArgumentsAndDuplicateInstance()
        {
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            ProbeCommand command = new ProbeCommand("command", new List<string>());

            Assert.Throws<ArgumentNullException>(() => scheduler.AddCommand(null));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => scheduler.AddCommand(command, (CommandQueueMode)999));
            Assert.That(scheduler.AddCommand(command), Is.True);
            Assert.Throws<InvalidOperationException>(() => scheduler.AddCommand(command));
        }

        /// <summary>验证上下文加入的顺序与并发子命令会共同阻止父命令提前完成。</summary>
        [Test]
        public void AddCommand_InCallbackOwnsSequentialAndConcurrentChildren()
        {
            List<string> trace = new List<string>();
            CommandScheduler scheduler = CommandScheduler.Instance;
            ProbeCommand sequential = new ProbeCommand(
                "sequential",
                trace,
                ticksToComplete: 2);
            ProbeCommand concurrent = new ProbeCommand(
                "concurrent",
                trace,
                ticksToComplete: 2);
            ProbeCommand parent = new ProbeCommand(
                "parent",
                trace,
                onStart: context =>
                {
                    scheduler.AddCommand(sequential, CommandQueueMode.Sequential);
                    scheduler.AddCommand(concurrent, CommandQueueMode.Concurrent);
                });
            ModuleManager.Instance.Start();
            scheduler.AddCommand(parent);

            scheduler.Tick(0f);

            Assert.That(parent.State, Is.EqualTo(CommandState.Running));
            Assert.That(sequential.State, Is.EqualTo(CommandState.Running));
            Assert.That(concurrent.State, Is.EqualTo(CommandState.Running));

            scheduler.Tick(0f);

            Assert.That(parent.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(sequential.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(concurrent.State, Is.EqualTo(CommandState.Succeeded));
        }

        /// <summary>验证嵌套回调中的全局 AddCommand 始终归属当前栈顶命令，而不是外层父命令。</summary>
        [Test]
        public void AddCommand_InNestedCallbackUsesStackTopAsParent()
        {
            List<string> trace = new List<string>();
            CommandScheduler scheduler = CommandScheduler.Instance;
            ProbeCommand grandchild = new ProbeCommand("grandchild", trace);
            ProbeCommand child = new ProbeCommand(
                "child",
                trace,
                onStart: context => scheduler.AddCommand(grandchild));
            ProbeCommand parent = new ProbeCommand(
                "parent",
                trace,
                onStart: context => scheduler.AddCommand(child));
            ModuleManager.Instance.Start();
            scheduler.AddCommand(parent);

            scheduler.Tick(0f);

            Assert.That(parent.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(child.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(grandchild.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(
                trace.IndexOf("grandchild:succeeded"),
                Is.LessThan(trace.IndexOf("child:succeeded")));
            Assert.That(
                trace.IndexOf("child:succeeded"),
                Is.LessThan(trace.IndexOf("parent:succeeded")));
        }

        /// <summary>验证预期失败终止根队列并取消尚未执行的命令。</summary>
        [Test]
        public void ExpectedFailure_CancelsRemainingRootCommands()
        {
            List<string> trace = new List<string>();
            InvalidOperationException failure = new InvalidOperationException("expected");
            ProbeCommand failing = new ProbeCommand(
                "failing",
                trace,
                expectedFailure: failure);
            ProbeCommand pending = new ProbeCommand("pending", trace);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(failing);
            scheduler.AddCommand(pending);

            Assert.DoesNotThrow(() => scheduler.Tick(0f));

            Assert.That(failing.State, Is.EqualTo(CommandState.Failed));
            Assert.That(failing.Failure, Is.SameAs(failure));
            Assert.That(pending.State, Is.EqualTo(CommandState.Canceled));
            Assert.That(scheduler.HasPendingCommands, Is.False);
        }

        /// <summary>验证未处理异常恢复执行上下文、取消旧队列，并允许之后调度新流程。</summary>
        [Test]
        public void UnexpectedException_RestoresContextAndAllowsNewQueue()
        {
            List<string> trace = new List<string>();
            ProbeCommand throwing = new ProbeCommand(
                "throwing",
                trace,
                unexpectedFailure: new InvalidOperationException("unexpected"));
            ProbeCommand canceled = new ProbeCommand("canceled", trace);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(throwing);
            scheduler.AddCommand(canceled);

            Assert.Throws<InvalidOperationException>(() => scheduler.Tick(0f));
            Assert.That(throwing.State, Is.EqualTo(CommandState.Failed));
            Assert.That(canceled.State, Is.EqualTo(CommandState.Canceled));

            ProbeCommand recovery = new ProbeCommand("recovery", trace);
            scheduler.AddCommand(recovery);
            scheduler.Tick(0f);

            Assert.That(recovery.State, Is.EqualTo(CommandState.Succeeded));
        }

        /// <summary>验证调度器停止会取消运行中与等待中的全部命令。</summary>
        [Test]
        public void Stop_CancelsAllPendingCommands()
        {
            List<string> trace = new List<string>();
            ProbeCommand running = new ProbeCommand(
                "running",
                trace,
                ticksToComplete: 3);
            ProbeCommand pending = new ProbeCommand("pending", trace);
            ModuleManager manager = ModuleManager.Instance;
            CommandScheduler scheduler = CommandScheduler.Instance;
            manager.Start();
            scheduler.AddCommand(running);
            scheduler.AddCommand(pending);
            manager.Tick(0f);

            manager.Stop();

            Assert.That(running.State, Is.EqualTo(CommandState.Canceled));
            Assert.That(pending.State, Is.EqualTo(CommandState.Canceled));
            Assert.That(scheduler.IsStarted, Is.False);
            Assert.That(scheduler.HasPendingCommands, Is.False);
        }

        /// <summary>验证成功的根命令和子命令分别只记录一次开始与成功终态，并包含诊断字段。</summary>
        [Test]
        public void LifecycleLogs_SuccessfulRootAndChildEmitOneStartAndTerminalEach()
        {
            EnableCommandLogging();
            Regex startedPattern = CreateStartedLogPattern();
            Regex succeededPattern = CreateTerminalLogPattern("Succeeded");
            LogAssert.Expect(LogType.Log, startedPattern);
            LogAssert.Expect(LogType.Log, startedPattern);
            LogAssert.Expect(LogType.Log, succeededPattern);
            LogAssert.Expect(LogType.Log, succeededPattern);

            List<string> trace = new List<string>();
            ProbeCommand child = new ProbeCommand("child", trace);
            ProbeCommand parent = new ProbeCommand(
                "parent",
                trace,
                onStart: context => context.Enqueue(child));
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(parent);

            scheduler.Tick(0f);

            Assert.That(parent.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(child.State, Is.EqualTo(CommandState.Succeeded));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证失败命令在清理完成后只记录一次带原始异常文本的错误终态。</summary>
        [Test]
        public void LifecycleLogs_FailedCommandEmitsOneStartAndFailedTerminal()
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(
                LogType.Error,
                CreateFailedLogPattern("System.InvalidOperationException: expected"));

            List<string> trace = new List<string>();
            ProbeCommand command = new ProbeCommand(
                "failing",
                trace,
                expectedFailure: new InvalidOperationException("expected"));
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);

            scheduler.Tick(0f);

            Assert.That(command.State, Is.EqualTo(CommandState.Failed));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证调度器停止时分别记录从未启动和运行中命令，不约束两种取消日志的相对顺序。</summary>
        [Test]
        public void LifecycleLogs_CanceledCommandsReportWhetherTheyStarted()
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(LogType.Warning, CreateCanceledLogPattern(false));
            LogAssert.Expect(LogType.Warning, CreateCanceledLogPattern(true));

            List<string> trace = new List<string>();
            ProbeCommand running = new ProbeCommand(
                "running",
                trace,
                ticksToComplete: 3);
            ProbeCommand pending = new ProbeCommand("pending", trace);
            ModuleManager manager = ModuleManager.Instance;
            CommandScheduler scheduler = CommandScheduler.Instance;
            manager.Start();
            scheduler.AddCommand(running);
            scheduler.AddCommand(pending);
            manager.Tick(0f);

            manager.Stop();

            Assert.That(running.State, Is.EqualTo(CommandState.Canceled));
            Assert.That(pending.State, Is.EqualTo(CommandState.Canceled));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证 OnStart 或 OnTick 的未处理异常只产生 Started 和 Failed，并继续抛出原异常。</summary>
        /// <param name="throwFromStart">为 true 时从 OnStart 抛错；为 false 时从 OnTick 抛错。</param>
        /// <param name="failureMessage">用于区分本次异常来源的消息。</param>
        [TestCase(true, "unexpected-start")]
        [TestCase(false, "unexpected-tick")]
        public void LifecycleLogs_UnhandledStartOrTickExceptionEmitsOnlyFailed(
            bool throwFromStart,
            string failureMessage)
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(
                LogType.Error,
                CreateFailedLogPattern(
                    "System.InvalidOperationException: " + failureMessage));

            List<string> trace = new List<string>();
            InvalidOperationException failure =
                new InvalidOperationException(failureMessage);
            Action<CommandContext> startAction = null;
            Exception tickFailure = failure;
            if (throwFromStart)
            {
                startAction = context => throw failure;
                tickFailure = null;
            }

            ProbeCommand command = new ProbeCommand(
                "throwing",
                trace,
                onStart: startAction,
                unexpectedFailure: tickFailure);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);

            InvalidOperationException observed = Assert.Throws<InvalidOperationException>(
                () => scheduler.Tick(0f));

            Assert.That(observed, Is.SameAs(failure));
            Assert.That(command.State, Is.EqualTo(CommandState.Failed));
            Assert.That(command.Failure, Is.SameAs(failure));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证 OnSucceeded 抛错前不会记录成功，最终只记录 Failed 并继续抛出原异常。</summary>
        [Test]
        public void LifecycleLogs_SucceededCallbackExceptionEmitsOnlyFailed()
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(
                LogType.Error,
                CreateFailedLogPattern(
                    "System.InvalidOperationException: succeeded-callback"));

            List<string> trace = new List<string>();
            InvalidOperationException failure =
                new InvalidOperationException("succeeded-callback");
            ProbeCommand command = new ProbeCommand(
                "throwing",
                trace,
                succeededCallbackFailure: failure);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);

            InvalidOperationException observed = Assert.Throws<InvalidOperationException>(
                () => scheduler.Tick(0f));

            Assert.That(observed, Is.SameAs(failure));
            Assert.That(command.State, Is.EqualTo(CommandState.Failed));
            Assert.That(command.Failure, Is.SameAs(failure));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证 OnFailed 抛错时仍只记录一次 Failed，并保留既有聚合异常传播。</summary>
        [Test]
        public void LifecycleLogs_FailedCallbackExceptionEmitsOneFailedAndAggregates()
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(
                LogType.Error,
                CreateFailedLogPattern(
                    "System.InvalidOperationException: expected-failure"));

            List<string> trace = new List<string>();
            InvalidOperationException expectedFailure =
                new InvalidOperationException("expected-failure");
            InvalidOperationException callbackFailure =
                new InvalidOperationException("failed-callback");
            ProbeCommand command = new ProbeCommand(
                "failing",
                trace,
                expectedFailure: expectedFailure,
                failedCallbackFailure: callbackFailure);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);

            AggregateException observed = Assert.Throws<AggregateException>(
                () => scheduler.Tick(0f));

            Assert.That(command.State, Is.EqualTo(CommandState.Failed));
            Assert.That(command.Failure, Is.SameAs(expectedFailure));
            CollectionAssert.Contains(
                observed.Flatten().InnerExceptions,
                callbackFailure);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证 OnCanceled 抛错时仍只记录一次 Canceled，并保留既有聚合异常传播。</summary>
        [Test]
        public void LifecycleLogs_CanceledCallbackExceptionEmitsOneCanceledAndAggregates()
        {
            EnableCommandLogging();
            LogAssert.Expect(LogType.Log, CreateStartedLogPattern());
            LogAssert.Expect(LogType.Warning, CreateCanceledLogPattern(true));

            List<string> trace = new List<string>();
            InvalidOperationException callbackFailure =
                new InvalidOperationException("canceled-callback");
            ProbeCommand command = new ProbeCommand(
                "canceling",
                trace,
                ticksToComplete: 2,
                canceledCallbackFailure: callbackFailure);
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);
            scheduler.Tick(0f);

            AggregateException observed = Assert.Throws<AggregateException>(
                scheduler.Stop);

            Assert.That(command.State, Is.EqualTo(CommandState.Canceled));
            CollectionAssert.Contains(
                observed.Flatten().InnerExceptions,
                callbackFailure);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>开启当前临时配置中的命令生命周期日志分类。</summary>
        private void EnableCommandLogging()
        {
            SetCommandLogging(true);
        }

        /// <summary>设置当前临时配置中的命令生命周期日志分类。</summary>
        /// <param name="enabled">命令分类是否允许实际写入 Unity Console。</param>
        private void SetCommandLogging(bool enabled)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                "commandEnabled",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(logConfig, enabled);
        }

        /// <summary>创建匹配测试命令 Started 日志及其诊断编号和完整类型名的正则表达式。</summary>
        /// <returns>匹配一个完整 Started 日志的正则表达式。</returns>
        private static Regex CreateStartedLogPattern()
        {
            return new Regex(
                "^\\[Command\\] Started id=[0-9]+ type='" +
                Regex.Escape(typeof(ProbeCommand).FullName) +
                "'\\.$");
        }

        /// <summary>创建匹配测试命令指定终态及其诊断字段的正则表达式。</summary>
        /// <param name="terminalName">终态日志名称，例如 Succeeded。</param>
        /// <returns>匹配一个完整成功终态日志的正则表达式。</returns>
        private static Regex CreateTerminalLogPattern(string terminalName)
        {
            return new Regex(
                "^\\[Command\\] " + Regex.Escape(terminalName) +
                " id=[0-9]+ type='" + Regex.Escape(typeof(ProbeCommand).FullName) +
                "' durationMs=[0-9]+(?:\\.[0-9]+)?\\.$");
        }

        /// <summary>创建匹配失败终态及异常首行的正则表达式，只把首行作为跨 Unity 版本稳定合同。</summary>
        /// <param name="exceptionText">失败日志必须包含的异常类型和消息文本。</param>
        /// <returns>匹配一个完整失败终态日志的正则表达式。</returns>
        private static Regex CreateFailedLogPattern(string exceptionText)
        {
            return new Regex(
                "^\\[Command\\] Failed id=[0-9]+ type='" +
                Regex.Escape(typeof(ProbeCommand).FullName) +
                "' durationMs=[0-9]+(?:\\.[0-9]+)? exception=" +
                Regex.Escape(exceptionText));
        }

        /// <summary>创建匹配取消终态及命令是否已启动字段的正则表达式。</summary>
        /// <param name="started">期望日志记录的启动状态。</param>
        /// <returns>匹配一个完整取消终态日志的正则表达式。</returns>
        private static Regex CreateCanceledLogPattern(bool started)
        {
            return new Regex(
                "^\\[Command\\] Canceled id=[0-9]+ type='" +
                Regex.Escape(typeof(ProbeCommand).FullName) +
                "' durationMs=[0-9]+(?:\\.[0-9]+)? started=" +
                (started ? "true" : "false") +
                "\\.$");
        }

        /// <summary>提供可记录状态、延迟完成以及模拟预期或未处理失败的测试命令。</summary>
        private sealed class ProbeCommand : Command
        {
            /// <summary>保存写入执行记录时使用的命令名称。</summary>
            private readonly string name;

            /// <summary>保存共享执行记录列表。</summary>
            private readonly IList<string> trace;

            /// <summary>保存命令自身成功前需要执行的 Tick 次数。</summary>
            private readonly int ticksToComplete;

            /// <summary>保存启动时执行的附加回调；允许为 null。</summary>
            private readonly Action<CommandContext> startAction;

            /// <summary>保存命令应通过 Fail 报告的预期失败；允许为 null。</summary>
            private readonly Exception expectedFailure;

            /// <summary>保存命令应直接抛出的未处理异常；允许为 null。</summary>
            private readonly Exception unexpectedFailure;

            /// <summary>保存 OnSucceeded 回调应抛出的异常；允许为 null。</summary>
            private readonly Exception succeededCallbackFailure;

            /// <summary>保存 OnFailed 回调应抛出的异常；允许为 null。</summary>
            private readonly Exception failedCallbackFailure;

            /// <summary>保存 OnCanceled 回调应抛出的异常；允许为 null。</summary>
            private readonly Exception canceledCallbackFailure;

            /// <summary>记录命令自身已经执行的 Tick 次数。</summary>
            private int tickCount;

            /// <summary>初始化一个按配置记录和完成的测试命令。</summary>
            /// <param name="name">写入记录的命令名称。</param>
            /// <param name="trace">接收执行记录的共享列表。</param>
            /// <param name="ticksToComplete">成功前需要的 Tick 次数，必须大于零。</param>
            /// <param name="onStart">启动时执行的附加回调；允许为 null。</param>
            /// <param name="expectedFailure">通过 Fail 报告的预期失败；允许为 null。</param>
            /// <param name="unexpectedFailure">从 OnTick 直接抛出的未处理异常；允许为 null。</param>
            /// <param name="succeededCallbackFailure">OnSucceeded 回调应抛出的异常；允许为 null。</param>
            /// <param name="failedCallbackFailure">OnFailed 回调应抛出的异常；允许为 null。</param>
            /// <param name="canceledCallbackFailure">OnCanceled 回调应抛出的异常；允许为 null。</param>
            public ProbeCommand(
                string name,
                IList<string> trace,
                int ticksToComplete = 1,
                Action<CommandContext> onStart = null,
                Exception expectedFailure = null,
                Exception unexpectedFailure = null,
                Exception succeededCallbackFailure = null,
                Exception failedCallbackFailure = null,
                Exception canceledCallbackFailure = null)
            {
                if (ticksToComplete <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(ticksToComplete));
                }

                this.name = name;
                this.trace = trace;
                this.ticksToComplete = ticksToComplete;
                startAction = onStart;
                this.expectedFailure = expectedFailure;
                this.unexpectedFailure = unexpectedFailure;
                this.succeededCallbackFailure = succeededCallbackFailure;
                this.failedCallbackFailure = failedCallbackFailure;
                this.canceledCallbackFailure = canceledCallbackFailure;
            }

            /// <inheritdoc/>
            protected override void OnStart(CommandContext context)
            {
                trace.Add($"{name}:start");
                startAction?.Invoke(context);
            }

            /// <inheritdoc/>
            protected override bool OnTick(CommandContext context, float deltaTime)
            {
                trace.Add($"{name}:tick");
                if (unexpectedFailure != null)
                {
                    throw unexpectedFailure;
                }

                if (expectedFailure != null)
                {
                    Fail(expectedFailure);
                    return false;
                }

                tickCount++;
                return tickCount >= ticksToComplete;
            }

            /// <inheritdoc/>
            protected override void OnSucceeded()
            {
                trace.Add($"{name}:succeeded");
                if (succeededCallbackFailure != null)
                {
                    throw succeededCallbackFailure;
                }
            }

            /// <inheritdoc/>
            protected override void OnFailed(Exception exception)
            {
                trace.Add($"{name}:failed");
                if (failedCallbackFailure != null)
                {
                    throw failedCallbackFailure;
                }
            }

            /// <inheritdoc/>
            protected override void OnCanceled()
            {
                trace.Add($"{name}:canceled");
                if (canceledCallbackFailure != null)
                {
                    throw canceledCallbackFailure;
                }
            }
        }
    }
}
