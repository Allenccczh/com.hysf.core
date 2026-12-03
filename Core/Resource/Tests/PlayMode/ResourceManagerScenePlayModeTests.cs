using System;
using System.Collections;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Core.Resources.Tests.PlayMode
{
    /// <summary>验证 ResourceManager 在真实 Play Mode 场景卸载事件中的所有权清理合同。</summary>
    public sealed class ResourceManagerScenePlayModeTests
    {
        /// <summary>保存测试使用的最小底层资源访问替身。</summary>
        private FakeRawResourceAccess rawAccess;

        /// <summary>保存测试使用且由清理阶段负责关闭的隔离 ResourceManager。</summary>
        private ResourceManager manager;

        /// <summary>保存测试期间注入 CoreLog 的隔离日志配置。</summary>
        private LogConfig logConfig;

        /// <summary>保存测试开始前的 Play Mode 活动场景，仅在活动场景确实改变时用于恢复。</summary>
        private Scene originalActiveScene;

        /// <summary>保存测试创建且必须在清理阶段卸载的临时运行时场景。</summary>
        private Scene temporaryScene;

        /// <summary>为每个用例创建隔离访问器、Manager 和默认关闭的日志配置。</summary>
        [SetUp]
        public void SetUp()
        {
            originalActiveScene = SceneManager.GetActiveScene();
            temporaryScene = default(Scene);
            rawAccess = new FakeRawResourceAccess();
            manager = ResourceManager.CreateForTesting(rawAccess);
            logConfig = ScriptableObject.CreateInstance<LogConfig>();
            CoreLog.Configure(logConfig);
        }

        /// <summary>关闭 Manager、卸载残留临时场景并恢复日志配置，避免污染其他 PlayMode 用例。</summary>
        /// <returns>逐帧等待残留场景卸载完成的清理协程。</returns>
        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Exception cleanupFailure = null;
            try
            {
                SetResourceLogging(false);
            }
            catch (Exception exception)
            {
                RecordCleanupFailure(ref cleanupFailure, exception);
            }

            try
            {
                manager?.Dispose();
            }
            catch (Exception exception)
            {
                RecordCleanupFailure(ref cleanupFailure, exception);
            }

            if (originalActiveScene.IsValid() &&
                originalActiveScene.isLoaded &&
                SceneManager.GetActiveScene() != originalActiveScene)
            {
                try
                {
                    if (!SceneManager.SetActiveScene(originalActiveScene))
                    {
                        throw new InvalidOperationException(
                            "Unity refused to restore the PlayMode scene active before this test.");
                    }
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(ref cleanupFailure, exception);
                }
            }

            AsyncOperation unloadOperation = null;
            if (temporaryScene.IsValid() && temporaryScene.isLoaded)
            {
                try
                {
                    unloadOperation = SceneManager.UnloadSceneAsync(temporaryScene);
                }
                catch (Exception exception)
                {
                    RecordCleanupFailure(ref cleanupFailure, exception);
                }
            }

            while (unloadOperation != null && !unloadOperation.isDone)
            {
                yield return null;
            }

            CoreLog.Configure(null);
            try
            {
                if (logConfig != null)
                {
                    Object.DestroyImmediate(logConfig);
                }
            }
            catch (Exception exception)
            {
                RecordCleanupFailure(ref cleanupFailure, exception);
            }

            if (cleanupFailure != null)
            {
                throw cleanupFailure;
            }
        }

        /// <summary>验证真实外部卸载通知清空 Single 所有权，并让后续 Dispose 保持幂等。</summary>
        [UnityTest]
        public IEnumerator ExternalUnload_ReleasesManagedSceneExactlyOnce()
        {
            string address = "tests/resource-manager/playmode-scene";
            temporaryScene = SceneManager.CreateScene(
                "ResourceManagerPlayMode-" + Guid.NewGuid().ToString("N"));
            rawAccess.Scene = temporaryScene;
            if (originalActiveScene.IsValid() &&
                originalActiveScene.isLoaded &&
                SceneManager.GetActiveScene() != originalActiveScene)
            {
                Assert.That(SceneManager.SetActiveScene(originalActiveScene), Is.True);
            }

            SetResourceLogging(true);
            LogAssert.Expect(
                LogType.Log,
                $"[ResourceManager] SceneLoadRequested address='{address}' mode=Single " +
                "inFlight=true managedScenes=0.");
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] InitializeRequested shared=false inFlight=true managedScenes=0.");
            LogAssert.Expect(
                LogType.Log,
                "[ResourceManager] InitializeSucceeded inFlight=false managedScenes=0.");
            LogAssert.Expect(
                LogType.Log,
                $"[ResourceManager] SceneLoadSucceeded address='{address}' " +
                $"scene='{temporaryScene.name}' mode=Single inFlight=false managedScenes=1.");
            Task<Scene> loadTask = manager.LoadSceneAsync(address);
            while (!loadTask.IsCompleted)
            {
                yield return null;
            }

            Assert.That(loadTask.IsCanceled, Is.False);
            Assert.That(loadTask.IsFaulted, Is.False, loadTask.Exception?.ToString());
            Assert.That(loadTask.Result, Is.EqualTo(temporaryScene));
            Assert.That(rawAccess.SceneReleaseCount, Is.Zero);

            LogAssert.Expect(
                LogType.Log,
                $"[ResourceManager] SceneReleased address='{address}' " +
                $"scene='{temporaryScene.name}' reason='ObservedUnload' " +
                "inFlight=false managedScenes=0.");
            AsyncOperation unloadOperation = SceneManager.UnloadSceneAsync(temporaryScene);
            Assert.That(unloadOperation, Is.Not.Null);
            while (!unloadOperation.isDone)
            {
                yield return null;
            }

            Assert.That(rawAccess.SceneReleaseCount, Is.EqualTo(1));
            SetResourceLogging(false);
            manager.Dispose();
            manager.Dispose();
            Assert.That(rawAccess.SceneReleaseCount, Is.EqualTo(1));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>设置隔离日志配置中的资源分类开关。</summary>
        /// <param name="enabled">是否允许当前用例输出资源分类日志。</param>
        private void SetResourceLogging(bool enabled)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                "resourceEnabled",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(logConfig, enabled);
        }

        /// <summary>仅保存清理阶段出现的首个异常，同时允许后续清理步骤继续执行。</summary>
        /// <param name="cleanupFailure">接收首个清理异常的引用；初始允许为 null。</param>
        /// <param name="exception">当前清理步骤抛出的非空异常。</param>
        private static void RecordCleanupFailure(
            ref Exception cleanupFailure,
            Exception exception)
        {
            if (cleanupFailure == null)
            {
                cleanupFailure = exception;
            }
        }

        /// <summary>为场景所有权测试提供最小初始化、场景结果和释放计数，不承载 Asset 行为。</summary>
        private sealed class FakeRawResourceAccess : IRawResourceAccess
        {
            /// <summary>取得或设置本用例中场景加载应返回的有效运行时场景。</summary>
            public Scene Scene { get; set; }

            /// <summary>取得指定场景被要求释放的累计次数。</summary>
            public int SceneReleaseCount { get; private set; }

            /// <inheritdoc/>
            public Task InitializeAsync()
            {
                return Task.CompletedTask;
            }

            /// <inheritdoc/>
            public Task<T> LoadAsync<T>(string address)
                where T : Object
            {
                throw new NotSupportedException("This PlayMode fake does not load Asset resources.");
            }

            /// <inheritdoc/>
            public async Task<Scene> LoadSceneAsync(
                string address,
                CancellationToken cancellationToken,
                ScenePreloadHandle preparation = null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (preparation != null)
                {
                    await preparation.WaitForActivationAsync(cancellationToken);
                }

                return Scene;
            }

            /// <inheritdoc/>
            public void Release(Object asset)
            {
                throw new NotSupportedException("This PlayMode fake does not release Asset resources.");
            }

            /// <inheritdoc/>
            public void ReleaseScene(Scene scene)
            {
                if (!scene.Equals(Scene))
                {
                    throw new InvalidOperationException(
                        "ResourceManager attempted to release a scene not owned by the PlayMode fake.");
                }

                SceneReleaseCount++;
            }
        }
    }
}
