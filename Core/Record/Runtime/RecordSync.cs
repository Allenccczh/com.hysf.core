using System;
using System.Collections.Generic;
using Core.Common;
using Core.Common.Storage;
using Core.Logging;
using Core.Login;
using Core.Save;
using UnityEngine;

namespace Core.Records
{
    public sealed partial class RecordControl
    {
        internal const string INDEX_KEY = "core.record.index.v1";
        private readonly HashSet<Record> m_stored = new HashSet<Record>();
        private CloudUploadQueue<RecordRequest> m_uploads;
        private readonly HashSet<(string, string)> m_indexed = new HashSet<(string, string)>();
        private readonly Dictionary<string, KeyLayout> m_cloudLayouts = new Dictionary<string, KeyLayout>(StringComparer.Ordinal);
        private readonly Dictionary<Record, bool> m_syncAllowed = new Dictionary<Record, bool>();
        private RecordIndex m_index;
        private CloudSession m_session;

        private enum KeyLayout { Plain, Custom, Mixed }

        [Serializable]
        private struct Identity
        {
            public string key;
            public string custom;
        }

        [Serializable]
        private sealed class RecordIndex
        {
            public List<Identity> items = new List<Identity>();
        }

        [Serializable]
        private sealed class RecordRequest
        {
            public int playerID;
            public string key;
            public string custom;
            public int value;
            public int deadline;
        }

        /// <summary>本次登录的记录已经应用，可以刷新持有 Record 引用的界面。</summary>
        public event Action onCloudRecordsApplied;

        internal static string snapshotKey(Record record) =>
            BuildStorageKey(record.Key, record.CustomKey) + ".synced";

        private RecordIndex getIndex()
        {
            if (m_index != null) return m_index;
            string json = LocalStorage.GetString(INDEX_KEY);
            if (!string.IsNullOrEmpty(json))
            {
                try { m_index = JsonUtility.FromJson<RecordIndex>(json); }
                catch (ArgumentException error) { CoreLog.Warning(LogCategory.Login, $"Record 索引损坏。{error}"); }
            }
            if (m_index?.items == null) m_index = new RecordIndex();
            foreach (var item in m_index.items) m_indexed.Add((item.key, item.custom));
            return m_index;
        }

        // 旧版仅有 value|deadline，首次读到时也登记，未写入的默认零值不参与同步。
        private bool track(Record record)
        {
            if (!m_stored.Add(record)) return false;
            var index = getIndex();
            if (!m_indexed.Add((record.Key, record.CustomKey))) return false;
            index.items.Add(new Identity { key = record.Key, custom = record.CustomKey });
            return true;
        }

        private void onSaved(Record record)
        {
            if (track(record)) LocalStorage.SetString(INDEX_KEY, JsonUtility.ToJson(m_index));
            if (m_session != null && !m_session.lifetime.IsCancellationRequested)
                startUpload(record);
        }

        private static bool validSegment(string segment) =>
            !segment.Contains(".") && !segment.Contains("\0") && !segment.StartsWith("$", StringComparison.Ordinal);

        private static KeyLayout layoutOf(Record record) =>
            record.CustomKey.Length == 0 ? KeyLayout.Plain : KeyLayout.Custom;

        private static bool validCustom(string custom) =>
            validSegment(custom) && custom != "value" && custom != "deadline";

        // key 和 customKey 不可变，同一次登录内每条记录只校验和告警一次。
        private bool canSync(Record record)
        {
            if (m_syncAllowed.TryGetValue(record, out bool allowed)) return allowed;
            allowed = checkLayout(record);
            m_syncAllowed.Add(record, allowed);
            return allowed;
        }

