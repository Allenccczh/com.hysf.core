using System;
using System.Collections.Generic;
using System.Linq;
using Core.Common.Commands;
using Core.Common.Modules;
using NUnit.Framework;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证模块单例自动登记、迟启动边界、生命周期顺序和失败回滚。</summary>
    public sealed class ModuleManagerEditModeTests
    {
        /// <summary>在每个测试前清除全局 Manager 与生产 Module 单例。</summary>
        [SetUp]
        public void SetUp()
        {
            ModuleManager.ResetForTesting();
        }

        /// <summary>在每个测试后再次清除全局状态，避免失败用例污染后续测试。</summary>
        [TearDown]
        public void TearDown()
        {
            ModuleManager.ResetForTesting();
        }

        /// <summary>验证模块按登记顺序启动和 Tick，并按逆序停止。</summary>
        [Test]
        public void Lifecycle_UsesRegistrationAndReverseStopOrder()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(new RecordingModule<FirstTag>("first", trace));
            manager.RegisterForTesting(new RecordingModule<SecondTag>("second", trace));

            manager.Start();
            manager.Tick(0.25f);
            manager.Stop();

            CollectionAssert.AreEqual(
                new[]
                {
                    "first:start",
                    "second:start",
                    "first:tick",
                    "second:tick",
                    "second:stop",
                    "first:stop"
                },
                trace);
            Assert.That(manager.IsStarted, Is.False);
        }

        /// <summary>验证同一具体运行时类型的第二个模块登记会被拒绝。</summary>
        [Test]
        public void Registration_RejectsDuplicateRuntimeType()
        {
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(
                new RecordingModule<FirstTag>("first", new List<string>()));

            Assert.Throws<InvalidOperationException>(
                () => manager.RegisterForTesting(
                    new RecordingModule<FirstTag>("duplicate", new List<string>())));
        }

        /// <summary>验证 Manager 启动后登记的模块直到下一次 Tick 开头才启动，并在同 Tick 更新。</summary>
        [Test]
        public void LateRegistration_StartsAtNextTickAndTicksImmediately()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.Start();
            manager.RegisterForTesting(new RecordingModule<FirstTag>("late", trace));

            Assert.That(trace, Is.Empty);
            manager.Tick(0f);

            CollectionAssert.AreEqual(new[] { "late:start", "late:tick" }, trace);
        }

        /// <summary>验证初始 Start 回调中新登记的模块也必须等待第一次 Tick。</summary>
        [Test]
        public void StartCallbackRegistration_DefersUntilNextTick()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(
                new RecordingModule<FirstTag>(
                    "first",
                    trace,
                    onStart: () => manager.RegisterForTesting(
                        new RecordingModule<SecondTag>("second", trace))));

            manager.Start();
            CollectionAssert.AreEqual(new[] { "first:start" }, trace);

            manager.Tick(0f);
            CollectionAssert.AreEqual(
                new[]
                {
                    "first:start",
                    "second:start",
                    "first:tick",
                    "second:tick"
                },
                trace);
        }

        /// <summary>验证当前 Tick 回调中新登记的模块不改变当前遍历，并推迟到再下一次 Tick。</summary>
        [Test]
        public void TickCallbackRegistration_DefersUntilFollowingTick()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            bool registered = false;
            manager.RegisterForTesting(
                new RecordingModule<FirstTag>(
                    "first",
                    trace,
                    onTick: () =>
                    {
                        if (registered)
                        {
                            return;
                        }

                        registered = true;
                        manager.RegisterForTesting(
                            new RecordingModule<SecondTag>("second", trace));
                    }));
            manager.Start();

            manager.Tick(0f);
            CollectionAssert.AreEqual(new[] { "first:start", "first:tick" }, trace);

            manager.Tick(0f);
            CollectionAssert.AreEqual(
                new[]
                {
                    "first:start",
                    "first:tick",
                    "second:start",
                    "first:tick",
                    "second:tick"
                },
                trace);
        }

        /// <summary>验证初始启动失败会逆序停止已经成功启动的模块并回到未启动状态。</summary>
        [Test]
        public void StartFailure_RollsBackStartedModules()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(new RecordingModule<FirstTag>("first", trace));
            manager.RegisterForTesting(
                new RecordingModule<SecondTag>("second", trace, failOnStart: true));

            Assert.Throws<InvalidOperationException>(() => manager.Start());

            CollectionAssert.AreEqual(
                new[] { "first:start", "second:start", "first:stop" },
                trace);
            Assert.That(manager.IsStarted, Is.False);
        }

        /// <summary>验证迟登记模块启动失败会回滚此前运行模块并使 Manager 回到未启动状态。</summary>
        [Test]
        public void LateStartFailure_RollsBackAllStartedModules()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(new RecordingModule<FirstTag>("first", trace));
            manager.Start();
            manager.RegisterForTesting(
                new RecordingModule<SecondTag>("late", trace, failOnStart: true));

            Assert.Throws<InvalidOperationException>(() => manager.Tick(0f));

            CollectionAssert.AreEqual(
                new[] { "first:start", "late:start", "first:stop" },
                trace);
            Assert.That(manager.IsStarted, Is.False);
        }

        /// <summary>验证 Stop 不会调用尚未经过迟启动阶段的待处理模块。</summary>
        [Test]
        public void Stop_DoesNotStopPendingModule()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.Start();
            manager.RegisterForTesting(new RecordingModule<FirstTag>("pending", trace));

            manager.Stop();

            Assert.That(trace, Is.Empty);
        }

        /// <summary>验证 Stop 会尝试全部已启动模块，并按逆序聚合每个停止失败。</summary>
        [Test]
        public void Stop_AggregatesFailuresAfterStoppingEveryStartedModule()
        {
            List<string> trace = new List<string>();
            ModuleManager manager = ModuleManager.CreateForTesting();
            manager.RegisterForTesting(
                new RecordingModule<FirstTag>("first", trace, failOnStop: true));
            manager.RegisterForTesting(
                new RecordingModule<SecondTag>("second", trace, failOnStop: true));
            manager.Start();

            AggregateException exception = Assert.Throws<AggregateException>(manager.Stop);

            Assert.That(exception.InnerExceptions.Count, Is.EqualTo(2));
            CollectionAssert.AreEqual(
                new[]
                {
                    "first:start",
                    "second:start",
                    "second:stop",
                    "first:stop"
                },
                trace);
        }

        /// <summary>验证生产 Scheduler 通过 Module 泛型基类自动登记，且会话重置后产生全新实例。</summary>
        [Test]
        public void ProductionModule_AutoRegistersAndResetsSingleton()
        {
            ModuleManager firstManager = ModuleManager.Instance;
            CommandScheduler firstScheduler = CommandScheduler.Instance;

            Assert.That(
                firstManager.GetRequired<CommandScheduler>(),
                Is.SameAs(firstScheduler));

            ModuleManager.ResetForTesting();
            ModuleManager secondManager = ModuleManager.Instance;
            CommandScheduler secondScheduler = CommandScheduler.Instance;

            Assert.That(secondManager, Is.Not.SameAs(firstManager));
            Assert.That(secondScheduler, Is.Not.SameAs(firstScheduler));
            Assert.That(
                secondManager.GetRequired<CommandScheduler>(),
                Is.SameAs(secondScheduler));
        }

        /// <summary>验证 Core 生产程序集中的每个具体 IModule 都经对应的 Module 泛型基类实现。</summary>
        [Test]
        public void ProductionModules_InheritModuleOfSelf()
        {
            Type[] moduleTypes = typeof(IModule).Assembly.GetTypes()
                .Where(type =>
                    type.IsClass &&
                    !type.IsAbstract &&
                    typeof(IModule).IsAssignableFrom(type))
                .ToArray();

            Assert.That(moduleTypes, Is.Not.Empty);
            foreach (Type moduleType in moduleTypes)
            {
                Type expectedBase = typeof(Module<>).MakeGenericType(moduleType);
                Assert.That(
                    expectedBase.IsAssignableFrom(moduleType),
                    Is.True,
                    moduleType.FullName);
            }
        }

        /// <summary>区分第一个测试模块的具体类型。</summary>
        private sealed class FirstTag
        {
        }

        /// <summary>区分第二个测试模块的具体类型。</summary>
        private sealed class SecondTag
        {
        }

        /// <summary>把模块生命周期调用记录到共享列表，并按配置执行回调或模拟失败。</summary>
        /// <typeparam name="TTag">用于生成不同具体模块类型的空标记类型。</typeparam>
        private sealed class RecordingModule<TTag> : IModule
        {
            /// <summary>保存写入生命周期记录时使用的模块名称。</summary>
            private readonly string name;

            /// <summary>保存共享生命周期记录列表。</summary>
            private readonly IList<string> trace;

            /// <summary>指示启动回调是否应抛出测试异常。</summary>
            private readonly bool failOnStart;

            /// <summary>指示停止回调是否应抛出测试异常。</summary>
            private readonly bool failOnStop;

            /// <summary>保存启动时执行的附加回调；允许为空。</summary>
            private readonly Action onStart;

            /// <summary>保存 Tick 时执行的附加回调；允许为空。</summary>
            private readonly Action onTick;

            /// <summary>初始化一个可记录、回调并按配置失败的测试模块。</summary>
            /// <param name="name">写入记录的模块名称。</param>
            /// <param name="trace">接收生命周期记录的共享列表。</param>
            /// <param name="failOnStart">为 true 时在 Start 中抛出测试异常。</param>
            /// <param name="failOnStop">为 true 时在 Stop 中抛出测试异常。</param>
            /// <param name="onStart">Start 记录后执行的附加回调；允许为空。</param>
            /// <param name="onTick">Tick 记录后执行的附加回调；允许为空。</param>
            public RecordingModule(
                string name,
                IList<string> trace,
                bool failOnStart = false,
                bool failOnStop = false,
                Action onStart = null,
                Action onTick = null)
            {
                this.name = name;
                this.trace = trace;
                this.failOnStart = failOnStart;
                this.failOnStop = failOnStop;
                this.onStart = onStart;
                this.onTick = onTick;
            }

            /// <inheritdoc/>
            public void Start()
            {
                trace.Add($"{name}:start");
                onStart?.Invoke();
                if (failOnStart)
                {
                    throw new InvalidOperationException($"{name} start failed");
                }
            }

            /// <inheritdoc/>
            public void Tick(float deltaTime)
            {
                trace.Add($"{name}:tick");
                onTick?.Invoke();
            }

            /// <inheritdoc/>
            public void Stop()
            {
                trace.Add($"{name}:stop");
                if (failOnStop)
                {
                    throw new InvalidOperationException($"{name} stop failed");
                }
            }
        }
    }
}
