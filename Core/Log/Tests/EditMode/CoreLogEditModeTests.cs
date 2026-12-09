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
            "[CoreLog] LogConfig is not configured; all log categories are enabled.";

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
            LogCategory.Platform
        };

        /// <summary>保存当前测试创建并注入统一日志入口的临时配置。</summary>
        private LogConfig config;

        /// <summary>为每个测试创建采用字段默认值的独立日志配置并注入统一入口。</summary>
        [SetUp]
        public void SetUp()
        {
            config = ScriptableObject.CreateInstance<LogConfig>();
            CoreLog.Configure(config);
        }

        /// <summary>清除统一入口配置并销毁当前测试创建的临时对象。</summary>
        [TearDown]
        public void TearDown()
        {
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(config);
        }

        /// <summary>验证配置类型提供固定创建菜单，九个 Inspector 开关均可序列化并具有中文提示。</summary>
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
        }

        /// <summary>验证新建配置默认开启低频功能分类，包括通用 Core UI 日志。</summary>
        /// <param name="category">本次验证的功能日志分类。</param>
        [TestCase(LogCategory.Stage)]
        [TestCase(LogCategory.Login)]
        [TestCase(LogCategory.Sdk)]
        [TestCase(LogCategory.UI)]
        [TestCase(LogCategory.Platform)]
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

        /// <summary>验证追加 Platform 分类并保留其他分类的序列化整数值。</summary>
        [Test]
        public void CategoryValues_AppendPlatformWithoutRenumberingExistingCategories()
        {
            Assert.That(AllCategories, Has.Length.EqualTo(9));
            Assert.That(Enum.GetValues(typeof(LogCategory)), Has.Length.EqualTo(9));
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
        }

        /// <summary>验证每个序列化开关只控制与其对应的功能分类。</summary>
        /// <param name="category">要关闭的功能日志分类。</param>
        /// <param name="fieldName">与分类对应的私有序列化字段名。</param>
        [TestCase(LogCategory.Stage, "stageEnabled")]
        [TestCase(LogCategory.Login, "loginEnabled")]
        [TestCase(LogCategory.Sdk, "sdkEnabled")]
        [TestCase(LogCategory.Resource, "resourceEnabled")]
        [TestCase(LogCategory.Pool, "poolEnabled")]
        [TestCase(LogCategory.Load, "loadEnabled")]
        [TestCase(LogCategory.Command, "commandEnabled")]
        [TestCase(LogCategory.UI, "uiEnabled")]
        [TestCase(LogCategory.Platform, "platformEnabled")]
        public void ConfigToggle_DisablesOnlyMappedCategory(
            LogCategory category,
            string fieldName)
        {
            EnableEveryCategory();
            SetToggle(fieldName, false);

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

        /// <summary>验证关闭分类会同时屏蔽普通、警告、错误和异常日志。</summary>
        [Test]
        public void DisabledCategory_SuppressesEveryLogType()
        {
            SetToggle("stageEnabled", false);

            CoreLog.Log(LogCategory.Stage, "suppressed-log");
            CoreLog.Warning(LogCategory.Stage, "suppressed-warning");
            CoreLog.Error(LogCategory.Stage, "suppressed-error");
            CoreLog.Error(
                LogCategory.Stage,
                new InvalidOperationException("suppressed-exception"));

            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>验证未注入配置时所有分类保持开启，且缺少配置只报告一次。</summary>
        [Test]
        public void MissingConfig_FailsOpenAndReportsOnce()
        {
            CoreLog.Configure(null);

            LogAssert.Expect(LogType.Error, MissingConfigurationMessage);
            LogAssert.Expect(LogType.Log, "first-without-config");
            CoreLog.Log(LogCategory.Login, "first-without-config");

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
            LogAssert.Expect(LogType.Error, MissingConfigurationMessage);
            LogAssert.Expect(LogType.Log, "unconfigured-after-session-reset");
            CoreLog.Log(LogCategory.Resource, "unconfigured-after-session-reset");
            LogAssert.NoUnexpectedReceived();
        }

        /// <summary>把当前配置的全部合法分类设置为开启，供开关隔离测试建立统一基线。</summary>
        private void EnableEveryCategory()
        {
            SetToggle("stageEnabled", true);
            SetToggle("loginEnabled", true);
            SetToggle("sdkEnabled", true);
            SetToggle("resourceEnabled", true);
            SetToggle("poolEnabled", true);
            SetToggle("loadEnabled", true);
            SetToggle("commandEnabled", true);
            SetToggle("uiEnabled", true);
            SetToggle("platformEnabled", true);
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

        /// <summary>设置当前临时配置中的指定功能开关。</summary>
        /// <param name="fieldName">要设置的 LogConfig 私有字段名。</param>
        /// <param name="enabled">要写入的启用状态。</param>
        private void SetToggle(string fieldName, bool enabled)
        {
            GetConfigField(fieldName).SetValue(config, enabled);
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
