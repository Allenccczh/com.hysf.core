using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Core.Resources.Tests.EditMode
{
    /// <summary>验证 ResourceLoader 通过真实 Addressables 调度报告初始化、Asset、场景与句柄释放结果。</summary>
    public sealed class ResourceLoaderEditModeTests
    {
        /// <summary>成功用例生成唯一地址时使用的固定前缀。</summary>
        private const string SuccessAddressPrefix = "tests/resource-loader/logging-texture-success-";

        /// <summary>失败用例生成唯一地址时使用的固定前缀。</summary>
        private const string FailureAddressPrefix = "tests/resource-loader/logging-texture-failure-";

        /// <summary>保存当前测试注入且默认关闭资源诊断的日志配置。</summary>
        private LogConfig logConfig;

        /// <summary>在每个测试前创建隔离日志配置并注入统一入口。</summary>
        [SetUp]
        public void SetUp()
        {
            MarkAddressablesForReinitialization();
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            CoreLog.Configure(logConfig);
        }

        /// <summary>在每个测试后关闭资源日志并清理统一日志配置。</summary>
        [TearDown]
        public void TearDown()
        {
            SetResourceLogging(false);
            MarkAddressablesForReinitialization();
            CoreLog.Configure(null);
            Object.DestroyImmediate(logConfig);
        }

        /// <summary>验证 ResourceLoader 初始化日志明确区分底层开始与成功，并保留定位器身份。</summary>
        [UnityTest]
        public IEnumerator Initialize_ReportsAddressablesLifecycle()
        {
            return RunAsyncTest(async () =>
            {
                SetResourceLogging(true);
                LogAssert.Expect(LogType.Log, "[ResourceLoader] InitializeStarted.");
                LogAssert.Expect(
                    LogType.Log,
                    new Regex(@"\[ResourceLoader\] InitializeSucceeded locator='[^']+'\."));

                await ResourceLoader.InitializeAsync();

                LogAssert.NoUnexpectedReceived();
            });
        }

        /// <summary>验证成功原始加载和释放日志保留地址、类型、资源身份及 Handle 计数。</summary>
        [UnityTest]
        public IEnumerator LoadAndRelease_ReportSuccessfulAddressablesLifecycle()
        {
            return RunAsyncTest(async () =>
            {
                await EnsureAddressablesInitializedAsync();
                string address = SuccessAddressPrefix + Guid.NewGuid().ToString("N");
                TestTextureProvider provider = new TestTextureProvider(
                    "ResourceLoaderLoggingSuccessProvider-" + Guid.NewGuid().ToString("N"),
                    null);
                using (ResourceLoaderLocationScope scope =
                       new ResourceLoaderLocationScope(address, provider))
                {
                    SetResourceLogging(true);
                    LogAssert.Expect(
                        LogType.Log,
                        $"[ResourceLoader] LoadStarted address='{address}' " +
                        "type='UnityEngine.Texture2D'.");
                    LogAssert.Expect(
                        LogType.Log,
                        new Regex(
                            $@"\[ResourceLoader\] LoadSucceeded address='{address}' " +
                            @"type='UnityEngine\.Texture2D' assetName='ResourceLoaderTestTexture' " +
                            @"instanceId=-?\d+ assetHandleCount=1 trackedAssets=1\."));
                    Texture2D asset = await ResourceLoader.LoadAsync<Texture2D>(address);

                    int instanceId = asset.GetInstanceID();
                    LogAssert.Expect(
                        LogType.Log,
                        $"[ResourceLoader] ReleaseSucceeded address='{address}' " +
                        "type='UnityEngine.Texture2D' assetName='ResourceLoaderTestTexture' " +
                        $"instanceId={instanceId} remainingAssetHandles=0 trackedAssets=0.");
                    ResourceLoader.Release(asset);

                    await WaitForProviderReleaseAsync(provider);
                    Assert.That(provider.ReleaseCount, Is.EqualTo(1));
                    LogAssert.NoUnexpectedReceived();
                }
            });
        }

        /// <summary>验证 Addressables Provider 失败时 ResourceLoader 报告原始地址和请求类型并传播异常。</summary>
        [UnityTest]
        public IEnumerator LoadFailure_ReportsAddressAndType()
        {
            return RunAsyncTest(async () =>
            {
                await EnsureAddressablesInitializedAsync();
                InvalidOperationException expectedFailure =
                    new InvalidOperationException("Expected provider failure.");
                string address = FailureAddressPrefix + Guid.NewGuid().ToString("N");
                TestTextureProvider provider = new TestTextureProvider(
                    "ResourceLoaderLoggingFailureProvider-" + Guid.NewGuid().ToString("N"),
                    expectedFailure);
                Action<AsyncOperationHandle, Exception> previousExceptionHandler =
                    UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler;
                UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler = (handle, exception) => { };
                try
                {
                    using (ResourceLoaderLocationScope scope =
                           new ResourceLoaderLocationScope(address, provider))
                    {
                        SetResourceLogging(true);
                        LogAssert.Expect(
                            LogType.Log,
                            $"[ResourceLoader] LoadStarted address='{address}' " +
                            "type='UnityEngine.Texture2D'.");
                        LogAssert.Expect(
                            LogType.Exception,
                            new Regex(
                                $@"InvalidOperationException: \[ResourceLoader\] LoadFailed " +
                                $@"address='{address}' type='UnityEngine\.Texture2D'\."));
                        await AssertTaskThrowsAsync<InvalidOperationException>(
                            ResourceLoader.LoadAsync<Texture2D>(address));
                        LogAssert.NoUnexpectedReceived();
                    }
                }
                finally
                {
                    UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler =
                        previousExceptionHandler;
                }
            });
        }

        /// <summary>验证场景地址解析失败时记录底层开始、句柄清理与可检索的失败主消息。</summary>
        [UnityTest]
        public IEnumerator SceneLoadFailure_ReportsAddressAndReleasesFailedHandle()
        {
            return RunAsyncTest(async () =>
            {
                await EnsureAddressablesInitializedAsync();
                string address = "tests/resource-loader/missing-scene-" + Guid.NewGuid().ToString("N");
                Action<AsyncOperationHandle, Exception> previousExceptionHandler =
                    UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler;
                UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler = (handle, exception) => { };
                try
                {
                    SetResourceLogging(true);
                    LogAssert.Expect(
                        LogType.Log,
                        $"[ResourceLoader] SceneLoadStarted address='{address}' mode=Single.");
                    LogAssert.Expect(
                        LogType.Log,
                        $"[ResourceLoader] SceneReleaseObserved address='{address}' reason='Failed' " +
                        "handleValid=true sceneLoaded=false trackedScenes=0.");
                    LogAssert.Expect(
                        LogType.Exception,
                        new Regex(
                            $@"InvalidOperationException: \[ResourceLoader\] SceneLoadFailed " +
                            $@"address='{address}' mode=Single\."));

                    await AssertTaskThrowsAsync<Exception>(
                        ResourceLoader.LoadSceneAsync(address, default(System.Threading.CancellationToken)));
                    LogAssert.NoUnexpectedReceived();
                }
                finally
                {
                    UnityEngine.ResourceManagement.ResourceManager.ExceptionHandler =
                        previousExceptionHandler;
                }
            });
        }

        /// <summary>确保 Addressables 已完成一次可保留全局运行时状态的初始化。</summary>
        /// <returns>初始化成功后完成的任务。</returns>
        private static async Task EnsureAddressablesInitializedAsync()
        {
            AsyncOperationHandle<IResourceLocator> operation = Addressables.InitializeAsync(false);
            try
            {
                await operation.Task;
                if (operation.Status != AsyncOperationStatus.Succeeded)
                {
                    throw operation.OperationException ??
                        new InvalidOperationException("Addressables initialization failed in ResourceLoader tests.");
                }
            }
            finally
            {
                if (operation.IsValid())
                {
                    Addressables.Release(operation);
                }
            }
        }

        /// <summary>设置当前测试日志配置中的资源分类开关。</summary>
        /// <param name="enabled">资源日志是否允许输出。</param>
        private void SetResourceLogging(bool enabled)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                "resourceEnabled",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(logConfig, enabled);
        }

        /// <summary>标记静态 Addressables 在下次主线程访问时重建，避免 EditMode 测试污染无 Domain Reload 的 Play Mode。</summary>
        private static void MarkAddressablesForReinitialization()
        {
            FieldInfo field = typeof(Addressables).GetField(
                "reinitializeAddressables",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null)
            {
                throw new InvalidOperationException(
                    "Addressables 1.22.3 reinitialization flag was not found.");
            }

            field.SetValue(null, true);
        }

        /// <summary>等待任务并断言其以指定异常类型失败。</summary>
        /// <typeparam name="TException">预期异常类型。</typeparam>
        /// <param name="task">要等待的任务；不允许为 null。</param>
        /// <returns>断言完成后的任务。</returns>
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

        /// <summary>等待 Addressables 在后续 Editor 更新中执行 Provider 释放回调。</summary>
        /// <param name="provider">应收到一次释放回调的测试 Provider。</param>
        /// <returns>释放回调发生或等待上限到达后的任务。</returns>
        private static async Task WaitForProviderReleaseAsync(TestTextureProvider provider)
        {
            const int maximumAttempts = 50;
            for (int attempt = 0; attempt < maximumAttempts && provider.ReleaseCount == 0; attempt++)
            {
                await Task.Delay(10);
            }
        }

        /// <summary>把异步断言转换为 Unity Test Runner 可逐帧驱动的协程。</summary>
        /// <param name="testBody">创建异步测试任务的函数；不允许为 null。</param>
        /// <returns>等待任务完成并传播失败的测试协程。</returns>
        private static IEnumerator RunAsyncTest(Func<Task> testBody)
        {
            Task testTask = testBody();
            while (!testTask.IsCompleted)
            {
                yield return null;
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

        /// <summary>在测试期间安装唯一资源位置，并在释放时恢复被该地址命中的已有定位器。</summary>
        private sealed class ResourceLoaderLocationScope : IDisposable
        {
            /// <summary>测试期间加入 Addressables 的资源定位器。</summary>
            private readonly ResourceLocationMap locator;

            /// <summary>测试期间加入 Addressables ResourceManager 的资源 Provider。</summary>
            private readonly TestTextureProvider provider;

            /// <summary>为避免固定字符串地址冲突而暂时移除的已有定位器。</summary>
            private readonly List<IResourceLocator> displacedLocators;

            /// <summary>安装指定地址对应的测试纹理 Provider。</summary>
            /// <param name="address">测试期间使用的唯一字符串地址。</param>
            /// <param name="provider">为该地址提供成功或失败结果的测试 Provider。</param>
            public ResourceLoaderLocationScope(string address, TestTextureProvider provider)
            {
                this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
                displacedLocators = new List<IResourceLocator>();
                foreach (IResourceLocator existingLocator in
                         new List<IResourceLocator>(Addressables.ResourceLocators))
                {
                    IList<IResourceLocation> ignoredLocations;
                    if (!existingLocator.Locate(address, typeof(Texture2D), out ignoredLocations))
                    {
                        continue;
                    }

                    displacedLocators.Add(existingLocator);
                    Addressables.RemoveResourceLocator(existingLocator);
                }

                Addressables.ResourceManager.ResourceProviders.Add(provider);
                locator = new ResourceLocationMap(provider.ProviderId + "Locator");
                locator.Add(
                    address,
                    new ResourceLocationBase(
                        address,
                        address,
                        provider.ProviderId,
                        typeof(Texture2D)));
                Addressables.AddResourceLocator(locator);
            }

            /// <summary>移除测试定位器和 Provider，并恢复此前暂时移除的定位器。</summary>
            public void Dispose()
            {
                Addressables.RemoveResourceLocator(locator);
                Addressables.ResourceManager.ResourceProviders.Remove(provider);
                for (int index = 0; index < displacedLocators.Count; index++)
                {
                    Addressables.AddResourceLocator(displacedLocators[index]);
                }

                provider.DestroyRemainingAsset();
            }
        }

        /// <summary>为 ResourceLoader 测试同步提供纹理结果，并统计 Addressables 释放回调。</summary>
        private sealed class TestTextureProvider : ResourceProviderBase
        {
            /// <summary>当前测试 Provider 在 Addressables ResourceManager 中使用的唯一 ID。</summary>
            private readonly string providerId;

            /// <summary>Provider 应报告的预期失败；为 null 时创建纹理并成功完成。</summary>
            private readonly Exception failure;

            /// <summary>保存尚未由释放回调销毁的测试纹理。</summary>
            private Texture2D asset;

            /// <summary>初始化具有唯一 ID 的成功或失败模式测试 Provider。</summary>
            /// <param name="providerId">当前用例独占的非空 Provider ID。</param>
            /// <param name="failure">需要报告的失败；为 null 时提供成功纹理。</param>
            public TestTextureProvider(string providerId, Exception failure)
            {
                this.providerId = providerId;
                this.failure = failure;
            }

            /// <inheritdoc/>
            public override string ProviderId => providerId;

            /// <summary>取得 Addressables 调用释放回调的累计次数。</summary>
            public int ReleaseCount { get; private set; }

            /// <inheritdoc/>
            public override void Provide(ProvideHandle provideHandle)
            {
                if (failure != null)
                {
                    provideHandle.Complete<Texture2D>(null, false, failure);
                    return;
                }

                asset = new Texture2D(1, 1)
                {
                    name = "ResourceLoaderTestTexture"
                };
                provideHandle.Complete(asset, true, null);
            }

            /// <inheritdoc/>
            public override void Release(IResourceLocation location, object releasedAsset)
            {
                ReleaseCount++;
                Object.DestroyImmediate(releasedAsset as Object);
                asset = null;
            }

            /// <summary>在测试提前失败且 Addressables 未回调释放时销毁残留纹理。</summary>
            public void DestroyRemainingAsset()
            {
                if (asset == null)
                {
                    return;
                }

                Object.DestroyImmediate(asset);
                asset = null;
            }
        }
    }
}
