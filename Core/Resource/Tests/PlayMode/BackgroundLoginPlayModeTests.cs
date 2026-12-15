using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Core.Common;
using Core.Common.Storage;
using Core.Loading;
using Core.Logging;
using Core.Login;
using Core.Net;
using Core.Platform;
using Core.Records;
using Core.Save;
using Core.Stage;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Resources.Tests.PlayMode
{
    /// <summary>验证资源加载完成与后台登录相互独立，场景生命周期结束后不再应用迟到的存档。</summary>
    public sealed class BackgroundLoginPlayModeTests
    {
        private sealed class TestPlatform : PlatformBase
        {
            public int calls;
            public int interactiveCalls;
            public Task<string> code = Task.FromResult("code");

            internal TestPlatform() : base(PlatformType.Douyin) { }

            protected override Task<string> loginCoreAsync()
            {
                interactiveCalls++;
                return Task.FromException<string>(new InvalidOperationException("首次未取到凭证"));
            }

            protected override Task<string> loginSilentlyAsync()
            {
                calls++;
                return code;
            }
        }

        private readonly BackgroundLoginOptions m_options = new BackgroundLoginOptions
        {
            serverUrl = "https://server.test",
            portalUrl = "https://portal.test",
            retryIntervalSeconds = 1
        };
        private TestPlatform m_platform;
        private CancellationTokenSource m_lifetime;
        private LogConfig m_log;
        private string m_index;
        private string m_key;
        private int? m_progress;

        [SetUp]
        public void setUp()
        {
            m_lifetime = new CancellationTokenSource();
            m_log = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(m_log);
            m_platform = new TestPlatform();
            m_key = "login" + Guid.NewGuid().ToString("N");
            m_index = LocalStorage.GetString(RecordControl.INDEX_KEY);
            m_progress = LocalStorage.GetInt(StageControl.STORAGE_KEY);
            LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            LocalStorage.DeleteKey(StageControl.STORAGE_KEY);
            StageControl.reset();
            RecordControl.ResetForTesting();
            LoadProgressTracker.Instance.Reset();
            PlatformManager.reset();
            PlatformManager.register(PlatformType.Douyin, _ => m_platform);
            AppConfig.register(new AppConfigItem(1001, "PlayTest"));
            PlatformManager.initializeFromAppConfigAsync(PlatformType.Douyin, 1001).GetAwaiter().GetResult();
        }

        [TearDown]
        public void tearDown()
        {
            m_lifetime.Cancel();
            m_lifetime.Dispose();
            LoginService.resetBackground();
            PlatformManager.reset();
            ShortConnect.reset();
            HttpTextRequester.transportForTests = null;
            LoadProgressTracker.Instance.Reset();
            RecordControl.ResetForTesting();
            StageControl.reset();
            string key = RecordControl.BuildStorageKey(m_key, "");
            LocalStorage.DeleteKey(key);
            LocalStorage.DeleteKey(key + ".synced");
            if (m_index == null) LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            else LocalStorage.SetString(RecordControl.INDEX_KEY, m_index);
            if (m_progress.HasValue) LocalStorage.SetInt(StageControl.STORAGE_KEY, m_progress.Value);
            else LocalStorage.DeleteKey(StageControl.STORAGE_KEY);
            CoreLog.Configure(null);
            UnityEngine.Object.Destroy(m_log);
        }

        [UnityTest]
        public IEnumerator userLoginSharesTaskAndOnlyPromptsOnFirstAttempt()
        {
            int portal = 0, server = 0;
            HttpTextRequester.transportForTests = (url, _) =>
            {
                if (url == m_options.portalUrl)
                {
                    portal++;
                    return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
                }
                server++;
                return Task.FromResult("{\"code\":0,\"data\":{\"id\":17,\"isNew\":true,\"stage\":5}}");
            };
            var options = new BackgroundLoginOptions
            {
                serverUrl = m_options.serverUrl, portalUrl = m_options.portalUrl,
                interactiveFirstAttempt = true, retryIntervalSeconds = 1
            };
            var task = LoginService.startBackgroundLoginAsync(options, m_lifetime.Token);
            Assert.AreSame(task, LoginService.startBackgroundLoginAsync(options, m_lifetime.Token));
            Assert.IsTrue(LoginService.isLoggingIn);
            Assert.IsFalse(LoginService.isLoggedIn);
            double end = Time.realtimeSinceStartupAsDouble + 4;
            while (!task.IsCompleted && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.IsTrue(task.IsCompleted);
            var login = task.GetAwaiter().GetResult();
            Assert.AreSame(login, LoginService.currentLogin);
            Assert.IsTrue(LoginService.isLoggedIn);
            Assert.IsFalse(LoginService.isLoggingIn);
            Assert.IsNull(StageControl.Instance.getCloudProgress());
            SaveManager.setCloudSaveEnabled(true);
            Assert.AreEqual(5, StageControl.Instance.getCloudProgress());
            SaveManager.setCloudSaveEnabled(false);
            Assert.AreSame(login, LoginService.currentLogin);
            Assert.AreEqual(1, m_platform.interactiveCalls);
            Assert.AreEqual(1, m_platform.calls);
            Assert.AreEqual(1, portal);
            Assert.AreEqual(1, server);
        }

        [UnityTest]
        public IEnumerator finishesLoadingOfflineAndRetriesOnlyFailedSteps()
        {
            SaveManager.setCloudSaveEnabled(true);
            int portal = 0, login = 0, record = 0;
            var writes = new List<string>();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                if (url == m_options.portalUrl)
                {
                    portal++;
                    return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
                }
                if (url.EndsWith("/sc_login"))
                {
                    if (++login <= 5) throw new IOException("offline");
                    return Task.FromResult("{\"code\":0,\"data\":{\"id\":17,\"isNew\":true,\"stage\":5}}");
                }
                writes.Add(request.body);
                if (++record == 1) throw new TimeoutException();
                return Task.FromResult("{\"code\":0}");
            };
            var tracker = LoadProgressTracker.Instance;
            tracker.RegisterWeight(1);
            var task = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            tracker.UpdateProgress(1);
            Assert.AreEqual(1f, tracker.Progress);
            Assert.IsFalse(task.IsCompleted);
            var count = RecordControl.Instance.GetRecord(m_key);
            count.Increment();
            Assert.Zero(record);
            double end = Time.realtimeSinceStartupAsDouble + 6;
            while (!task.IsCompleted && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(17, task.GetAwaiter().GetResult().playerID);
            Assert.AreEqual(1, portal);
            Assert.AreEqual(1, m_platform.calls);
            Assert.AreEqual(6, login);
            Assert.AreEqual(1, record);
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(count)));
            count.Increment();
            while (record < 3 && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.AreEqual(3, record);
            Assert.AreEqual(writes[0], writes[1]);
            StringAssert.Contains("\"value\":1", writes[1]);
            StringAssert.Contains("\"value\":2", writes[2]);
            Assert.AreEqual("2|0", LocalStorage.GetString(RecordControl.snapshotKey(count)));
        }

        [UnityTest]
        public IEnumerator queuesRetryIndependentlyAndAdvanceAfterExhaustion()
        {
            var stages = new List<(string body, double start)>();
            var records = new List<(string body, double start)>();
            var options = new List<HttpRequestOptions>();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                if (url == m_options.portalUrl) return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
                if (url.EndsWith("/sc_login")) return Task.FromResult("{\"code\":0,\"data\":{\"id\":17,\"isNew\":true,\"stage\":1}}");
                options.Add(request);
                if (url.EndsWith("/sc_stage/updateStage"))
                {
                    stages.Add((request.body, Time.realtimeSinceStartupAsDouble));
                    if (stages.Count <= 4) throw new TimeoutException("stage");
                }
                else
                {
                    records.Add((request.body, Time.realtimeSinceStartupAsDouble));
                    if (records.Count <= 6)
                        throw new IOException("offline");
                }
                return Task.FromResult("{\"code\":0}");
            };
            SaveManager.setCloudSaveEnabled(true);
            var login = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            double end = Time.realtimeSinceStartupAsDouble + 18;
            while (!login.IsCompleted && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.IsTrue(login.IsCompleted);
            login.GetAwaiter().GetResult();
            var stage = StageControl.Instance;
            var record = RecordControl.Instance.GetRecord(m_key);
            stage.setProgress(2);
            record.Reset(0, 100);
            record.Reset(TimeAssit.GetCurrentTime() + 2, 120);
            record.Reset(0, 150);
            record.Reset(0, 180);
            Assert.AreEqual(1, stages.Count);
            Assert.AreEqual(1, records.Count);

            while ((stages.Count < 4 || records.Count < 5) && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.AreEqual(4, stages.Count);
            Assert.AreEqual(5, records.Count);
            Assert.AreEqual(1, stage.getCloudProgress());
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(record)));
            Assert.AreEqual(180, record.GetValue());
            for (int i = 1; i < 4; i++)
            {
                Assert.AreEqual(stages[0].body, stages[i].body);
                Assert.AreEqual(records[0].body, records[i].body);
                Assert.GreaterOrEqual(stages[i].start - stages[i - 1].start, 1.99);
                Assert.GreaterOrEqual(records[i].start - records[i - 1].start, 1.99);
            }
            StringAssert.Contains("\"value\":100", records[0].body);
            StringAssert.Contains("\"value\":150", records[4].body);
            while (records.Count < 8 && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.AreEqual(4, stages.Count, "耗尽后不再自动重发关卡。");
            Assert.AreEqual(8, records.Count);
            Assert.AreEqual(records[4].body, records[5].body);
            Assert.AreEqual(records[4].body, records[6].body);
            StringAssert.Contains("\"value\":180", records[7].body);
            Assert.AreEqual("180|0", LocalStorage.GetString(RecordControl.snapshotKey(record)));
            stage.setProgress(3);
            Assert.AreEqual(5, stages.Count);
            Assert.AreEqual(3, stage.getCloudProgress());
            foreach (var request in options)
            {
                Assert.AreEqual(5000, request.timeoutMs);
                Assert.AreEqual(3, request.retryCount);
                Assert.AreEqual(2000, request.retryIntervalMs);
            }
        }

        [UnityTest]
        public IEnumerator disablingSyncCancelsRetryDelayAndQueuedItems()
        {
            int writes = 0;
            HttpTextRequester.transportForTests = (url, _) =>
            {
                if (url == m_options.portalUrl) return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
                if (url.EndsWith("/sc_login")) return Task.FromResult("{\"code\":0,\"data\":{\"id\":17,\"isNew\":true,\"stage\":1}}");
                writes++;
                throw new IOException("offline");
            };
            SaveManager.setCloudSaveEnabled(true);
            var login = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            yield return null;
            Assert.IsTrue(login.IsCompleted);
            login.GetAwaiter().GetResult();
            var record = RecordControl.Instance.GetRecord(m_key);
            StageControl.Instance.setProgress(2);
            record.Increment();
            StageControl.Instance.setProgress(3);
            record.Increment();
            Assert.AreEqual(2, writes);
            SaveManager.setCloudSaveEnabled(false);
            yield return new WaitForSecondsRealtime(2.2f);
            Assert.AreEqual(2, writes);
            Assert.AreEqual(2, record.GetValue());
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(record)));
            Assert.IsTrue(LoginService.isLoggedIn);
        }

        [UnityTest]
        public IEnumerator sdkTimeoutRetriesWithoutUsingLateCode()
        {
            var first = new TaskCompletionSource<string>();
            m_platform.code = first.Task;
            int portal = 0;
            HttpTextRequester.transportForTests = (url, _) =>
            {
                if (url != m_options.portalUrl) return Task.FromResult("{\"code\":0,\"data\":{\"id\":17}}");
                portal++;
                return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
            };
            var task = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            m_platform.code = Task.FromResult("second");
            double end = Time.realtimeSinceStartupAsDouble + 16;
            while (!task.IsCompleted && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(17, task.GetAwaiter().GetResult().playerID);
            Assert.AreEqual(2, m_platform.calls);
            first.SetResult("late");
            yield return null;
            Assert.AreEqual(1, portal);
        }

        [UnityTest]
        public IEnumerator cancellationStopsServerTransportRetries()
        {
            var reply = new TaskCompletionSource<string>();
            int logins = 0;
            HttpTextRequester.transportForTests = (url, _) =>
            {
                if (url == m_options.portalUrl)
                    return Task.FromResult("{\"code\":0,\"username\":\"66@1001@player\"}");
                logins++;
                return reply.Task;
            };
            var task = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            m_lifetime.Cancel();
            reply.SetException(new IOException("offline"));
            yield return null;
            yield return null;
            Assert.IsTrue(task.IsCanceled);
            Assert.AreEqual(1, logins);
        }

        [UnityTest]
        public IEnumerator cancellationDiscardsLateSdkCompletion()
        {
            var sdk = new TaskCompletionSource<string>();
            m_platform.code = sdk.Task;
            int requests = 0;
            HttpTextRequester.transportForTests = (_, _) =>
            {
                requests++;
                return Task.FromResult("{\"code\":0}");
            };
            var task = LoginService.startBackgroundLoginAsync(m_options, m_lifetime.Token);
            m_lifetime.Cancel();
            sdk.SetResult("late");
            yield return null;
            yield return null;
            Assert.IsTrue(task.IsCanceled);
            Assert.Zero(requests);
            Assert.IsNull(StageControl.Instance.getCloudProgress());
        }
    }
}
