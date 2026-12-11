using System;
using System.Collections.Generic;

namespace Core.Platform
{
    /// <summary>封装抖音侧边栏入口判定与切回前台参数解析规则，便于在编辑器单元测试中验证。</summary>
    internal static class DouyinSidebarRules
    {
        /// <summary>对齐 Cocos 版本的抖音/抖音极速版侧边栏场景码集合。</summary>
        private static readonly HashSet<string> m_sidebarScenes = new HashSet<string>(StringComparer.Ordinal)
        {
            "021001",
            "021036",
            "101001",
            "101036"
        };

        /// <summary>抖音官方侧边栏复访的启动来源标识。</summary>
        internal const string SIDEBAR_LAUNCH_FROM = "homepage";

        /// <summary>抖音官方侧边栏复访的入口位置标识。</summary>
        internal const string SIDEBAR_LOCATION = "sidebar_card";

        /// <summary>判断给定入口信息是否属于抖音侧边栏进入。</summary>
        internal static bool isSidebarEntry(string scene, string launchFrom, string location)
        {
            string normalizedScene = scene?.Trim();
            if (!string.IsNullOrEmpty(normalizedScene) && m_sidebarScenes.Contains(normalizedScene))
            {
                return true;
            }

            return string.Equals(launchFrom?.Trim(), SIDEBAR_LAUNCH_FROM, StringComparison.Ordinal)
                && string.Equals(location?.Trim(), SIDEBAR_LOCATION, StringComparison.Ordinal);
        }

        /// <summary>从 TTSDK OnShow 参数字典中安全提取场景码、启动来源和入口位置。</summary>
        internal static void extractShowFields(IDictionary<string, object> param,
            out string scene, out string launchFrom, out string location)
        {
            scene = readString(param, "scene");
            launchFrom = readString(param, "launchFrom");
            if (string.IsNullOrEmpty(launchFrom))
            {
                launchFrom = readString(param, "launch_from");
            }
            location = readString(param, "location");
        }

        /// <summary>从弱类型字典读取指定键的字符串表示，缺失或为空时返回空字符串。</summary>
        private static string readString(IDictionary<string, object> param, string key)
        {
            if (param == null || !param.TryGetValue(key, out object value) || value == null)
            {
                return string.Empty;
            }

            return value is string text ? text : value.ToString() ?? string.Empty;
        }
    }
}
