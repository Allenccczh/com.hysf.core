using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.Net;
using Core.Platform;

namespace Core.Config
{
    /// <summary>保存当前渠道解析得到的服务地址，缺失的字段为空字符串。</summary>
    public sealed class ConfigResult
    {
        public string serverUrl { get; }
        public string portalUrl { get; }

        /// <summary>保存接入方可按需使用的地址。</summary>
        internal ConfigResult(string serverUrl, string portalUrl)
        {
            this.serverUrl = serverUrl?.Trim() ?? "";
            this.portalUrl = portalUrl?.Trim() ?? "";
        }
    }

    /// <summary>独立下载远程配置，不修改游戏服或平台状态。</summary>
    public static class ConfigService
    {
        /// <summary>按远程 JSON 字段读取 Unity 支持的渠道配置。</summary>
        [Serializable]
        private sealed class RemoteConfig
        {
            public string serverUrl = null;
            public string portal_url = null;
            public string portal_wx_url = null;
        }

        /// <summary>下载一份配置并选出实际平台使用的 Portal 地址。</summary>
        public static Task<ConfigResult> loadAsync(string configUrl, PlatformType platform) =>
            loadAsync(configUrl, platform, CancellationToken.None);

        internal static async Task<ConfigResult> loadAsync(string configUrl, PlatformType platform, CancellationToken cancellation)
        {
            if (string.IsNullOrWhiteSpace(configUrl))
            {
                CoreLog.Warning(LogCategory.Config, $"[ConfigService] {platform} 未配置 configUrl，请先配置远程配置地址。");
                throw new ArgumentException("请先配置远程配置地址", nameof(configUrl));
            }
            CoreLog.Log(LogCategory.Config, "[ConfigService] 请求远程配置。");
            var config = await HttpJsonRequester.requestJsonAsync<RemoteConfig>(configUrl.Trim(), new HttpRequestOptions
            {
                method = "GET",
                timeoutMs = 2000,
                retryCount = 5,
                retryIntervalMs = 1000,
                cancellation = cancellation
            });
            string portalUrl = platform switch
            {
                PlatformType.Wechat => config.portal_wx_url,
                PlatformType.Douyin => config.portal_url,
                _ => ""
            };
            CoreLog.Log(LogCategory.Config, $"[ConfigService] 配置解析成功，平台 {platform}。");
            return new ConfigResult(config.serverUrl, portalUrl);
        }
    }
}
