using System;
using System.Threading.Tasks;
using Core.Logging;
using Core.Net;
using Core.Platform;

namespace Core.Login
{
    /// <summary>登录完成后交给业务的身份信息。</summary>
    public sealed class LoginResult
    {
        public string accountName { get; }
        public string openID { get; }
        public int playerID { get; }

        /// <summary>保存当前账号、平台身份和游戏服玩家编号。</summary>
        internal LoginResult(string accountName, string openID, int playerID)
        {
            this.accountName = accountName;
            this.openID = openID;
            this.playerID = playerID;
        }
    }

    /// <summary>游戏服务器登录请求。</summary>
    [Serializable]
    public sealed class LoginReq
    {
        public string accountName;
        public int platform;
    }

    /// <summary>游戏服务器返回的登录数据。</summary>
    [Serializable]
    public sealed class LoginData
    {
        public int id;
    }

    /// <summary>游戏服务器登录响应。</summary>
    [Serializable]
    public sealed class LoginAck : BaseAck
    {
        public LoginData data;

        /// <summary>成功响应中的玩家编号必须来自 data.id 整数字段。</summary>
        internal override void validate(string text)
        {
            base.validate(text);
            if (code == 0 && data != null) HttpJsonRequester.requireInteger(text, "id", data.id, "data");
        }
    }

    /// <summary>登录游戏服，并提供可选的完整登录与调试快捷入口。</summary>
    public static class LoginService
    {
        /// <summary>先兑换平台账号，再使用完整账号登录游戏服。</summary>
        public static async Task<LoginResult> loginAsync(string portalUrl)
        {
            ShortConnect.ensureInitialized();
            var account = await PortalLoginService.loginAsync(portalUrl);
            return await loginServerAsync(account.accountName, account.openID);
        }

        /// <summary>仅允许编辑器、Windows 和普通 Web 使用调试快捷入口。</summary>
        public static async Task<LoginResult> debugLoginAsync(string accountName)
        {
            var type = PlatformManager.instance.Type;
            if (type != PlatformType.Windows && type != PlatformType.Web)
                throw new PlatformNotSupportedException("当前平台不允许调试登录。");
            return await loginServerAsync(accountName);
        }

        /// <summary>只用已有账号登录游戏服，按当前运行平台选择服务端编号。</summary>
        public static async Task<LoginResult> loginServerAsync(string accountName, string openID = "")
        {
            if (string.IsNullOrWhiteSpace(accountName) || accountName.Contains("://"))
                throw new ArgumentException("请输入有效账号，不能使用 URL。", nameof(accountName));
            int platform = PlatformManager.instance.Type switch
            {
                PlatformType.Wechat => 1,
                PlatformType.Douyin => 66,
                PlatformType.Windows or PlatformType.Web => -1,
                _ => throw new PlatformNotSupportedException("未知游戏服渠道。")
            };
            var request = new LoginReq { accountName = accountName, platform = platform };
            CoreLog.Log(LogCategory.Login, $"[LoginService] 请求游戏服登录，platform={platform}。");
            LoginAck ack = await ShortConnect.sendRequestAsync<LoginAck>(request, "/sc_login", true);
            if (ack.data == null || ack.data.id <= 0) throw new FormatException("游戏服未返回有效的 playerID。");
            CoreLog.Log(LogCategory.Login, $"[LoginService] 游戏服登录成功，playerID={ack.data.id}。");
            return new LoginResult(accountName, openID ?? "", ack.data.id);
        }
    }
}
