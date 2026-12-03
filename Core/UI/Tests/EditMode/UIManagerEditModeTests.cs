using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Core.UI.Tests.EditMode
{
    /// <summary>验证通用 UIManager 的单例、场景接管、FIFO、缓存、生命周期、取消、事件与资源所有权合同。</summary>
    public sealed class UIManagerEditModeTests
    {
        /// <summary>当前测试创建的 Manager 根对象。</summary>
        private GameObject managerRoot;

        /// <summary>当前测试驱动的 UIManager。</summary>
        private UIManager manager;

        /// <summary>当前测试使用的可控实例加载与归还替身。</summary>
        private FakeUIResourceAccess resourceAccess;

        /// <summary>用于关闭 UI 分类输出以避免预期失败污染测试日志的配置。</summary>
        private LogConfig logConfig;

        /// <summary>在每个测试前建立隔离的 Manager、资源替身和关闭 UI 日志的配置。</summary>
        [SetUp]
        public void SetUp()
        {
            UIManager.ResetSessionState();
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            SetPrivateField(logConfig, "uiEnabled", false);
            CoreLog.Configure(logConfig);

            resourceAccess = new FakeUIResourceAccess();
            managerRoot = new GameObject("CoreUIManagerEditModeTest");
            manager = managerRoot.AddComponent<UIManager>();
            if (!UIManager.TryGetInstance(out UIManager ignored))
            {
                InvokeLifecycle(manager, "Awake");
            }

            manager.ConfigureResourceAccessForTesting(
                resourceAccess.LoadAsync,
                resourceAccess.Release);
        }

        /// <summary>销毁测试对象、复位静态单例和日志配置，并清理未归还的测试 GameObject。</summary>
        [TearDown]
        public void TearDown()
        {
            try
            {
                if (managerRoot != null)
                {
                    InvokeLifecycle(manager, "OnDestroy");
                    Object.DestroyImmediate(managerRoot);
                }
            }
            finally
            {
                UIManager.ResetSessionState();
                CoreLog.Configure(null);
                if (logConfig != null)
                {
                    Object.DestroyImmediate(logConfig);
                }

                resourceAccess.DestroyRemainingObjects();
            }
        }

        /// <summary>验证有效实例可查询，而子系统重置会清除静态槽且不会销毁场景组件。</summary>
        [Test]
        public void SingletonRegistration_ResetClearsStaticSlot()
        {
            Assert.That(UIManager.Instance, Is.SameAs(manager));
            Assert.That(UIManager.TryGetInstance(out UIManager current), Is.True);
            Assert.That(current, Is.SameAs(manager));

            UIManager.ResetSessionState();

            Assert.That(UIManager.TryGetInstance(out current), Is.False);
            Assert.That(current, Is.Null);
            Assert.Throws<InvalidOperationException>(() =>
            {
                UIManager ignored = UIManager.Instance;
            });
            Assert.That(manager.Events, Is.Not.Null);
        }

        /// <summary>验证第二个场景 Manager 在 Awake 时直接抛出配置异常，且不替换现有实例。</summary>
        [Test]
        public void Awake_WithDuplicateManager_ThrowsAndPreservesOriginal()
        {
            GameObject duplicateRoot = new GameObject("DuplicateCoreUIManager");
            duplicateRoot.SetActive(false);
            UIManager duplicate = duplicateRoot.AddComponent<UIManager>();
            MethodInfo awake = typeof(UIManager).GetMethod(
                "Awake",
                BindingFlags.Instance | BindingFlags.NonPublic);

            TargetInvocationException exception = Assert.Throws<TargetInvocationException>(
                () => awake.Invoke(duplicate, null));

            Assert.That(exception.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(UIManager.Instance, Is.SameAs(manager));
            Object.DestroyImmediate(duplicateRoot);
        }

        /// <summary>验证场景实例接管会先写入参数，再完成挂载、打开、栈提交和事件发布。</summary>
        [Test]
        public void OpenSceneUI_TypedParametersPrecedeOpenedAndCommitHierarchyStackAndEvent()
        {
            GameObject originalParent = resourceAccess.CreateObject("OriginalSceneUIParent");
            ParameterUI sceneUI = resourceAccess.CreateUI<ParameterUI>("SceneParameterUI")
                .GetComponent<ParameterUI>();
            sceneUI.transform.SetParent(originalParent.transform, false);
            sceneUI.gameObject.SetActive(false);
            resourceAccess.CreateObject("ExistingManagerChild").transform.SetParent(
                manager.transform,
                false);

            bool eventObservedCommittedState = false;
            manager.Events.Subscribe<UIOpenedEvent>(message =>
            {
                eventObservedCommittedState = message.Address == "ui/scene-parameter" &&
                    ReferenceEquals(message.UI, sceneUI) &&
                    manager.IsOpen(message.Address) &&
                    ReferenceEquals(manager.TopUI, sceneUI);
            });

            ParameterUI opened = manager.OpenSceneUI<ParameterUI, TestParameters>(
                "ui/scene-parameter",
                sceneUI,
                new TestParameters(17));

            Assert.That(opened, Is.SameAs(sceneUI));
            Assert.That(sceneUI.CallbackOrder, Is.EqualTo(new[] { "Parameters:17", "Opened" }));
            Assert.That(sceneUI.transform.parent, Is.SameAs(manager.transform));
            Assert.That(sceneUI.transform.GetSiblingIndex(),
                Is.EqualTo(manager.transform.childCount - 1));
            Assert.That(sceneUI.gameObject.activeSelf, Is.True);
            Assert.That(sceneUI.IsOpen, Is.True);
            Assert.That(manager.GetStackSnapshot(), Is.EqualTo(new UIBase[] { sceneUI }));
            Assert.That(eventObservedCommittedState, Is.True);
            Assert.That(resourceAccess.LoadCount, Is.Zero);
        }

        /// <summary>验证同键异实例及同实例异键均被拒绝，且不会改变已提交场景记录。</summary>
        [Test]
        public void OpenSceneUI_ConflictingKeyOrInstanceReturnsNullAndPreservesRecord()
        {
            TestUI first = resourceAccess.CreateUI<TestUI>("FirstSceneUI")
                .GetComponent<TestUI>();
            TestUI second = resourceAccess.CreateUI<TestUI>("SecondSceneUI")
                .GetComponent<TestUI>();

            Assert.That(manager.OpenSceneUI("ui/scene", first), Is.SameAs(first));
            Assert.That(manager.OpenSceneUI("ui/scene", second), Is.Null);
            Assert.That(manager.OpenSceneUI("ui/other", first), Is.Null);

            Assert.That(manager.GetUI<TestUI>("ui/scene"), Is.SameAs(first));
            Assert.That(manager.GetUI<TestUI>("ui/other"), Is.Null);
            Assert.That(manager.TopUI, Is.SameAs(first));
            Assert.That(first.OpenedCount, Is.EqualTo(1));
            Assert.That(second.OpenedCount, Is.Zero);
            Assert.That(resourceAccess.LoadCount, Is.Zero);
        }

        /// <summary>验证场景界面打开回调失败会恢复原父级、层级、激活状态、打开状态和 Manager 记录。</summary>
        [Test]
        public void OpenSceneUI_OnOpenedFailureRollsBackSceneStateWithoutRelease()
        {
            GameObject originalParent = resourceAccess.CreateObject("RollbackSceneParent");
            resourceAccess.CreateObject("RollbackEarlierSibling").transform.SetParent(
                originalParent.transform,
                false);
            TestUI sceneUI = resourceAccess.CreateUI<TestUI>("RollbackSceneUI")
                .GetComponent<TestUI>();
            sceneUI.transform.SetParent(originalParent.transform, false);
            sceneUI.gameObject.SetActive(false);
            int originalSiblingIndex = sceneUI.transform.GetSiblingIndex();
            sceneUI.ThrowOnOpened = true;

            Assert.Throws<InvalidOperationException>(() =>
                manager.OpenSceneUI("ui/scene-rollback", sceneUI));

            Assert.That(sceneUI.transform.parent, Is.SameAs(originalParent.transform));
            Assert.That(sceneUI.transform.GetSiblingIndex(), Is.EqualTo(originalSiblingIndex));
            Assert.That(sceneUI.gameObject.activeSelf, Is.False);
            Assert.That(sceneUI.IsOpen, Is.False);
            Assert.That(manager.GetUI<TestUI>("ui/scene-rollback"), Is.Null);
            Assert.That(manager.TopUI, Is.Null);
            Assert.That(resourceAccess.GetReleaseCount(sceneUI.gameObject), Is.Zero);
        }

        /// <summary>验证缓存场景界面可由现有 OpenAsync 同键重开，而驱逐只停用和移除记录。</summary>
        [UnityTest]
        public IEnumerator SceneUI_CloseReopenAndEvictNeverUseResourceOwnership()
        {
            return RunAsyncTest(async () =>
            {
                TestUI sceneUI = resourceAccess.CreateUI<TestUI>("CachedSceneUI")
                    .GetComponent<TestUI>();
                manager.OpenSceneUI("ui/scene-cache", sceneUI);

                Assert.That(await manager.CloseAsync("ui/scene-cache"), Is.True);
                Assert.That(sceneUI.gameObject.activeSelf, Is.False);
                Assert.That(resourceAccess.GetReleaseCount(sceneUI.gameObject), Is.Zero);

                TestUI reopened = await manager.OpenAsync<TestUI>("ui/scene-cache");
                Assert.That(reopened, Is.SameAs(sceneUI));
                Assert.That(resourceAccess.LoadCount, Is.Zero);
                Assert.That(sceneUI.OpenedCount, Is.EqualTo(2));

                Assert.That(
                    await manager.CloseAsync("ui/scene-cache", destroy: true),
                    Is.True);
                Assert.That(manager.GetUI<TestUI>("ui/scene-cache"), Is.Null);
                Assert.That(sceneUI.gameObject.activeSelf, Is.False);
                Assert.That(sceneUI.gameObject, Is.Not.Null);
                Assert.That(resourceAccess.GetReleaseCount(sceneUI.gameObject), Is.Zero);

                Assert.That(
                    manager.OpenSceneUI("ui/scene-cache", sceneUI),
                    Is.SameAs(sceneUI));
                Assert.That(resourceAccess.LoadCount, Is.Zero);
            });
        }

        /// <summary>验证 ClearAll 对场景实例提交关闭事件并停用对象，但不归还或销毁场景对象。</summary>
        [Test]
        public void ClearAll_SceneUIClosesAndEvictsWithoutReleaseOrDestroy()
        {
            TestUI sceneUI = resourceAccess.CreateUI<TestUI>("ClearedSceneUI")
                .GetComponent<TestUI>();
            bool closedEventObserved = false;
            manager.Events.Subscribe<UIClosedEvent>(message =>
            {
                closedEventObserved = message.Address == "ui/scene-clear" &&
                    message.Destroyed &&
                    !manager.IsOpen(message.Address);
            });
            manager.OpenSceneUI("ui/scene-clear", sceneUI);

            manager.ClearAll();

            Assert.That(sceneUI.IsOpen, Is.False);
            Assert.That(sceneUI.ClosedCount, Is.EqualTo(1));
            Assert.That(sceneUI.gameObject.activeSelf, Is.False);
            Assert.That(sceneUI.gameObject, Is.Not.Null);
            Assert.That(manager.GetUI<TestUI>("ui/scene-clear"), Is.Null);
            Assert.That(resourceAccess.GetReleaseCount(sceneUI.gameObject), Is.Zero);
            Assert.That(closedEventObserved, Is.True);
        }

        /// <summary>验证 Awake 按 Inspector 数组顺序接管初始场景界面并形成一致的层级与打开栈。</summary>
        [Test]
        public void Awake_InitialSceneUIsOpenInConfiguredOrder()
        {
            TestUI first = resourceAccess.CreateUI<TestUI>("InitialSceneFirst")
                .GetComponent<TestUI>();
            TestUI second = resourceAccess.CreateUI<TestUI>("InitialSceneSecond")
                .GetComponent<TestUI>();
            first.gameObject.SetActive(false);
            second.gameObject.SetActive(false);
            PrepareUninitializedManager(
                new[] { "ui/initial-first", "ui/initial-second" },
                new UIBase[] { first, second });

            InvokeLifecycle(manager, "Awake");

            Assert.That(manager.GetStackSnapshot(), Is.EqualTo(new UIBase[] { first, second }));
            Assert.That(first.transform.parent, Is.SameAs(manager.transform));
            Assert.That(second.transform.parent, Is.SameAs(manager.transform));
            Assert.That(first.transform.GetSiblingIndex(), Is.LessThan(second.transform.GetSiblingIndex()));
            Assert.That(first.OpenedCount, Is.EqualTo(1));
            Assert.That(second.OpenedCount, Is.EqualTo(1));
            Assert.That(first.gameObject.activeSelf, Is.True);
            Assert.That(second.gameObject.activeSelf, Is.True);
        }

        /// <summary>验证初始场景列表中的空键、空引用、同节点引用、重复键和重复实例都会令 Awake 明确失败。</summary>
        [Test]
        public void Awake_InvalidInitialSceneUIConfigurationFailsExplicitly()
        {
            TestUI first = resourceAccess.CreateUI<TestUI>("InvalidInitialFirst")
                .GetComponent<TestUI>();
            TestUI second = resourceAccess.CreateUI<TestUI>("InvalidInitialSecond")
                .GetComponent<TestUI>();

            PrepareUninitializedManager(
                new[] { string.Empty },
                new UIBase[] { first });
            AssertAwakeConfigurationFailure(manager);

            PrepareUninitializedManager(
                new[] { "ui/null" },
                new UIBase[] { null });
            AssertAwakeConfigurationFailure(manager);

            PrepareUninitializedManager(Array.Empty<string>(), Array.Empty<UIBase>());
            TestUI managerNodeUI = managerRoot.AddComponent<TestUI>();
            SetPrivateField(
                manager,
                "initialSceneUIs",
                CreateInitialSceneUIEntries(
                    new[] { "ui/manager-node" },
                    new UIBase[] { managerNodeUI }));
            AssertAwakeConfigurationFailure(manager);

            PrepareUninitializedManager(
                new[] { "ui/duplicate", "ui/duplicate" },
                new UIBase[] { first, second });
            AssertAwakeConfigurationFailure(manager);

            PrepareUninitializedManager(
                new[] { "ui/first-key", "ui/second-key" },
                new UIBase[] { first, first });
            AssertAwakeConfigurationFailure(manager);
        }

        /// <summary>验证不同地址严格 FIFO，且首请求失败不会永久阻断后续请求。</summary>
        [UnityTest]
        public IEnumerator OpenAsync_ProcessesStrictFifoAndContinuesAfterFailure()
        {
            return RunAsyncTest(async () =>
            {
                Task<TestUI> first = manager.OpenAsync<TestUI>("ui/first");
                Task<TestUI> second = manager.OpenAsync<TestUI>("ui/second");
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(1));
                Assert.That(resourceAccess.GetInvocation(0).Address, Is.EqualTo("ui/first"));

                InvalidOperationException expected =
                    new InvalidOperationException("Expected first load failure.");
                resourceAccess.Fail(0, expected);
                await AssertTaskThrowsAsync<InvalidOperationException>(first);
                await WaitUntilAsync(() => resourceAccess.LoadCount == 2);
                Assert.That(resourceAccess.GetInvocation(1).Address, Is.EqualTo("ui/second"));

                GameObject secondObject = resourceAccess.CreateUI<TestUI>("SecondUI");
                resourceAccess.Complete(1, secondObject);
                TestUI secondUI = await second;
                Assert.That(secondUI.gameObject, Is.SameAs(secondObject));
            });
        }

        /// <summary>验证相同地址加载期间的重复打开立即返回 null，且不会产生第二次资源请求。</summary>
        [UnityTest]
        public IEnumerator OpenAsync_DuplicateLoadingReturnsNullWithoutSharingTask()
        {
            return RunAsyncTest(async () =>
            {
                Task<TestUI> first = manager.OpenAsync<TestUI>("ui/duplicate");
                Task<TestUI> duplicate = manager.OpenAsync<TestUI>("ui/duplicate");

                Assert.That(duplicate.IsCompleted, Is.True);
                Assert.That(await duplicate, Is.Null);
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(1));

                resourceAccess.Complete(
                    0,
                    resourceAccess.CreateUI<TestUI>("DuplicateUI"));
                Assert.That(await first, Is.Not.Null);
            });
        }

        /// <summary>验证根缺少 UIBase、仅子节点存在、根包含多个以及请求类型不匹配都会归还实例并保留根因。</summary>
        [UnityTest]
        public IEnumerator OpenAsync_InvalidRootContractsReleaseEachInstance()
        {
            return RunAsyncTest(async () =>
            {
                GameObject missing = resourceAccess.CreateObject("MissingRootUI");
                Task<TestUI> missingTask = manager.OpenAsync<TestUI>("ui/missing");
                resourceAccess.Complete(0, missing);
                await AssertTaskThrowsAsync<InvalidOperationException>(missingTask);
                Assert.That(resourceAccess.GetReleaseCount(missing), Is.EqualTo(1));

                GameObject childOnly = resourceAccess.CreateObject("ChildOnlyRoot");
                GameObject child = resourceAccess.CreateObject("ChildUI");
                child.transform.SetParent(childOnly.transform, false);
                child.AddComponent<TestUI>();
                Task<TestUI> childTask = manager.OpenAsync<TestUI>("ui/child-only");
                resourceAccess.Complete(1, childOnly);
                await AssertTaskThrowsAsync<InvalidOperationException>(childTask);
                Assert.That(resourceAccess.GetReleaseCount(childOnly), Is.EqualTo(1));

                GameObject multiple = resourceAccess.CreateObject("MultipleRootUI");
                multiple.AddComponent<TestUI>();
                multiple.AddComponent<SecondaryUI>();
                Task<TestUI> multipleTask = manager.OpenAsync<TestUI>("ui/multiple");
                resourceAccess.Complete(2, multiple);
                await AssertTaskThrowsAsync<InvalidOperationException>(multipleTask);
                Assert.That(resourceAccess.GetReleaseCount(multiple), Is.EqualTo(1));

                GameObject wrong = resourceAccess.CreateUI<SecondaryUI>("WrongTypeUI");
                Task<TestUI> wrongTask = manager.OpenAsync<TestUI>("ui/wrong-type");
                resourceAccess.Complete(3, wrong);
                await AssertTaskThrowsAsync<InvalidOperationException>(wrongTask);
                Assert.That(resourceAccess.GetReleaseCount(wrong), Is.EqualTo(1));
            });
        }

        /// <summary>验证强类型参数先于 OnOpened 写入，且加载实例挂到 Manager 根节点。</summary>
        [UnityTest]
        public IEnumerator OpenAsync_TypedParametersPrecedeOpenedCallback()
        {
            return RunAsyncTest(async () =>
            {
                ParameterUI expected = resourceAccess.CreateUI<ParameterUI>("ParameterUI")
                    .GetComponent<ParameterUI>();
                Task<ParameterUI> opening = manager.OpenAsync<ParameterUI, TestParameters>(
                    "ui/parameter",
                    new TestParameters(7));
                resourceAccess.Complete(0, expected.gameObject);

                ParameterUI opened = await opening;

                Assert.That(opened, Is.SameAs(expected));
                Assert.That(opened.Value, Is.EqualTo(7));
                Assert.That(opened.CallbackOrder, Is.EqualTo(new[] { "Parameters:7", "Opened" }));
                Assert.That(opened.IsOpen, Is.True);
                Assert.That(opened.transform.parent, Is.SameAs(manager.transform));
            });
        }

        /// <summary>验证 OnOpened 根因会传播，且尚未完成打开的实例会从状态中移除并恰好归还一次。</summary>
        [UnityTest]
        public IEnumerator OpenAsync_OnOpenedFailureRollsBackAndReleasesInstance()
        {
            return RunAsyncTest(async () =>
            {
                GameObject instanceObject = resourceAccess.CreateUI<TestUI>("ThrowingOpenedUI");
                TestUI ui = instanceObject.GetComponent<TestUI>();
                ui.ThrowOnOpened = true;
                Task<TestUI> opening = manager.OpenAsync<TestUI>("ui/opened-failure");
                resourceAccess.Complete(0, instanceObject);

                await AssertTaskThrowsAsync<InvalidOperationException>(opening);

                Assert.That(ui.IsOpen, Is.False);
                Assert.That(manager.GetUI<TestUI>("ui/opened-failure"), Is.Null);
                Assert.That(manager.TopUI, Is.Null);
                Assert.That(resourceAccess.GetReleaseCount(instanceObject), Is.EqualTo(1));
            });
        }

        /// <summary>验证活动界面和缓存界面均复用同一实例、刷新参数并移动到层级与打开栈顶。</summary>
        [UnityTest]
        public IEnumerator Reopen_ReusesInstanceRefreshesParametersAndMovesToTop()
        {
            return RunAsyncTest(async () =>
            {
                ParameterUI firstUI = await CompleteOpenAsync<ParameterUI, TestParameters>(
                    "ui/first",
                    new TestParameters(1),
                    resourceAccess.CreateUI<ParameterUI>("FirstUI"));
                TestUI secondUI = await CompleteOpenAsync<TestUI>(
                    "ui/second",
                    resourceAccess.CreateUI<TestUI>("SecondUI"));
                int loadCount = resourceAccess.LoadCount;

                ParameterUI activeReopen = await manager.OpenAsync<ParameterUI, TestParameters>(
                    "ui/first",
                    new TestParameters(2));
                Assert.That(activeReopen, Is.SameAs(firstUI));
                Assert.That(firstUI.Value, Is.EqualTo(2));
                Assert.That(manager.TopUI, Is.SameAs(firstUI));
                Assert.That(firstUI.transform.GetSiblingIndex(),
                    Is.EqualTo(manager.transform.childCount - 1));

                Assert.That(await manager.CloseAsync("ui/first"), Is.True);
                Assert.That(firstUI.gameObject.activeSelf, Is.False);
                Assert.That(manager.TopUI, Is.SameAs(secondUI));

                ParameterUI cachedReopen = await manager.OpenAsync<ParameterUI, TestParameters>(
                    "ui/first",
                    new TestParameters(3));
                Assert.That(cachedReopen, Is.SameAs(firstUI));
                Assert.That(firstUI.Value, Is.EqualTo(3));
                Assert.That(firstUI.OpenedCount, Is.EqualTo(3));
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(loadCount));
                Assert.That(manager.TopUI, Is.SameAs(firstUI));
            });
        }

        /// <summary>验证普通缓存关闭不归还，非缓存策略与强制驱逐都恰好归还一次。</summary>
        [UnityTest]
        public IEnumerator CloseAsync_HonorsCacheAndDestroyPoliciesExactlyOnce()
        {
            return RunAsyncTest(async () =>
            {
                GameObject cachedObject = resourceAccess.CreateUI<TestUI>("CachedUI");
                TestUI cached = await CompleteOpenAsync<TestUI>("ui/cache", cachedObject);
                Assert.That(await manager.CloseAsync(cached), Is.True);
                Assert.That(resourceAccess.GetReleaseCount(cachedObject), Is.Zero);
                Assert.That(manager.GetUI<TestUI>("ui/cache"), Is.SameAs(cached));

                Assert.That(await manager.OpenAsync<TestUI>("ui/cache", cache: false), Is.SameAs(cached));
                Assert.That(await manager.CloseAsync("ui/cache"), Is.True);
                Assert.That(resourceAccess.GetReleaseCount(cachedObject), Is.EqualTo(1));
                Assert.That(manager.GetUI<TestUI>("ui/cache"), Is.Null);

                GameObject forcedObject = resourceAccess.CreateUI<TestUI>("ForcedUI");
                await CompleteOpenAsync<TestUI>("ui/forced", forcedObject);
                Assert.That(await manager.CloseAsync("ui/forced", destroy: true), Is.True);
                Assert.That(resourceAccess.GetReleaseCount(forcedObject), Is.EqualTo(1));
                manager.ClearAll();
                Assert.That(resourceAccess.GetReleaseCount(forcedObject), Is.EqualTo(1));
            });
        }

        /// <summary>验证关闭加载中地址会取消调用方并等待忽略取消的迟到实例归还后才完成。</summary>
        [UnityTest]
        public IEnumerator CloseAsync_LoadingRequestWaitsForLateInstanceRelease()
        {
            return RunAsyncTest(async () =>
            {
                Task<TestUI> opening = manager.OpenAsync<TestUI>("ui/late");
                FakeUIResourceAccess.LoadInvocation invocation = resourceAccess.GetInvocation(0);
                Task<bool> closing = manager.CloseAsync("ui/late");

                Assert.That(invocation.CancellationToken.IsCancellationRequested, Is.True);
                Assert.That(closing.IsCompleted, Is.False);
                await AssertTaskThrowsAsync<OperationCanceledException>(opening);

                GameObject lateObject = resourceAccess.CreateUI<TestUI>("LateUI");
                resourceAccess.Complete(0, lateObject);
                Assert.That(await closing, Is.True);
                Assert.That(resourceAccess.GetReleaseCount(lateObject), Is.EqualTo(1));
            });
        }

        /// <summary>验证关闭准备被取消或失败时保持原界面、打开栈和缓存状态。</summary>
        [UnityTest]
        public IEnumerator CloseAsync_CanceledOrFailedPreparationPreservesOpenState()
        {
            return RunAsyncTest(async () =>
            {
                TestUI ui = await CompleteOpenAsync<TestUI>(
                    "ui/closing",
                    resourceAccess.CreateUI<TestUI>("ClosingUI"));
                ui.ClosingGate = new TaskCompletionSource<bool>();
                CancellationTokenSource cancellation = new CancellationTokenSource();
                Task<bool> canceledClose = manager.CloseAsync(
                    "ui/closing",
                    cancellationToken: cancellation.Token);
                Task<TestUI> conflictingOpen = manager.OpenAsync<TestUI>("ui/closing");
                Task<bool> duplicateClose = manager.CloseAsync("ui/closing");
                Assert.That(await conflictingOpen, Is.Null);
                Assert.That(await duplicateClose, Is.False);
                cancellation.Cancel();
                await AssertTaskThrowsAsync<OperationCanceledException>(canceledClose);

                Assert.That(manager.IsOpen("ui/closing"), Is.True);
                Assert.That(manager.TopUI, Is.SameAs(ui));
                Assert.That(ui.gameObject.activeSelf, Is.True);

                ui.ClosingGate = null;
                ui.ClosingException = new InvalidOperationException("Expected close failure.");
                Task<bool> failedClose = manager.CloseAsync("ui/closing");
                await AssertTaskThrowsAsync<InvalidOperationException>(failedClose);
                Assert.That(manager.IsOpen("ui/closing"), Is.True);
                Assert.That(manager.TopUI, Is.SameAs(ui));
                cancellation.Dispose();
            });
        }

        /// <summary>验证关闭钩子忽略取消时，Manager 仍会在提交关闭状态前保留调用方取消语义。</summary>
        [UnityTest]
        public IEnumerator CloseAsync_IgnoredCancellationCannotCommitClose()
        {
            return RunAsyncTest(async () =>
            {
                GameObject instanceObject = resourceAccess.CreateUI<TestUI>("IgnoredCancellationUI");
                TestUI ui = await CompleteOpenAsync<TestUI>(
                    "ui/ignored-cancellation",
                    instanceObject);
                ui.ClosingGate = new TaskCompletionSource<bool>();
                ui.IgnoreClosingCancellation = true;
                CancellationTokenSource cancellation = new CancellationTokenSource();
                Task<bool> closing = manager.CloseAsync(
                    "ui/ignored-cancellation",
                    destroy: true,
                    cancellationToken: cancellation.Token);

                cancellation.Cancel();
                Assert.That(ui.ObservedClosingToken.IsCancellationRequested, Is.True);
                Assert.That(closing.IsCompleted, Is.False);
                ui.ClosingGate.SetResult(true);
                await AssertTaskThrowsAsync<OperationCanceledException>(closing);

                Assert.That(manager.IsOpen("ui/ignored-cancellation"), Is.True);
                Assert.That(manager.GetUI<TestUI>("ui/ignored-cancellation"), Is.SameAs(ui));
                Assert.That(manager.TopUI, Is.SameAs(ui));
                Assert.That(ui.IsOpen, Is.True);
                Assert.That(instanceObject.activeSelf, Is.True);
                Assert.That(resourceAccess.GetReleaseCount(instanceObject), Is.Zero);

                ui.ClosingGate = null;
                ui.IgnoreClosingCancellation = false;
                Assert.That(
                    await manager.CloseAsync("ui/ignored-cancellation", destroy: true),
                    Is.True);
                Assert.That(resourceAccess.GetReleaseCount(instanceObject), Is.EqualTo(1));
                cancellation.Dispose();
            });
        }

        /// <summary>验证 OnClosed 异常被隔离，已提交的关闭和资源归还不会回滚。</summary>
        [UnityTest]
        public IEnumerator CloseAsync_OnClosedFailureStillCommitsClose()
        {
            return RunAsyncTest(async () =>
            {
                GameObject instanceObject = resourceAccess.CreateUI<TestUI>("ThrowingClosedUI");
                TestUI ui = await CompleteOpenAsync<TestUI>("ui/closed-failure", instanceObject);
                ui.ThrowOnClosed = true;

                bool result = await manager.CloseAsync("ui/closed-failure", destroy: true);

                Assert.That(result, Is.True);
                Assert.That(ui.IsOpen, Is.False);
                Assert.That(manager.GetUI<TestUI>("ui/closed-failure"), Is.Null);
                Assert.That(resourceAccess.GetReleaseCount(instanceObject), Is.EqualTo(1));
                Assert.That(ui.ClosedCount, Is.EqualTo(1));
            });
        }

        /// <summary>验证按实例、按地址和按栈顶关闭，以及栈快照与无目标返回值。</summary>
        [UnityTest]
        public IEnumerator CloseApis_UseAddressInstanceAndTopStackContracts()
        {
            return RunAsyncTest(async () =>
            {
                TestUI first = await CompleteOpenAsync<TestUI>(
                    "ui/a",
                    resourceAccess.CreateUI<TestUI>("A"));
                TestUI second = await CompleteOpenAsync<TestUI>(
                    "ui/b",
                    resourceAccess.CreateUI<TestUI>("B"));
                TestUI third = await CompleteOpenAsync<TestUI>(
                    "ui/c",
                    resourceAccess.CreateUI<TestUI>("C"));

                IReadOnlyList<UIBase> snapshot = manager.GetStackSnapshot();
                Assert.That(snapshot, Is.EqualTo(new UIBase[] { first, second, third }));
                Assert.That(await manager.CloseAsync(first), Is.True);
                Assert.That(await manager.CloseTopAsync(), Is.True);
                Assert.That(manager.TopUI, Is.SameAs(second));
                Assert.That(await manager.CloseAsync("ui/b"), Is.True);
                Assert.That(manager.TopUI, Is.Null);
                Assert.That(snapshot.Count, Is.EqualTo(3));
                Assert.That(await manager.CloseTopAsync(), Is.False);
                Assert.That(await manager.CloseAsync("ui/missing"), Is.False);
            });
        }

        /// <summary>验证实例被外部销毁后查询会惰性移除记录且不重复调用 ResourceManager 归还。</summary>
        [UnityTest]
        public IEnumerator ExternalDestroy_QueryRemovesRecordWithoutRelease()
        {
            return RunAsyncTest(async () =>
            {
                GameObject instanceObject = resourceAccess.CreateUI<TestUI>("ExternalDestroyUI");
                await CompleteOpenAsync<TestUI>("ui/external", instanceObject);

                Object.DestroyImmediate(instanceObject);

                Assert.That(manager.GetUI<TestUI>("ui/external"), Is.Null);
                Assert.That(manager.IsOpen("ui/external"), Is.False);
                Assert.That(manager.TopUI, Is.Null);
                Assert.That(resourceAccess.GetReleaseCount(instanceObject), Is.Zero);
            });
        }

        /// <summary>验证只销毁 UIBase 组件会归还仍存活的根对象，并隔离迟到关闭且允许同地址重开。</summary>
        [UnityTest]
        public IEnumerator ExternalDestroy_UIComponentOnlyReleasesInstanceAndAllowsReopen()
        {
            return RunAsyncTest(async () =>
            {
                GameObject oldObject = resourceAccess.CreateUI<TestUI>("DestroyedComponentUI");
                TestUI oldUI = await CompleteOpenAsync<TestUI>("ui/component-only", oldObject);
                TaskCompletionSource<bool> oldClosingGate = new TaskCompletionSource<bool>();
                oldUI.ClosingGate = oldClosingGate;
                oldUI.IgnoreClosingCancellation = true;
                Task<bool> staleClose = manager.CloseAsync(
                    "ui/component-only",
                    destroy: true);

                Object.DestroyImmediate(oldUI);

                Assert.That(manager.GetUI<TestUI>("ui/component-only"), Is.Null);
                Assert.That(manager.IsOpen("ui/component-only"), Is.False);
                Assert.That(manager.TopUI, Is.Null);
                Assert.That(oldObject, Is.Not.Null);
                Assert.That(resourceAccess.GetReleaseCount(oldObject), Is.EqualTo(1));

                GameObject newObject = resourceAccess.CreateUI<TestUI>("ReplacementUI");
                TestUI replacement = await CompleteOpenAsync<TestUI>(
                    "ui/component-only",
                    newObject);
                oldClosingGate.SetResult(true);
                await AssertTaskThrowsAsync<OperationCanceledException>(staleClose);

                Assert.That(resourceAccess.GetReleaseCount(oldObject), Is.EqualTo(1));
                Assert.That(manager.GetUI<TestUI>("ui/component-only"), Is.SameAs(replacement));
                Assert.That(manager.TopUI, Is.SameAs(replacement));
                Assert.That(replacement.IsOpen, Is.True);
                Assert.That(
                    await manager.CloseAsync("ui/component-only", destroy: true),
                    Is.True);
                Assert.That(resourceAccess.GetReleaseCount(newObject), Is.EqualTo(1));
            });
        }

        /// <summary>验证场景 UI 组件被外部销毁后只移除记录并停用根对象，不进入资源归还路径。</summary>
        [Test]
        public void ExternalDestroy_SceneUIComponentOnlyDeactivatesWithoutRelease()
        {
            GameObject sceneObject = resourceAccess.CreateUI<TestUI>("DestroyedSceneComponentUI");
            TestUI sceneUI = sceneObject.GetComponent<TestUI>();
            manager.OpenSceneUI("ui/scene-component-only", sceneUI);

            Object.DestroyImmediate(sceneUI);

            Assert.That(manager.GetUI<TestUI>("ui/scene-component-only"), Is.Null);
            Assert.That(manager.TopUI, Is.Null);
            Assert.That(sceneObject, Is.Not.Null);
            Assert.That(sceneObject.activeSelf, Is.False);
            Assert.That(resourceAccess.GetReleaseCount(sceneObject), Is.Zero);
        }

        /// <summary>验证 ClearAll 取消全部等待方、释放记录并隔离迟到结果，同时新代次可立即打开。</summary>
        [UnityTest]
        public IEnumerator ClearAll_CancelsRequestsReleasesInstancesAndAllowsNewGeneration()
        {
            return RunAsyncTest(async () =>
            {
                GameObject existingObject = resourceAccess.CreateUI<TestUI>("ExistingUI");
                await CompleteOpenAsync<TestUI>("ui/existing", existingObject);
                Task<TestUI> active = manager.OpenAsync<TestUI>("ui/active-old");
                Task<TestUI> queued = manager.OpenAsync<TestUI>("ui/queued-old");
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(2));

                manager.ClearAll();

                await AssertTaskThrowsAsync<OperationCanceledException>(active);
                await AssertTaskThrowsAsync<OperationCanceledException>(queued);
                Assert.That(resourceAccess.GetReleaseCount(existingObject), Is.EqualTo(1));
                Assert.That(manager.TopUI, Is.Null);

                Task<TestUI> fresh = manager.OpenAsync<TestUI>("ui/fresh");
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(3));
                GameObject freshObject = resourceAccess.CreateUI<TestUI>("FreshUI");
                resourceAccess.Complete(2, freshObject);
                Assert.That(await fresh, Is.Not.Null);

                GameObject lateObject = resourceAccess.CreateUI<TestUI>("LateOldUI");
                resourceAccess.Complete(1, lateObject);
                await WaitUntilAsync(() => resourceAccess.GetReleaseCount(lateObject) == 1);
                Assert.That(resourceAccess.GetReleaseCount(lateObject), Is.EqualTo(1));
                Assert.That(manager.GetUI<TestUI>("ui/fresh"), Is.Not.Null);
            });
        }

        /// <summary>验证打开和关闭事件观察到已提交状态，订阅者异常不会令操作失败或回滚。</summary>
        [UnityTest]
        public IEnumerator Events_PublishAfterStateCommitAndContainSubscriberFailure()
        {
            return RunAsyncTest(async () =>
            {
                bool openedStateObserved = false;
                bool closedStateObserved = false;
                bool destroyedObserved = false;
                manager.Events.Subscribe<UIOpenedEvent>(message =>
                {
                    openedStateObserved = manager.IsOpen(message.Address) && message.UI.IsOpen;
                    throw new InvalidOperationException("Expected opened subscriber failure.");
                });
                manager.Events.Subscribe<UIClosedEvent>(message =>
                {
                    closedStateObserved = !manager.IsOpen(message.Address) && !message.UI.IsOpen;
                    destroyedObserved = message.Destroyed;
                    throw new InvalidOperationException("Expected closed subscriber failure.");
                });

                TestUI ui = await CompleteOpenAsync<TestUI>(
                    "ui/events",
                    resourceAccess.CreateUI<TestUI>("EventsUI"));
                Assert.That(openedStateObserved, Is.True);
                Assert.That(ui, Is.Not.Null);

                Assert.That(await manager.CloseAsync("ui/events", destroy: true), Is.True);
                Assert.That(closedStateObserved, Is.True);
                Assert.That(destroyedObserved, Is.True);
            });
        }

        /// <summary>验证 Manager 销毁会清空静态槽、取消加载并归还现有及迟到实例。</summary>
        [UnityTest]
        public IEnumerator OnDestroy_CleansRecordsPendingRequestsEventsAndStaticSlot()
        {
            return RunAsyncTest(async () =>
            {
                GameObject existingObject = resourceAccess.CreateUI<TestUI>("DestroyExistingUI");
                await CompleteOpenAsync<TestUI>("ui/existing", existingObject);
                Task<TestUI> pending = manager.OpenAsync<TestUI>("ui/destroy-pending");
                Core.Common.Events.IEventBus events = manager.Events;
                Assert.That(resourceAccess.LoadCount, Is.EqualTo(2));

                InvokeLifecycle(manager, "OnDestroy");
                Object.DestroyImmediate(managerRoot);
                managerRoot = null;

                Assert.That(UIManager.TryGetInstance(out UIManager ignored), Is.False);
                Assert.Throws<ObjectDisposedException>(() =>
                    events.Subscribe<UIOpenedEvent>(message => { }));
                Assert.That(resourceAccess.GetReleaseCount(existingObject), Is.EqualTo(1));
                await AssertTaskThrowsAsync<OperationCanceledException>(pending);

                GameObject lateObject = resourceAccess.CreateUI<TestUI>("DestroyLateUI");
                resourceAccess.Complete(1, lateObject);
                await WaitUntilAsync(() => resourceAccess.GetReleaseCount(lateObject) == 1);
                Assert.That(resourceAccess.GetReleaseCount(lateObject), Is.EqualTo(1));
            });
        }

        /// <summary>销毁当前测试 Manager，并建立已写入初始场景界面配置但尚未执行 Awake 的替代实例。</summary>
        /// <param name="keys">按打开顺序提供的界面唯一键；不允许为 null。</param>
        /// <param name="uis">与键逐项对应的场景界面；元素允许为 null 以验证非法配置。</param>
        private void PrepareUninitializedManager(string[] keys, UIBase[] uis)
        {
            if (managerRoot != null)
            {
                InvokeLifecycle(manager, "OnDestroy");
                Object.DestroyImmediate(managerRoot);
            }

            UIManager.ResetSessionState();
            managerRoot = new GameObject("CoreUIInitialSceneTestManager");
            managerRoot.SetActive(false);
            manager = managerRoot.AddComponent<UIManager>();
            SetPrivateField(
                manager,
                "initialSceneUIs",
                CreateInitialSceneUIEntries(keys, uis));
        }

        /// <summary>创建与 UIManager 私有 Inspector 条目类型一致的测试数组。</summary>
        /// <param name="keys">按配置顺序提供的界面键；不允许为 null。</param>
        /// <param name="uis">与键逐项对应的界面引用；不允许为 null。</param>
        /// <returns>可写入 UIManager 初始场景字段的强类型运行时数组。</returns>
        private static Array CreateInitialSceneUIEntries(string[] keys, UIBase[] uis)
        {
            if (keys == null)
            {
                throw new ArgumentNullException(nameof(keys));
            }

            if (uis == null)
            {
                throw new ArgumentNullException(nameof(uis));
            }

            if (keys.Length != uis.Length)
            {
                throw new ArgumentException("Initial scene UI test arrays must have equal lengths.");
            }

            Type entryType = typeof(UIManager).GetNestedType(
                "InitialSceneUIEntry",
                BindingFlags.NonPublic);
            Assert.That(entryType, Is.Not.Null);
            Array entries = Array.CreateInstance(entryType, keys.Length);
            for (int index = 0; index < keys.Length; index++)
            {
                object entry = Activator.CreateInstance(entryType, true);
                SetPrivateField(entry, "key", keys[index]);
                SetPrivateField(entry, "ui", uis[index]);
                entries.SetValue(entry, index);
            }

            return entries;
        }

        /// <summary>断言指定未初始化 Manager 会因初始场景界面配置无效而在 Awake 明确失败。</summary>
        /// <param name="target">已写入非法初始配置但尚未执行 Awake 的 Manager。</param>
        private static void AssertAwakeConfigurationFailure(UIManager target)
        {
            TargetInvocationException exception = Assert.Throws<TargetInvocationException>(
                () => InvokeLifecycle(target, "Awake"));
            Assert.That(exception.InnerException, Is.TypeOf<InvalidOperationException>());
            Assert.That(UIManager.TryGetInstance(out UIManager ignored), Is.False);
        }

        /// <summary>完成一个无参打开请求，并返回由 Manager 提交的界面。</summary>
        /// <typeparam name="TUI">测试 Prefab 根节点的 UIBase 派生类型。</typeparam>
        /// <param name="address">测试使用的唯一资源地址。</param>
        /// <param name="instanceObject">要交给当前活动加载的测试 GameObject。</param>
        /// <returns>打开流程完成后的强类型 UI。</returns>
        private async Task<TUI> CompleteOpenAsync<TUI>(string address, GameObject instanceObject)
            where TUI : UIBase
        {
            Task<TUI> opening = manager.OpenAsync<TUI>(address);
            int invocationIndex = resourceAccess.LoadCount - 1;
            resourceAccess.Complete(invocationIndex, instanceObject);
            return await opening;
        }

        /// <summary>完成一个强类型参数打开请求，并返回由 Manager 提交的界面。</summary>
        /// <typeparam name="TUI">测试 Prefab 根节点的 UIBase 派生类型。</typeparam>
        /// <typeparam name="TParameters">测试界面接收的参数类型。</typeparam>
        /// <param name="address">测试使用的唯一资源地址。</param>
        /// <param name="parameters">本次打开写入的测试参数。</param>
        /// <param name="instanceObject">要交给当前活动加载的测试 GameObject。</param>
        /// <returns>打开流程完成后的强类型 UI。</returns>
        private async Task<TUI> CompleteOpenAsync<TUI, TParameters>(
            string address,
            TParameters parameters,
            GameObject instanceObject)
            where TUI : UIBase, IUIParameterReceiver<TParameters>
        {
            Task<TUI> opening = manager.OpenAsync<TUI, TParameters>(address, parameters);
            int invocationIndex = resourceAccess.LoadCount - 1;
            resourceAccess.Complete(invocationIndex, instanceObject);
            return await opening;
        }

        /// <summary>把异步测试体适配为 Unity EditMode 测试可驱动的 IEnumerator。</summary>
        /// <param name="testBody">要执行的异步断言体；不允许为 null。</param>
        /// <returns>逐帧等待异步断言体终态的枚举器。</returns>
        private static IEnumerator RunAsyncTest(Func<Task> testBody)
        {
            if (testBody == null)
            {
                throw new ArgumentNullException(nameof(testBody));
            }

            Task testTask = testBody();
            if (testTask == null)
            {
                throw new InvalidOperationException("The asynchronous UI test body returned null.");
            }

            while (!testTask.IsCompleted)
            {
                yield return null;
            }

            if (testTask.IsCanceled)
            {
                throw new OperationCanceledException("The asynchronous UI test body was canceled.");
            }

            if (testTask.IsFaulted)
            {
                AggregateException aggregate = testTask.Exception.Flatten();
                Exception failure = aggregate.InnerExceptions.Count == 1
                    ? aggregate.InnerExceptions[0]
                    : aggregate;
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        /// <summary>等待任务并断言其以指定异常类型结束。</summary>
        /// <typeparam name="TException">预期的异常类型。</typeparam>
        /// <param name="task">要等待的任务；不允许为 null。</param>
        /// <returns>断言完成时结束的任务。</returns>
        private static async Task AssertTaskThrowsAsync<TException>(Task task)
            where TException : Exception
        {
            try
            {
                await task;
            }
            catch (TException)
            {
                return;
            }

            Assert.Fail($"Expected task to throw '{typeof(TException).FullName}'.");
        }

        /// <summary>逐次让出执行权，直到条件成立或达到防止测试永久挂起的上限。</summary>
        /// <param name="condition">返回等待目标是否已经满足的函数。</param>
        /// <returns>条件成立时完成的任务。</returns>
        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (condition())
                {
                    return;
                }

                await Task.Yield();
            }

            Assert.Fail("Timed out waiting for the expected asynchronous UI condition.");
        }

        /// <summary>通过反射设置测试专用的私有字段，避免扩大生产配置接口。</summary>
        /// <param name="target">包含目标字段的对象。</param>
        /// <param name="fieldName">要设置的实例字段名称。</param>
        /// <param name="value">要写入的字段值。</param>
        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Missing field '{fieldName}'.");
            field.SetValue(target, value);
        }

        /// <summary>在普通 MonoBehaviour 不由 EditMode 自动派发生命周期时显式调用目标回调。</summary>
        /// <param name="target">要接收生命周期回调的 UIManager 测试实例。</param>
        /// <param name="methodName">要调用的无参私有生命周期函数名称。</param>
        private static void InvokeLifecycle(UIManager target, string methodName)
        {
            MethodInfo method = typeof(UIManager).GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing lifecycle method '{methodName}'.");
            method.Invoke(target, null);
        }
    }

    /// <summary>提供可观察生命周期、可控关闭准备和关闭异常的测试 UI。</summary>
    internal class TestUI : UIBase
    {
        /// <summary>获取 OnOpened 被调用的累计次数。</summary>
        public int OpenedCount { get; private set; }

        /// <summary>获取 OnClosingAsync 被调用的累计次数。</summary>
        public int ClosingCount { get; private set; }

        /// <summary>获取 OnClosed 被调用的累计次数。</summary>
        public int ClosedCount { get; private set; }

        /// <summary>获取最近一次关闭准备收到的取消标记。</summary>
        public CancellationToken ObservedClosingToken { get; private set; }

        /// <summary>获取或设置关闭准备需要等待的测试门；为 null 时同步完成。</summary>
        public TaskCompletionSource<bool> ClosingGate { get; set; }

        /// <summary>获取或设置关闭测试门是否故意忽略 Manager 传入的取消标记。</summary>
        public bool IgnoreClosingCancellation { get; set; }

        /// <summary>获取或设置关闭准备要同步返回的测试异常；为 null 时不失败。</summary>
        public Exception ClosingException { get; set; }

        /// <summary>获取或设置 OnClosed 是否在计数后抛出测试异常。</summary>
        public bool ThrowOnClosed { get; set; }

        /// <summary>获取或设置 OnOpened 是否在计数后抛出测试异常。</summary>
        public bool ThrowOnOpened { get; set; }

        /// <inheritdoc/>
        protected internal override void OnOpened()
        {
            OpenedCount++;
            if (ThrowOnOpened)
            {
                throw new InvalidOperationException("Expected OnOpened failure.");
            }
        }

        /// <inheritdoc/>
        protected internal override Task OnClosingAsync(CancellationToken cancellationToken)
        {
            ClosingCount++;
            ObservedClosingToken = cancellationToken;
            if (ClosingException != null)
            {
                return Task.FromException(ClosingException);
            }

            if (ClosingGate == null)
            {
                return Task.CompletedTask;
            }

            return IgnoreClosingCancellation
                ? ClosingGate.Task
                : WaitForGateAsync(ClosingGate.Task, cancellationToken);
        }

        /// <inheritdoc/>
        protected internal override void OnClosed()
        {
            ClosedCount++;
            if (ThrowOnClosed)
            {
                throw new InvalidOperationException("Expected OnClosed failure.");
            }
        }

        /// <summary>等待测试门或取消标记中的首个终态，并保留原异常或取消原因。</summary>
        /// <param name="gate">关闭准备等待的可控测试任务。</param>
        /// <param name="cancellationToken">取消本次关闭准备的标记。</param>
        /// <returns>测试门成功时完成，取消或测试门失败时保留对应终态的任务。</returns>
        private static async Task WaitForGateAsync(Task gate, CancellationToken cancellationToken)
        {
            TaskCompletionSource<bool> cancellation = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => cancellation.TrySetResult(true)))
            {
                Task completed = await Task.WhenAny(gate, cancellation.Task);
                if (ReferenceEquals(completed, cancellation.Task))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                await gate;
            }
        }
    }

    /// <summary>提供参数写入顺序与最新值观察能力的测试 UI。</summary>
    internal sealed class ParameterUI : TestUI, IUIParameterReceiver<TestParameters>
    {
        /// <summary>保存参数写入与打开回调的可观察顺序。</summary>
        private readonly List<string> callbackOrder = new List<string>();

        /// <summary>获取最近一次写入的参数值。</summary>
        public int Value { get; private set; }

        /// <summary>获取参数写入与打开回调的只读顺序。</summary>
        public IReadOnlyList<string> CallbackOrder => callbackOrder;

        /// <inheritdoc/>
        public void SetParameters(TestParameters parameters)
        {
            Value = parameters.Value;
            callbackOrder.Add($"Parameters:{parameters.Value}");
        }

        /// <inheritdoc/>
        protected internal override void OnOpened()
        {
            callbackOrder.Add("Opened");
            base.OnOpened();
        }
    }

    /// <summary>提供与 TestUI 不同的根组件类型，用于类型不匹配和多根组件校验。</summary>
    internal sealed class SecondaryUI : UIBase
    {
    }

    /// <summary>表示 ParameterUI 单次打开接收的不可变测试参数。</summary>
    internal readonly struct TestParameters
    {
        /// <summary>初始化具有指定整数内容的测试参数。</summary>
        /// <param name="value">要由 ParameterUI 记录的测试值。</param>
        public TestParameters(int value)
        {
            Value = value;
        }

        /// <summary>获取本次参数携带的测试整数。</summary>
        public int Value { get; }
    }

    /// <summary>提供逐请求可控完成且记录取消与归还次数的 UI 资源测试替身。</summary>
    internal sealed class FakeUIResourceAccess
    {
        /// <summary>保存按实际开始顺序创建的加载调用。</summary>
        private readonly List<LoadInvocation> invocations = new List<LoadInvocation>();

        /// <summary>按托管引用保存每个测试实例收到的归还次数。</summary>
        private readonly Dictionary<GameObject, int> releaseCounts =
            new Dictionary<GameObject, int>();

        /// <summary>保存测试创建且需要在 TearDown 兜底销毁的 GameObject。</summary>
        private readonly List<GameObject> createdObjects = new List<GameObject>();

        /// <summary>获取实际进入加载入口的累计次数。</summary>
        public int LoadCount => invocations.Count;

        /// <summary>创建一个不带 UIBase 的测试 GameObject 并登记清理所有权。</summary>
        /// <param name="name">测试对象名称。</param>
        /// <returns>新建且仍为活动状态的 GameObject。</returns>
        public GameObject CreateObject(string name)
        {
            GameObject instanceObject = new GameObject(name);
            createdObjects.Add(instanceObject);
            return instanceObject;
        }

        /// <summary>创建根节点带一个指定 UIBase 组件的测试 GameObject。</summary>
        /// <typeparam name="TUI">要添加到根节点的 UIBase 派生类型。</typeparam>
        /// <param name="name">测试对象名称。</param>
        /// <returns>包含指定根 UI 组件的 GameObject。</returns>
        public GameObject CreateUI<TUI>(string name)
            where TUI : UIBase
        {
            GameObject instanceObject = CreateObject(name);
            instanceObject.AddComponent<TUI>();
            return instanceObject;
        }

        /// <summary>登记一个可控加载调用，并在测试提交结果后模拟挂到指定父节点。</summary>
        /// <param name="address">本次加载请求的资源地址。</param>
        /// <param name="parent">Manager 指定的 UI 父节点。</param>
        /// <param name="cancellationToken">本次加载收到但故意不主动遵循的取消标记。</param>
        /// <returns>由测试通过 Complete 或 Fail 提交的实例任务。</returns>
        public async Task<GameObject> LoadAsync(
            string address,
            Transform parent,
            CancellationToken cancellationToken)
        {
            LoadInvocation invocation = new LoadInvocation(address, parent, cancellationToken);
            invocations.Add(invocation);
            GameObject instanceObject = await invocation.Completion.Task;
            if (instanceObject != null && parent != null)
            {
                instanceObject.transform.SetParent(parent, false);
            }

            return instanceObject;
        }

        /// <summary>记录实例归还次数；返回 false 以验证 UIManager 不把该结果误判为泄漏。</summary>
        /// <param name="instanceObject">被 UIManager 请求归还的实例。</param>
        /// <returns>恒为 false，模拟资源系统已自行处理或已无登记。</returns>
        public bool Release(GameObject instanceObject)
        {
            int count;
            releaseCounts.TryGetValue(instanceObject, out count);
            releaseCounts[instanceObject] = count + 1;
            return false;
        }

        /// <summary>获取指定索引已经实际开始的加载调用。</summary>
        /// <param name="index">从零开始的调用顺序索引。</param>
        /// <returns>对应的可控加载调用。</returns>
        public LoadInvocation GetInvocation(int index)
        {
            return invocations[index];
        }

        /// <summary>成功完成指定加载调用。</summary>
        /// <param name="index">从零开始的调用顺序索引。</param>
        /// <param name="instanceObject">要返回给 UIManager 的测试实例。</param>
        public void Complete(int index, GameObject instanceObject)
        {
            invocations[index].Completion.SetResult(instanceObject);
        }

        /// <summary>以指定根因异常完成指定加载调用。</summary>
        /// <param name="index">从零开始的调用顺序索引。</param>
        /// <param name="exception">要传播给 UIManager 的测试根因。</param>
        public void Fail(int index, Exception exception)
        {
            invocations[index].Completion.SetException(exception);
        }

        /// <summary>取得指定测试实例被请求归还的累计次数。</summary>
        /// <param name="instanceObject">要查询托管身份的测试实例，包括已被外部销毁的对象。</param>
        /// <returns>该实例的归还累计次数。</returns>
        public int GetReleaseCount(GameObject instanceObject)
        {
            int count;
            releaseCounts.TryGetValue(instanceObject, out count);
            return count;
        }

        /// <summary>立即销毁测试创建且仍有效的所有 GameObject。</summary>
        public void DestroyRemainingObjects()
        {
            for (int index = 0; index < createdObjects.Count; index++)
            {
                GameObject instanceObject = createdObjects[index];
                if (instanceObject != null)
                {
                    Object.DestroyImmediate(instanceObject);
                }
            }

            createdObjects.Clear();
        }

        /// <summary>保存单次资源加载的地址、父节点、取消标记和可控完成源。</summary>
        internal sealed class LoadInvocation
        {
            /// <summary>初始化一个可由测试提交终态的资源加载调用。</summary>
            /// <param name="address">本次加载使用的资源地址。</param>
            /// <param name="parent">本次加载指定的父节点。</param>
            /// <param name="cancellationToken">本次加载收到的取消标记。</param>
            public LoadInvocation(
                string address,
                Transform parent,
                CancellationToken cancellationToken)
            {
                Address = address;
                Parent = parent;
                CancellationToken = cancellationToken;
                Completion = new TaskCompletionSource<GameObject>();
            }

            /// <summary>获取本次加载使用的资源地址。</summary>
            public string Address { get; }

            /// <summary>获取本次加载指定的父节点。</summary>
            public Transform Parent { get; }

            /// <summary>获取本次加载收到的取消标记。</summary>
            public CancellationToken CancellationToken { get; }

            /// <summary>获取由测试控制本次加载结果的任务源。</summary>
            public TaskCompletionSource<GameObject> Completion { get; }
        }
    }
}
