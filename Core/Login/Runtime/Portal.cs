using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Core.Net;
using Core.Platform;

namespace Core.Login
{
    /// <summary>保留 Portal 返回的业务错误码和消息。</summary>
    public sealed class PortalException : Exception
    {
        public int code { get; }

        /// <summary>根据 Portal 业务失败响应创建异常。</summary>
        internal PortalException(int code, string message) : base(message ?? string.Empty) => this.code = code;
    }

    /// <summary>向当前渠道的 Portal 兑换游戏账号。</summary>
    internal static class Portal
    {
        /// <summary>通用渠道平台凭证。</summary>
        [Serializable]
        private class PortalReq
        {
            public int portalAppID;
            public string code;
        }

        /// <summary>微信额外携带主渠道和子渠道。</summary>
        [Serializable]
        private sealed class WechatReq : PortalReq
        {
            public int chid = 1;
            public string subchid = "";
        }

        /// <summary>接收 Portal 账号和业务错误详情。</summary>
        [Serializable]
        private sealed class PortalAck : BaseAck
        {
            public string username = null;
            public string message = null;
        }

        /// <summary>按当前渠道发送一次临时凭证，解析完整账号及平台身份。</summary>
        internal static async Task<PortalLoginResult> loginAsync(
            string url, PlatformType type, int gameID, string code, CancellationToken cancellation = default)
        {
            PortalReq request = type == PlatformType.Wechat ? new WechatReq() : new PortalReq();
            request.portalAppID = gameID;
            request.code = code;
            var ack = await HttpJsonRequester.requestAckAsync<PortalAck>(url, request, 10000, 0, cancellation);
            if (ack.code != 0) throw new PortalException(ack.code, ack.message);
            Match account = Regex.Match(ack.username ?? "", @"\A[0-9]+@[0-9]+@([^@\s]+)\z");
            if (!account.Success) throw new FormatException("Portal 返回的账号格式无效。");
            return new PortalLoginResult(ack.username, account.Groups[1].Value);
        }
    }
}
