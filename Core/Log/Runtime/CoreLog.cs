using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Core.Logging
{
    /// <summary>为项目代码提供按功能分类控制的统一 Unity 日志输出入口。</summary>
    public static class CoreLog
    {
        /// <summary>缺少配置时首次实际输出前报告的固定诊断消息。</summary>
        private const string MissingConfigurationMessage =
            "[CoreLog] LogConfig is not configured; using default log settings (all categories enabled).";

        /// <summary>保存当前注入的日志配置；为空时按全部分类开启处理。</summary>
        private static LogConfig configuration;

        /// <summary>记录当前运行会话是否已经报告过缺少日志配置。</summary>
        private static bool missingConfigurationReported;

        /// <summary>注入或清除统一日志入口使用的配置。</summary>
        /// <param name="config">要使用的日志配置；允许为 null，表示恢复未配置且全部分类开启的状态。</param>
        public static void Configure(LogConfig config)
        {
            configuration = config;
            missingConfigurationReported = false;
        }

        /// <summary>判断指定功能分类当前是否允许输出日志。</summary>
        /// <param name="category">要查询的功能日志分类。</param>
        /// <returns>已注入配置时返回对应开关状态；未配置时返回 true。</returns>
        public static bool IsEnabled(LogCategory category)
        {
            return configuration == null || configuration.IsEnabled(category);
        }

        /// <summary>在指定功能分类开启时输出普通日志。</summary>
        /// <param name="category">日志所属的功能分类。</param>
        /// <param name="message">要输出的消息对象；允许为 null，并遵循 Unity 的消息格式化行为。</param>
        /// <param name="context">关联的 Unity 对象；允许为 null。</param>
        public static void Log(
            LogCategory category,
            object message,
            Object context = null)
        {
            if (!ShouldWrite(category))
            {
                return;
            }

            Debug.Log(message, context);
        }

        /// <summary>在指定功能分类开启时输出警告日志。</summary>
        /// <param name="category">日志所属的功能分类。</param>
        /// <param name="message">要输出的消息对象；允许为 null，并遵循 Unity 的消息格式化行为。</param>
        /// <param name="context">关联的 Unity 对象；允许为 null。</param>
        public static void Warning(
            LogCategory category,
            object message,
            Object context = null)
        {
            if (!ShouldWrite(category))
            {
                return;
            }

            Debug.LogWarning(message, context);
        }

        /// <summary>在错误保护或指定功能分类开启时输出错误日志。</summary>
        /// <param name="category">日志所属的功能分类。</param>
        /// <param name="message">要输出的消息对象；允许为 null，并遵循 Unity 的消息格式化行为。</param>
        /// <param name="context">关联的 Unity 对象；允许为 null。</param>
        public static void Error(
            LogCategory category,
            object message,
            Object context = null)
        {
            if (!ShouldWriteError(category))
            {
                return;
            }

            Debug.LogError(message, context);
        }

        /// <summary>在错误保护或指定功能分类开启时输出异常并保留 Unity 的异常日志语义。</summary>
        /// <param name="category">日志所属的功能分类。</param>
        /// <param name="exception">要输出的异常；允许为 null，此时按普通空错误消息输出。</param>
        /// <param name="context">关联的 Unity 对象；允许为 null。</param>
        public static void Error(
            LogCategory category,
            Exception exception,
            Object context = null)
        {
            if (!ShouldWriteError(category))
            {
                return;
            }

            if (exception == null)
            {
                Debug.LogError(null, context);
                return;
            }

            Debug.LogException(exception, context);
        }

        /// <summary>判断指定功能分类当前是否允许输出错误和异常。</summary>
        public static bool IsErrorEnabled(LogCategory category) =>
            configuration == null || configuration.AlwaysLogErrors || configuration.IsEnabled(category);

        /// <summary>判断当前是否允许输出指定自定义标签的日志。</summary>
        public static bool IsTagEnabled(string tag)
        {
            ValidateTag(tag);
            return configuration == null || configuration.CustomTagEnabled;
        }

        /// <summary>判断当前是否允许输出指定自定义标签的错误和异常。</summary>
        public static bool IsTagErrorEnabled(string tag)
        {
            ValidateTag(tag);
            return configuration == null || configuration.AlwaysLogErrors || configuration.CustomTagEnabled;
        }

        /// <summary>在自定义标签开关开启时输出普通日志。</summary>
        public static void Log(string tag, object message, Object context = null)
        {
            if (ShouldWriteTag(tag))
            {
                Debug.Log(FormatTaggedMessage(tag, message), context);
            }
        }

        /// <summary>在自定义标签开关开启时输出警告。</summary>
        public static void Warning(string tag, object message, Object context = null)
        {
            if (ShouldWriteTag(tag))
            {
                Debug.LogWarning(FormatTaggedMessage(tag, message), context);
            }
        }

        /// <summary>在错误保护或自定义标签开关开启时输出错误。</summary>
        public static void Error(string tag, object message, Object context = null)
        {
            if (ShouldWriteTag(tag, isError: true))
            {
                Debug.LogError(FormatTaggedMessage(tag, message), context);
            }
        }

        /// <summary>在错误保护或自定义标签开关开启时输出异常并保留 Unity 异常语义。</summary>
        public static void Error(string tag, Exception exception, Object context = null)
        {
            if (!ShouldWriteTag(tag, isError: true))
            {
                return;
            }

            if (exception == null)
            {
                Debug.LogError($"[{tag}]", context);
                return;
            }

            Debug.LogException(exception, context);
        }

        /// <summary>在旧会话的子系统清理完成后、场景 Awake 前重置日志状态，使旧资源清理仍能使用上一局配置。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void ResetSessionState()
        {
            configuration = null;
            missingConfigurationReported = false;
        }

        /// <summary>报告缺少配置并判断指定分类是否允许本次实际输出。</summary>
        /// <param name="category">本次日志所属的功能分类。</param>
        /// <returns>本次日志应继续输出时为 true；否则为 false。</returns>
        private static bool ShouldWrite(LogCategory category)
        {
            ReportMissingConfigurationOnce();
            return IsEnabled(category);
        }

        private static bool ShouldWriteError(LogCategory category)
        {
            ReportMissingConfigurationOnce();
            return IsErrorEnabled(category);
        }

        private static bool ShouldWriteTag(string tag, bool isError = false)
        {
            bool enabled = isError ? IsTagErrorEnabled(tag) : IsTagEnabled(tag);
            ReportMissingConfigurationOnce();
            return enabled;
        }

        private static void ValidateTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag))
            {
                throw new ArgumentException("Log tag must not be null, empty or whitespace.", nameof(tag));
            }
        }

        private static string FormatTaggedMessage(string tag, object message) =>
            message == null ? $"[{tag}]" : $"[{tag}] {message}";

        /// <summary>在未注入配置时直接通过 Unity 报告一次诊断，避免配置错误被统一入口自身屏蔽。</summary>
        private static void ReportMissingConfigurationOnce()
        {
            if (configuration != null || missingConfigurationReported)
            {
                return;
            }

            missingConfigurationReported = true;
            Debug.LogWarning(MissingConfigurationMessage);
        }
    }
}
