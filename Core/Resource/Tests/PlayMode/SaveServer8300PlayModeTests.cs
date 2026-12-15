#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Core.Common;
using Core.Common.Storage;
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
    /// <summary>仅手动运行。每次在本机游戏服创建独立调试账号，使用真实 HTTP 读回验证。</summary>
    public sealed class SaveServer8300PlayModeTests
    {
        private const string SERVER = "http://127.0.0.1:8300";
        private string m_account;
        private CancellationTokenSource m_lifetime;
        private int m_playerID;
        private string m_coin;
        private string m_counters;

        [UnityTest, Explicit("仅在本机 8300 测试服运行，会创建专用测试账号")]
        public IEnumerator localServerRoundTrip()
        {
            Assert.IsNull(HttpTextRequester.transportForTests, "联调不允许替换 HTTP 传输。");
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 12);
            m_account = "qaSave" + suffix;
            m_coin = "coin" + suffix;
            m_counters = "count" + suffix;
            int? stage = LocalStorage.GetInt(StageControl.STORAGE_KEY);
            string index = LocalStorage.GetString(RecordControl.INDEX_KEY);
            var log = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(log);
            try
            {
                resetLocal();
                var run = runAsync();
                double timeout = Time.realtimeSinceStartupAsDouble + 75;
                while (!run.IsCompleted && Time.realtimeSinceStartupAsDouble < timeout) yield return null;
                Assert.IsTrue(run.IsCompleted, "联调超时，请检查 127.0.0.1:8300 和最后一条 [Save8300] 日志。");
                run.GetAwaiter().GetResult();
            }
            finally
            {
                resetLocal();
                m_lifetime.Dispose();
                ShortConnect.reset();
                PlatformManager.reset();
                if (stage.HasValue) LocalStorage.SetInt(StageControl.STORAGE_KEY, stage.Value);
                if (index != null) LocalStorage.SetString(RecordControl.INDEX_KEY, index);
                CoreLog.Configure(null);
                UnityEngine.Object.Destroy(log);
            }
        }

        private void restart()
        {
            m_lifetime?.Cancel();
            m_lifetime?.Dispose();
            LoginService.resetBackground();
            StageControl.reset();
            RecordControl.ResetForTesting();
            m_lifetime = new CancellationTokenSource();
        }

        // 只清理本轮的三个随机测试键。原进度与索引由外层 finally 恢复。
        private void resetLocal()
        {
            restart();
            LocalStorage.DeleteKey(StageControl.STORAGE_KEY);
            LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            foreach (var id in new[] { (m_coin, ""), (m_counters, "a"), (m_counters, "b") })
            {
                string key = RecordControl.BuildStorageKey(id.Item1, id.Item2);
                LocalStorage.DeleteKey(key);
                LocalStorage.DeleteKey(key + ".synced");
            }
        }

        private static void passed(string message) => CoreLog.Log(LogCategory.Login, "[Save8300] " + message);

        private Task<LoginResult> start(bool enabled = true)
        {
            SaveManager.setCloudSaveEnabled(enabled);
            return LoginService.startBackgroundLoginAsync(m_lifetime.Token, m_account, SERVER);
        }

        private static async Task waitForAsync(Func<bool> confirmed, string step)
        {
            double end = Time.realtimeSinceStartupAsDouble + 10;
            while (!confirmed() && Time.realtimeSinceStartupAsDouble < end) await Task.Yield();
            Assert.IsTrue(confirmed(), step + " 未在 10 秒内收到写入确认");
        }

        private static bool confirmed(Record record) => LocalStorage.GetString(RecordControl.snapshotKey(record))
            == Record.serialize(record.Deadline, record.RawValue);

        private async Task<LoginData> readAsync(int stage, int? coin, int count)
        {
            // 直接回读协议响应，避免重新发布登录状态并触发另一次合并。
            var request = new LoginReq { accountName = m_account, platform = -1 };
            var cloud = (await ShortConnect.sendRequestAsync<LoginAck>(request, "/sc_login")).data;
            Assert.AreEqual(m_playerID, cloud.id);
            Assert.AreEqual(false, cloud.isNew);
            Assert.AreEqual(stage, cloud.stage, "服务端关卡");
            Assert.AreEqual(count, cloud.recordList?.Count, "服务端记录条数");
            if (coin.HasValue)
            {
                var item = cloud.recordList.Single(r => r.key == m_coin && r.customKey == "");
                Assert.AreEqual(coin, item.value, "服务端金币");
                Assert.Zero(item.deadline);
            }
            return cloud;
        }

        private async Task runAsync()
        {
            PlatformManager.reset();
            await PlatformManager.initializeAsync(id => new AppConfigItem(id, "Save8300"), 1001);
            ShortConnect.initialize(SERVER);
            var first = await LoginService.debugLoginAsync(m_account);
            m_playerID = first.playerID;
            Assert.IsTrue(first.isNew == true && first.stage == 1 && first.recordList?.Count == 0, "需要空白新账号");
            passed($"S01 {SERVER} account={m_account} playerID={m_playerID} stage=1 records=0");

            var local = RecordControl.Instance.GetRecord(m_coin);
            var stage = StageControl.Instance;
            var off = start(false);
            local.Reset(0, 100);
            stage.setProgress(3);
            await off;
            Assert.IsNull(stage.getCloudProgress());
            await readAsync(1, null, 0);
            restart();
            Assert.AreEqual(3, StageControl.Instance.getProgress());
            Assert.AreEqual(100, RecordControl.Instance.GetRecord(m_coin).GetValue());
            passed("S02 关闭同步，本地重载 3/100，云端 1/空");

            stage = StageControl.Instance;
            local = RecordControl.Instance.GetRecord(m_coin);
            var login = start();
            Assert.AreSame(login, start());
            await login;
            await waitForAsync(() => confirmed(local) && stage.getCloudProgress() == 3, "S03");
            await readAsync(3, 100, 1);
            passed("S03 开启同步，登录任务复用，补传 3/100");

            local.Increment();
            local.Increment(RecordType.Normal, 4);
            local.Increment(RecordType.Normal, 5);
            var daily = RecordControl.Instance.GetRecord(m_counters, "a");
            var permanent = RecordControl.Instance.GetRecord(m_counters, "b");
            daily.Increment(RecordType.Day, 3);
            permanent.Reset(0, 7);
            await waitForAsync(() => confirmed(local) && confirmed(daily) && confirmed(permanent), "S04");
            var records = (await readAsync(3, 110, 3)).recordList;
            var a = records.Single(r => r.key == m_counters && r.customKey == "a");
            var b = records.Single(r => r.key == m_counters && r.customKey == "b");
            Assert.AreEqual(3, a.value);
            Assert.AreEqual(daily.Deadline, a.deadline);
            Assert.Greater(a.deadline, TimeAssit.GetCurrentTime());
            Assert.AreEqual(7, b.value);
            Assert.Zero(b.deadline);
            passed($"S04 连写金币 110，a=3 deadline={a.deadline}，b=7 deadline=0");

            restart();
            RecordControl.Instance.GetRecord(m_coin).Increment(RecordType.Normal, 40);
            restart();
            var before = await start();
            Assert.AreEqual(110, before.recordList.Single(r => r.key == m_coin).value);
            local = RecordControl.Instance.GetRecord(m_coin);
            Assert.AreEqual(150, local.GetValue());
            await waitForAsync(() => confirmed(local), "S05");
            await readAsync(3, 150, 3);
            passed("S05 未登录加 40 后重建缓存，登录返回 110，补传后 150");

            restart();
            local = RecordControl.Instance.GetRecord(m_coin);
            local.Reset(0, 175);
            // 用同一测试账号的独立 HTTP 写入模拟另一设备，保留本地快照 150。
            await ShortConnect.sendRequestAsync<BaseAck>(new OtherRecord
                { playerID = m_playerID, key = m_coin, value = 220 }, "/sc_record/updateRecord");
            await ShortConnect.sendRequestAsync<BaseAck>(new OtherStage
                { playerID = m_playerID, stage = 20 }, "/sc_stage/updateStage");
            stage = StageControl.Instance;
            int available = 0, applied = 0;
            stage.onCloudProgressAvailable += () => available++;
            RecordControl.Instance.onCloudRecordsApplied += () => applied++;
            await start();
            Assert.AreEqual(1, applied);
            Assert.AreSame(local, RecordControl.Instance.GetRecord(m_coin));
            Assert.AreEqual(220, local.GetValue());
            Assert.IsTrue(confirmed(local));
            Assert.AreEqual(3, stage.getProgress());
            Assert.AreEqual(20, stage.getCloudProgress());
            Assert.AreEqual(1, available);
            Assert.IsTrue(stage.canRestore());
            await readAsync(20, 220, 3);
            passed("S06 双改 175/220，原引用恢复 220，关卡本地 3 云端 20，两项通知各一次");

            stage.setProgress(19);
            await readAsync(20, 220, 3);
            stage.setProgress(20);
            Assert.IsFalse(stage.restoreCloudProgress());
            await readAsync(20, 220, 3);
            stage.setProgress(21);
            await waitForAsync(() => stage.getCloudProgress() == 21, "S07");
            await readAsync(21, 220, 3);
            passed("S07 本地 19、20、21，云端依次 20、20、21");

            resetLocal();
            stage = StageControl.Instance;
            Assert.AreEqual(1, stage.getProgress());
            await start();
            Assert.AreEqual(1, stage.getProgress());
            Assert.IsTrue(stage.restoreCloudProgress());
            Assert.IsFalse(stage.restoreCloudProgress());
            Assert.AreEqual(21, stage.getProgress());
            Assert.AreEqual(220, RecordControl.Instance.GetRecord(m_coin).GetValue());
            Assert.AreEqual(a.deadline, RecordControl.Instance.GetRecord(m_counters, "a").Deadline);
            Assert.AreEqual(7, RecordControl.Instance.GetRecord(m_counters, "b").GetValue());
            passed("S08 清空测试档后 Record 自动恢复，Stage 1 手动恢复到 21，重复恢复无效");

            stage.setProgress(71);
            await waitForAsync(() => stage.getCloudProgress() == 71, "S09");
            await readAsync(71, 220, 3);
            stage.setProgress(122);
            await readAsync(71, 220, 3);
            Assert.AreEqual(122, stage.getProgress());
            Assert.AreEqual(71, stage.getCloudProgress());
            passed("S09 领先 50 关上传到 71，领先 51 关只存本地 122");

            restart();
            await start(false);
            stage = StageControl.Instance;
            Assert.AreEqual(122, stage.getProgress());
            Assert.IsNull(stage.getCloudProgress());
            RecordControl.Instance.GetRecord(m_coin).Reset(0, 250);
            stage.setProgress(123);
            await readAsync(71, 220, 3);
            passed("S10 关闭开关后登录并修改，本地 123/250，云端仍为 71/220");
        }

        [Serializable]
        private sealed class OtherRecord
        {
            public int playerID;
            public string key;
            public string custom = "";
            public int value;
            public int deadline = 0;
        }

        [Serializable]
        private sealed class OtherStage
        {
            public int playerID;
            public int stage;
        }
    }
}
#endif
