using System;

namespace Core.Common
{
    /// <summary>提供基于设备系统时钟和本地时区的 Unix 秒及周期重置时间计算。</summary>
    public static class TimeAssit
    {
        /// <summary>取得设备当前的 Unix 时间。</summary>
        /// <returns>自 Unix 纪元起经过的完整秒数。</returns>
        public static long GetCurrentTime()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        /// <summary>计算指定时刻之后下一次本地每日重置时间。</summary>
        /// <param name="time">作为计算起点的 Unix 秒。</param>
        /// <param name="hour">本地重置小时，范围为 0 至 24；24 表示下一日零点。</param>
        /// <returns>严格晚于指定时刻的下一次本地重置时间，以 Unix 秒表示。</returns>
        /// <exception cref="ArgumentOutOfRangeException">重置小时不在 0 至 24 范围内时抛出。</exception>
        public static long GetNextResetTime(long time, int hour)
        {
            if (hour < 0 || hour > 24)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(hour),
                    hour,
                    "Reset hour must be between 0 and 24.");
            }

            DateTime localTime = GetLocalDateTime(time);
            DateTime nextResetTime = localTime.Date.AddHours(hour);
            if (nextResetTime <= localTime)
            {
                nextResetTime = nextResetTime.AddDays(1d);
            }

            return GetUnixTime(nextResetTime);
        }

        /// <summary>取得当前时刻之后下一个本地周一零点。</summary>
        /// <returns>严格晚于当前时刻的下一个本地周一零点，以 Unix 秒表示。</returns>
        public static long GetNextWeekStartTime()
        {
            return GetNextWeekStartTime(GetCurrentTime());
        }

        /// <summary>取得当前时刻之后下一个本地月份首日零点。</summary>
        /// <returns>严格晚于当前时刻的下一个本地月份首日零点，以 Unix 秒表示。</returns>
        public static long GetNextMonthStartTime()
        {
            return GetNextMonthStartTime(GetCurrentTime());
        }

        /// <summary>计算指定时刻之后下一个本地周一零点。</summary>
        /// <param name="time">作为计算起点的 Unix 秒。</param>
        /// <returns>严格晚于指定时刻的下一个本地周一零点，以 Unix 秒表示。</returns>
        internal static long GetNextWeekStartTime(long time)
        {
            DateTime localTime = GetLocalDateTime(time);
            int daysUntilMonday =
                ((int)DayOfWeek.Monday - (int)localTime.DayOfWeek + 7) % 7;
            if (daysUntilMonday == 0)
            {
                daysUntilMonday = 7;
            }

            return GetUnixTime(localTime.Date.AddDays(daysUntilMonday));
        }

        /// <summary>计算指定时刻之后下一个本地月份首日零点。</summary>
        /// <param name="time">作为计算起点的 Unix 秒。</param>
        /// <returns>严格晚于指定时刻的下一个本地月份首日零点，以 Unix 秒表示。</returns>
        internal static long GetNextMonthStartTime(long time)
        {
            DateTime localTime = GetLocalDateTime(time);
            DateTime nextMonthStart = new DateTime(
                localTime.Year,
                localTime.Month,
                1).AddMonths(1);
            return GetUnixTime(nextMonthStart);
        }

        /// <summary>把 Unix 秒转换为设备本地时区的不带 Kind 日历时间。</summary>
        /// <param name="time">要转换的 Unix 秒。</param>
        /// <returns>设备本地时区对应的日历时间。</returns>
        private static DateTime GetLocalDateTime(long time)
        {
            DateTimeOffset localTime = TimeZoneInfo.ConvertTime(
                DateTimeOffset.FromUnixTimeSeconds(time),
                TimeZoneInfo.Local);
            return DateTime.SpecifyKind(localTime.DateTime, DateTimeKind.Unspecified);
        }

        /// <summary>把设备本地日历时间转换为 Unix 秒，并规范化夏令时跳过或重复的时间。</summary>
        /// <param name="localTime">Kind 必须按未指定处理的设备本地日历时间。</param>
        /// <returns>对应的 Unix 秒；无效本地时间会推进到第一个有效分钟。</returns>
        private static long GetUnixTime(DateTime localTime)
        {
            TimeZoneInfo localTimeZone = TimeZoneInfo.Local;
            DateTime normalizedTime = DateTime.SpecifyKind(
                localTime,
                DateTimeKind.Unspecified);
            while (localTimeZone.IsInvalidTime(normalizedTime))
            {
                normalizedTime = normalizedTime.AddMinutes(1d);
            }

            TimeSpan offset = localTimeZone.GetUtcOffset(normalizedTime);
            if (localTimeZone.IsAmbiguousTime(normalizedTime))
            {
                TimeSpan[] ambiguousOffsets =
                    localTimeZone.GetAmbiguousTimeOffsets(normalizedTime);
                offset = ambiguousOffsets[0];
                for (int index = 1; index < ambiguousOffsets.Length; index++)
                {
                    if (ambiguousOffsets[index] > offset)
                    {
                        offset = ambiguousOffsets[index];
                    }
                }
            }

            return new DateTimeOffset(normalizedTime, offset).ToUnixTimeSeconds();
        }
    }
}
