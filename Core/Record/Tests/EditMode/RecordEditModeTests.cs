using System;
using System.Collections.Generic;
using System.Reflection;
using Core.Common;
using Core.Common.Storage;
using NUnit.Framework;

namespace Core.Records.Tests.EditMode
{
    /// <summary>验证 Record 的身份、有效期、本地持久化和异常输入合同。</summary>
    public sealed class RecordEditModeTests
    {
        /// <summary>保存当前测试创建的内部 LocalStorage 键，供用例结束后精确清理。</summary>
        private readonly List<string> createdStorageKeys = new List<string>();
        private string m_previousIndex;

        /// <summary>在每个测试前清理 RecordControl 的会话内单例状态。</summary>
        [SetUp]
        public void SetUp()
        {
            RecordControl.ResetForTesting();
            m_previousIndex = LocalStorage.GetString(RecordControl.INDEX_KEY);
            LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            createdStorageKeys.Clear();
        }

        /// <summary>在每个测试后清理会话缓存及该用例创建的全部本地记录。</summary>
        [TearDown]
        public void TearDown()
        {
            RecordControl.ResetForTesting();
            for (int index = 0; index < createdStorageKeys.Count; index++)
            {
                LocalStorage.DeleteKey(createdStorageKeys[index]);
            }

            createdStorageKeys.Clear();
            if (m_previousIndex == null) LocalStorage.DeleteKey(RecordControl.INDEX_KEY);
            else LocalStorage.SetString(RecordControl.INDEX_KEY, m_previousIndex);
        }

        /// <summary>验证相同键组合复用同一对象，而不同 customKey 与不同大小写保持隔离。</summary>
        [Test]
        public void GetRecord_ReusesIdentityAndIsolatesCustomKeysAndCasing()
        {
            string key = CreateKey("identity");
            Record first = GetTrackedRecord(key, "variant-a");
            Record same = GetTrackedRecord(key, "variant-a");
            Record otherCustom = GetTrackedRecord(key, "variant-b");
            Record otherCase = GetTrackedRecord(key.ToUpperInvariant(), "variant-a");
            string defaultCustomKey = CreateKey("default-custom");
            Record defaultCustom = GetTrackedRecord(defaultCustomKey);
            Record explicitEmptyCustom = GetTrackedRecord(defaultCustomKey, string.Empty);

            Assert.That(same, Is.SameAs(first));
            Assert.That(otherCustom, Is.Not.SameAs(first));
            Assert.That(otherCase, Is.Not.SameAs(first));
            Assert.That(explicitEmptyCustom, Is.SameAs(defaultCustom));
            Assert.That(first.Key, Is.EqualTo(key));
            Assert.That(first.CustomKey, Is.EqualTo("variant-a"));
        }

        /// <summary>验证业务层不能绕过 RecordControl 直接构造控制器或 Record。</summary>
        [Test]
        public void ProductionTypes_HaveNoPublicConstructors()
        {
            Type[] productionTypes =
            {
                typeof(RecordControl),
                typeof(Record)
            };

            foreach (Type productionType in productionTypes)
            {
                ConstructorInfo[] constructors = productionType.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public);
                Assert.That(
                    constructors,
                    Is.Empty,
                    productionType.FullName + " must not expose a public constructor.");
            }
        }

        /// <summary>验证普通记录永久累计，并在清理控制器缓存后从 LocalStorage 恢复。</summary>
        [Test]
        public void Increment_NormalRecordAccumulatesAndPersistsAcrossSessionReset()
        {
            string key = CreateKey("normal");
            Record original = GetTrackedRecord(key);
            original.Increment();
            original.Increment(RecordType.Normal, 2);

            Assert.That(original.GetValue(), Is.EqualTo(3));
            Assert.That(original.RawValue, Is.EqualTo(3));
            Assert.That(original.Deadline, Is.Zero);

            RecordControl.ResetForTesting();
            Record restored = GetTrackedRecord(key);

            Assert.That(restored, Is.Not.SameAs(original));
            Assert.That(restored.GetValue(), Is.EqualTo(3));
            Assert.That(restored.Deadline, Is.Zero);
        }

