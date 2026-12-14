using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Loading;
using Core.Logging;

namespace Core.Login
{
    /// <summary>取得平台凭证并兑换账号，成功后只公开 Portal 结果。</summary>
    public sealed class PortalLoginCommand : ResultLoadCommand<PortalLoginResult>
    {
        private readonly Func<string> m_portalUrl;

        /// <summary>使用已知的 Portal 地址。</summary>
        public PortalLoginCommand(string portalUrl, float weight = 1f) : this(() => portalUrl, weight) { }

        /// <summary>保存启动时读取地址的函数。</summary>
        private PortalLoginCommand(Func<string> portalUrl, float weight)
            : base(weight, LogCategory.Login, "平台登录") => m_portalUrl = portalUrl;

        /// <summary>预先登记权重，运行到此步骤时再读取 Portal 地址。</summary>
        public static PortalLoginCommand createDeferred(Func<string> portalUrl, float weight = 1f) =>
            new PortalLoginCommand(portalUrl ?? throw new ArgumentNullException(nameof(portalUrl)), weight);

        /// <summary>执行平台登录和凭证兑换。</summary>
        protected override Task<PortalLoginResult> executeAsync(CancellationToken cancellation) =>
            PortalLoginService.loginAsync(m_portalUrl(), cancellation);

        /// <summary>保留 Portal 的失败码。</summary>
        protected override void OnFailed(Exception exception)
        {
            if (exception is PortalException error)
                CoreLog.Warning(LogCategory.Login, $"[PortalLoginCommand] Portal 登录失败，code={error.code}。");
            else base.OnFailed(exception);
        }
    }
}
