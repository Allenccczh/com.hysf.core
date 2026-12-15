using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.Platform;

namespace Core.Login
{
    /// <summary>保存 Portal 兑换的完整账号和平台唯一身份。</summary>
    public sealed class PortalLoginResult
    {
        public string accountName { get; }
        public string openID { get; }

        /// <summary>建立不包含平台临时凭证的兑换结果。</summary>
        internal PortalLoginResult(string accountName, string openID)
        {
            this.accountName = accountName;
            this.openID = openID;
        }
    }

    /// <summary>从当前小游戏 SDK 取码并向 Portal 兑换账号。</summary>
    public static class PortalLoginService
    {
        /// <summary>只获取平台身份，无需配置游戏服。</summary>
        public static Task<PortalLoginResult> loginAsync(string portalUrl) =>
            loginAsync(portalUrl, CancellationToken.None);

        /// <summary>在 SDK 和 Portal 回调后分别检查取消状态。</summary>
        internal static async Task<PortalLoginResult> loginAsync(string portalUrl, CancellationToken cancellation,
            bool background = false, bool interactive = false)
        {
            var platform = PlatformManager.instance;
            if (platform.Type != PlatformType.Wechat && platform.Type != PlatformType.Douyin)
                throw new PlatformNotSupportedException("当前平台不支持 Portal 登录。");
            if (string.IsNullOrWhiteSpace(portalUrl)) throw new ArgumentException("Portal 地址不能为空。", nameof(portalUrl));
            int gameID = AppConfig.getGameID();
            var login = platform.loginAsync(background && !interactive);
            if (background)
            {
                double deadline = UnityEngine.Time.realtimeSinceStartupAsDouble + 10;
                while (!login.IsCompleted)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (UnityEngine.Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new TimeoutException("平台 SDK 取码超时。");
                    await Task.Yield();
                }
            }
            string code = await login;
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(code)) throw new InvalidOperationException("SDK 未返回有效的登录凭证。");
            CoreLog.Log(LogCategory.Login, $"[PortalLoginService] {platform.Type} SDK 登录成功，开始 Portal 登录。");
            var result = await Portal.loginAsync(portalUrl, platform.Type, gameID, code, cancellation);
            cancellation.ThrowIfCancellationRequested();
            CoreLog.Log(LogCategory.Login, "[PortalLoginService] Portal 登录成功。");
            return result;
        }
    }
}
