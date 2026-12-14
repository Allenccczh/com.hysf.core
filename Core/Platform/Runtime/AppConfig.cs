using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Core.Platform
{
    /// <summary>由游戏提供的一份马甲配置。</summary>
    [Serializable]
    public sealed class AppConfigItem : ISerializationCallbackReceiver
    {
        /// <summary>读取旧版场景和预制体中的嵌套广告位。</summary>
        [Serializable]
        private sealed class LegacyAdUnitIds
        {
            public string wechatRewardedAdUnitId = null;
            public string wechatInterstitialAdUnitId = null;
            public string douyinRewardedAdUnitId = null;
            public string douyinInterstitialAdUnitId = null;
        }

        [SerializeField] private int m_gameID;
        [SerializeField] private string m_name;
        [SerializeField] private string m_configUrl;
        [SerializeField] private string m_wechatRewardedAdUnitId;
        [SerializeField] private string m_wechatInterstitialAdUnitId;
        [SerializeField] private string m_douyinRewardedAdUnitId;
        [SerializeField] private string m_douyinInterstitialAdUnitId;
        // 保留旧字段名供 Unity 读取已保存的配置。
        [SerializeField, HideInInspector] private LegacyAdUnitIds m_platformSettings;

        public int gameID => m_gameID;
        public string name => m_name;
        /// <summary>当前 Game ID 对应的完整远程配置地址，未配置时返回空字符串。</summary>
        public string configUrl => m_configUrl ?? string.Empty;
        public string wechatRewardedAdUnitId => m_wechatRewardedAdUnitId;
        public string wechatInterstitialAdUnitId => m_wechatInterstitialAdUnitId;
        public string douyinRewardedAdUnitId => m_douyinRewardedAdUnitId;
        public string douyinInterstitialAdUnitId => m_douyinInterstitialAdUnitId;

        /// <summary>创建指定马甲并设置可选的渠道广告位和远程配置地址。</summary>
        public AppConfigItem(int gameID, string name, string wechatRewardedAdUnitId = null,
            string wechatInterstitialAdUnitId = null, string douyinRewardedAdUnitId = null,
            string douyinInterstitialAdUnitId = null, string configUrl = "")
        {
            m_gameID = gameID;
            m_name = name;
            m_configUrl = configUrl;
            m_wechatRewardedAdUnitId = wechatRewardedAdUnitId;
            m_wechatInterstitialAdUnitId = wechatInterstitialAdUnitId;
            m_douyinRewardedAdUnitId = douyinRewardedAdUnitId;
            m_douyinInterstitialAdUnitId = douyinInterstitialAdUnitId;
        }

        /// <summary>序列化时直接保存已迁移的广告位字段。</summary>
        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        /// <summary>将旧结构中的广告位迁移到当前配置，优先保留已填写的新字段。</summary>
        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            if (m_platformSettings == null) return;

            if (string.IsNullOrEmpty(m_wechatRewardedAdUnitId))
                m_wechatRewardedAdUnitId = m_platformSettings.wechatRewardedAdUnitId;
            if (string.IsNullOrEmpty(m_wechatInterstitialAdUnitId))
                m_wechatInterstitialAdUnitId = m_platformSettings.wechatInterstitialAdUnitId;
            if (string.IsNullOrEmpty(m_douyinRewardedAdUnitId))
                m_douyinRewardedAdUnitId = m_platformSettings.douyinRewardedAdUnitId;
            if (string.IsNullOrEmpty(m_douyinInterstitialAdUnitId))
                m_douyinInterstitialAdUnitId = m_platformSettings.douyinInterstitialAdUnitId;

            m_platformSettings = null;
        }
    }

    /// <summary>注册游戏配置，并选择本次启动所用的马甲。</summary>
    public static class AppConfig
    {
        internal const string BUILD_GAME_ID_RESOURCE = "HysfCore/BuildGameID";

        private static Dictionary<int, AppConfigItem> m_items;
        private static AppConfigItem m_current;
        private static bool m_isLocked;

        /// <summary>注册一份具有唯一正整数 ID 的游戏配置。</summary>
        public static void register(AppConfigItem item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (item.gameID <= 0) throw new ArgumentOutOfRangeException(nameof(item), "gameID 必须是正整数。");
            if (m_items == null) m_items = new Dictionary<int, AppConfigItem>();
            if (m_items.ContainsKey(item.gameID))
                throw new InvalidOperationException($"已注册 gameID {item.gameID} 的配置。");

            m_items.Add(item.gameID, item);
        }

        /// <summary>选择已注册的游戏配置，重复选择当前 ID 时复用当前配置。</summary>
        public static void setCurrentGameID(int gameID)
        {
            if (m_current?.gameID == gameID) return;
            if (m_items == null || !m_items.TryGetValue(gameID, out AppConfigItem item))
                throw new InvalidOperationException($"未注册 gameID {gameID} 的配置。");
            if (m_isLocked)
                throw new InvalidOperationException($"平台已绑定 gameID {m_current.gameID}，本次运行无法切换到 {gameID}。");

            m_current = item;
        }

        /// <summary>获取当前选择的游戏 ID。</summary>
        public static int getGameID() => getAppConfig().gameID;

        /// <summary>获取当前选择的游戏配置。</summary>
        public static AppConfigItem getAppConfig() => m_current ??
            throw new InvalidOperationException("尚未选择 gameID。请配置 Build Profile，或在启动时调用 AppConfig.setCurrentGameID()。");

        /// <summary>使用构建 ID 或预选配置，只解析本次启动所需的马甲。</summary>
        internal static AppConfigItem selectForStartup(int? buildGameID,
            Func<int, AppConfigItem> resolveConfig = null, int? fallbackGameID = null)
        {
            if (m_current != null)
            {
                if (buildGameID.HasValue && m_current.gameID != buildGameID.Value)
                    throw new InvalidOperationException($"已选择的 gameID {m_current.gameID} 与 Build Profile 的 gameID {buildGameID.Value} 不一致。");
                return m_current;
            }

            if (resolveConfig == null)
            {
                if (buildGameID.HasValue) setCurrentGameID(buildGameID.Value);
                return getAppConfig();
            }

            int gameID = buildGameID ?? fallbackGameID ??
                throw new InvalidOperationException("缺少 gameID。请配置 Build Profile，或传入 fallbackGameID。");
            if (gameID <= 0) throw new ArgumentOutOfRangeException(nameof(fallbackGameID), "gameID 必须是正整数。");

            AppConfigItem item = resolveConfig(gameID) ??
                throw new InvalidOperationException($"未找到 gameID {gameID} 的配置。");
            if (item.gameID != gameID)
                throw new InvalidOperationException($"gameID {gameID} 的配置解析返回了不匹配的 gameID {item.gameID}。");

            m_current = item;
            return item;
        }

        internal static int? loadBuildGameID()
        {
            TextAsset asset = UnityEngine.Resources.Load<TextAsset>(BUILD_GAME_ID_RESOURCE);
            return asset == null ? (int?)null : parseBuildGameID(asset.text);
        }

        internal static int parseBuildGameID(string value)
        {
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int gameID) && gameID > 0)
                return gameID;

            throw new InvalidOperationException("构建包内的 gameID 无效。请检查 Build Profile 的 Game ID 后重新构建。");
        }

        internal static void lockSelection() => m_isLocked = true;

        internal static void reset()
        {
            m_items?.Clear();
            m_current = null;
            m_isLocked = false;
        }
    }
}
