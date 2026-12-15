using System;
using System.Globalization;
using Core.Common;
using Core.Common.Storage;

namespace Core.Records
{
    /// <summary>定义记录值在累加后采用的有效期周期。</summary>
    public enum RecordType
    {
        /// <summary>记录永久有效，不设置截止时间。</summary>
        Normal,

        /// <summary>记录有效到下一个设备本地零点。</summary>
        Day,

        /// <summary>记录有效到下一个设备本地周一零点。</summary>
        Week,

        /// <summary>记录有效到下一个设备本地月份首日零点。</summary>
        Month
    }

    /// <summary>
    /// 表示只能由 RecordControl 创建的整数记录，并在读取、累加和重置时统一处理有效期与持久化。
    /// 调用方应仅在 Unity 主线程使用实例。
    /// </summary>
    public sealed class Record
    {
        /// <summary>持久化字符串中分隔记录值与截止时间的字符。</summary>
        private const char StateSeparator = '|';

        /// <summary>保存本记录在 LocalStorage 中使用的内部键。</summary>
        private readonly string storageKey;
        private readonly Action<Record> m_onSaved;

        /// <summary>保存尚未经过截止时间过滤的原始整数值。</summary>
        private int value;

        /// <summary>保存记录的 Unix 秒截止时间；零表示永久有效。</summary>
        private long deadline;

        /// <summary>使用已经从本地存储恢复的状态初始化记录。</summary>
        /// <param name="key">记录的主键；保证非空。</param>
        /// <param name="customKey">区分同一主键下不同记录的自定义键；允许为空字符串。</param>
        /// <param name="storageKey">本记录对应的内部 LocalStorage 键。</param>
        /// <param name="value">恢复的原始整数值。</param>
        /// <param name="deadline">恢复的 Unix 秒截止时间；零表示永久有效。</param>
        internal Record(
            string key,
            string customKey,
            string storageKey,
            int value,
            long deadline,
            Action<Record> onSaved)
        {
            Key = key;
            CustomKey = customKey;
            this.storageKey = storageKey;
            m_onSaved = onSaved;
            this.value = value;
            this.deadline = deadline;
        }

        /// <summary>取得记录的大小写敏感主键。</summary>
        public string Key { get; }

        /// <summary>取得区分同一主键下不同记录的大小写敏感自定义键。</summary>
        public string CustomKey { get; }

        /// <summary>取得未经过有效期过滤的原始值，仅供程序集内部验证和持久化管理。</summary>
        internal int RawValue => value;

        /// <summary>取得记录的 Unix 秒截止时间，仅供程序集内部验证和持久化管理。</summary>
        internal long Deadline => deadline;

        /// <summary>取得当前仍在有效期内的记录值。</summary>
        /// <returns>永久有效或尚未到期时返回原始值；已经到期时返回 0。</returns>
        public int GetValue()
        {
            return isValidAt(deadline, TimeAssit.GetCurrentTime()) ? value : 0;
        }

        /// <summary>按指定周期增加记录值；已过期的原始值会先按零处理。</summary>
        /// <param name="type">本次累加后采用的有效期周期。</param>
        /// <param name="count">要增加的整数，允许为零或负数。</param>
        /// <exception cref="ArgumentOutOfRangeException">记录类型不是已定义值时抛出。</exception>
        /// <exception cref="OverflowException">原始值与增量的结果超出 Int32 范围时抛出。</exception>
        public void Increment(
            RecordType type = RecordType.Normal,
            int count = 1)
        {
            long currentTime = TimeAssit.GetCurrentTime();
            long nextDeadline;
            switch (type)
            {
                case RecordType.Normal:
                    nextDeadline = 0;
                    break;
                case RecordType.Day:
                    nextDeadline = TimeAssit.GetNextResetTime(currentTime, 24);
                    break;
                case RecordType.Week:
                    nextDeadline = TimeAssit.GetNextWeekStartTime(currentTime);
                    break;
                case RecordType.Month:
                    nextDeadline = TimeAssit.GetNextMonthStartTime(currentTime);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(type),
                        type,
                        "Unsupported record type.");
            }

            int currentValue = isValidAt(deadline, currentTime) ? value : 0;
            int nextValue = checked(currentValue + count);
            PersistAndCommit(nextDeadline, nextValue);
        }

        /// <summary>用指定截止时间和值覆盖当前记录，并立即持久化。</summary>
        /// <param name="deadline">Unix 秒截止时间；零表示永久有效，过去时间表示立即过期。</param>
        /// <param name="value">要保存的原始整数值，允许为负数。</param>
        public void Reset(long deadline, int value)
        {
            PersistAndCommit(deadline, value);
        }

        /// <summary>尝试解析 LocalStorage 中保存的记录状态。</summary>
        /// <param name="serializedState">格式应为 value|deadline 的存储字符串；允许为 null。</param>
        /// <param name="value">解析成功时返回原始整数值；失败时返回 0。</param>
        /// <param name="deadline">解析成功时返回 Unix 秒截止时间；失败时返回 0。</param>
        /// <returns>字符串完整且两个数字均成功解析时返回 true；否则返回 false。</returns>
        internal static bool TryParseState(
            string serializedState,
            out int value,
            out long deadline)
        {
            value = 0;
            deadline = 0;
            if (string.IsNullOrEmpty(serializedState))
            {
                return false;
            }

            int separatorIndex = serializedState.IndexOf(StateSeparator);
            if (separatorIndex <= 0 ||
                separatorIndex != serializedState.LastIndexOf(StateSeparator) ||
                separatorIndex >= serializedState.Length - 1)
            {
                return false;
            }

            string valueText = serializedState.Substring(0, separatorIndex);
            string deadlineText = serializedState.Substring(separatorIndex + 1);
            int parsedValue;
            long parsedDeadline;
            if (!int.TryParse(
                    valueText,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out parsedValue) ||
                !long.TryParse(
                    deadlineText,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out parsedDeadline))
            {
                return false;
            }

            value = parsedValue;
            deadline = parsedDeadline;
            return true;
        }

        /// <summary>判断当前原始状态在指定 Unix 秒时刻是否仍然有效。</summary>
        /// <param name="deadline">原始记录的 Unix 秒截止时间，零表示永久。</param>
        /// <param name="time">用于判断的 Unix 秒。</param>
        /// <returns>截止时间为零或严格晚于指定时刻时返回 true。</returns>
        internal static bool isValidAt(long deadline, long time)
        {
            return deadline == 0 || deadline > time;
        }

        /// <summary>先持久化完整新状态，再提交内存字段，避免存储失败时暴露未保存的新值。</summary>
        /// <param name="nextDeadline">要保存的 Unix 秒截止时间。</param>
        /// <param name="nextValue">要保存的原始整数值。</param>
        private void PersistAndCommit(long nextDeadline, int nextValue)
        {
            applyState(nextDeadline, nextValue);
            m_onSaved(this);
        }

        /// <summary>从登录恢复时原地更新已有实例，不触发业务写入通知。</summary>
        internal void applyState(long nextDeadline, int nextValue)
        {
            LocalStorage.SetString(storageKey, serialize(nextDeadline, nextValue));
            deadline = nextDeadline;
            value = nextValue;
        }

        internal static string serialize(long deadline, int value) =>
            value.ToString(CultureInfo.InvariantCulture) + StateSeparator + deadline.ToString(CultureInfo.InvariantCulture);
    }
}