        /// <summary>验证过期读取返回零且无写入副作用，随后累加从零开始建立新周期。</summary>
        [Test]
        public void ExpiredRecord_GetReturnsZeroAndIncrementStartsNewPeriod()
        {
            string key = CreateKey("expired");
            Record record = GetTrackedRecord(key);
            long expiredDeadline = TimeAssit.GetCurrentTime();
            record.Reset(expiredDeadline, 7);
            string storageKey = RecordControl.BuildStorageKey(key, string.Empty);
            string stateBeforeRead = LocalStorage.GetString(storageKey);

            Assert.That(record.GetValue(), Is.Zero);
            Assert.That(record.RawValue, Is.EqualTo(7));
            Assert.That(LocalStorage.GetString(storageKey), Is.EqualTo(stateBeforeRead));

            record.Increment(RecordType.Day, 2);

            Assert.That(record.GetValue(), Is.EqualTo(2));
            Assert.That(record.RawValue, Is.EqualTo(2));
            Assert.That(record.Deadline, Is.GreaterThan(TimeAssit.GetCurrentTime()));
        }

        /// <summary>验证日、周、月累加分别产生未来的本地日历周期截止时间。</summary>
        [Test]
        public void Increment_PeriodicTypesAssignExpectedFutureBoundaries()
        {
            Record daily = GetTrackedRecord(CreateKey("day"));
            Record weekly = GetTrackedRecord(CreateKey("week"));
            Record monthly = GetTrackedRecord(CreateKey("month"));

            daily.Increment(RecordType.Day);
            weekly.Increment(RecordType.Week);
            monthly.Increment(RecordType.Month);

            AssertLocalBoundary(daily.Deadline, null, null);
            AssertLocalBoundary(weekly.Deadline, DayOfWeek.Monday, null);
            AssertLocalBoundary(monthly.Deadline, null, 1);
        }

        /// <summary>验证 Reset 保存任意值与截止时间，并在截止时间到达后隐藏原始值。</summary>
        [Test]
        public void Reset_PersistsValueAndUsesDeadlineForVisibility()
        {
            string key = CreateKey("reset");
            Record record = GetTrackedRecord(key, "custom");
            long futureDeadline = TimeAssit.GetCurrentTime() + 60;
            record.Reset(futureDeadline, -4);

            Assert.That(record.GetValue(), Is.EqualTo(-4));

            RecordControl.ResetForTesting();
            Record restored = GetTrackedRecord(key, "custom");
            Assert.That(restored.GetValue(), Is.EqualTo(-4));
            Assert.That(restored.Deadline, Is.EqualTo(futureDeadline));

            restored.Reset(TimeAssit.GetCurrentTime(), -4);
            Assert.That(restored.GetValue(), Is.Zero);
        }

        [Test]
        public void previewReadsStoredValueWithoutRegisteringKeys()
        {
            string key = CreateKey("preview");
            var control = RecordControl.Instance;
            Assert.IsNull(control.getLocalValue(key));
            string storageKey = TrackStorageKey(key, "a");
            LocalStorage.SetString(storageKey, "-6|0");
            Assert.AreEqual(-6, control.getLocalValue(key, "a"));
            Assert.IsNull(control.getLocalValue(key, "b"));
            LocalStorage.SetString(storageKey, "7|1");
            Assert.AreEqual(0, control.getLocalValue(key, "a"));
            LocalStorage.SetString(storageKey, "broken");
            Assert.IsNull(control.getLocalValue(key, "a"));
            Assert.IsFalse(LocalStorage.HasKey(RecordControl.INDEX_KEY));
        }

        /// <summary>验证损坏的持久化内容按默认记录恢复，下一次写入能够修复该条目。</summary>
        [Test]
        public void GetRecord_CorruptStorageFallsBackAndNextWriteRepairsState()
        {
            string key = CreateKey("corrupt");
            string storageKey = TrackStorageKey(key, string.Empty);
            LocalStorage.SetString(storageKey, "invalid-state");

            Record record = RecordControl.Instance.GetRecord(key);

            Assert.That(record.GetValue(), Is.Zero);
            Assert.That(record.RawValue, Is.Zero);
            Assert.That(record.Deadline, Is.Zero);

            record.Increment();
            RecordControl.ResetForTesting();
            Record restored = RecordControl.Instance.GetRecord(key);

            Assert.That(restored.GetValue(), Is.EqualTo(1));
        }

