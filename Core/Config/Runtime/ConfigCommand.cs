using System.Threading;
using System.Threading.Tasks;
using Core.Loading;
using Core.Logging;
using Core.Platform;

namespace Core.Config
{
    /// <summary>只下载并返回远程配置的加载步骤。</summary>
    public sealed class ConfigCommand : ResultLoadCommand<ConfigResult>
    {
        private readonly string m_configUrl;
        private readonly PlatformType m_platform;

        /// <summary>登记本批次要加载的配置地址和渠道。</summary>
        public ConfigCommand(string configUrl, PlatformType platform, float weight = 1f)
            : base(weight, LogCategory.Config, "加载远程配置")
        {
            m_configUrl = configUrl;
            m_platform = platform;
        }

        /// <summary>开始下载当前渠道配置。</summary>
        protected override Task<ConfigResult> executeAsync(CancellationToken cancellation) =>
            ConfigService.loadAsync(m_configUrl, m_platform);
    }
}
