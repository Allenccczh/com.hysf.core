using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Core.Platform
{
    /// <summary>由游戏提供的一份马甲配置。</summary>
    [Serializable]
    public sealed class AppConfigItem
    {
        [SerializeField] private int m_gameID;
        [SerializeField] private string m_name;
        [SerializeField] private PlatformSettings m_platformSettings = new PlatformSettings();

        public int gameID => m_gameID;
        public string name => m_name;
        public PlatformSettings platformSettings => m_platformSettings;

        public AppConfigItem(int gameID, string name, PlatformSettings platformSettings = null)
        {
            m_gameID = gameID;
            m_name = name;
            m_platformSettings = platformSettings ?? new PlatformSettings();
        }
    }

    /// <summary>注册游戏配置，并选择本次启动所用的马甲。</summary>
    public static class AppConfig
    {
        internal const string BUILD_GAME_ID_RESOURCE = "HysfCore/BuildGameID";

        private static readonly Dictionary<int, AppConfigItem> m_items = new Dictionary<int, AppConfigItem>();
        private static AppConfigItem m_current;
        internal static bool isLocked { get; private set; }

        /// <summary>注册一份具有唯一正整数 ID 的游戏配置。</summary>
        public static void register(AppConfigItem item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (item.gameID <= 0) throw new ArgumentOutOfRangeException(nameof(item), "gameID 必须是正整数。");
            if (m_items.ContainsKey(item.gameID))
                throw new InvalidOperationException($"已注册 gameID {item.gameID} 的配置。");

            m_items.Add(item.gameID, item);
        }

        /// <summary>在启动平台前选择已注册的游戏配置。</summary>
        public static void setCurrentGameID(int gameID)
        {
            if (!m_items.TryGetValue(gameID, out AppConfigItem item))
                throw new InvalidOperationException($"未注册 gameID {gameID} 的配置。");
            if (isLocked && m_current != item)
                throw new InvalidOperationException($"平台已绑定 gameID {m_current.gameID}，本次运行无法切换到 {gameID}。");

            m_current = item;
        }

        /// <summary>获取当前选择的游戏 ID。</summary>
        public static int getGameID() => getAppConfig().gameID;

        /// <summary>获取当前选择的游戏配置。</summary>
        public static AppConfigItem getAppConfig() => m_current ??
            throw new InvalidOperationException("尚未选择 gameID。请配置 Build Profile，或在启动时调用 AppConfig.setCurrentGameID()。");

        internal static AppConfigItem selectForStartup(int? buildGameID)
        {
            if (buildGameID.HasValue)
            {
                if (m_current != null && m_current.gameID != buildGameID.Value)
                    throw new InvalidOperationException($"已选择的 gameID {m_current.gameID} 与 Build Profile 的 gameID {buildGameID.Value} 不一致。");

                setCurrentGameID(buildGameID.Value);
            }

            return getAppConfig();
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

        internal static void lockSelection() => isLocked = true;

        internal static void reset()
        {
            m_items.Clear();
            m_current = null;
            isLocked = false;
        }
    }
}
