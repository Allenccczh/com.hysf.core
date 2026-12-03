using System;
using System.Reflection;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Loading.Tests.EditMode
{
    /// <summary>验证加载命令自动登记、成功累计和进度记录器批次边界。</summary>
    public sealed class LoadProgressTrackerEditModeTests
    {
        /// <summary>保存当前测试注入且默认关闭加载诊断的日志配置。</summary>
        private LogConfig logConfig;

        /// <summary>在每个测试前注入隔离日志配置，并建立一个零进度且允许登记的新批次。</summary>
        [SetUp]
        public void SetUp()
        {
            ModuleManager.ResetForTesting();
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            CoreLog.Configure(logConfig);
            LoadProgressTracker.Instance.Reset();
        }

        /// <summary>在每个测试后清空静态进度和日志配置，避免失败用例污染后续测试。</summary>
        [TearDown]
        public void TearDown()
        {
            try
            {
                ModuleManager.ResetForTesting();
                LoadProgressTracker.Instance.Reset();
            }
            finally
            {
                CoreLog.Configure(null);
                UnityEngine.Object.DestroyImmediate(logConfig);
            }
        }

        /// <summary>验证新批次和显式重置后的归一化进度都为零。</summary>
        [Test]
        public void Reset_ClearsProgressAndAllowsNewBatch()
        {
            ImmediateLoadCommand first = new ImmediateLoadCommand();
            CommandScheduler scheduler = StartScheduler(first);
            scheduler.Tick(0f);
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(1f));

            LoadProgressTracker.Instance.Reset();

            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0f));
            Assert.DoesNotThrow(() => new ImmediateLoadCommand());
        }

        /// <summary>验证构造 LoadCommand 会自动登记其权重，成功后由基类累计完整进度。</summary>
        [Test]
        public void Constructor_RegistersWeightAndSuccessCompletesIt()
        {
            ImmediateLoadCommand command = new ImmediateLoadCommand(2f);
            Assert.That(command.Weight, Is.EqualTo(2f));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0f));

            CommandScheduler scheduler = StartScheduler(command);
            scheduler.Tick(0f);

            Assert.That(command.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(1f));
        }

        /// <summary>验证权重 1 与 3 的顺序命令完成后分别得到 0.25 和 1 的累计进度。</summary>
        [Test]
        public void WeightedCommands_ReportQuarterThenCompleteProgress()
        {
            ImmediateLoadCommand first = new ImmediateLoadCommand(1f);
            DelayedLoadCommand second = new DelayedLoadCommand(3f, 2);
            CommandScheduler scheduler = StartScheduler(first, second);

            scheduler.Tick(0f);
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0.25f).Within(0.000001f));

            scheduler.Tick(0f);
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(1f));
        }

        /// <summary>验证每次成功累计权重都以 Load 分类报告增量、累计量、总量和归一化百分比。</summary>
        [Test]
        public void SuccessfulCommands_LogEachProgressIncreaseWhenEnabled()
        {
            SetLoadLogging(true);
            ImmediateLoadCommand first = new ImmediateLoadCommand(1f);
            DelayedLoadCommand second = new DelayedLoadCommand(1f, 2);
            CommandScheduler scheduler = StartScheduler(first, second);

            LogAssert.Expect(
                LogType.Log,
                "[Load] ProgressAdvanced deltaWeight=1 completedWeight=1 totalWeight=2 progress=50%.");
            scheduler.Tick(0f);

            LogAssert.Expect(
                LogType.Log,
                "[Load] ProgressAdvanced deltaWeight=1 completedWeight=2 totalWeight=2 progress=100%.");
            scheduler.Tick(0f);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证失败和取消终态即使开启 Load 分类也不会伪造成功进度日志。</summary>
        [Test]
        public void FailedAndCanceledCommands_DoNotLogProgressIncrease()
        {
            SetLoadLogging(true);
            FailingLoadCommand failedCommand = new FailingLoadCommand();
            CommandScheduler failedScheduler = StartScheduler(failedCommand);
            failedScheduler.Tick(0f);

            LoadProgressTracker.Instance.Reset();
            DelayedLoadCommand canceledCommand =
                new DelayedLoadCommand(1f, int.MaxValue);
            CommandScheduler canceledScheduler = StartScheduler(canceledCommand);
            canceledScheduler.Tick(0f);
            canceledScheduler.Stop();

            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证成功命令进入终态后继续 Tick 不会重复累计权重。</summary>
        [Test]
        public void SuccessfulCommand_OnlyContributesOnce()
        {
            ImmediateLoadCommand command = new ImmediateLoadCommand();
            CommandScheduler scheduler = StartScheduler(command);

            scheduler.Tick(0f);
            scheduler.Tick(0f);

            Assert.That(command.State, Is.EqualTo(CommandState.Succeeded));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(1f));
        }

        /// <summary>验证预期失败的加载命令不会累计已经登记的权重。</summary>
        [Test]
        public void FailedCommand_DoesNotAdvanceProgress()
        {
            FailingLoadCommand command = new FailingLoadCommand();
            CommandScheduler scheduler = StartScheduler(command);

            scheduler.Tick(0f);

            Assert.That(command.State, Is.EqualTo(CommandState.Failed));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0f));
        }

        /// <summary>验证尚未完成的加载命令被调度器取消时不会累计权重。</summary>
        [Test]
        public void CanceledCommand_DoesNotAdvanceProgress()
        {
            DelayedLoadCommand command = new DelayedLoadCommand(1f, int.MaxValue);
            CommandScheduler scheduler = StartScheduler(command);
            scheduler.Tick(0f);

            scheduler.Stop();

            Assert.That(command.State, Is.EqualTo(CommandState.Canceled));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0f));
        }

        /// <summary>验证 NaN、正负无穷、零和负数权重均在构造时被拒绝。</summary>
        [Test]
        public void Constructor_RejectsNonPositiveAndNonFiniteWeights()
        {
            float[] invalidWeights =
            {
                0f,
                -1f,
                float.NaN,
                float.PositiveInfinity,
                float.NegativeInfinity
            };

            foreach (float invalidWeight in invalidWeights)
            {
                Assert.Throws<ArgumentOutOfRangeException>(
                    () => new ImmediateLoadCommand(invalidWeight));
            }
        }

        /// <summary>验证首次成功累计后拒绝继续构造和登记新的加载命令。</summary>
        [Test]
        public void FirstCompletion_SealsFurtherWeightRegistration()
        {
            ImmediateLoadCommand command = new ImmediateLoadCommand();
            CommandScheduler scheduler = StartScheduler(command);
            scheduler.Tick(0f);

            Assert.Throws<InvalidOperationException>(() => new ImmediateLoadCommand());
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(1f));
        }

        /// <summary>验证内部累计入口会在修改状态前拒绝超过登记剩余量的权重。</summary>
        [Test]
        public void UpdateProgress_RejectsMoreThanRegisteredWeight()
        {
            DelayedLoadCommand command = new DelayedLoadCommand(1f, int.MaxValue);
            MethodInfo updateMethod = typeof(LoadProgressTracker).GetMethod(
                "UpdateProgress",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.That(updateMethod, Is.Not.Null);
            TargetInvocationException invocationException = Assert.Throws<TargetInvocationException>(
                () => updateMethod.Invoke(LoadProgressTracker.Instance, new object[] { 2f }));

            Assert.That(invocationException.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(command.State, Is.EqualTo(CommandState.Created));
            Assert.That(LoadProgressTracker.Instance.Progress, Is.EqualTo(0f));
        }

        /// <summary>验证进度记录器不属于模块生命周期，且旧加载模块、状态和 BeginLoad API 已完全移除。</summary>
        [Test]
        public void LoadingContracts_ExcludeLegacyModuleAndStateTypes()
        {
            Type trackerType = typeof(LoadProgressTracker);
            Assembly runtimeAssembly = trackerType.Assembly;

            Assert.That(typeof(IModule).IsAssignableFrom(trackerType), Is.False);
            Assert.That(trackerType.GetMethod("BeginLoad", BindingFlags.Instance | BindingFlags.Public), Is.Null);
            Assert.That(runtimeAssembly.GetType("Core.Loading.LoadModule"), Is.Null);
            Assert.That(runtimeAssembly.GetType("Core.Loading.LoadState"), Is.Null);
        }

        /// <summary>创建、入队并启动只包含指定根命令的调度器。</summary>
        /// <param name="commands">要按顺序入队的全新命令；不允许包含 <see langword="null"/>。</param>
        /// <returns>已经启动且尚未 Tick 的命令调度器。</returns>
        private static CommandScheduler StartScheduler(params Command[] commands)
        {
            CommandScheduler scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            foreach (Command command in commands)
            {
                scheduler.AddCommand(command);
            }
            return scheduler;
        }

        /// <summary>设置当前测试日志配置中的加载分类开关。</summary>
        /// <param name="enabled">加载进度日志是否允许输出。</param>
        private void SetLoadLogging(bool enabled)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                "loadEnabled",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(logConfig, enabled);
        }

        /// <summary>提供首次 Tick 即成功的测试加载命令。</summary>
        private sealed class ImmediateLoadCommand : LoadCommand
        {
            /// <summary>初始化指定权重的立即成功命令。</summary>
            /// <param name="weight">命令登记与完成时使用的正有限权重。</param>
            public ImmediateLoadCommand(float weight = 1f)
                : base(weight)
            {
            }

            /// <summary>在首次调用时立即报告自身工作完成。</summary>
            /// <param name="context">当前命令上下文；本测试命令不添加子命令。</param>
            /// <param name="deltaTime">自上一帧起经过的秒数；本测试命令不使用。</param>
            /// <returns>始终返回 <see langword="true"/>。</returns>
            protected override bool OnTick(CommandContext context, float deltaTime)
            {
                return true;
            }
        }

        /// <summary>提供在指定 Tick 次数后才成功的测试加载命令。</summary>
        private sealed class DelayedLoadCommand : LoadCommand
        {
            /// <summary>命令成功前需要接收的 Tick 总次数。</summary>
            private readonly int requiredTickCount;

            /// <summary>记录当前已经接收的 Tick 次数。</summary>
            private int tickCount;

            /// <summary>初始化指定权重和完成时机的延迟命令。</summary>
            /// <param name="weight">命令登记与完成时使用的正有限权重。</param>
            /// <param name="requiredTickCount">命令报告成功前所需的 Tick 次数；测试中保证大于零。</param>
            public DelayedLoadCommand(float weight, int requiredTickCount)
                : base(weight)
            {
                this.requiredTickCount = requiredTickCount;
            }

            /// <summary>累计一次 Tick，并在达到指定次数后报告自身工作完成。</summary>
            /// <param name="context">当前命令上下文；本测试命令不添加子命令。</param>
            /// <param name="deltaTime">自上一帧起经过的秒数；本测试命令不使用。</param>
            /// <returns>累计 Tick 次数达到目标时为 <see langword="true"/>。</returns>
            protected override bool OnTick(CommandContext context, float deltaTime)
            {
                tickCount++;
                return tickCount >= requiredTickCount;
            }
        }

        /// <summary>提供首次 Tick 即进入预期失败状态的测试加载命令。</summary>
        private sealed class FailingLoadCommand : LoadCommand
        {
            /// <summary>初始化默认权重的失败测试命令。</summary>
            public FailingLoadCommand()
            {
            }

            /// <summary>把运行中的命令标记为预期失败，且不报告成功完成。</summary>
            /// <param name="context">当前命令上下文；本测试命令不添加子命令。</param>
            /// <param name="deltaTime">自上一帧起经过的秒数；本测试命令不使用。</param>
            /// <returns>始终返回 <see langword="false"/>。</returns>
            protected override bool OnTick(CommandContext context, float deltaTime)
            {
                Fail(new InvalidOperationException("Expected load command failure."));
                return false;
            }
        }
    }
}