        // 服务端只读回一种结构。已有云档时只拦截与该结构冲突的记录。
        private bool checkLayout(Record record)
        {
            string custom = record.CustomKey;
            if (!validSegment(record.Key) || !validCustom(custom))
            {
                CoreLog.Warning(LogCategory.Login, $"Record 键与服务器结构不兼容，仅本地保存：{record.Key}/{custom}");
                return false;
            }

            var layout = layoutOf(record);
            if (m_cloudLayouts.TryGetValue(record.Key, out var expected))
            {
                if (layout == expected) return true;
                string reason = expected == KeyLayout.Plain ? "该 key 使用空 customKey" :
                    expected == KeyLayout.Custom ? "该 key 使用非空 customKey" : "该 key 混用了空和非空 customKey";
                CoreLog.Warning(LogCategory.Login,
                    $"Record 仅本地保存，key={record.Key}，customKey=\"{custom}\"，{reason}。");
                return false;
            }

            // 新键已有两种本地存档时，不由遍历顺序决定上传哪种。仅读取过的实例不参与判断。
            foreach (var other in records[record.Key].Values)
            {
                if (layoutOf(other) == layout || !m_stored.Contains(other) || !validCustom(other.CustomKey)) continue;
                m_cloudLayouts[record.Key] = KeyLayout.Mixed;
                CoreLog.Warning(LogCategory.Login, $"Record 新键 {record.Key} 同时存在空和非空 customKey，仅本地保存。");
                return false;
            }
            // 首个有效写入发出前锁定结构，防止同一主键的在途请求互相冲突。
            m_cloudLayouts[record.Key] = layout;
            return true;
        }

        internal void applyLogin(IReadOnlyList<LoginRecord> cloud, CloudSession session, bool resume = false)
        {
            m_session = null;
            m_uploads = new CloudUploadQueue<RecordRequest>(session, "/sc_record/updateRecord", canSend, confirm);
            if (resume)
            {
                m_session = session;
                foreach (var record in m_stored)
                {
                    if (LocalStorage.GetString(snapshotKey(record)) != Record.serialize(record.Deadline, record.RawValue))
                        startUpload(record);
                }
                return;
            }
            m_cloudLayouts.Clear();
            m_syncAllowed.Clear();
            foreach (var id in getIndex().items)
            {
                if (!string.IsNullOrWhiteSpace(id.key) && id.custom != null) GetRecord(id.key, id.custom);
            }
            var remote = new Dictionary<Record, LoginRecord>();
            foreach (var item in cloud)
            {
                var record = GetRecord(item.key, item.customKey);
                remote.Add(record, item);
                var layout = layoutOf(record);
                m_cloudLayouts[item.key] = m_cloudLayouts.TryGetValue(item.key, out var previous) && previous != layout
                    ? KeyLayout.Mixed : layout;
            }

            var pending = new List<Record>();
            bool indexChanged = false;
            foreach (var pair in remote)
            {
                var local = pair.Key;
                if (!canSync(local)) continue;
                var incoming = pair.Value;
                string key = snapshotKey(local);
                string state = Record.serialize(incoming.deadline, incoming.value);
                string baseline = LocalStorage.GetString(key);
                bool equal = local.RawValue == incoming.value && local.Deadline == incoming.deadline;
                if (m_stored.Contains(local) && !equal && baseline == state)
                {
                    pending.Add(local);
                    continue;
                }
                // 无同步基准或双方都变更时采用云端。原值与截止时间必须一起保存。
                if (!equal || !m_stored.Contains(local))
                {
                    local.applyState(incoming.deadline, incoming.value);
                    indexChanged |= track(local);
                }
                if (baseline != state) LocalStorage.SetString(key, state);
            }
            // 首次恢复整份云档只序列化一次索引。
            if (indexChanged) LocalStorage.SetString(INDEX_KEY, JsonUtility.ToJson(m_index));
            foreach (var local in m_stored)
                if (!remote.ContainsKey(local)) pending.Add(local);

            m_session = session;
            foreach (var record in pending) startUpload(record);
            try { onCloudRecordsApplied?.Invoke(); }
            catch (Exception error) { CoreLog.Error(LogCategory.Login, error); }
        }

        private void startUpload(Record record)
        {
            if (record.Deadline < 0 || record.Deadline > int.MaxValue)
            {
                CoreLog.Warning(LogCategory.Login, $"Record 截止时间超出服务端范围：{record.Key}");
                return;
            }
            if (record.Deadline != 0 && record.Deadline <= TimeAssit.GetCurrentTime()) return;
            if (!canSync(record)) return;

            // 同一条记录也逐次排队，网络重试和确认均使用入队时的快照。
            m_uploads.enqueue(new RecordRequest
            {
                playerID = m_session.playerID,
                key = record.Key,
                custom = record.CustomKey,
                value = record.RawValue,
                deadline = (int)record.Deadline
            });
        }

        private static bool canSend(RecordRequest request) =>
            request.deadline == 0 || request.deadline > TimeAssit.GetCurrentTime();

        private void confirm(RecordRequest request)
        {
            var record = records[request.key][request.custom];
            LocalStorage.SetString(snapshotKey(record), Record.serialize(request.deadline, request.value));
        }
    }
}
