using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Core.Common;
using Core.Common.Storage;
using Core.Logging;
using Core.Login;
using Core.Net;
using Core.Platform;
using Core.Save;
using Core.Stage;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Core.Records.Tests.EditMode
{
    public sealed class CloudSaveEditModeTests
    {
        private const string SERVER = "https://save.test";
        private readonly List<string> m_requests = new List<string>();
        private readonly List<string> m_keys = new List<string>();
        private CancellationTokenSource m_lifetime;
        private LogConfig m_config;
        private string m_key;
        private string m_index;
        private int? m_progress;
        private CloudSession session => new CloudSession(12, m_lifetime.Token);

        [SetUp]
        public void setUp()
        {
            RecordControl.ResetForTesting();
            StageControl.reset();
            LoginService.resetBackground();
            PlatformManager.reset();
            m_key = "save" + Guid.NewGuid().ToString("N");
            m_index = LocalStorage.GetString(RecordControl.INDEX_KEY);
            m_progress = LocalStorage.GetInt(StageControl.STORAGE_KEY);
            LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            LocalStorage.DeleteKey(StageControl.STORAGE_KEY);
            m_config = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(m_config);
            m_lifetime = new CancellationTokenSource();
            m_requests.Clear();
            m_keys.Clear();
            ShortConnect.initialize(SERVER);
            AppConfig.register(new AppConfigItem(1001, "Test"));
            PlatformManager.initializeFromAppConfigAsync(PlatformType.Windows, 1001).GetAwaiter().GetResult();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                m_requests.Add(url + " " + request.body);
                return Task.FromResult("{\"code\":0}");
            };
        }

        [TearDown]
        public void tearDown()
        {
            m_lifetime.Cancel();
            m_lifetime.Dispose();
            LoginService.resetBackground();
            HttpTextRequester.transportForTests = null;
            ShortConnect.reset();
            PlatformManager.reset();
            StageControl.reset();
            RecordControl.ResetForTesting();
            foreach (string key in m_keys)
            {
                LocalStorage.DeleteKey(key);
                LocalStorage.DeleteKey(key + ".synced");
            }
            if (m_index == null) LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            else LocalStorage.SetString(RecordControl.INDEX_KEY, m_index);
            if (m_progress.HasValue) LocalStorage.SetInt(StageControl.STORAGE_KEY, m_progress.Value);
            else LocalStorage.DeleteKey(StageControl.STORAGE_KEY);
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(m_config);
        }

        private Record getRecord(string custom = "", string suffix = "")
        {
            m_keys.Add(RecordControl.BuildStorageKey(m_key + suffix, custom));
            return RecordControl.Instance.GetRecord(m_key + suffix, custom);
        }

        private void loginForRecordLog()
        {
            var transport = HttpTextRequester.transportForTests;
            HttpTextRequester.transportForTests = (_, _) =>
                Task.FromResult("{\"code\":0,\"data\":{\"id\":12}}");
            LoginService.debugLoginAsync("tester").GetAwaiter().GetResult();
            HttpTextRequester.transportForTests = transport;
        }

        [Serializable]
        private sealed class RecordLogData
        {
            public string customData = "";
        }

        [Test]
        public void doRecordSendsJsonStringWithoutCloudSave()
        {
            m_config.SetEnabled(LogCategory.Net, false);
            m_config.SetEnabled(LogCategory.Save, false);
            loginForRecordLog();
            Assert.IsFalse(SaveManager.isCloudSaveEnabled);
            var requests = new List<HttpRequestOptions>();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                m_requests.Add(url);
                requests.Add(request);
                return Task.FromResult("{\"code\":0}");
            };

            RecordControl.doRecord("LOGIN");
            const string DETAILS = "playerID=12, reason=STAGE, customReason=startStage";
            LogAssert.Expect(UnityEngine.LogType.Log, "[doRecord] 开始上报，" + DETAILS);
            LogAssert.Expect(UnityEngine.LogType.Log, "[doRecord] 上报成功，" + DETAILS);
            RecordControl.doRecord("STAGE", "startStage", new
            {
                stageID = 1001,
                extra = new Dictionary<string, string> { ["name"] = "第\"一\"关\n" }
            });

            CollectionAssert.AreEqual(new[] { SERVER + "/sc_doRecord", SERVER + "/sc_doRecord" }, m_requests);
            Assert.AreEqual("POST", requests[0].method);
            Assert.AreEqual("application/json", requests[0].headers["Content-Type"]);
            Assert.AreEqual("{\"playerID\":12,\"reason\":\"LOGIN\",\"customReason\":\"\",\"customData\":\"{}\"}",
                requests[0].body);
            StringAssert.Contains("\"reason\":\"STAGE\",\"customReason\":\"startStage\"", requests[1].body);
            var log = UnityEngine.JsonUtility.FromJson<RecordLogData>(requests[1].body);
            Assert.AreEqual("{\"stageID\":1001,\"extra\":{\"name\":\"第\\\"一\\\"关\\n\"}}", log.customData);
        }

        [Test]
        public void doRecordSkipsInvalidEventsWithoutThrowing()
        {
            m_config.SetEnabled(LogCategory.Login, false);
            m_config.SetEnabled(LogCategory.Net, false);
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex("尚未登录游戏服"));
            RecordControl.doRecord("LOGIN");
            loginForRecordLog();
            LogAssert.Expect(UnityEngine.LogType.Warning, new Regex("reason 不能为空"));
            RecordControl.doRecord("  ");
            var cycle = new List<object>();
            cycle.Add(cycle);
            LogAssert.Expect(UnityEngine.LogType.Exception, new Regex("JsonSerializationException"));
            RecordControl.doRecord("STAGE", "", cycle);
            Assert.IsEmpty(m_requests);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void doRecordDoesNotRetryFailures(bool timeout)
        {
            loginForRecordLog();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                m_requests.Add(url);
                if (timeout) throw new TimeoutException("record timeout");
                return Task.FromResult("{\"code\":1}");
            };
            if (timeout) LogAssert.Expect(UnityEngine.LogType.Exception, new Regex("TimeoutException: record timeout"));
            else LogAssert.Expect(UnityEngine.LogType.Warning, "[doRecord] 上报失败，code=1, playerID=12, reason=LOGIN, customReason=");
            RecordControl.doRecord("LOGIN");
            CollectionAssert.AreEqual(new[] { SERVER + "/sc_doRecord" }, m_requests);
        }

        [TestCase("", null, -1)]
        [TestCase(",\"stage\":1,\"isNew\":true", 1, 0)]
        [TestCase(",\"stage\":0,\"isNew\":false,\"recordList\":{}", null, 0)]
        [TestCase(",\"stage\":32,\"recordList\":[]", 32, -1)]
        [TestCase(",\"stage\":\"1\",\"recordList\":{\"gold\":{\"\":{\"value\":1.1,\"deadline\":0}}}", null, -1)]
        [TestCase(",\"recordList\":{\"a\":{\"\":{\"value\":12,\"deadline\":0}},\"b\":{\"c\":{\"value\":0}}}", null, -1)]
        public void distinguishesMissingAndInvalidSave(string fields, int? stage, int count)
        {
            HttpTextRequester.transportForTests = (_, _) =>
                Task.FromResult("{\"code\":0,\"data\":{\"id\":12" + fields + "}}");
            var result = LoginService.debugLoginAsync("tester").GetAwaiter().GetResult();
            Assert.AreEqual(12, result.playerID);
            Assert.AreEqual(stage, result.stage);
            Assert.AreEqual(count, result.recordList?.Count ?? -1);
        }

        [TestCase(100, 100, 100, 100, 0)]
        [TestCase(150, 100, 100, 150, 1)]
        [TestCase(100, 100, 200, 200, 0)]
        [TestCase(150, 100, 200, 200, 0)]
        [TestCase(150, 100, 150, 150, 0)]
        [TestCase(100, null, 200, 200, 0)]
        [TestCase(100, null, null, 100, 1)]
        [TestCase(null, null, 200, 200, 0)]
        [TestCase(null, null, null, 0, 0)]
        public void mergesRecordAndPreservesReferences(int? local, int? synced, int? cloud, int expected, int uploads)
        {
            var record = getRecord();
            if (local.HasValue) record.Reset(0, local.Value);
            string snapshot = RecordControl.snapshotKey(record);
            if (synced.HasValue) LocalStorage.SetString(snapshot, synced + "|0");
            int applied = 0;
            RecordControl.Instance.onCloudRecordsApplied += () => applied++;
            RecordControl.Instance.applyLogin(cloud.HasValue
                ? new[] { new LoginRecord(m_key, "", cloud.Value, 0) }
                : Array.Empty<LoginRecord>(), session);
            Assert.AreSame(record, getRecord());
            Assert.AreEqual(expected, record.GetValue());
            Assert.AreEqual(1, applied);
            Assert.AreEqual(uploads, m_requests.Count);
            Assert.AreEqual(local.HasValue || cloud.HasValue ? expected + "|0" : null, LocalStorage.GetString(snapshot));
            if (uploads > 0)
                StringAssert.EndsWith("/sc_record/updateRecord {\"playerID\":12,\"key\":\"" + m_key +
                    "\",\"custom\":\"\",\"value\":" + expected + ",\"deadline\":0}", m_requests[0]);
        }

        [Test]
        public void indexesEntireCloudAndRestoresOfflineChangeWithoutOpeningRecord()
        {
            var cloud = new[]
            {
                new LoginRecord(m_key, "a", 30, 0),
                new LoginRecord(m_key, "b", 42, 0)
            };
            RecordControl.Instance.applyLogin(cloud, session);
            Assert.AreEqual(30, getRecord("a").GetValue());
            Assert.AreEqual(42, getRecord("b").GetValue());
            RecordControl.ResetForTesting();
            Assert.AreEqual(30, getRecord("a").GetValue());
            getRecord("b").Increment();
            RecordControl.ResetForTesting();
            Assert.IsEmpty(m_requests);
            RecordControl.Instance.applyLogin(cloud, session);
            Assert.AreEqual(1, m_requests.Count);
            StringAssert.Contains("\"custom\":\"b\",\"value\":43", m_requests[0]);
        }

        [Test]
        public void comparesDeadlineAndNeverResurrectsExpiredValues()
        {
            var record = getRecord("12");
            record.Reset(0, 40);
            LocalStorage.SetString(RecordControl.snapshotKey(record), "30|0");
            int expired = (int)TimeAssit.GetCurrentTime() - 1;
            RecordControl.Instance.applyLogin(new[] { new LoginRecord(m_key, "12", 30, expired) }, session);
            Assert.Zero(record.GetValue());
            Assert.AreEqual(expired, record.Deadline);
            record.Increment();
            Assert.AreEqual(1, record.GetValue());
            Assert.AreEqual(1, m_requests.Count);
            StringAssert.Contains("\"custom\":\"12\"", m_requests[0]);
        }

        [Test]
        public void cloudPlainRecordStillSyncsWithLocalCustomSibling()
        {
            getRecord("t").Reset(0, 91);
            getRecord().Reset(0, 10);
            RecordControl.ResetForTesting();
            var control = RecordControl.Instance;
            var cloud = new[] { new LoginRecord(m_key, "", 20, 0) };
            control.applyLogin(cloud, session);

            Assert.AreEqual(20, control.getLocalValue(m_key));
            Assert.AreEqual(91, control.getLocalValue(m_key, "t"));
            Assert.IsEmpty(m_requests);
            getRecord("t").Reset(0, 92);
            getRecord().Reset(0, 21);
            Assert.AreEqual(1, m_requests.Count);
            StringAssert.Contains("\"custom\":\"\",\"value\":21", m_requests[0]);
            Assert.AreEqual("21|0", LocalStorage.GetString(RecordControl.snapshotKey(getRecord())));
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(getRecord("t"))));
            Assert.AreEqual(92, control.getLocalValue(m_key, "t"));
        }

        [Test]
        public void cloudCustomGroupAcceptsNewSiblingsButNotPlainRecord()
        {
            getRecord().Reset(0, 91);
            getRecord("a").Reset(0, 10);
            var cloud = new[] { new LoginRecord(m_key, "a", 20, 0) };
            RecordControl.Instance.applyLogin(cloud, session);
            Assert.AreEqual(20, getRecord("a").GetValue());
            getRecord("b").Reset(0, 30);
            getRecord().Reset(0, 92);
            getRecord("a").Increment();
            Assert.AreEqual(2, m_requests.Count);
            StringAssert.Contains("\"custom\":\"b\",\"value\":30", m_requests[0]);
            StringAssert.Contains("\"custom\":\"a\",\"value\":21", m_requests[1]);
            Assert.AreEqual(92, getRecord().GetValue());
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(getRecord())));
        }

        [TestCase("")]
        [TestCase("t")]
        public void firstUploadKeepsItsLayoutUntilFreshLogin(string custom)
        {
            var cloud = Array.Empty<LoginRecord>();
            RecordControl.Instance.applyLogin(cloud, session);
            var other = getRecord(custom == "" ? "t" : "");
            var first = getRecord(custom);
            first.Reset(0, 10);
            other.Reset(0, 55);
            first.Increment();
            Assert.AreEqual(2, m_requests.Count);
            StringAssert.Contains("\"custom\":\"" + custom + "\",\"value\":11", m_requests[1]);
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(other)));
            RecordControl.Instance.applyLogin(new[] { new LoginRecord(m_key, other.CustomKey, 70, 0) }, session);
            Assert.AreEqual(70, other.GetValue());
            Assert.AreEqual(11, first.GetValue());
            Assert.AreEqual(2, m_requests.Count);
        }

        [Test]
        public void onResumeKeepsAcceptedLayoutAndWarnsOnceForConflictingRecord()
        {
            var cloud = new[] { new LoginRecord(m_key, "", 4, 0) };
            var plain = getRecord();
            var custom = getRecord("t");
            var control = RecordControl.Instance;
            int warnings = 0;
            void onLog(string message, string trace, UnityEngine.LogType type)
            {
                if (type == UnityEngine.LogType.Warning && message.Contains(m_key)) warnings++;
            }

            UnityEngine.Application.logMessageReceived += onLog;
            try
            {
                control.applyLogin(cloud, session);
                custom.Reset(0, 9);
                custom.Increment();
                control.applyLogin(cloud, session, true);
                plain.Increment();
                Assert.AreEqual(1, warnings);
                Assert.AreEqual(1, m_requests.Count);
                Assert.AreEqual(10, custom.GetValue());
                Assert.AreEqual("5|0", LocalStorage.GetString(RecordControl.snapshotKey(plain)));
            }
            finally { UnityEngine.Application.logMessageReceived -= onLog; }
        }

        [Test]
        public void recoversUnopenedChangesButSkipsIncompatibleAndExpiredKeys()
        {
            getRecord().Reset(0, 5);
            getRecord("", ".unsupported").Reset(0, 2);
            getRecord("", "mixed").Reset(0, 1);
            getRecord("a", "mixed").Reset(0, 1);
            getRecord("value", "reserved").Reset(0, 9);
            getRecord("a", "expired").Reset(1, 1);
            getRecord("a", "long").Reset(long.MaxValue, 1);
            RecordControl.ResetForTesting();
            RecordControl.Instance.applyLogin(Array.Empty<LoginRecord>(), session);
            Assert.AreEqual(1, m_requests.Count);
            StringAssert.Contains("\"value\":5", m_requests[0]);
            string legacy = RecordControl.BuildStorageKey(m_key + "old", "");
            LocalStorage.SetString(legacy, "11|0");
            Assert.AreEqual(11, getRecord("", "old").GetValue());
            Assert.AreEqual(2, m_requests.Count);
        }

        private sealed class TestStorage : ILocalStorage
        {
            private readonly Dictionary<string, object> m_values = new Dictionary<string, object>();
            public void setInt(string key, int value) => m_values[key] = value;
            public int getInt(string key) => (int)m_values[key];
            public void setFloat(string key, float value) => m_values[key] = value;
            public float getFloat(string key) => (float)m_values[key];
            public void setString(string key, string value) => m_values[key] = value;
            public string getString(string key) => (string)m_values[key];
            public bool hasKey(string key) => m_values.ContainsKey(key);
            public void deleteKey(string key) => m_values.Remove(key);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void restoresOfflineProgressFromChannelStorageBeforeLogin(bool enableCloudSave)
        {
            var original = LocalStorage.storage;
            try
            {
                var channel = new TestStorage();
                LocalStorage.storage = channel;
                SaveManager.setCloudSaveEnabled(enableCloudSave);
                Assert.AreEqual(1, StageControl.Instance.getProgress());
                StageControl.Instance.setProgress(10);
                getRecord().Reset(0, -7);
                Assert.AreEqual(10, channel.getInt(StageControl.STORAGE_KEY));
                Assert.IsFalse(original.hasKey(StageControl.STORAGE_KEY));

                LoginService.resetBackground();
                StageControl.reset();
                RecordControl.ResetForTesting();
                Assert.AreEqual(10, StageControl.Instance.getProgress());
                Assert.AreEqual(-7, getRecord().GetValue());
                Assert.IsEmpty(m_requests);
            }
            finally
            {
                LocalStorage.storage = original;
            }
        }

        [TestCase(20, 0)]
        [TestCase(21, 1)]
        [TestCase(70, 1)]
        [TestCase(71, 0)]
        public void protectsCloudAndRespectsServerLimit(int target, int uploads)
        {
            var stage = StageControl.Instance;
            Assert.AreEqual(1, stage.getProgress());
            stage.setProgress(5);
            int notifications = 0;
            stage.onCloudProgressAvailable += () => notifications++;
            stage.applyLogin(20, session);
            Assert.AreEqual(1, notifications);
            Assert.IsTrue(stage.canRestore());
            Assert.AreEqual(5, stage.getProgress());
            stage.setProgress(target);
            stage.setProgress(3);
            Assert.IsFalse(stage.restoreCloudProgress());
            Assert.AreEqual(uploads, m_requests.Count);
            if (uploads > 0)
                StringAssert.EndsWith("/sc_stage/updateStage {\"playerID\":12,\"stage\":" + target + "}", m_requests[0]);
            StageControl.reset();
            Assert.AreEqual(target, StageControl.Instance.getProgress());
        }

        [Test]
        public void restorationIsExplicitAndDoesNotEcho()
        {
            var stage = StageControl.Instance;
            Assert.IsFalse(stage.restoreCloudProgress());
            stage.applyLogin(30, session);
            Assert.IsTrue(stage.restoreCloudProgress());
            Assert.AreEqual(30, stage.getProgress());
            Assert.IsFalse(stage.restoreCloudProgress());
            Assert.IsEmpty(m_requests);
        }

        [UnityTest]
        public IEnumerator cancelledUploadCannotConfirmSnapshot()
        {
            var record = getRecord();
            RecordControl.Instance.applyLogin(new[] { new LoginRecord(m_key, "", 3, 0) }, session);
            var late = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, _) => late.Task;
            record.Increment();
            m_lifetime.Cancel();
            late.SetResult("{\"code\":0}");
            yield return null;
            Assert.AreEqual("3|0", LocalStorage.GetString(RecordControl.snapshotKey(record)));
            Assert.AreEqual(4, record.GetValue());
        }

        [UnityTest]
        public IEnumerator stageAcknowledgesOnlySentProgress()
        {
            var stage = StageControl.Instance;
            stage.applyLogin(1, session);
            var first = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, request) =>
            {
                m_requests.Add(request.body);
                return m_requests.Count == 1 ? first.Task : Task.FromResult("{\"code\":0}");
            };
            stage.setProgress(2);
            stage.setProgress(3);
            stage.setProgress(4);
            Assert.AreEqual(1, m_requests.Count);
            Assert.AreEqual(1, stage.getCloudProgress());
            first.SetResult("{\"code\":0}");
            for (int i = 0; i < 30 && m_requests.Count < 3; i++) yield return null;
            Assert.AreEqual(3, m_requests.Count);
            Assert.AreEqual(4, stage.getCloudProgress());
            StringAssert.Contains("\"stage\":2", m_requests[0]);
            StringAssert.Contains("\"stage\":3", m_requests[1]);
            StringAssert.Contains("\"stage\":4", m_requests[2]);
        }

        [UnityTest]
        public IEnumerator serializesChangesEvenWhenRevertingToPreviousSnapshot()
        {
            var record = getRecord();
            RecordControl.Instance.applyLogin(new[] { new LoginRecord(m_key, "", 5, 0) }, session);
            var first = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, request) =>
            {
                m_requests.Add(request.body);
                return m_requests.Count == 1 ? first.Task : Task.FromResult("{\"code\":0}");
            };
            record.Increment();
            record.Increment();
            record.Reset(0, 5);
            Assert.AreEqual(1, m_requests.Count);
            first.SetResult("{\"code\":0}");
            for (int i = 0; i < 30 && m_requests.Count < 3; i++) yield return null;
            Assert.AreEqual(3, m_requests.Count);
            StringAssert.Contains("\"value\":6", m_requests[0]);
            StringAssert.Contains("\"value\":7", m_requests[1]);
            StringAssert.Contains("\"value\":5", m_requests[2]);
            Assert.AreEqual("5|0", LocalStorage.GetString(RecordControl.snapshotKey(record)));
        }

        [UnityTest]
        public IEnumerator recordsAcrossKeysShareFifoAndOnlyConfirmSentValues()
        {
            var a = getRecord("a");
            var b = getRecord("", "other");
            RecordControl.Instance.applyLogin(Array.Empty<LoginRecord>(), session);
            var first = new TaskCompletionSource<string>();
            var second = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, options) =>
            {
                m_requests.Add(options.body);
                if (m_requests.Count == 1) return first.Task;
                if (m_requests.Count == 2) return second.Task;
                return Task.FromResult("{\"code\":0}");
            };
            a.Reset(0, 100);
            b.Reset(0, 5);
            a.Reset(0, 150);
            a.Reset(0, 180);
            Assert.AreEqual(1, m_requests.Count);
            Assert.AreEqual(180, a.GetValue());
            Assert.AreEqual(5, b.GetValue());
            first.SetResult("{\"code\":0}");
            for (int i = 0; i < 30 && m_requests.Count < 2; i++) yield return null;
            Assert.AreEqual(2, m_requests.Count);
            Assert.AreEqual("100|0", LocalStorage.GetString(RecordControl.snapshotKey(a)));
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(b)));
            second.SetResult("{\"code\":17}");
            for (int i = 0; i < 30 && m_requests.Count < 4; i++) yield return null;
            Assert.AreEqual(4, m_requests.Count);
            StringAssert.Contains("\"value\":100", m_requests[0]);
            StringAssert.Contains("\"key\":\"" + b.Key + "\"", m_requests[1]);
            StringAssert.Contains("\"value\":150", m_requests[2]);
            StringAssert.Contains("\"value\":180", m_requests[3]);
            Assert.AreEqual("180|0", LocalStorage.GetString(RecordControl.snapshotKey(a)));
            Assert.IsNull(LocalStorage.GetString(RecordControl.snapshotKey(b)));
        }

        [UnityTest]
        public IEnumerator stageChecksGapAgainstLastSuccessfulRequest([ValueSource(nameof(switchValues))] bool success)
        {
            var stage = StageControl.Instance;
            stage.applyLogin(1, session);
            var first = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, options) =>
            {
                m_requests.Add(options.body);
                return m_requests.Count == 1 ? first.Task : Task.FromResult("{\"code\":0}");
            };
            stage.setProgress(51);
            stage.setProgress(52);
            Assert.AreEqual(1, m_requests.Count);
            first.SetResult(success ? "{\"code\":0}" : "{\"code\":1}");
            yield return null;
            Assert.AreEqual(success ? 2 : 1, m_requests.Count);
            Assert.AreEqual(success ? 52 : 1, stage.getCloudProgress());
            Assert.AreEqual(52, stage.getProgress());
        }

        [UnityTest]
        public IEnumerator disablingCloudDropsBothQueuesAndIgnoresLateReplies()
        {
            var record = getRecord();
            var stage = StageControl.Instance;
            var pending = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (url, options) =>
            {
                if (url.EndsWith("/sc_login"))
                    return Task.FromResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":1,\"isNew\":true}}");
                m_requests.Add(options.body);
                return m_requests.Count <= 2 ? pending.Task : Task.FromResult("{\"code\":0}");
            };
            SaveManager.setCloudSaveEnabled(true);
            LoginService.debugLoginAsync("tester").GetAwaiter().GetResult();
            for (int i = 2; i <= 4; i++)
            {
                record.Reset(0, i);
                stage.setProgress(i);
            }
            Assert.AreEqual(2, m_requests.Count);
            SaveManager.setCloudSaveEnabled(false);
            record.Reset(0, 5);
            stage.setProgress(5);
            SaveManager.setCloudSaveEnabled(true);
            pending.SetResult("{\"code\":0}");
            yield return null;
            Assert.AreEqual(4, m_requests.Count);
            StringAssert.Contains("\"stage\":5", m_requests[2]);
            StringAssert.Contains("\"value\":5", m_requests[3]);
            Assert.AreEqual(5, stage.getCloudProgress());
            Assert.AreEqual("5|0", LocalStorage.GetString(RecordControl.snapshotKey(record)));
        }

        [UnityTest]
        public IEnumerator unifiedSwitchAndSingleStartup([ValueSource(nameof(switchValues))] bool enabled)
        {
            var record = getRecord();
            var stage = StageControl.Instance;
            int logins = 0;
            var reply = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (url, request) =>
            {
                if (!url.EndsWith("/sc_login"))
                {
                    m_requests.Add(request.body);
                    return Task.FromResult("{\"code\":0}");
                }
                logins++;
                return reply.Task;
            };
            getRecord("12", "wins");
            Assert.IsFalse(SaveManager.isCloudSaveEnabled);
            SaveManager.setCloudSaveEnabled(enabled);
            Assert.AreEqual(enabled, SaveManager.isCloudSaveEnabled);
            Task<LoginResult> login = LoginService.startBackgroundLoginAsync(m_lifetime.Token, "test", SERVER);
            Assert.AreSame(login, LoginService.startBackgroundLoginAsync(m_lifetime.Token, "test", SERVER));
            record.Reset(0, 8);
            stage.setProgress(2);
            Assert.IsEmpty(m_requests);
            reply.SetResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":7,\"recordList\":{\"" +
                m_key + "\":{\"\":{\"value\":52,\"deadline\":0}},\"" + m_key +
                "wins\":{\"12\":{\"value\":2,\"deadline\":0}}}}}");
            for (int i = 0; i < 30 && !login.IsCompleted; i++) yield return null;
            Assert.IsTrue(login.IsCompleted);
            var result = login.GetAwaiter().GetResult();
            Assert.AreEqual(1, logins);
            Assert.AreEqual(2, result.recordList.Count);
            Assert.AreEqual(enabled ? 52 : 8, record.GetValue());
            Assert.AreEqual(enabled ? 2 : 0, getRecord("12", "wins").GetValue());
            Assert.AreEqual(enabled, stage.canRestore());
            Assert.IsEmpty(m_requests);
            record.Increment();
            stage.setProgress(8);
            Assert.AreEqual(enabled ? 2 : 0, m_requests.Count);
        }

        [Test]
        public void restartingSyncKeepsIdentityAndDoesNotReplayLoginSnapshot()
        {
            int logins = 0, merges = 0;
            HttpTextRequester.transportForTests = (url, request) =>
            {
                if (url.EndsWith("/sc_login"))
                {
                    logins++;
                    return Task.FromResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":1,\"recordList\":{\""
                        + m_key + "\":{\"\":{\"value\":100,\"deadline\":0}}}}}");
                }
                m_requests.Add(request.body);
                return Task.FromResult("{\"code\":0}");
            };
            var identity = LoginService.debugLoginAsync("tester").GetAwaiter().GetResult();
            var record = getRecord();
            var stage = StageControl.Instance;
            RecordControl.Instance.onCloudRecordsApplied += () => merges++;
            Assert.IsNull(stage.getCloudProgress());
            SaveManager.setCloudSaveEnabled(true);
            Assert.AreEqual(100, record.GetValue());
            stage.setProgress(51);
            record.Reset(0, 120);
            Assert.AreEqual(2, m_requests.Count);
            SaveManager.setCloudSaveEnabled(false);
            Assert.IsFalse(SaveManager.isCloudSaveEnabled);
            Assert.IsTrue(LoginService.isLoggedIn);
            Assert.IsNull(stage.getCloudProgress());
            stage.setProgress(52);
            record.Reset(0, 145);
            Assert.AreEqual(2, m_requests.Count);
            SaveManager.setCloudSaveEnabled(true);
            SaveManager.setCloudSaveEnabled(true);
            Assert.AreSame(identity, LoginService.currentLogin);
            Assert.AreEqual(1, logins);
            Assert.AreEqual(1, merges);
            Assert.AreEqual(52, stage.getCloudProgress());
            Assert.AreEqual(145, record.GetValue());
            Assert.AreEqual("145|0", LocalStorage.GetString(RecordControl.snapshotKey(record)));
            Assert.AreEqual(4, m_requests.Count);
            LoginService.resetBackground();
            Assert.IsNull(LoginService.currentLogin);
            Assert.IsFalse(SaveManager.isCloudSaveEnabled);
            Assert.IsNull(stage.getCloudProgress());
        }

        [UnityTest]
        public IEnumerator switchDuringLoginUsesLatestSetting([ValueSource(nameof(switchValues))] bool enabled)
        {
            var reply = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, _) => reply.Task;
            SaveManager.setCloudSaveEnabled(!enabled);
            var task = LoginService.startBackgroundLoginAsync(m_lifetime.Token, "tester", SERVER);
            SaveManager.setCloudSaveEnabled(enabled);
            Assert.IsNull(StageControl.Instance.getCloudProgress());
            reply.SetResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":7,\"isNew\":false}}");
            for (int i = 0; i < 30 && !task.IsCompleted; i++) yield return null;
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(12, task.GetAwaiter().GetResult().playerID);
            Assert.AreEqual(enabled, SaveManager.isCloudSaveEnabled);
            Assert.AreEqual(enabled, StageControl.Instance.canRestore());
        }

        [Test]
        public void singleLoginActivatesPendingSaveWithoutBackgroundOptions()
        {
            m_config.SetEnabled(LogCategory.Login, false);
            m_config.SetEnabled(LogCategory.Record, false);
            m_config.SetEnabled(LogCategory.Net, false);
            var record = getRecord();
            LogAssert.Expect(UnityEngine.LogType.Log, "[SaveManager] 云存档已开启，等待游戏服登录。");
            SaveManager.setCloudSaveEnabled(true);
            Assert.IsEmpty(m_requests);
            Assert.IsFalse(LoginService.isLoggingIn);
            HttpTextRequester.transportForTests = (_, _) => Task.FromResult(
                "{\"code\":0,\"data\":{\"id\":12,\"stage\":7,\"recordList\":{\"" + m_key +
                "\":{\"\":{\"value\":52,\"deadline\":0}}}}}");
            LogAssert.Expect(UnityEngine.LogType.Log,
                "[SaveManager] 云存档加载完成，playerID=12，云端关卡=7，本地关卡=1 -> 1，云端 Record=1 条。");
            LoginService.debugLoginAsync("tester").GetAwaiter().GetResult();
            Assert.AreEqual(1, StageControl.Instance.getProgress());
            Assert.AreEqual(7, StageControl.Instance.getCloudProgress());
            Assert.AreEqual(52, record.GetValue());
            SaveManager.setCloudSaveEnabled(false);
            Assert.IsTrue(LoginService.isLoggedIn);
            Assert.IsNull(StageControl.Instance.getCloudProgress());
        }

        [TestCase(false, true)]
        [TestCase(true, false)]
        public void legacyOptInCannotOverrideExplicitSwitch(bool explicitlyDisabled, bool expected)
        {
            if (explicitlyDisabled) SaveManager.setCloudSaveEnabled(false);
            HttpTextRequester.transportForTests = (_, _) =>
                Task.FromResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":7,\"isNew\":false}}");
            var options = new BackgroundLoginOptions { enableCloudSave = true, serverUrl = SERVER, debugAccount = "test" };
            LoginService.startBackgroundLoginAsync(options, m_lifetime.Token).GetAwaiter().GetResult();
            Assert.AreEqual(expected, SaveManager.isCloudSaveEnabled);
            Assert.AreEqual(expected, StageControl.Instance.canRestore());
        }

        [Test]
        public void disablingSaveInStageNotificationDoesNotCancelLogin()
        {
            SaveManager.setCloudSaveEnabled(true);
            StageControl.Instance.onCloudProgressAvailable += () => SaveManager.setCloudSaveEnabled(false);
            int applied = 0;
            RecordControl.Instance.onCloudRecordsApplied += () => applied++;
            HttpTextRequester.transportForTests = (_, _) =>
                Task.FromResult("{\"code\":0,\"data\":{\"id\":12,\"stage\":7,\"isNew\":false}}");
            var login = LoginService.startBackgroundLoginAsync(m_lifetime.Token, "tester", SERVER).GetAwaiter().GetResult();
            Assert.AreSame(login, LoginService.currentLogin);
            Assert.IsFalse(SaveManager.isCloudSaveEnabled);
            Assert.Zero(applied);
        }

        private static readonly bool[] switchValues = { true, false };
    }
}
