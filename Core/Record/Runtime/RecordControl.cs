using System;
using System.Collections.Generic;
using System.Text;
using Core.Common;
using Core.Common.Singletons;
using Core.Common.Storage;
using Core.Logging;
using Core.Login;
using Core.Net;
using Newtonsoft.Json;
using UnityEngine;

namespace Core.Records
{
    /// <summary>
    /// 在当前 Unity 会话内按 key 与 customKey 缓存唯一 Record，并从 LocalStorage 惰性恢复其持久化状态。
    /// 调用方应仅在 Unity 主线程访问本控制器。
    /// </summary>
    public sealed partial class RecordControl : Singleton<RecordControl>
    {
        /// <summary>隔离 Record 数据与其他 PlayerPrefs 数据使用的固定内部键前缀。</summary>
        private const string StorageKeyPrefix = "core.record.";

        /// <summary>按大小写敏感主键和自定义键保存当前会话已经取得的 Record。</summary>
        private readonly Dictionary<string, Dictionary<string, Record>> records;

        /// <summary>初始化一个尚未加载任何记录的控制器。</summary>
        private RecordControl()
        {
            records = new Dictionary<string, Dictionary<string, Record>>(
                StringComparer.Ordinal);
        }

        /// <summary>取得当前 Unity 会话惰性创建的唯一 RecordControl。</summary>
        public static RecordControl Instance =>
            GetOrCreate(() => new RecordControl());

        [Serializable]
        private sealed class DoRecordRequest
        {
            public int playerID;
            public string reason;
            public string customReason;
            public string customData;
        }

        /// <summary>为当前登录玩家上报一条业务日志，独立于云存档，不等待回包或重试。</summary>
        public static void doRecord(string reason, string customReason = "", object customData = null)
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                CoreLog.Warning(LogCategory.Record, "[doRecord] reason 不能为空，跳过上报。");
                return;
            }

            var login = LoginService.currentLogin;
            if (login == null)
            {
                CoreLog.Warning(LogCategory.Record, "[doRecord] 尚未登录游戏服，跳过上报。");
                return;
            }

            string json;
            try
            {
                json = customData == null ? "{}" : JsonConvert.SerializeObject(customData);
            }
            catch (Exception error)
            {
                CoreLog.Error(LogCategory.Record, error);
                return;
            }

            string details = $"playerID={login.playerID}, reason={reason}, customReason={customReason}";
            CoreLog.Log(LogCategory.Record, $"[doRecord] 开始上报，{details}");
            ShortConnect.sendRequest<BaseAck>(new DoRecordRequest
            {
                playerID = login.playerID,
                reason = reason,
                customReason = customReason ?? "",
                customData = json
            }, ack =>
            {
                if (ack.code == 0) CoreLog.Log(LogCategory.Record, $"[doRecord] 上报成功，{details}");
                else CoreLog.Warning(LogCategory.Record, $"[doRecord] 上报失败，code={ack.code}, {details}");
            }, "/sc_doRecord", false);
        }

        /// <summary>只读查询本地记录。未保存或损坏时返回 null，不创建实例、登记索引或触发上传。</summary>
        public int? getLocalValue(string key, string customKey = "")
        {
            string state = LocalStorage.GetString(BuildStorageKey(key, customKey));
            if (!Record.TryParseState(state, out int value, out long deadline)) return null;
            return Record.isValidAt(deadline, TimeAssit.GetCurrentTime()) ? value : 0;
        }

        /// <summary>取得指定 key 与 customKey 对应的唯一 Record，并在首次访问时从本地恢复。</summary>
        /// <param name="key">大小写敏感的记录主键；不能为 null、空字符串或只包含空白。</param>
        /// <param name="customKey">大小写敏感的自定义键；允许为空字符串但不能为 null。</param>
        /// <returns>当前会话中与指定键组合唯一对应的 Record。</returns>
        /// <exception cref="ArgumentNullException">key 或 customKey 为 null 时抛出。</exception>
        /// <exception cref="ArgumentException">key 为空字符串或只包含空白时抛出。</exception>
        public Record GetRecord(string key, string customKey = "")
        {
            string storageKey = BuildStorageKey(key, customKey);
            Dictionary<string, Record> recordsByCustomKey;
            if (!records.TryGetValue(key, out recordsByCustomKey))
            {
                recordsByCustomKey = new Dictionary<string, Record>(
                    StringComparer.Ordinal);
                records.Add(key, recordsByCustomKey);
            }

            Record record;
            if (recordsByCustomKey.TryGetValue(customKey, out record))
            {
                return record;
            }

            bool stored = Record.TryParseState(LocalStorage.GetString(storageKey), out int value, out long deadline);

            record = new Record(key, customKey, storageKey, value, deadline, onSaved);
            recordsByCustomKey.Add(customKey, record);
            if (stored) onSaved(record);
            return record;
        }

        /// <summary>为指定业务键组合构造不会发生分隔符冲突的内部 LocalStorage 键。</summary>
        /// <param name="key">大小写敏感的记录主键；不能为 null、空字符串或只包含空白。</param>
        /// <param name="customKey">大小写敏感的自定义键；允许为空字符串但不能为 null。</param>
        /// <returns>使用固定前缀与 Base64Url 键片段组成的内部存储键。</returns>
        internal static string BuildStorageKey(string key, string customKey)
        {
            ValidateIdentity(key, customKey);
            return StorageKeyPrefix +
                EncodeStorageKeyComponent(key) +
                "." +
                EncodeStorageKeyComponent(customKey);
        }

        /// <summary>清理 RecordControl 的会话缓存和单例槽，但保留全部本地持久化记录。</summary>
        internal static void ResetForTesting()
        {
            RecordControl existingInstance = GetExistingInstance();
            if (existingInstance == null)
            {
                return;
            }

            existingInstance.records.Clear();
            ClearInstance(existingInstance);
        }

        /// <summary>验证 Record 身份键满足公开接口合同。</summary>
        /// <param name="key">要验证的记录主键。</param>
        /// <param name="customKey">要验证的自定义键。</param>
        /// <exception cref="ArgumentNullException">任一键为 null 时抛出。</exception>
        /// <exception cref="ArgumentException">记录主键为空字符串或只包含空白时抛出。</exception>
        private static void ValidateIdentity(string key, string customKey)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException(
                    "Record key cannot be empty or whitespace.",
                    nameof(key));
            }

            if (customKey == null)
            {
                throw new ArgumentNullException(nameof(customKey));
            }
        }

        /// <summary>把任意 UTF-8 字符串编码为不包含存储键分隔符的 Base64Url 片段。</summary>
        /// <param name="value">要编码的非 null 字符串；允许为空字符串。</param>
        /// <returns>移除填充并替换特殊字符后的 Base64Url 字符串。</returns>
        private static string EncodeStorageKeyComponent(string value)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        /// <summary>在 Unity 子系统初始化时清除上一个 Play Session 残留的内存缓存。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSessionState()
        {
            ResetForTesting();
        }
    }
}
