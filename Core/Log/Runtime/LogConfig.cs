using System;
using UnityEngine;

namespace Core.Logging
{
    /// <summary>保存各功能日志分类的启用状态，供统一日志入口在运行时查询。</summary>
    [CreateAssetMenu(
        fileName = "LogConfig",
        menuName = "Core/Logging/Log Config")]
    public sealed class LogConfig : ScriptableObject
    {
        /// <summary>控制关卡编排、输入和界面相关日志是否允许输出。</summary>
        [Tooltip("是否允许 Stage 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool stageEnabled = true;

        /// <summary>控制登录和账号流程相关日志是否允许输出。</summary>
        [Tooltip("是否允许 Login 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool loginEnabled = true;

        /// <summary>控制外部 SDK 接入和回调相关日志是否允许输出。</summary>
        [Tooltip("是否允许 SDK 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool sdkEnabled = true;

        /// <summary>控制资源加载、释放和引用计数日志是否允许输出。</summary>
        [Tooltip("是否允许资源加载、释放和引用计数输出日志；默认关闭以避免高频输出。")]
        [SerializeField] private bool resourceEnabled;

        /// <summary>控制 GameObject 对象池获取、归还和异常日志是否允许输出。</summary>
        [Tooltip("是否允许对象池获取、归还和异常输出日志；默认关闭以避免高频输出。")]
        [SerializeField] private bool poolEnabled;

        /// <summary>控制加载批次和成功进度变化日志是否允许输出。</summary>
        [Tooltip("是否允许加载批次和成功进度变化输出日志；默认关闭以避免诊断日志干扰。")]
        [SerializeField] private bool loadEnabled;

        /// <summary>控制命令开始和终态生命周期日志是否允许输出。</summary>
        [Tooltip("是否允许命令开始、成功、失败和取消生命周期输出日志；默认关闭以避免诊断日志干扰。")]
        [SerializeField] private bool commandEnabled;

        /// <summary>控制 Core UI 打开、关闭、缓存、栈和生命周期日志是否允许输出。</summary>
        [Tooltip("是否允许 Core UI 打开、关闭、缓存、栈和生命周期输出日志。")]
        [SerializeField] private bool uiEnabled = true;

        /// <summary>控制 Core 平台初始化、登录和广告日志是否允许输出。</summary>
        [Tooltip("是否允许 Core 的平台初始化、登录和广告输出日志。")]
        [SerializeField] private bool platformEnabled = true;

        /// <summary>控制音乐、音效和音频组件相关日志是否允许输出。</summary>
        [Tooltip("是否允许音乐、音效和音频组件输出日志。")]
        [SerializeField] private bool audioEnabled = true;

        /// <summary>控制网络请求和重试日志。</summary>
        [Tooltip("是否允许网络请求和重试输出日志。")]
        [SerializeField] private bool netEnabled = true;

        /// <summary>控制远程配置下载与解析日志。</summary>
        [Tooltip("是否允许远程配置下载与解析输出日志。")]
        [SerializeField] private bool configEnabled = true;

        /// <summary>控制本地记录和业务日志上报的诊断输出。</summary>
        [Tooltip("是否允许本地记录和业务日志上报输出日志。")]
        [SerializeField] private bool recordEnabled = true;

        /// <summary>控制云存档解析、合并与同步日志。</summary>
        [Tooltip("是否允许云存档解析、合并与同步输出日志。")]
        [SerializeField] private bool saveEnabled = true;

        /// <summary>控制自定义标签日志是否允许输出。</summary>
        [Tooltip("是否允许使用自定义标签输出日志。")]
        [SerializeField] private bool customTagEnabled = true;

        /// <summary>控制错误和异常是否始终输出。</summary>
        [Tooltip("是否始终输出错误和异常，即使对应的分类或自定义标签开关已关闭。")]
        [SerializeField] private bool alwaysLogErrors = true;

        /// <summary>获取错误和异常是否始终输出。</summary>
        public bool AlwaysLogErrors => alwaysLogErrors;

        /// <summary>获取自定义标签日志的开关状态。</summary>
        public bool CustomTagEnabled => customTagEnabled;

        /// <summary>创建采用字段默认值的运行时配置，由调用方负责销毁。</summary>
        public static LogConfig CreateRuntimeDefault() => CreateInstance<LogConfig>();

        /// <summary>判断指定功能分类当前是否允许输出日志。</summary>
        /// <param name="category">要查询的功能日志分类；未定义的枚举值视为关闭。</param>
        /// <returns>指定分类已开启时为 true；否则为 false。</returns>
        public bool IsEnabled(LogCategory category)
        {
            switch (category)
            {
                case LogCategory.Stage:
                    return stageEnabled;
                case LogCategory.Login:
                    return loginEnabled;
                case LogCategory.Sdk:
                    return sdkEnabled;
                case LogCategory.Resource:
                    return resourceEnabled;
                case LogCategory.Pool:
                    return poolEnabled;
                case LogCategory.Load:
                    return loadEnabled;
                case LogCategory.Command:
                    return commandEnabled;
                case LogCategory.UI:
                    return uiEnabled;
                case LogCategory.Platform:
                    return platformEnabled;
                case LogCategory.Audio:
                    return audioEnabled;
                case LogCategory.Net:
                    return netEnabled;
                case LogCategory.Config:
                    return configEnabled;
                case LogCategory.Record:
                    return recordEnabled;
                case LogCategory.Save:
                    return saveEnabled;
                default:
                    return false;
            }
        }

        /// <summary>设置指定功能分类的日志开关。</summary>
        /// <exception cref="ArgumentOutOfRangeException">分类未定义时抛出。</exception>
        public void SetEnabled(LogCategory category, bool enabled)
        {
            switch (category)
            {
                case LogCategory.Stage:
                    stageEnabled = enabled;
                    break;
                case LogCategory.Login:
                    loginEnabled = enabled;
                    break;
                case LogCategory.Sdk:
                    sdkEnabled = enabled;
                    break;
                case LogCategory.Resource:
                    resourceEnabled = enabled;
                    break;
                case LogCategory.Pool:
                    poolEnabled = enabled;
                    break;
                case LogCategory.Load:
                    loadEnabled = enabled;
                    break;
                case LogCategory.Command:
                    commandEnabled = enabled;
                    break;
                case LogCategory.UI:
                    uiEnabled = enabled;
                    break;
                case LogCategory.Platform:
                    platformEnabled = enabled;
                    break;
                case LogCategory.Audio:
                    audioEnabled = enabled;
                    break;
                case LogCategory.Net:
                    netEnabled = enabled;
                    break;
                case LogCategory.Config:
                    configEnabled = enabled;
                    break;
                case LogCategory.Record:
                    recordEnabled = enabled;
                    break;
                case LogCategory.Save:
                    saveEnabled = enabled;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(category), category, null);
            }
        }

        /// <summary>设置错误和异常是否始终输出。</summary>
        public void SetAlwaysLogErrors(bool enabled) => alwaysLogErrors = enabled;

        /// <summary>设置自定义标签日志开关。</summary>
        public void SetCustomTagEnabled(bool enabled) => customTagEnabled = enabled;
    }
}
