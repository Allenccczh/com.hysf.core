using System;
using NUnit.Framework;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证 TimeAssit 的 Unix 秒单位及本地日、周、月重置边界。</summary>
    public sealed class TimeAssitEditModeTests
    {
        /// <summary>验证当前时间位于调用前后的系统 Unix 秒之间。</summary>
        [Test]
        public void GetCurrentTime_ReturnsCurrentUnixSeconds()
        {
            long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long current = TimeAssit.GetCurrentTime();
            long after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            Assert.That(current, Is.InRange(before, after));
        }

        /// <summary>验证每日重置采用本地日历，且候选时间不晚于起点时推进到下一日。</summary>
        [Test]
        public void GetNextResetTime_UsesStrictlyFutureLocalBoundary()
        {
            long morning = CreateLocalUnixTime(2026, 5, 13, 10, 30, 0);
            long earlyMorning = CreateLocalUnixTime(2026, 5, 13, 3, 0, 0);
            long expectedMidnight = CreateLocalUnixTime(2026, 5, 14, 0, 0, 0);
            long expectedSameDayFive = CreateLocalUnixTime(2026, 5, 13, 5, 0, 0);

            Assert.That(
                TimeAssit.GetNextResetTime(morning, 24),
                Is.EqualTo(expectedMidnight));
            Assert.That(
                TimeAssit.GetNextResetTime(morning, 0),
                Is.EqualTo(expectedMidnight));
            Assert.That(
                TimeAssit.GetNextResetTime(earlyMorning, 5),
                Is.EqualTo(expectedSameDayFive));
        }

        /// <summary>验证无效的每日重置小时会被明确拒绝。</summary>
        [Test]
        public void GetNextResetTime_InvalidHourThrowsArgumentOutOfRangeException()
        {
            long current = TimeAssit.GetCurrentTime();

            Assert.Throws<ArgumentOutOfRangeException>(
                () => TimeAssit.GetNextResetTime(current, -1));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => TimeAssit.GetNextResetTime(current, 25));
        }

        /// <summary>验证每周截止时间是严格晚于起点的下一个本地周一零点。</summary>
        [Test]
        public void GetNextWeekStartTime_ReturnsNextLocalMondayMidnight()
        {
            long wednesday = CreateLocalUnixTime(2026, 5, 13, 12, 0, 0);
            long mondayMidnight = CreateLocalUnixTime(2026, 5, 18, 0, 0, 0);
            long exactMonday = CreateLocalUnixTime(2026, 5, 18, 0, 0, 0);
            long followingMonday = CreateLocalUnixTime(2026, 5, 25, 0, 0, 0);

            Assert.That(
                TimeAssit.GetNextWeekStartTime(wednesday),
                Is.EqualTo(mondayMidnight));
            Assert.That(
                TimeAssit.GetNextWeekStartTime(exactMonday),
                Is.EqualTo(followingMonday));
        }

        /// <summary>验证每月截止时间是严格晚于起点的下一个本地月份首日零点。</summary>
        [Test]
        public void GetNextMonthStartTime_ReturnsNextLocalMonthMidnight()
        {
            long middleOfMay = CreateLocalUnixTime(2026, 5, 15, 12, 0, 0);
            long juneStart = CreateLocalUnixTime(2026, 6, 1, 0, 0, 0);
            long exactJuneStart = CreateLocalUnixTime(2026, 6, 1, 0, 0, 0);
            long julyStart = CreateLocalUnixTime(2026, 7, 1, 0, 0, 0);

            Assert.That(
                TimeAssit.GetNextMonthStartTime(middleOfMay),
                Is.EqualTo(juneStart));
            Assert.That(
                TimeAssit.GetNextMonthStartTime(exactJuneStart),
                Is.EqualTo(julyStart));
        }

        /// <summary>使用设备本地时区把确定的日历时间转换为测试使用的 Unix 秒。</summary>
        /// <param name="year">本地年份。</param>
        /// <param name="month">本地月份，范围为 1 至 12。</param>
        /// <param name="day">本地月份中的日期。</param>
        /// <param name="hour">本地小时，范围为 0 至 23。</param>
        /// <param name="minute">本地分钟，范围为 0 至 59。</param>
        /// <param name="second">本地秒，范围为 0 至 59。</param>
        /// <returns>指定本地日历时间对应的 Unix 秒。</returns>
        private static long CreateLocalUnixTime(
            int year,
            int month,
            int day,
            int hour,
            int minute,
            int second)
        {
            DateTime localTime = new DateTime(
                year,
                month,
                day,
                hour,
                minute,
                second,
                DateTimeKind.Unspecified);
            TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(localTime);
            return new DateTimeOffset(localTime, offset).ToUnixTimeSeconds();
        }
    }
}
