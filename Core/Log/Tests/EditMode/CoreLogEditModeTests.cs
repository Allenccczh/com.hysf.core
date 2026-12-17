using System;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Logging.Tests.EditMode
{
    /// <summary>验证日志配置的序列化合同和统一日志入口的分类过滤行为。</summary>
    public sealed class CoreLogEditModeTests
    {
        /// <summary>保存缺少配置时统一入口输出的固定诊断消息。</summary>
        private const string MissingConfigurationMessage =
            "[CoreLog] LogConfig is not configured; using default log settings (all categories enabled).";

        /// <summary>保存测试覆盖的全部合法日志分类。</summary>
        private static readonly LogCategory[] AllCategories =
        {
            LogCategory.Stage,
            LogCategory.Login,
            LogCategory.Sdk,
            LogCategory.Resource,
            LogCategory.Pool,
            LogCategory.Load,
            LogCategory.Command,
            LogCategory.UI,
            LogCategory.Platform,
            LogCategory.Audio,
            LogCategory.Net,
            LogCategory.Config,
            LogCategory.Record,
            LogCategory.Save
        };

        /// <summary>保存当前测试创建并注入统一日志入口的临时配置。</summary>
        private LogConfig config;

        /// <summary>为每个测试创建采用字段默认值的独立日志配置并注入统一入口。</summary>
        [SetUp]
        public void SetUp()
        {
            config = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(config);
        }

        /// <summary>清除统一入口配置并销毁当前测试创建的临时对象。</summary>
        [TearDown]
        public void TearDown()
        {
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(config);
        }

        /// <summary>验证配置类型提供固定创建菜单，全部 Inspector 开关均可序列化并具有中文提示。</summary>
        [Test]
        public void ConfigMetadata_ExposesCreateMenuAndChineseTooltips()
        {
            CreateAssetMenuAttribute menu =
                typeof(LogConfig).GetCustomAttribute<CreateAssetMenuAttribute>();
            Assert.That(menu, Is.Not.Null);
            Assert.That(menu.fileName, Is.EqualTo("LogConfig"));
            Assert.That(menu.menuName, Is.EqualTo("Core/Logging/Log Config"));

            AssertSerializedToggle("stageEnabled");
            AssertSerializedToggle("loginEnabled");
            AssertSerializedToggle("sdkEnabled");
            AssertSerializedToggle("resourceEnabled");
            AssertSerializedToggle("poolEnabled");
            AssertSerializedToggle("loadEnabled");
            AssertSerializedToggle("commandEnabled");
            AssertSerializedToggle("uiEnabled");
            AssertSerializedToggle("platformEnabled");
            AssertSerializedToggle("audioEnabled");
            AssertSerializedToggle("netEnabled");
            AssertSerializedToggle("configEnabled");
            AssertSerializedToggle("recordEnabled");
            AssertSerializedToggle("saveEnabled");
            AssertSerializedToggle("customTagEnabled");
            AssertSerializedToggle("alwaysLogErrors");
        }

        /// <summary>验证新建配置默认开启低频功能分类，包括通用 Core UI 日志。</summary>
        /// <param name="category">本次验证的功能日志分类。</param>
        [TestCase(LogCategory.Stage)]
        [TestCase(LogCategory.Login)]
        [TestCase(LogCategory.Sdk)]
        [TestCase(LogCategory.UI)]
        [TestCase(LogCategory.Platform)]
        [TestCase(LogCategory.Audio)]
        [TestCase(LogCategory.Net)]
        [TestCase(LogCategory.Config)]
        [TestCase(LogCategory.Record)]
        [TestCase(LogCategory.Save)]
        public void ConfigDefaults_EnableLowFrequencyCategories(LogCategory category)
        {
            Assert.That(config.IsEnabled(category), Is.True);
            Assert.That(CoreLog.IsEnabled(category), Is.True);
        }

        /// <summary>验证新建配置默认关闭资源、对象池、加载和命令诊断日志。</summary>
        /// <param name="category">本次验证的诊断型日志分类。</param>
        [TestCase(LogCategory.Resource)]
        [TestCase(LogCategory.Pool)]
        [TestCase(LogCategory.Load)]
        [TestCase(LogCategory.Command)]
        public void ConfigDefaults_DisableDiagnosticCategories(LogCategory category)
        {
            Assert.That(config.IsEnabled(category), Is.False);
            Assert.That(CoreLog.IsEnabled(category), Is.False);
        }

        /// <summary>验证追加 Record 和 Save 分类并保留已有分类的序列化整数值。</summary>
        [Test]
        public void categoryValuesPreserveExistingNumbers()
        {
            Assert.That(AllCategories, Has.Length.EqualTo(14));
            Assert.That(Enum.GetValues(typeof(LogCategory)), Has.Length.EqualTo(14));
            Assert.That((int)LogCategory.Stage, Is.EqualTo(0));
            Assert.That(Enum.IsDefined(typeof(LogCategory), 1), Is.False);
            Assert.That((int)LogCategory.Login, Is.EqualTo(2));
            Assert.That((int)LogCategory.Sdk, Is.EqualTo(3));
            Assert.That((int)LogCategory.Resource, Is.EqualTo(4));
            Assert.That((int)LogCategory.Pool, Is.EqualTo(5));
            Assert.That((int)LogCategory.Load, Is.EqualTo(6));
            Assert.That((int)LogCategory.Command, Is.EqualTo(7));
            Assert.That((int)LogCategory.UI, Is.EqualTo(8));
            Assert.That((int)LogCategory.Platform, Is.EqualTo(9));
            Assert.That((int)LogCategory.Audio, Is.EqualTo(10));
            Assert.That((int)LogCategory.Net, Is.EqualTo(11));
            Assert.That((int)LogCategory.Config, Is.EqualTo(12));
            Assert.That((int)LogCategory.Record, Is.EqualTo(13));
            Assert.That((int)LogCategory.Save, Is.EqualTo(14));
        }

        /// <summary>验证每个序列化开关只控制与其对应的功能分类。</summary>
        /// <param name="category">要关闭的功能日志分类。</param>
        [TestCase(LogCategory.Stage)]
        [TestCase(LogCategory.Login)]
        [TestCase(LogCategory.Sdk)]
        [TestCase(LogCategory.Resource)]
        [TestCase(LogCategory.Pool)]
        [TestCase(LogCategory.Load)]
        [TestCase(LogCategory.Command)]
        [TestCase(LogCategory.UI)]
        [TestCase(LogCategory.Platform)]
        [TestCase(LogCategory.Audio)]
        [TestCase(LogCategory.Net)]
        [TestCase(LogCategory.Config)]
        [TestCase(LogCategory.Record)]
        [TestCase(LogCategory.Save)]
        public void ConfigToggle_DisablesOnlyMappedCategory(LogCategory category)
        {
            foreach (LogCategory candidate in AllCategories)
            {
                config.SetEnabled(candidate, true);
                Assert.That(CoreLog.IsEnabled(candidate), Is.True, candidate.ToString());
            }

            config.SetEnabled(category, false);

            for (int index = 0; index < AllCategories.Length; index++)
            {
                LogCategory candidate = AllCategories[index];
                bool expected = candidate != category;
                Assert.That(
                    CoreLog.IsEnabled(candidate),
                    Is.EqualTo(expected),
                    candidate.ToString());
            }
        }

        /// <summary>验证开启分类的普通、警告、错误和异常接口保留对应 Unity 日志类型。</summary>
        [Test]
        public void EnabledCategory_EmitsExpectedUnityLogTypes()
        {
            LogAssert.Expect(LogType.Log, "core-log");
            CoreLog.Log(LogCategory.Stage, "core-log");

            LogAssert.Expect(LogType.Warning, "core-warning");
            CoreLog.Warning(LogCategory.Stage, "core-warning");

            LogAssert.Expect(LogType.Error, "core-error");
            CoreLog.Error(LogCategory.Stage, "core-error");

            LogAssert.Expect(
                LogType.Exception,
                new Regex("InvalidOperationException: core-exception"));
            CoreLog.Error(
                LogCategory.Stage,
                new InvalidOperationException("core-exception"));

            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证分类关闭时，错误保护决定是否保留错误和异常。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void DisabledCategory_RespectsErrorSafeguard(bool alwaysLogErrors)
        {
            Assert.That(config.AlwaysLogErrors, Is.True);
            config.SetAlwaysLogErrors(alwaysLogErrors);
            config.SetEnabled(LogCategory.Stage, false);
            Assert.That(CoreLog.IsErrorEnabled(LogCategory.Stage), Is.EqualTo(alwaysLogErrors));
            if (alwaysLogErrors)
            {
                LogAssert.Expect(LogType.Error, "disabled-category-error");
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: disabled-category-exception"));
            }

            CoreLog.Log(LogCategory.Stage, "suppressed-log");
            CoreLog.Warning(LogCategory.Stage, "suppressed-warning");
            CoreLog.Error(LogCategory.Stage, "disabled-category-error");
            CoreLog.Error(
                LogCategory.Stage,
                new InvalidOperationException("disabled-category-exception"));

            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证未注入配置时所有分类保持开启，且缺少配置只报告一次。</summary>
        [Test]
        public void MissingConfig_FailsOpenAndReportsOnce()
        {
            CoreLog.Configure(null);

            LogAssert.Expect(LogType.Warning, MissingConfigurationMessage);
            Assert.That(CoreLog.IsTagEnabled("QuickStart"), Is.True);
            Assert.That(CoreLog.IsTagErrorEnabled("QuickStart"), Is.True);
            LogAssert.Expect(LogType.Log, "[QuickStart] first-without-config");
            CoreLog.Log("QuickStart", "first-without-config");

            LogAssert.Expect(LogType.Warning, "second-without-config");
            CoreLog.Warning(LogCategory.Sdk, "second-without-config");

            Assert.That(CoreLog.IsEnabled(LogCategory.Platform), Is.True);
            Assert.That(CoreLog.IsEnabled(LogCategory.Resource), Is.True);
            Assert.That(CoreLog.IsEnabled(LogCategory.Pool), Is.True);
            Assert.That(CoreLog.IsEnabled(LogCategory.Load), Is.True);
            Assert.That(CoreLog.IsEnabled(LogCategory.Command), Is.True);
            Assert.That(CoreLog.IsEnabled(LogCategory.UI), Is.True);
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证日志重置晚于旧资源子系统清理，重置后仍会对真正缺少配置的日志报告诊断。</summary>
        [Test]
        public void SessionReset_AfterSubsystemCleanupStillDiagnosesMissingConfiguration()
        {
            MethodInfo reset = typeof(CoreLog).GetMethod("ResetSessionState",
                BindingFlags.Static | BindingFlags.NonPublic);
            MethodInfo resourceReset = typeof(Core.Resources.ResourceManager).GetMethod("ResetSessionState",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(reset.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>().loadType,
                Is.EqualTo(RuntimeInitializeLoadType.BeforeSceneLoad));
            Assert.That(resourceReset.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>().loadType,
                Is.EqualTo(RuntimeInitializeLoadType.SubsystemRegistration));
            Assert.That(CoreLog.IsEnabled(LogCategory.Resource), Is.False);

            reset.Invoke(null, null);

            Assert.That(CoreLog.IsEnabled(LogCategory.Resource), Is.True);
            LogAssert.Expect(LogType.Warning, MissingConfigurationMessage);
            LogAssert.Expect(LogType.Log, "unconfigured-after-session-reset");
            CoreLog.Log(LogCategory.Resource, "unconfigured-after-session-reset");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void RuntimeDefault_RejectsUndefinedCategory()
        {
            var undefined = (LogCategory)1;
            Assert.That(config.IsEnabled(undefined), Is.False);
            Assert.Throws<ArgumentOutOfRangeException>(() => config.SetEnabled(undefined, true));
        }

        [Test]
        public void CustomTag_FormatsMessagesAndPreservesExceptionType()
        {
            Assert.That(config.CustomTagEnabled, Is.True);
            Assert.That(CoreLog.IsTagEnabled("Feature"), Is.True);
            LogAssert.Expect(LogType.Log, "[Feature] 42");
            CoreLog.Log("Feature", 42, config);
            LogAssert.Expect(LogType.Warning, "[Feature]");
            CoreLog.Warning("Feature", null);
            LogAssert.Expect(LogType.Error, "[Feature] error");
            CoreLog.Error("Feature", "error");
            LogAssert.Expect(LogType.Error, "[Feature]");
            CoreLog.Error("Feature", (object)null);
            LogAssert.Expect(LogType.Error, "[Feature]");
            CoreLog.Error("Feature", (Exception)null);
            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: tagged exception"));
            CoreLog.Error("Feature", new InvalidOperationException("tagged exception"), config);
            LogAssert.NoUnexpectedReceived();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DisabledCustomTag_RespectsErrorSafeguard(bool alwaysLogErrors)
        {
            config.SetCustomTagEnabled(false);
            config.SetAlwaysLogErrors(alwaysLogErrors);
            Assert.That(config.CustomTagEnabled, Is.False);
            Assert.That(CoreLog.IsTagEnabled("Feature"), Is.False);
            Assert.That(CoreLog.IsTagErrorEnabled("Feature"), Is.EqualTo(alwaysLogErrors));

            CoreLog.Log("Feature", "suppressed-log");
            CoreLog.Warning("Feature", "suppressed-warning");
            if (alwaysLogErrors)
            {
                LogAssert.Expect(LogType.Error, "[Feature] error");
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: tagged exception"));
            }

            CoreLog.Error("Feature", "error");
            CoreLog.Error("Feature", new InvalidOperationException("tagged exception"));
            LogAssert.NoUnexpectedReceived();
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \t")]
        public void InvalidTag_ThrowsArgumentException(string tag)
        {
            Assert.Throws<ArgumentException>(() => CoreLog.IsTagEnabled(tag));
            Assert.Throws<ArgumentException>(() => CoreLog.IsTagErrorEnabled(tag));
            Assert.Throws<ArgumentException>(() => CoreLog.Log(tag, "log"));
            Assert.Throws<ArgumentException>(() => CoreLog.Warning(tag, "warning"));
            Assert.Throws<ArgumentException>(() => CoreLog.Error(tag, "error"));
            Assert.Throws<ArgumentException>(() => CoreLog.Error(tag, new InvalidOperationException()));
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证指定字段是带非空中文 Tooltip 的私有序列化布尔开关。</summary>
        /// <param name="fieldName">要验证的 LogConfig 私有字段名。</param>
        private static void AssertSerializedToggle(string fieldName)
        {
            FieldInfo field = GetConfigField(fieldName);
            Assert.That(field.FieldType, Is.EqualTo(typeof(bool)), fieldName);
            Assert.That(
                field.GetCustomAttribute<SerializeField>(),
                Is.Not.Null,
                fieldName);

            TooltipAttribute tooltip = field.GetCustomAttribute<TooltipAttribute>();
            Assert.That(tooltip, Is.Not.Null, fieldName);
            Assert.That(tooltip.tooltip, Does.Match("[\\u4e00-\\u9fff]"), fieldName);
        }

        /// <summary>查找 LogConfig 中的指定私有实例字段。</summary>
        /// <param name="fieldName">要查找的私有字段名。</param>
        /// <returns>匹配的字段；字段不存在时由测试断言失败。</returns>
        private static FieldInfo GetConfigField(string fieldName)
        {
            FieldInfo field = typeof(LogConfig).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, fieldName);
            return field;
        }
    }
}
