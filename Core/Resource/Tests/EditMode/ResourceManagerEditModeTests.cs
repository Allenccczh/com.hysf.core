using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Singletons;
using Core.Common.Commands;
using Core.Logging;
using Core.Pooling;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Core.Resources.Tests.EditMode
{
    /// <summary>验证资源管理器的初始化、Single 场景、资源引用、取消语义和 GameObject 池生命周期。</summary>
    public sealed class ResourceManagerEditModeTests
    {
        /// <summary>保存当前测试使用的可控原始资源访问器。</summary>
        private FakeRawResourceAccess rawAccess;

        /// <summary>保存当前测试使用的独立资源管理器。</summary>
        private ResourceManager manager;

        /// <summary>保存当前测试注入统一日志入口的默认关闭高频日志配置。</summary>
        private LogConfig logConfig;

        /// <summary>保存测试期间创建且需要在清理阶段关闭的临时内存场景。</summary>
        private List<Scene> createdScenes;

        /// <summary>为每个测试创建隔离的资源访问器和管理器。</summary>
        [SetUp]
        public void SetUp()
        {
            rawAccess = new FakeRawResourceAccess();
            manager = ResourceManager.CreateForTesting(rawAccess);
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            createdScenes = new List<Scene>();
            CoreLog.Configure(logConfig);
        }

        /// <summary>关闭管理器并销毁测试创建但不由生产加载器负责销毁的原始对象。</summary>
        [TearDown]
        public void TearDown()
        {
            try
            {
                SetLogToggle("resourceEnabled", false);
                SetLogToggle("poolEnabled", false);
                manager.Dispose();
            }
            finally
            {
                CoreLog.Configure(null);
                try
                {
                    Object.DestroyImmediate(logConfig);
                    rawAccess.DestroyAssets();
                }
                finally
                {
                    CloseCreatedPreviewScenes();
                }
            }
        }

        /// <summary>验证 ResourceLoader 只在 Core 程序集内部可见，且底层资源与场景入口均不能成为公开 API。</summary>
        [Test]
        public void ResourceLoader_ExposesInternalStaticAdapterContract()
        {
            Type loaderType = typeof(ResourceLoader);
            MethodInfo loadMethod = loaderType.GetMethod(
                nameof(ResourceLoader.LoadAsync),
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo releaseMethod = loaderType.GetMethod(
                nameof(ResourceLoader.Release),
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(Object) },
                null);
            MethodInfo initializeMethod = loaderType.GetMethod(
                nameof(ResourceLoader.InitializeAsync),
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo loadSceneMethod = loaderType.GetMethod(
                nameof(ResourceLoader.LoadSceneAsync),
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo releaseSceneMethod = loaderType.GetMethod(
                nameof(ResourceLoader.ReleaseScene),
                BindingFlags.NonPublic | BindingFlags.Static);

            Assert.That(loaderType.IsNotPublic, Is.True);
            Assert.That(loaderType.IsAbstract, Is.True);
            Assert.That(loaderType.IsSealed, Is.True);
            Assert.That(loadMethod, Is.Not.Null);
            Assert.That(releaseMethod, Is.Not.Null);
            Assert.That(initializeMethod, Is.Not.Null);
            Assert.That(loadSceneMethod, Is.Not.Null);
            Assert.That(releaseSceneMethod, Is.Not.Null);
        }

        /// <summary>验证 ResourceManager 公开固定初始化与无 Mode 参数的 Single 场景任务契约。</summary>
        [Test]
        public void ResourceManager_ExposesInitializationAndSingleSceneContracts()
        {
            MethodInfo initializeMethod = typeof(ResourceManager).GetMethod(
                nameof(ResourceManager.InitializeAsync),
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(CancellationToken) },
                null);
            MethodInfo sceneMethod = typeof(ResourceManager).GetMethod(
                nameof(ResourceManager.LoadSceneAsync),
                BindingFlags.Instance | BindingFlags.Public,
                null,
                new[] { typeof(string), typeof(CancellationToken) },
                null);

            Assert.That(initializeMethod, Is.Not.Null);
            Assert.That(initializeMethod.ReturnType, Is.EqualTo(typeof(Task)));
            Assert.That(initializeMethod.GetParameters()[0].IsOptional, Is.True);
            Assert.That(sceneMethod, Is.Not.Null);
            Assert.That(sceneMethod.ReturnType, Is.EqualTo(typeof(Task<Scene>)));
            Assert.That(sceneMethod.GetParameters()[1].IsOptional, Is.True);
        }

        /// <summary>验证生产单例释放后清理实例槽，并允许后续访问创建不同的新实例。</summary>
        [Test]
        public void Instance_DisposeClearsSlotAndAllowsRecreation()
        {
            ResourceManager first = ResourceManager.Instance;
            first.Dispose();

            Assert.That(ResourceManagerSingletonProbe.ExistingInstance, Is.Null);
            ResourceManager second = ResourceManager.Instance;
            try
            {
                Assert.That(second, Is.Not.SameAs(first));
            }
            finally
            {
                second.Dispose();
            }
        }

        /// <summary>验证子系统重置在单例尚未创建时不会隐式创建 ResourceManager。</summary>
        [Test]
        public void ResetSessionState_WithoutInstance_DoesNotCreateOne()
        {
            ResourceManager existingInstance = ResourceManagerSingletonProbe.ExistingInstance;
            existingInstance?.Dispose();
            MethodInfo resetMethod = typeof(ResourceManager).GetMethod(
                "ResetSessionState",
                BindingFlags.Static | BindingFlags.NonPublic);

            Assert.That(resetMethod, Is.Not.Null);
            Assert.DoesNotThrow(() => resetMethod.Invoke(null, null));
            Assert.That(ResourceManagerSingletonProbe.ExistingInstance, Is.Null);
        }

        /// <summary>验证并发初始化调用共享一次底层任务，成功后再次调用仍复用完成结果。</summary>
        [UnityTest]
        public IEnumerator InitializeAsync_DeduplicatesConcurrentAndCompletedCalls()
        {
            return RunAsyncTest(async () =>
            {
                TaskCompletionSource<bool> initialization = rawAccess.EnqueueInitialization();
                Task first = manager.InitializeAsync();
                Task second = manager.InitializeAsync();
                Assert.That(rawAccess.InitializeCount, Is.EqualTo(1));

                initialization.SetResult(true);
                await Task.WhenAll(first, second);
                await manager.InitializeAsync();
                Assert.That(rawAccess.InitializeCount, Is.EqualTo(1));
            });
        }

        /// <summary>验证一个初始化等待者取消不会取消共享底层任务或影响其他等待者。</summary>
        [UnityTest]
        public IEnumerator InitializeAsync_CallerCancellationDoesNotCancelSharedInitialization()
        {
            return RunAsyncTest(async () =>
            {
                TaskCompletionSource<bool> initialization = rawAccess.EnqueueInitialization();
                CancellationTokenSource cancellation = new CancellationTokenSource();
                Task canceledCaller = manager.InitializeAsync(cancellation.Token);
                Task survivingCaller = manager.InitializeAsync();

                cancellation.Cancel();
                await AssertTaskThrowsAsync<OperationCanceledException>(canceledCaller);
                Assert.That(initialization.Task.IsCompleted, Is.False);
                initialization.SetResult(true);
                await survivingCaller;
                Assert.That(rawAccess.InitializeCount, Is.EqualTo(1));
                cancellation.Dispose();
            });
        }

        /// <summary>验证失败的共享初始化不会被缓存，下一次调用会创建可成功的新底层任务。</summary>
        [UnityTest]
        public IEnumerator InitializeAsync_FailureAllowsRetry()
        {
            return RunAsyncTest(async () =>
            {
                TaskCompletionSource<bool> failedInitialization = rawAccess.EnqueueInitialization();
                Task first = manager.InitializeAsync();
                failedInitialization.SetException(new InvalidOperationException("Expected initialization failure."));
                await AssertTaskThrowsAsync<InvalidOperationException>(first);

                rawAccess.RegisterCompletedInitialization();
                await manager.InitializeAsync();
                Assert.That(rawAccess.InitializeCount, Is.EqualTo(2));
            });
        }

        /// <summary>验证场景入口自动初始化、返回有效场景，并在 Manager 关闭时释放唯一所有权。</summary>
        [UnityTest]
        public IEnumerator LoadSceneAsync_InitializesLoadsAndReleasesOwnedScene()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("SceneSuccess");
                rawAccess.RegisterCompletedScene("scene/success", scene);

                Scene result = await manager.LoadSceneAsync("scene/success");
                Assert.That(result, Is.EqualTo(scene));
                Assert.That(rawAccess.InitializeCount, Is.EqualTo(1));
                Assert.That(rawAccess.GetSceneLoadCount("scene/success"), Is.EqualTo(1));
                Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.Zero);

                manager.Dispose();
                Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.EqualTo(1));
            });
        }

        /// <summary>验证预加载就绪后保持激活关闭且占用场景入口，只有普通切换命令执行后才提交场景。</summary>
        /// <returns>推进预加载和切换命令的测试枚举器。</returns>
        [UnityTest]
        public IEnumerator PreloadScene_WaitsForIndependentSwitchCommand()
        {
            return RunAsyncTest(async () =>
            {
                const string address = "scene/preloaded";
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("PreloadedScene");
                rawAccess.RegisterCompletedScene(address, scene);
                using (ScenePreloadHandle prepared = await manager.PreloadSceneAsync(address))
                {
                    Assert.That(rawAccess.GetSceneActivationCount(address), Is.Zero);
                    Assert.Throws<InvalidOperationException>(() => manager.LoadSceneAsync("scene/concurrent"));
                    float progressBefore = Core.Loading.LoadProgressTracker.Instance.Progress;
                    var command = new SwitchSceneCommand(prepared);
                    Assert.That(command, Is.Not.InstanceOf<Core.Loading.LoadCommand>());
                    CommandScheduler scheduler = CommandScheduler.Instance;
                    scheduler.Stop();
                    scheduler.Start();
                    try
                    {
                        Assert.That(scheduler.AddCommand(command), Is.True);
                        for (int tick = 0; tick < 20 && command.State != CommandState.Succeeded; tick++)
                        {
                            scheduler.Tick(0f);
                            await Task.Yield();
                        }

                        Assert.That(command.State, Is.EqualTo(CommandState.Succeeded));
                        Assert.That(rawAccess.GetSceneActivationCount(address), Is.EqualTo(1));
                        Assert.That(Core.Loading.LoadProgressTracker.Instance.Progress, Is.EqualTo(progressBefore));
                        Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.Zero);
                    }
                    finally
                    {
                        scheduler.Stop();
                    }
                }

                manager.Dispose();
                Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.EqualTo(1));
            });
        }

        /// <summary>验证放弃已就绪场景不会激活，并在清理后允许新的场景请求。</summary>
        /// <returns>等待取消清理与下一次加载的测试枚举器。</returns>
        [UnityTest]
        public IEnumerator PreloadScene_DisposeBeforeActivationReleasesReservation()
        {
            return RunAsyncTest(async () =>
            {
                const string address = "scene/preload-canceled";
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("CanceledPreload");
                rawAccess.RegisterCompletedScene(address, scene);
                ScenePreloadHandle prepared = await manager.PreloadSceneAsync(address);
                Task completion = (Task)typeof(ScenePreloadHandle).GetField("completion",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(prepared);
                prepared.Dispose();
                prepared.Dispose();
                await AssertTaskThrowsAsync<OperationCanceledException>(completion);
                Assert.That(rawAccess.GetSceneActivationCount(address), Is.Zero);
                Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.EqualTo(1));

                Scene next = CreateTestScene("AfterCanceledPreload");
                rawAccess.RegisterCompletedScene("scene/after-preload", next);
                Assert.That(await manager.LoadSceneAsync("scene/after-preload"), Is.EqualTo(next));
            });
        }

        /// <summary>验证预加载未就绪时的失败和取消都结束等待，且不会阻塞后续预加载。</summary>
        /// <returns>等待失败、取消与恢复结果的测试枚举器。</returns>
        [UnityTest]
        public IEnumerator PreloadScene_FailureAndCancellationCompletePreparationWait()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Task<ScenePreloadHandle> failed = manager.PreloadSceneAsync("scene/preload-failed");
                rawAccess.FailScene("scene/preload-failed", new InvalidOperationException("Expected preload failure."));
                await AssertTaskThrowsAsync<InvalidOperationException>(failed);
                using (var cancellation = new CancellationTokenSource())
                {
                    Task<ScenePreloadHandle> canceled = manager.PreloadSceneAsync("scene/preload-pending", cancellation.Token);
                    cancellation.Cancel();
                    await AssertTaskThrowsAsync<OperationCanceledException>(canceled);
                }

                Scene scene = CreateTestScene("RecoveredPreload");
                rawAccess.RegisterCompletedScene("scene/preload-recovered", scene);
                using (ScenePreloadHandle prepared = await manager.PreloadSceneAsync("scene/preload-recovered"))
                {
                    Assert.That(await manager.ActivateSceneAsync(prepared), Is.EqualTo(scene));
                }
            });
        }

        /// <summary>验证预加载占用只能由原 Manager 激活一次，拒绝错误所有者和重复激活。</summary>
        /// <returns>等待激活及非法调用验证的测试枚举器。</returns>
        [UnityTest]
        public IEnumerator PreloadScene_RejectsForeignOwnerAndDuplicateActivation()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("OwnedPreload");
                rawAccess.RegisterCompletedScene("scene/owned-preload", scene);
                using (ScenePreloadHandle prepared = await manager.PreloadSceneAsync("scene/owned-preload"))
                using (ResourceManager other = ResourceManager.CreateForTesting(rawAccess))
                {
                    await AssertTaskThrowsAsync<ArgumentException>(other.ActivateSceneAsync(prepared));
                    Assert.That(await manager.ActivateSceneAsync(prepared), Is.EqualTo(scene));
                    await AssertTaskThrowsAsync<InvalidOperationException>(manager.ActivateSceneAsync(prepared));
                    Assert.That(rawAccess.GetSceneActivationCount("scene/owned-preload"), Is.EqualTo(1));
                }
            });
        }

        /// <summary>验证进行中的 Single 场景切换会同步拒绝第二个请求，且取消后允许新请求。</summary>
        [UnityTest]
        public IEnumerator LoadSceneAsync_RejectsConcurrentRequestAndRecoversAfterCancellation()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                CancellationTokenSource cancellation = new CancellationTokenSource();
                Task<Scene> first = manager.LoadSceneAsync("scene/pending", cancellation.Token);

                Assert.Throws<InvalidOperationException>(
                    () => manager.LoadSceneAsync("scene/rejected"));
                Assert.That(rawAccess.GetSceneLoadCount("scene/rejected"), Is.Zero);

                cancellation.Cancel();
                await AssertTaskThrowsAsync<OperationCanceledException>(first);
                Assert.That(rawAccess.GetSceneCancellationCount("scene/pending"), Is.EqualTo(1));

                Scene recoveredScene = CreateTestScene("SceneRecovered");
                rawAccess.RegisterCompletedScene("scene/recovered", recoveredScene);
                Assert.That(
                    await manager.LoadSceneAsync("scene/recovered"),
                    Is.EqualTo(recoveredScene));
                cancellation.Dispose();
            });
        }

        /// <summary>验证底层已提交有效场景后紧随到达的调用方取消不会撤销成功结果或立即释放所有权。</summary>
        [UnityTest]
        public IEnumerator LoadSceneAsync_CancellationAfterRawCommitKeepsSuccessfulOwnership()
        {
            return RunAsyncTest(async () =>
            {
                const string address = "scene/committed-before-cancellation";
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("SceneCommittedBeforeCancellation");
                TaskCompletionSource<Scene> commitGate =
                    rawAccess.EnqueueSceneWithAsynchronousContinuations(address);
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    Task<Scene> sceneTask = manager.LoadSceneAsync(address, cancellation.Token);
                    Assert.That(rawAccess.GetSceneLoadCount(address), Is.EqualTo(1));

                    commitGate.SetResult(scene);
                    Assert.That(commitGate.Task.Status, Is.EqualTo(TaskStatus.RanToCompletion));
                    cancellation.Cancel();

                    Scene result = await sceneTask;
                    Assert.That(result, Is.EqualTo(scene));
                    Assert.That(rawAccess.GetSceneCancellationCount(address), Is.Zero);
                    Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.Zero);
                }

                manager.Dispose();
                Assert.That(rawAccess.GetSceneReleaseCount(scene), Is.EqualTo(1));
            });
        }

        /// <summary>验证底层场景失败传播给调用方、清空进行中槽，并允许后续 Single 请求成功。</summary>
        [UnityTest]
        public IEnumerator LoadSceneAsync_FailureAllowsNextRequest()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Task<Scene> failed = manager.LoadSceneAsync("scene/failed");
                rawAccess.FailScene(
                    "scene/failed",
                    new InvalidOperationException("Expected scene load failure."));
                await AssertTaskThrowsAsync<InvalidOperationException>(failed);

                Scene recoveredScene = CreateTestScene("SceneAfterFailure");
                rawAccess.RegisterCompletedScene("scene/after-failure", recoveredScene);
                Assert.That(
                    await manager.LoadSceneAsync("scene/after-failure"),
                    Is.EqualTo(recoveredScene));
            });
        }

        /// <summary>验证连续 Single 切换只保留新场景，并对未触发卸载事件的旧所有权释放一次。</summary>
        [UnityTest]
        public IEnumerator LoadSceneAsync_SequentialReplacementReleasesPreviousSceneOnce()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Scene firstScene = CreateTestScene("SceneFirst");
                Scene secondScene = CreateTestScene("SceneSecond");
                rawAccess.RegisterCompletedScene("scene/first", firstScene);
                rawAccess.RegisterCompletedScene("scene/second", secondScene);

                await manager.LoadSceneAsync("scene/first");
                await manager.LoadSceneAsync("scene/second");

                Assert.That(rawAccess.GetSceneReleaseCount(firstScene), Is.EqualTo(1));
                Assert.That(rawAccess.GetSceneReleaseCount(secondScene), Is.Zero);
                manager.Dispose();
                Assert.That(rawAccess.GetSceneReleaseCount(firstScene), Is.EqualTo(1));
                Assert.That(rawAccess.GetSceneReleaseCount(secondScene), Is.EqualTo(1));
            });
        }

        /// <summary>验证 Dispose 会取消尚未完成的底层场景操作并让调用方收到取消终态。</summary>
        [UnityTest]
        public IEnumerator Dispose_CancelsInFlightSceneLoad()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Task<Scene> sceneTask = manager.LoadSceneAsync("scene/dispose-pending");

                manager.Dispose();

                await AssertTaskThrowsAsync<OperationCanceledException>(sceneTask);
                Assert.That(
                    rawAccess.GetSceneCancellationCount("scene/dispose-pending"),
                    Is.EqualTo(1));
            });
        }

        /// <summary>验证 Manager 的初始化与场景成功日志包含层级、状态和 Single 所有权计数。</summary>
        [UnityTest]
        public IEnumerator SceneLoad_ReportsManagerLogsAndManagedSceneCount()
        {
            return RunAsyncTest(async () =>
            {
                rawAccess.RegisterCompletedInitialization();
                Scene scene = CreateTestScene("SceneLogged");
                rawAccess.RegisterCompletedScene("scene/logged", scene);
                SetLogToggle("resourceEnabled", true);
                LogAssert.Expect(
                    LogType.Log,
                    "[ResourceManager] SceneLoadRequested address='scene/logged' mode=Single " +
                    "inFlight=true managedScenes=0.");
                LogAssert.Expect(
                    LogType.Log,
                    "[ResourceManager] InitializeRequested shared=false inFlight=true managedScenes=0.");
                LogAssert.Expect(
                    LogType.Log,
                    "[ResourceManager] InitializeSucceeded inFlight=false managedScenes=0.");
                LogAssert.Expect(
                    LogType.Log,
                    $"[ResourceManager] SceneLoadSucceeded address='scene/logged' " +
                    $"scene='{scene.name}' mode=Single inFlight=false managedScenes=1.");
                await manager.LoadSceneAsync("scene/logged");

                SetLogToggle("resourceEnabled", false);
                LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>逐个关闭仍有效且已加载的测试 Preview Scene，不读取或改变 Test Runner 活动场景。</summary>
        private void CloseCreatedPreviewScenes()
        {
            Exception cleanupFailure = null;
            for (int index = createdScenes.Count - 1; index >= 0; index--)
            {
                Scene scene = createdScenes[index];
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    continue;
                }

                try
                {
                    EditorSceneManager.ClosePreviewScene(scene);
                }
                catch (Exception exception)
                {
                    if (cleanupFailure == null)
                    {
                        cleanupFailure = exception;
                    }
                }
            }

            createdScenes.Clear();
            if (cleanupFailure != null)
            {
                ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
            }
        }

        /// <summary>创建一个不进入 Test Runner 活动场景集合的有效 Preview Scene，并登记清理所有权。</summary>
        /// <param name="namePrefix">用于诊断的场景名前缀。</param>
        /// <returns>新建且已加载的临时场景。</returns>
        private Scene CreateTestScene(string namePrefix)
        {
            Scene scene = EditorSceneManager.NewPreviewScene();
            createdScenes.Add(scene);
            Assert.That(scene.IsValid(), Is.True, namePrefix);
            Assert.That(scene.isLoaded, Is.True, namePrefix);
            return scene;
        }

        /// <summary>验证同地址同类型并发请求只加载一次，独立 Handle 在最后释放时才释放原始资源。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_DeduplicatesAndCountsIndependentHandles()
        {
            return RunAsyncTest(async () =>
            {
            Task<ResourceHandle<Texture2D>> firstTask = manager.GetAssetAsync<Texture2D>("shared");
            Task<ResourceHandle<Texture2D>> secondTask = manager.GetAssetAsync<Texture2D>("shared");
            Assert.That(rawAccess.GetLoadCount<Texture2D>("shared"), Is.EqualTo(1));

            Texture2D texture = rawAccess.Complete<Texture2D>("shared", new Texture2D(1, 1));
            ResourceHandle<Texture2D> first = await firstTask;
            ResourceHandle<Texture2D> second = await secondTask;
            Assert.That(first.Asset, Is.SameAs(texture));
            Assert.That(second.Asset, Is.SameAs(texture));

            first.Dispose();
            first.Dispose();
            Assert.That(first.IsReleased, Is.True);
            Assert.Throws<ObjectDisposedException>(() => { Texture2D ignored = first.Asset; });
            Assert.That(rawAccess.GetReleaseCount(texture), Is.Zero);

            second.Dispose();
            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            });
        }

        /// <summary>验证相同地址的不同资源类型使用相互独立的加载与释放条目。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_IsolatesExactAssetTypes()
        {
            return RunAsyncTest(async () =>
            {
            Task<ResourceHandle<Texture2D>> textureTask = manager.GetAssetAsync<Texture2D>("typed");
            Task<ResourceHandle<Material>> materialTask = manager.GetAssetAsync<Material>("typed");
            Texture2D texture = rawAccess.Complete<Texture2D>("typed", new Texture2D(1, 1));
            Material material = rawAccess.Complete<Material>("typed", new Material(Shader.Find("Sprites/Default")));

            ResourceHandle<Texture2D> textureHandle = await textureTask;
            ResourceHandle<Material> materialHandle = await materialTask;
            Assert.That(rawAccess.GetLoadCount<Texture2D>("typed"), Is.EqualTo(1));
            Assert.That(rawAccess.GetLoadCount<Material>("typed"), Is.EqualTo(1));

            textureHandle.Dispose();
            materialHandle.Dispose();
            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            Assert.That(rawAccess.GetReleaseCount(material), Is.EqualTo(1));
            });
        }

        /// <summary>验证宽泛 Object 请求即使实际返回 Prefab，也不会绕过 GameObject 实例管理入口。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_RejectsRuntimeGameObjectResult()
        {
            return RunAsyncTest(async () =>
            {
            Task<ResourceHandle<Object>> handleTask = manager.GetAssetAsync<Object>("object-prefab");
            GameObject prefab = new GameObject("ObjectPrefab");
            rawAccess.Complete<Object>("object-prefab", prefab);

            await AssertTaskThrowsAsync<InvalidOperationException>(handleTask);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            });
        }

        /// <summary>验证失败条目会移除，使相同地址和类型的下一次请求重新加载。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_RemovesFailureForRetry()
        {
            return RunAsyncTest(async () =>
            {
            Task<ResourceHandle<Texture2D>> failedTask = manager.GetAssetAsync<Texture2D>("retry");
            rawAccess.Fail<Texture2D>("retry", new InvalidOperationException("expected"));
            await AssertTaskThrowsAsync<InvalidOperationException>(failedTask);

            Task<ResourceHandle<Texture2D>> retryTask = manager.GetAssetAsync<Texture2D>("retry");
            Texture2D texture = rawAccess.Complete<Texture2D>("retry", new Texture2D(1, 1));
            ResourceHandle<Texture2D> retryHandle = await retryTask;
            Assert.That(rawAccess.GetLoadCount<Texture2D>("retry"), Is.EqualTo(2));
            retryHandle.Dispose();
            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            });
        }

        /// <summary>验证取消一个调用方不会取消共享加载，其他调用方仍可取得资源。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_CancelsOnlyOneWaiter()
        {
            return RunAsyncTest(async () =>
            {
            CancellationTokenSource cancellation = new CancellationTokenSource();
            Task<ResourceHandle<Texture2D>> canceledTask =
                manager.GetAssetAsync<Texture2D>("cancel-one", cancellation.Token);
            Task<ResourceHandle<Texture2D>> successfulTask = manager.GetAssetAsync<Texture2D>("cancel-one");

            cancellation.Cancel();
            await AssertTaskThrowsAsync<OperationCanceledException>(canceledTask);
            Texture2D texture = rawAccess.Complete<Texture2D>("cancel-one", new Texture2D(1, 1));
            ResourceHandle<Texture2D> successfulHandle = await successfulTask;
            Assert.That(rawAccess.GetLoadCount<Texture2D>("cancel-one"), Is.EqualTo(1));

            successfulHandle.Dispose();
            cancellation.Dispose();
            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            });
        }

        /// <summary>验证全部调用方取消后底层加载仍完成，并在无人取得 Handle 时立即释放结果。</summary>
        [UnityTest]
        public IEnumerator GetAssetAsync_ReleasesCompletionAfterAllWaitersCancel()
        {
            return RunAsyncTest(async () =>
            {
            CancellationTokenSource cancellation = new CancellationTokenSource();
            Task<ResourceHandle<Texture2D>> canceledTask =
                manager.GetAssetAsync<Texture2D>("cancel-all", cancellation.Token);
            cancellation.Cancel();
            await AssertTaskThrowsAsync<OperationCanceledException>(canceledTask);

            Texture2D texture = rawAccess.Complete<Texture2D>("cancel-all", new Texture2D(1, 1));
            await Task.Yield();
            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            cancellation.Dispose();
            });
        }

        /// <summary>验证未注册池的 Prefab 实例由 Manager 追踪，归还时销毁实例并释放 Prefab 引用。</summary>
        [UnityTest]
        public IEnumerator GetGameObjectAsync_TracksStandaloneInstance()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("standalone", new GameObject("StandalonePrefab"));
            GameObject instanceObject = await manager.GetGameObjectAsync("standalone");
            GameObject unknown = new GameObject("Unknown");

            Assert.That(instanceObject, Is.Not.SameAs(prefab));
            Assert.That(manager.Release(instanceObject), Is.True);
            Assert.That(manager.Release(instanceObject), Is.False);
            Assert.That(manager.Release(unknown), Is.False);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            Object.DestroyImmediate(unknown);
            });
        }

        /// <summary>验证未池化实例被外部立即销毁时会自动释放其独立 Prefab 引用。</summary>
        [UnityTest]
        public IEnumerator GetGameObjectAsync_ExternalDestroyReleasesStandalonePrefab()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("destroyed-standalone", new GameObject("DestroyedPrefab"));
            GameObject instanceObject = await manager.GetGameObjectAsync("destroyed-standalone");

            Object.DestroyImmediate(instanceObject);

            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            Assert.That(manager.Release(instanceObject), Is.False);
            });
        }

        /// <summary>验证池预热、优先复用、空闲容量、回调顺序及注销后的 Prefab 释放。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_ReusesWithinCapacityAndRunsCallbacks()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("pooled", new GameObject("PooledPrefab"));
            List<string> callbacks = new List<string>();
            manager.RegisterGameObjectPool(
                "pooled",
                new GameObjectPoolOptions(
                    1,
                    value => callbacks.Add("acquire:" + value.name),
                    value => callbacks.Add("release:" + value.name)));

            await manager.PrewarmGameObjectPoolAsync("pooled", 1);
            GameObject first = await manager.GetGameObjectAsync("pooled");
            manager.Release(first);
            GameObject reused = await manager.GetGameObjectAsync("pooled");
            GameObject overflow = await manager.GetGameObjectAsync("pooled");
            Assert.That(reused, Is.SameAs(first));
            Assert.That(callbacks[0], Does.StartWith("acquire:"));
            Assert.That(callbacks[1], Does.StartWith("release:"));

            Assert.That(manager.Release(reused), Is.True);
            Assert.That(manager.Release(overflow), Is.True);
            Assert.That(manager.Release(overflow), Is.False);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.Zero);
            Assert.That(manager.UnregisterGameObjectPool("pooled"), Is.True);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            });
        }

        /// <summary>验证池地址在延迟注销期间不能重新注册，最后一个活动实例归还后才释放 Prefab。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_DelaysUnregisterUntilActiveInstanceReturns()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("delayed", new GameObject("DelayedPrefab"));
            manager.RegisterGameObjectPool("delayed", new GameObjectPoolOptions(2));
            GameObject active = await manager.GetGameObjectAsync("delayed");

            Assert.That(manager.UnregisterGameObjectPool("delayed"), Is.True);
            Assert.That(manager.HasGameObjectPool("delayed"), Is.False);
            Assert.Throws<InvalidOperationException>(
                () => manager.RegisterGameObjectPool("delayed", new GameObjectPoolOptions(1)));
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.Zero);

            Assert.That(manager.Release(active), Is.True);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            Assert.DoesNotThrow(
                () => manager.RegisterGameObjectPool("delayed", new GameObjectPoolOptions(1)));
            });
        }

        /// <summary>验证延迟注销中的池在活动实例被外部销毁后完成 Prefab 释放并允许重新注册。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_ExternalDestroyCompletesDelayedUnregister()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("destroyed-pooled", new GameObject("DestroyedPooledPrefab"));
            manager.RegisterGameObjectPool("destroyed-pooled", new GameObjectPoolOptions(1));
            GameObject active = await manager.GetGameObjectAsync("destroyed-pooled");
            manager.UnregisterGameObjectPool("destroyed-pooled");

            Object.DestroyImmediate(active);

            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            Assert.DoesNotThrow(
                () => manager.RegisterGameObjectPool("destroyed-pooled", new GameObjectPoolOptions(1)));
            });
        }

        /// <summary>验证池在 Prefab 加载过程中注销后会释放完成结果，并在观察完成后允许重新注册。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_UnregistersWhilePrefabIsLoading()
        {
            return RunAsyncTest(async () =>
            {
            manager.RegisterGameObjectPool("loading-pool", new GameObjectPoolOptions(1));
            Task prewarmTask = manager.PrewarmGameObjectPoolAsync("loading-pool", 1);
            Assert.That(manager.UnregisterGameObjectPool("loading-pool"), Is.True);
            GameObject prefab = rawAccess.Complete<GameObject>("loading-pool", new GameObject("LoadingPoolPrefab"));

            await AssertTaskThrowsAsync<InvalidOperationException>(prewarmTask);
            await Task.Yield();
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            Assert.DoesNotThrow(
                () => manager.RegisterGameObjectPool("loading-pool", new GameObjectPoolOptions(1)));
            });
        }

        /// <summary>验证获取和归还回调抛错后池与 Manager 追踪仍保持一致并可继续复用。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_CallbackFailuresKeepTrackingConsistent()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("callback-pool", new GameObject("CallbackPoolPrefab"));
            bool failAcquire = true;
            bool failRelease = true;
            manager.RegisterGameObjectPool(
                "callback-pool",
                new GameObjectPoolOptions(
                    1,
                    value =>
                    {
                        if (failAcquire)
                        {
                            failAcquire = false;
                            throw new InvalidOperationException("acquire");
                        }
                    },
                    value =>
                    {
                        if (failRelease)
                        {
                            failRelease = false;
                            throw new InvalidOperationException("release");
                        }
                    }));

            await AssertTaskThrowsAsync<InvalidOperationException>(
                manager.GetGameObjectAsync("callback-pool"));
            GameObject active = await manager.GetGameObjectAsync("callback-pool");
            Assert.Throws<InvalidOperationException>(() => manager.Release(active));
            Assert.That(manager.Release(active), Is.False);

            GameObject reused = await manager.GetGameObjectAsync("callback-pool");
            Assert.That(manager.Release(reused), Is.True);
            manager.UnregisterGameObjectPool("callback-pool");
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            });
        }

        /// <summary>验证清空全部池采用与单池注销相同的延迟释放语义。</summary>
        [UnityTest]
        public IEnumerator ClearGameObjectPools_DelaysReleaseUntilActiveInstanceReturns()
        {
            return RunAsyncTest(async () =>
            {
            GameObject prefab = rawAccess.RegisterCompleted("clear-pool", new GameObject("ClearPoolPrefab"));
            manager.RegisterGameObjectPool("clear-pool", new GameObjectPoolOptions(1));
            GameObject active = await manager.GetGameObjectAsync("clear-pool");

            manager.ClearGameObjectPools();
            Assert.That(manager.HasGameObjectPool("clear-pool"), Is.False);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.Zero);
            Assert.That(manager.Release(active), Is.True);
            Assert.That(rawAccess.GetReleaseCount(prefab), Is.EqualTo(1));
            });
        }

        /// <summary>验证 Manager 关闭时单个原始释放失败不会中断其他条目清理，且全部 Handle 都失效。</summary>
        [UnityTest]
        public IEnumerator Dispose_ContinuesAfterRawReleaseFailure()
        {
            return RunAsyncTest(async () =>
            {
            Texture2D texture = rawAccess.RegisterCompleted("dispose-texture", new Texture2D(1, 1));
            Material material = rawAccess.RegisterCompleted(
                "dispose-material",
                new Material(Shader.Find("Sprites/Default")));
            ResourceHandle<Texture2D> textureHandle = await manager.GetAssetAsync<Texture2D>("dispose-texture");
            ResourceHandle<Material> materialHandle = await manager.GetAssetAsync<Material>("dispose-material");
            rawAccess.ThrowOnRelease(texture);

            Assert.Throws<AggregateException>(() => manager.Dispose());

            Assert.That(rawAccess.GetReleaseCount(texture), Is.EqualTo(1));
            Assert.That(rawAccess.GetReleaseCount(material), Is.EqualTo(1));
            Assert.That(textureHandle.IsReleased, Is.True);
            Assert.That(materialHandle.IsReleased, Is.True);
            Assert.Throws<ObjectDisposedException>(() => { Texture2D ignored = textureHandle.Asset; });
            Assert.Throws<ObjectDisposedException>(() => { Material ignored = materialHandle.Asset; });
            });
        }

        /// <summary>验证重复注册、越界预热和未知实例释放均遵循明确失败合同。</summary>
        [UnityTest]
        public IEnumerator GameObjectPool_ValidatesRegistrationAndPrewarmArguments()
        {
            return RunAsyncTest(async () =>
            {
            manager.RegisterGameObjectPool("validated", new GameObjectPoolOptions(1));
            GameObject unknown = new GameObject("UnknownPoolObject");
            Assert.Throws<InvalidOperationException>(
                () => manager.RegisterGameObjectPool("validated", new GameObjectPoolOptions(1)));
            await AssertTaskThrowsAsync<ArgumentOutOfRangeException>(
                manager.PrewarmGameObjectPoolAsync("validated", 2));
            Assert.That(manager.Release(unknown), Is.False);
            Object.DestroyImmediate(unknown);
            });
        }

        /// <summary>验证默认配置会同时屏蔽资源引用和对象池高频日志。</summary>
        [UnityTest]
        public IEnumerator DiagnosticLogging_DefaultConfigurationSuppressesHighFrequencyLogs()
        {
            return RunAsyncTest(async () =>
            {
            rawAccess.RegisterCompleted("silent-resource", new Texture2D(1, 1));
            ResourceHandle<Texture2D> handle = await manager.GetAssetAsync<Texture2D>("silent-resource");
            handle.Dispose();

            rawAccess.RegisterCompleted("silent-pool", new GameObject("SilentPoolPrefab"));
            manager.RegisterGameObjectPool("silent-pool", new GameObjectPoolOptions(1));
            GameObject instanceObject = await manager.GetGameObjectAsync("silent-pool");
            manager.Release(instanceObject);
            manager.UnregisterGameObjectPool("silent-pool");

            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证开启资源分类后输出请求、缓存以及两次引用增加和减少的精确计数。</summary>
        [UnityTest]
        public IEnumerator ResourceLogging_ReportsLoadAndReferenceCountsWhenEnabled()
        {
            return RunAsyncTest(async () =>
            {
            SetLogToggle("resourceEnabled", true);

            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Request address='logged-resource' type='UnityEngine.Texture2D' " +
                "cacheHit=false waiters=1 cacheEntries=1 trackedHandles=0.");
            Task<ResourceHandle<Texture2D>> firstTask =
                manager.GetAssetAsync<Texture2D>("logged-resource");

            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] CacheStored address='logged-resource' type='UnityEngine.Texture2D' " +
                "cacheEntries=1 waiters=1.");
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Retain address='logged-resource' type='UnityEngine.Texture2D' " +
                "refCount=0->1 cacheHit=false cacheEntries=1 trackedHandles=1 " +
                "managedInstances=0 registeredPools=0.");
            rawAccess.Complete<Texture2D>("logged-resource", new Texture2D(1, 1));
            ResourceHandle<Texture2D> first = await firstTask;

            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Request address='logged-resource' type='UnityEngine.Texture2D' " +
                "cacheHit=true waiters=1 cacheEntries=1 trackedHandles=1.");
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Retain address='logged-resource' type='UnityEngine.Texture2D' " +
                "refCount=1->2 cacheHit=true cacheEntries=1 trackedHandles=2 " +
                "managedInstances=0 registeredPools=0.");
            ResourceHandle<Texture2D> second =
                await manager.GetAssetAsync<Texture2D>("logged-resource");

            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Release address='logged-resource' type='UnityEngine.Texture2D' " +
                "refCount=2->1 evict=false cacheEntries=1 trackedHandles=1 " +
                "managedInstances=0 registeredPools=0.");
            first.Dispose();

            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Release address='logged-resource' type='UnityEngine.Texture2D' " +
                "refCount=1->0 evict=true cacheEntries=1 trackedHandles=0 " +
                "managedInstances=0 registeredPools=0.");
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] CacheEvicted address='logged-resource' type='UnityEngine.Texture2D' " +
                "cacheEntries=0 trackedHandles=0 managedInstances=0 registeredPools=0.");
            second.Dispose();
            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证开启资源分类后底层加载失败只记录一次带地址和类型的异常日志。</summary>
        [UnityTest]
        public IEnumerator ResourceLogging_ReportsLoadFailureWhenEnabled()
        {
            return RunAsyncTest(async () =>
            {
            SetLogToggle("resourceEnabled", true);
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] Request address='logged-failure' type='UnityEngine.Texture2D' " +
                "cacheHit=false waiters=1 cacheEntries=1 trackedHandles=0.");
            Task<ResourceHandle<Texture2D>> loadTask =
                manager.GetAssetAsync<Texture2D>("logged-failure");

            LogAssert.Expect(
                LogType.Exception,
                new Regex(
                    @"InvalidOperationException: \[ResourceManager\] CacheLoadFailed " +
                    @"address='logged-failure' type='UnityEngine\.Texture2D' cacheEntries=1\."));
            rawAccess.Fail<Texture2D>(
                "logged-failure",
                new InvalidOperationException("Expected logged load failure."));
            await AssertTaskThrowsAsync<InvalidOperationException>(loadTask);
            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证对象池完整成功生命周期日志包含地址、实例来源、当前数量和空闲容量。</summary>
        [UnityTest]
        public IEnumerator PoolLogging_ReportsAcquireAndReturnWhenEnabled()
        {
            return RunAsyncTest(async () =>
            {
            SetLogToggle("poolEnabled", true);
            rawAccess.RegisterCompleted("logged-pool", new GameObject("LoggedPoolPrefab"));
            LogAssert.Expect(
                LogType.Log,
                "[Pool] Registered address='logged-pool' idleCapacity=2 registeredPools=1.");
            manager.RegisterGameObjectPool("logged-pool", new GameObjectPoolOptions(2));

            LogAssert.Expect(
                LogType.Log,
                "[Pool] Ready address='logged-pool' active=0 idle=0 total=0 " +
                "idleCapacity=2 registeredPools=1.");
            LogAssert.Expect(
                LogType.Log,
                "[Pool] PrewarmSucceeded address='logged-pool' targetIdle=1 created=1 " +
                "active=0 idle=1 total=1 idleCapacity=2 registeredPools=1.");
            await manager.PrewarmGameObjectPoolAsync("logged-pool", 1);

            LogAssert.Expect(
                LogType.Log,
                new Regex(
                    @"\[Pool\] Acquire address='logged-pool' instanceId=-?\d+ source=reused " +
                    @"active=1 idle=0 total=1 idleCapacity=2 managedInstances=1 registeredPools=1\."));
            GameObject instanceObject = await manager.GetGameObjectAsync("logged-pool");

            LogAssert.Expect(
                LogType.Log,
                $"[Pool] Return address='logged-pool' instanceId={instanceObject.GetInstanceID()} " +
                "result=cached active=0 idle=1 total=1 idleCapacity=2 " +
                "managedInstances=0 registeredPools=1.");
            Assert.That(manager.Release(instanceObject), Is.True);

            LogAssert.Expect(
                LogType.Log,
                "[Pool] UnregisterStarted address='logged-pool' active=0 destroyedIdle=1 " +
                "idleCapacity=2 deferred=false registeredPools=1.");
            LogAssert.Expect(
                LogType.Log,
                "[Pool] UnregisterCompleted address='logged-pool' active=0 idle=0 total=0 " +
                "idleCapacity=2 registeredPools=0.");
            manager.UnregisterGameObjectPool("logged-pool");
            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证对象池获取回调失败会记录一次带地址的异常日志并保持原异常传播。</summary>
        [UnityTest]
        public IEnumerator PoolLogging_ReportsAcquireFailureWhenEnabled()
        {
            return RunAsyncTest(async () =>
            {
            rawAccess.RegisterCompleted("failed-acquire-pool", new GameObject("FailedAcquirePrefab"));
            manager.RegisterGameObjectPool(
                "failed-acquire-pool",
                new GameObjectPoolOptions(
                    1,
                    value => throw new InvalidOperationException("Expected acquire callback failure.")));

            SetLogToggle("poolEnabled", true);
            LogAssert.Expect(
                LogType.Log,
                "[Pool] Ready address='failed-acquire-pool' active=0 idle=0 total=0 " +
                "idleCapacity=1 registeredPools=1.");
            LogAssert.Expect(
                LogType.Exception,
                new Regex(
                    @"InvalidOperationException: \[Pool\] AcquireFailed address='failed-acquire-pool' " +
                    @"active=0 idle=0 total=0 idleCapacity=1\."));
            await AssertTaskThrowsAsync<InvalidOperationException>(
                manager.GetGameObjectAsync("failed-acquire-pool"));
            SetLogToggle("poolEnabled", false);
            manager.UnregisterGameObjectPool("failed-acquire-pool");
            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证对象池回池回调失败会记录实例上下文并保持原异常传播。</summary>
        [UnityTest]
        public IEnumerator PoolLogging_ReportsReturnFailureWhenEnabled()
        {
            return RunAsyncTest(async () =>
            {
            rawAccess.RegisterCompleted("failed-return-pool", new GameObject("FailedReturnPrefab"));
            manager.RegisterGameObjectPool(
                "failed-return-pool",
                new GameObjectPoolOptions(
                    1,
                    null,
                    value => throw new InvalidOperationException("Expected return callback failure.")));

            SetLogToggle("poolEnabled", true);
            LogAssert.Expect(
                LogType.Log,
                "[Pool] Ready address='failed-return-pool' active=0 idle=0 total=0 " +
                "idleCapacity=1 registeredPools=1.");
            LogAssert.Expect(
                LogType.Log,
                new Regex(
                    @"\[Pool\] Acquire address='failed-return-pool' instanceId=-?\d+ source=created " +
                    @"active=1 idle=0 total=1 idleCapacity=1 managedInstances=1 registeredPools=1\."));
            GameObject instanceObject = await manager.GetGameObjectAsync("failed-return-pool");
            int instanceId = instanceObject.GetInstanceID();

            LogAssert.Expect(
                LogType.Exception,
                new Regex(
                    $@"InvalidOperationException: \[Pool\] ReturnFailed address='failed-return-pool' " +
                    $@"instanceId={instanceId} active=0 idle=1 total=1 idleCapacity=1\."));
            Assert.Throws<InvalidOperationException>(() => manager.Release(instanceObject));
            SetLogToggle("poolEnabled", false);
            manager.UnregisterGameObjectPool("failed-return-pool");
            LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>设置当前测试日志配置中的指定私有分类开关。</summary>
        /// <param name="fieldName">要设置的序列化字段名。</param>
        /// <param name="enabled">要写入的启用状态。</param>
        private void SetLogToggle(string fieldName, bool enabled)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            field.SetValue(logConfig, enabled);
        }

        /// <summary>把不阻塞主线程的异步测试任务转换为 Unity Test Runner 可执行的协程。</summary>
        /// <param name="testBody">创建异步测试任务的函数；不允许为 null，也不得返回 null。</param>
        /// <returns>逐帧等待任务完成并原样传播失败或取消的测试协程。</returns>
        private static IEnumerator RunAsyncTest(Func<Task> testBody)
        {
            if (testBody == null)
            {
                throw new ArgumentNullException(nameof(testBody));
            }

            Task testTask = testBody();
            if (testTask == null)
            {
                throw new InvalidOperationException("The asynchronous Unity test body returned null.");
            }

            while (!testTask.IsCompleted)
            {
                yield return null;
            }

            if (testTask.IsCanceled)
            {
                throw new OperationCanceledException("The asynchronous Unity test body was canceled.");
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

        /// <summary>等待任务并断言其以指定异常类型失败，兼容项目当前 NUnit 版本。</summary>
        /// <typeparam name="TException">预期异常类型。</typeparam>
        /// <param name="task">要等待的任务；不允许为 null。</param>
        /// <returns>表示断言完成的任务。</returns>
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

        /// <summary>为测试公开 ResourceManager 使用的受保护单例实例查询，不创建或修改实例。</summary>
        private sealed class ResourceManagerSingletonProbe : Singleton<ResourceManager>
        {
            /// <summary>初始化仅用于访问受保护静态查询入口的测试探针。</summary>
            private ResourceManagerSingletonProbe()
            {
            }

            /// <summary>查询 ResourceManager 当前已有的全局实例，且不会触发创建。</summary>
            public static ResourceManager ExistingInstance => GetExistingInstance();
        }

        /// <summary>提供按地址和类型可控完成的原始资源测试替身。</summary>
        private sealed class FakeRawResourceAccess : IRawResourceAccess
        {
            /// <summary>保存依次消费的可控初始化任务。</summary>
            private readonly Queue<TaskCompletionSource<bool>> pendingInitializations =
                new Queue<TaskCompletionSource<bool>>();

            /// <summary>保存底层初始化被请求的累计次数。</summary>
            private int initializeCount;

            /// <summary>保存每个加载键依次消费的可控任务。</summary>
            private readonly Dictionary<FakeResourceKey, Queue<TaskCompletionSource<Object>>> pendingLoads =
                new Dictionary<FakeResourceKey, Queue<TaskCompletionSource<Object>>>();

            /// <summary>保存每个键最近一次已经开始且可由测试完成的任务源。</summary>
            private readonly Dictionary<FakeResourceKey, TaskCompletionSource<Object>> activeLoads =
                new Dictionary<FakeResourceKey, TaskCompletionSource<Object>>();

            /// <summary>保存每个加载键被请求的累计次数。</summary>
            private readonly Dictionary<FakeResourceKey, int> loadCounts =
                new Dictionary<FakeResourceKey, int>();

            /// <summary>保存每个资源引用被释放的累计次数。</summary>
            private readonly Dictionary<Object, int> releaseCounts =
                new Dictionary<Object, int>(ReferenceEqualityComparer<Object>.Instance);

            /// <summary>保存每个场景地址依次消费的可控加载任务。</summary>
            private readonly Dictionary<string, Queue<TaskCompletionSource<Scene>>> pendingSceneLoads =
                new Dictionary<string, Queue<TaskCompletionSource<Scene>>>(StringComparer.Ordinal);

            /// <summary>保存每个场景地址最近一次已经开始且可由测试完成的任务源。</summary>
            private readonly Dictionary<string, TaskCompletionSource<Scene>> activeSceneLoads =
                new Dictionary<string, TaskCompletionSource<Scene>>(StringComparer.Ordinal);

            /// <summary>保存每个场景地址被请求的累计次数。</summary>
            private readonly Dictionary<string, int> sceneLoadCounts =
                new Dictionary<string, int>(StringComparer.Ordinal);

            /// <summary>保存每个场景真正通过激活门并返回给 Manager 的次数。</summary>
            private readonly Dictionary<string, int> sceneActivationCounts =
                new Dictionary<string, int>(StringComparer.Ordinal);

            /// <summary>保存每个场景地址观察到底层取消标记的累计次数。</summary>
            private readonly Dictionary<string, int> sceneCancellationCounts =
                new Dictionary<string, int>(StringComparer.Ordinal);

            /// <summary>保存每个场景身份被要求释放的累计次数。</summary>
            private readonly Dictionary<Scene, int> sceneReleaseCounts =
                new Dictionary<Scene, int>();

            /// <summary>保存被配置为在释放计数后抛出预期异常的资源引用。</summary>
            private readonly HashSet<Object> releaseFailures =
                new HashSet<Object>(ReferenceEqualityComparer<Object>.Instance);

            /// <summary>保存测试创建且需要在结束时销毁的原始 Unity 对象。</summary>
            private readonly List<Object> createdAssets = new List<Object>();

            /// <inheritdoc/>
            public async Task InitializeAsync()
            {
                initializeCount++;
                if (pendingInitializations.Count == 0)
                {
                    pendingInitializations.Enqueue(new TaskCompletionSource<bool>());
                }

                TaskCompletionSource<bool> completion = pendingInitializations.Dequeue();
                await completion.Task;
            }

            /// <inheritdoc/>
            public async Task<T> LoadAsync<T>(string address)
                where T : Object
            {
                FakeResourceKey key = new FakeResourceKey(address, typeof(T));
                int count;
                loadCounts.TryGetValue(key, out count);
                loadCounts[key] = count + 1;
                Queue<TaskCompletionSource<Object>> queue;
                if (!pendingLoads.TryGetValue(key, out queue) || queue.Count == 0)
                {
                    queue = queue ?? new Queue<TaskCompletionSource<Object>>();
                    pendingLoads[key] = queue;
                    queue.Enqueue(new TaskCompletionSource<Object>());
                }

                TaskCompletionSource<Object> completion = queue.Dequeue();
                activeLoads[key] = completion;
                return (T)await completion.Task;
            }

            /// <inheritdoc/>
            public async Task<Scene> LoadSceneAsync(
                string address,
                CancellationToken cancellationToken,
                ScenePreloadHandle preparation = null)
            {
                int count;
                sceneLoadCounts.TryGetValue(address, out count);
                sceneLoadCounts[address] = count + 1;
                Queue<TaskCompletionSource<Scene>> queue;
                if (!pendingSceneLoads.TryGetValue(address, out queue) || queue.Count == 0)
                {
                    queue = queue ?? new Queue<TaskCompletionSource<Scene>>();
                    pendingSceneLoads[address] = queue;
                    queue.Enqueue(new TaskCompletionSource<Scene>());
                }

                TaskCompletionSource<Scene> completion = queue.Dequeue();
                activeSceneLoads[address] = completion;
                using (cancellationToken.Register(() => CancelSceneLoad(address, completion)))
                {
                    Scene scene = await completion.Task;
                    if (preparation != null)
                    {
                        try
                        {
                            await preparation.WaitForActivationAsync(cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            ReleaseScene(scene);
                            throw;
                        }
                    }

                    sceneActivationCounts.TryGetValue(address, out int activated);
                    sceneActivationCounts[address] = activated + 1;
                    return scene;
                }
            }

            /// <inheritdoc/>
            public void Release(Object asset)
            {
                int count;
                releaseCounts.TryGetValue(asset, out count);
                releaseCounts[asset] = count + 1;
                if (releaseFailures.Contains(asset))
                {
                    throw new InvalidOperationException("Expected fake raw release failure.");
                }
            }

            /// <inheritdoc/>
            public void ReleaseScene(Scene scene)
            {
                int count;
                sceneReleaseCounts.TryGetValue(scene, out count);
                sceneReleaseCounts[scene] = count + 1;
            }

            /// <summary>取得底层初始化被请求的累计次数。</summary>
            public int InitializeCount => initializeCount;

            /// <summary>读取指定场景实际通过激活门的次数。</summary>
            /// <param name="address">要查询的场景地址。</param>
            /// <returns>已激活次数，尚未激活时为零。</returns>
            public int GetSceneActivationCount(string address)
            {
                return sceneActivationCounts.TryGetValue(address, out int count) ? count : 0;
            }

            /// <summary>登记下一次初始化调用使用的可控任务。</summary>
            /// <returns>可由测试提交成功或失败的初始化任务源。</returns>
            public TaskCompletionSource<bool> EnqueueInitialization()
            {
                TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>();
                pendingInitializations.Enqueue(completion);
                return completion;
            }

            /// <summary>登记下一次初始化调用会同步成功完成。</summary>
            public void RegisterCompletedInitialization()
            {
                EnqueueInitialization().SetResult(true);
            }

            /// <summary>登记下一次指定地址的场景加载会同步成功完成。</summary>
            /// <param name="address">场景加载使用的大小写敏感地址。</param>
            /// <param name="scene">要由测试替身返回的有效场景。</param>
            public void RegisterCompletedScene(string address, Scene scene)
            {
                EnqueueScene(address).SetResult(scene);
            }

            /// <summary>登记一个异步调度 continuation 的场景提交栅栏，用于稳定覆盖提交后取消竞态。</summary>
            /// <param name="address">下一次场景加载使用的大小写敏感地址。</param>
            /// <returns>先提交成功场景、再立即取消调用方标记的可控任务源。</returns>
            public TaskCompletionSource<Scene> EnqueueSceneWithAsynchronousContinuations(
                string address)
            {
                return EnqueueScene(
                    address,
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            /// <summary>使指定地址当前正在等待的场景加载以预期异常失败。</summary>
            /// <param name="address">当前存在进行中加载的大小写敏感场景地址。</param>
            /// <param name="exception">要传播给 Manager 的预期异常。</param>
            public void FailScene(string address, Exception exception)
            {
                TaskCompletionSource<Scene> completion;
                if (!activeSceneLoads.TryGetValue(address, out completion) || completion.Task.IsCompleted)
                {
                    throw new InvalidOperationException(
                        "No controllable scene load exists for the requested address.");
                }

                completion.SetException(exception);
            }

            /// <summary>取得指定场景地址被请求的累计次数。</summary>
            /// <param name="address">要查询的大小写敏感场景地址。</param>
            /// <returns>底层场景加载累计次数。</returns>
            public int GetSceneLoadCount(string address)
            {
                int count;
                sceneLoadCounts.TryGetValue(address, out count);
                return count;
            }

            /// <summary>取得指定场景地址观察到取消的累计次数。</summary>
            /// <param name="address">要查询的大小写敏感场景地址。</param>
            /// <returns>成功把对应加载任务转为取消的次数。</returns>
            public int GetSceneCancellationCount(string address)
            {
                int count;
                sceneCancellationCounts.TryGetValue(address, out count);
                return count;
            }

            /// <summary>取得指定场景身份被要求释放的累计次数。</summary>
            /// <param name="scene">要查询的场景身份。</param>
            /// <returns>测试访问器接收到的释放次数。</returns>
            public int GetSceneReleaseCount(Scene scene)
            {
                int count;
                sceneReleaseCounts.TryGetValue(scene, out count);
                return count;
            }

            /// <summary>配置指定资源在 Fake 执行释放计数后抛出预期异常。</summary>
            /// <param name="asset">要模拟释放失败的资源引用；不允许为 null。</param>
            public void ThrowOnRelease(Object asset)
            {
                releaseFailures.Add(asset);
            }

            /// <summary>预先登记一个会同步完成的资源结果。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <param name="asset">要返回并在测试结束时销毁的资源。</param>
            /// <returns>原样返回登记资源。</returns>
            public T RegisterCompleted<T>(string address, T asset)
                where T : Object
            {
                Enqueue<T>(address).SetResult(asset);
                createdAssets.Add(asset);
                return asset;
            }

            /// <summary>完成指定键当前正在等待的加载。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <param name="asset">成功加载的资源。</param>
            /// <returns>原样返回资源以便断言。</returns>
            public T Complete<T>(string address, T asset)
                where T : Object
            {
                createdAssets.Add(asset);
                GetActiveCompletion<T>(address).SetResult(asset);
                return asset;
            }

            /// <summary>使指定键当前正在等待的加载失败。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <param name="exception">要传播的预期异常。</param>
            public void Fail<T>(string address, Exception exception)
                where T : Object
            {
                GetActiveCompletion<T>(address).SetException(exception);
            }

            /// <summary>取得指定键的累计原始加载次数。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <returns>累计加载次数。</returns>
            public int GetLoadCount<T>(string address)
                where T : Object
            {
                int count;
                loadCounts.TryGetValue(new FakeResourceKey(address, typeof(T)), out count);
                return count;
            }

            /// <summary>取得指定资源引用的累计释放次数。</summary>
            /// <param name="asset">要查询的资源引用。</param>
            /// <returns>累计释放次数。</returns>
            public int GetReleaseCount(Object asset)
            {
                int count;
                releaseCounts.TryGetValue(asset, out count);
                return count;
            }

            /// <summary>销毁测试创建的全部原始 Unity 对象。</summary>
            public void DestroyAssets()
            {
                foreach (Object asset in createdAssets)
                {
                    if (asset != null)
                    {
                        Object.DestroyImmediate(asset);
                    }
                }

                createdAssets.Clear();
            }

            /// <summary>登记下一次指定键加载使用的可控任务。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <returns>可由测试完成的任务源。</returns>
            private TaskCompletionSource<Object> Enqueue<T>(string address)
                where T : Object
            {
                FakeResourceKey key = new FakeResourceKey(address, typeof(T));
                Queue<TaskCompletionSource<Object>> queue;
                if (!pendingLoads.TryGetValue(key, out queue))
                {
                    queue = new Queue<TaskCompletionSource<Object>>();
                    pendingLoads.Add(key, queue);
                }

                TaskCompletionSource<Object> completion = new TaskCompletionSource<Object>();
                queue.Enqueue(completion);
                return completion;
            }

            /// <summary>登记下一次指定地址场景加载使用的可控任务。</summary>
            /// <param name="address">场景加载使用的大小写敏感地址。</param>
            /// <param name="creationOptions">控制任务 continuation 调度方式的创建选项。</param>
            /// <returns>可由测试提交场景结果的任务源。</returns>
            private TaskCompletionSource<Scene> EnqueueScene(
                string address,
                TaskCreationOptions creationOptions = TaskCreationOptions.None)
            {
                Queue<TaskCompletionSource<Scene>> queue;
                if (!pendingSceneLoads.TryGetValue(address, out queue))
                {
                    queue = new Queue<TaskCompletionSource<Scene>>();
                    pendingSceneLoads.Add(address, queue);
                }

                TaskCompletionSource<Scene> completion =
                    new TaskCompletionSource<Scene>(creationOptions);
                queue.Enqueue(completion);
                return completion;
            }

            /// <summary>响应底层取消标记并只统计第一次成功取消指定场景任务。</summary>
            /// <param name="address">被取消场景加载的大小写敏感地址。</param>
            /// <param name="completion">要提交取消终态的确切任务源。</param>
            private void CancelSceneLoad(string address, TaskCompletionSource<Scene> completion)
            {
                if (!completion.TrySetCanceled())
                {
                    return;
                }

                int count;
                sceneCancellationCounts.TryGetValue(address, out count);
                sceneCancellationCounts[address] = count + 1;
            }

            /// <summary>取得已经被 LoadAsync 消费但仍在等待完成的任务源。</summary>
            /// <typeparam name="T">资源的精确 Unity 对象类型。</typeparam>
            /// <param name="address">资源地址。</param>
            /// <returns>当前活动任务源。</returns>
            private TaskCompletionSource<Object> GetActiveCompletion<T>(string address)
                where T : Object
            {
                FakeResourceKey key = new FakeResourceKey(address, typeof(T));
                TaskCompletionSource<Object> completion;
                if (!activeLoads.TryGetValue(key, out completion) || completion.Task.IsCompleted)
                {
                    throw new InvalidOperationException("No controllable load exists for the requested key.");
                }

                return completion;
            }
        }

        /// <summary>表示测试替身使用的大小写敏感地址和精确类型键。</summary>
        private struct FakeResourceKey : IEquatable<FakeResourceKey>
        {
            /// <summary>资源地址。</summary>
            private readonly string address;

            /// <summary>资源精确类型。</summary>
            private readonly Type assetType;

            /// <summary>初始化一个测试资源键。</summary>
            /// <param name="address">资源地址。</param>
            /// <param name="assetType">资源精确类型。</param>
            public FakeResourceKey(string address, Type assetType)
            {
                this.address = address;
                this.assetType = assetType;
            }

            /// <summary>判断另一个测试键是否具有相同地址和类型。</summary>
            /// <param name="other">另一个测试键。</param>
            /// <returns>地址和类型均相同时返回 true。</returns>
            public bool Equals(FakeResourceKey other)
            {
                return string.Equals(address, other.address, StringComparison.Ordinal) && assetType == other.assetType;
            }

            /// <inheritdoc/>
            public override bool Equals(object obj)
            {
                return obj is FakeResourceKey && Equals((FakeResourceKey)obj);
            }

            /// <inheritdoc/>
            public override int GetHashCode()
            {
                unchecked
                {
                    return (StringComparer.Ordinal.GetHashCode(address) * 397) ^ assetType.GetHashCode();
                }
            }
        }
    }
}
