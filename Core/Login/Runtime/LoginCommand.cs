using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Loading;
using Core.Logging;
using Core.Net;

namespace Core.Login
{
    /// <summary>使用明确的账号登录游戏服，不负责平台凭证兑换和配置加载。</summary>
    public sealed class LoginCommand : ResultLoadCommand<LoginResult>
    {
        private readonly Func<(string accountName, string openID)> m_account;

        /// <summary>使用已有账号和可选的 openID 创建游戏服登录步骤。</summary>
        public LoginCommand(string accountName, float weight = 1f, string openID = "")
            : this(() => (accountName, openID), weight) { }

        /// <summary>保存启动时读取账号的函数。</summary>
        private LoginCommand(Func<(string accountName, string openID)> account, float weight)
            : base(weight, LogCategory.Login, "游戏服登录") => m_account = account;

        /// <summary>预先登记权重，运行到此步骤时再读取账号。</summary>
        public static LoginCommand createDeferred(Func<(string accountName, string openID)> account, float weight = 1f) =>
            new LoginCommand(account ?? throw new ArgumentNullException(nameof(account)), weight);

        /// <summary>取一次参数，仅发起游戏服登录。</summary>
        protected override Task<LoginResult> executeAsync(CancellationToken cancellation)
        {
            var account = m_account();
            return LoginService.loginServerAsync(account.accountName, account.openID, cancellation);
        }

        /// <summary>记录游戏服务器返回的业务码。</summary>
        protected override void OnFailed(Exception exception)
        {
            if (exception is ShortConnectException error)
                CoreLog.Warning(LogCategory.Login, $"[LoginCommand] 登录失败，游戏服 code={error.code}。");
            else base.OnFailed(exception);
        }
    }
}