        /// <summary>验证主键与自定义键按照公开合同拒绝无效输入。</summary>
        [Test]
        public void GetRecord_InvalidIdentityThrowsArgumentException()
        {
            Assert.Throws<ArgumentNullException>(
                () => RecordControl.Instance.GetRecord(null));
            Assert.Throws<ArgumentException>(
                () => RecordControl.Instance.GetRecord(string.Empty));
            Assert.Throws<ArgumentException>(
                () => RecordControl.Instance.GetRecord(" "));
            Assert.Throws<ArgumentNullException>(
                () => RecordControl.Instance.GetRecord("valid", null));
        }

        /// <summary>验证未知周期与整数溢出均不会修改已经保存的记录状态。</summary>
        [Test]
        public void Increment_InvalidTypeOrOverflowLeavesStateUnchanged()
        {
            string key = CreateKey("invalid-increment");
            Record record = GetTrackedRecord(key);

            Assert.Throws<ArgumentOutOfRangeException>(
                () => record.Increment((RecordType)999));
            Assert.That(record.GetValue(), Is.Zero);

            record.Reset(0, int.MaxValue);
            string storageKey = RecordControl.BuildStorageKey(key, string.Empty);
            string stateBeforeOverflow = LocalStorage.GetString(storageKey);

            Assert.Throws<OverflowException>(() => record.Increment());
            Assert.That(record.GetValue(), Is.EqualTo(int.MaxValue));
            Assert.That(
                LocalStorage.GetString(storageKey),
                Is.EqualTo(stateBeforeOverflow));
        }

        /// <summary>创建一个带唯一片段的测试业务主键。</summary>
        /// <param name="suffix">说明测试用途的非空后缀。</param>
        /// <returns>当前测试运行内唯一的业务主键。</returns>
        private static string CreateKey(string suffix)
        {
            return $"tests.core.record.{Guid.NewGuid():N}.{suffix}";
        }

        /// <summary>登记存储清理键并通过当前 RecordControl 取得对应 Record。</summary>
        /// <param name="key">要取得的测试记录主键。</param>
        /// <param name="customKey">要取得的测试记录自定义键；允许为空字符串。</param>
        /// <returns>指定测试键组合对应的 Record。</returns>
        private Record GetTrackedRecord(string key, string customKey = "")
        {
            TrackStorageKey(key, customKey);
            return RecordControl.Instance.GetRecord(key, customKey);
        }

        /// <summary>登记一个测试记录的内部存储键，确保 TearDown 可以删除它。</summary>
        /// <param name="key">测试记录主键。</param>
        /// <param name="customKey">测试记录自定义键。</param>
        /// <returns>该测试记录对应的内部 LocalStorage 键。</returns>
        private string TrackStorageKey(string key, string customKey)
        {
            string storageKey = RecordControl.BuildStorageKey(key, customKey);
            if (!createdStorageKeys.Contains(storageKey))
            {
                createdStorageKeys.Add(storageKey);
            }

            return storageKey;
        }

        /// <summary>验证截止时间是未来的本地零点，并按需验证星期或月份日期。</summary>
        /// <param name="deadline">要验证的 Unix 秒截止时间。</param>
        /// <param name="expectedDayOfWeek">预期星期；为 null 时不验证星期。</param>
        /// <param name="expectedDayOfMonth">预期月份日期；为 null 时不验证日期。</param>
        private static void AssertLocalBoundary(
            long deadline,
            DayOfWeek? expectedDayOfWeek,
            int? expectedDayOfMonth)
        {
            Assert.That(deadline, Is.GreaterThan(TimeAssit.GetCurrentTime()));
            DateTimeOffset localDeadline = TimeZoneInfo.ConvertTime(
                DateTimeOffset.FromUnixTimeSeconds(deadline),
                TimeZoneInfo.Local);
            Assert.That(localDeadline.Hour, Is.Zero);
            Assert.That(localDeadline.Minute, Is.Zero);
            Assert.That(localDeadline.Second, Is.Zero);
            if (expectedDayOfWeek.HasValue)
            {
                Assert.That(
                    localDeadline.DayOfWeek,
                    Is.EqualTo(expectedDayOfWeek.Value));
            }

            if (expectedDayOfMonth.HasValue)
            {
                Assert.That(
                    localDeadline.Day,
                    Is.EqualTo(expectedDayOfMonth.Value));
            }
        }
    }
}
