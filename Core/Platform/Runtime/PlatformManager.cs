using System;
using System.Threading.Tasks;
using Core.Logging;
using UnityEngine;

namespace Core.Platform
{
    /// <summary>在启动时为当前构建目标创建唯一的平台实例。</summary>
    public static class PlatformManager
    {
        private static PlatformBase m_instance;
        private static (PlatformType type, Func<PlatformSettings, PlatformBase> create) m_channel;

        /// <summary>获取游戏启动时创建的平台实例。</summary>
        public static PlatformBase instance => m_instance ??
            throw new InvalidOperationException("Call PlatformManager.initializeAsync() at startup.");

        /// <summary>使用当前马甲配置创建并初始化实际平台。</summary>
        public static Task initializeAsync()
        {
            try
            {
                PlatformType type = getBuildPlatformType();
                int? buildGameID = type == PlatformType.Wechat || type == PlatformType.Douyin
                    ? AppConfig.loadBuildGameID()
                    : null;
                return initializeFromAppConfigAsync(type, buildGameID);
            }
            catch (Exception error)
            {
                logCreationFailure(error);
                throw;
            }
        }

        /// <summary>创建实际运行平台并开始 SDK 初始化，重复调用复用同一个初始化任务。</summary>
        public static Task initializeAsync(PlatformSettings settings)
        {
            try
            {
                return initializeAsync(getBuildPlatformType(), settings);
            }
            catch (Exception error)
            {
                logCreationFailure(error);
                throw;
            }
        }

        /// <summary>记录平台选择或创建失败的诊断。</summary>
        private static void logCreationFailure(Exception error)
        {
            string detail = error is PlatformNotSupportedException ? error.Message : error.ToString();
            CoreLog.Warning(LogCategory.Platform, $"[Core.Platform] 平台实例创建失败。{detail}");
        }

        /// <summary>为指定的平台创建并初始化对应实例。</summary>
        internal static Task initializeAsync(PlatformType type, PlatformSettings settings)
        {
            if (m_instance == null)
            {
                if (settings == null) throw new ArgumentNullException(nameof(settings));
                m_instance = createPlatform(type, settings);
            }

            return m_instance.initializeAsync();
        }

        /// <summary>以包内 ID 或显式选定的 ID 解析马甲，并在创建平台后固定选择。</summary>
        internal static Task initializeFromAppConfigAsync(PlatformType type, int? buildGameID)
        {
            if (m_instance != null && !AppConfig.isLocked)
                throw new InvalidOperationException("平台已通过 PlatformSettings 初始化，本次运行无法切换到 AppConfig 初始化。");

            AppConfigItem item = AppConfig.selectForStartup(buildGameID);
            if (m_instance == null)
            {
                m_instance = createPlatform(type, item.platformSettings);
                AppConfig.lockSelection();
            }

            return m_instance.initializeAsync();
        }

        /// <summary>在场景加载前登记当前小游戏渠道的实现。</summary>
        internal static void register(PlatformType type, Func<PlatformSettings, PlatformBase> create)
        {
            m_channel = (type, create);
        }

        /// <summary>创建运行平台，小游戏 SDK 缺失时报告明确的启动错误。</summary>
        private static PlatformBase createPlatform(PlatformType type, PlatformSettings settings)
        {
            switch (type)
            {
                case PlatformType.Windows: return new PlatformWindows();
                case PlatformType.Web: return new PlatformWeb();
                case PlatformType.Wechat:
                case PlatformType.Douyin:
                    if (m_channel.type == type && m_channel.create != null) return m_channel.create(settings);
                    throw new InvalidOperationException($"未加载 {type} 的官方 C# SDK 或渠道程序集。请检查 SDK 安装和子平台配置。");
                default: throw new PlatformNotSupportedException($"Unsupported platform: {type}");
            }
        }

        /// <summary>依据构建目标识别平台，编辑器使用 Windows 模拟。</summary>
        private static PlatformType getBuildPlatformType()
        {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN
            return PlatformType.Windows;
#elif MINIGAME_SUBPLATFORM_WEIXIN
            return PlatformType.Wechat;
#elif MINIGAME_SUBPLATFORM_DOUYIN
            return PlatformType.Douyin;
#elif UNITY_MINIGAME || UNITY_WEIXINMINIGAME
            throw new PlatformNotSupportedException("请选择微信或抖音小游戏子平台。");
#elif UNITY_WEBGL
            return PlatformType.Web;
#else
            throw new PlatformNotSupportedException("Core.Platform supports Windows, Web, Wechat and Douyin.");
#endif
        }

        /// <summary>在新播放会话中清除前一会话的平台和渠道注册。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void reset()
        {
            m_instance = null;
            m_channel = default;
            AppConfig.reset();
        }
    }
}
