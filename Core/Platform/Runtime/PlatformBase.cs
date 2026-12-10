using System;
using System.Threading.Tasks;
using Core.Logging;

namespace Core.Platform
{
    /// <summary>提供业务统一使用的登录与广告能力。</summary>
    public abstract class PlatformBase
    {
        protected const string REWARD_AD = "激励广告";
        protected const string INTERSTITIAL_AD = "插屏广告";

        private Task m_initialization;
        private bool m_adInProgress;

        /// <summary>获取当前运行渠道，供诊断和测试使用。</summary>
        public PlatformType Type { get; }

        /// <summary>标识通用平台日志所属的渠道。</summary>
        protected string logPrefix => $"[Core.Platform] {Type}";

        /// <summary>初始化指定平台的公共状态。</summary>
        protected PlatformBase(PlatformType type) => Type = type;

        /// <summary>等待 SDK 初始化后取得供业务服务端使用的登录码。</summary>
        public async Task<string> loginAsync()
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} 登录开始。");
            Task initialization = initializeAsync();
            try
            {
                await initialization;
                string code = await loginCoreAsync();
                CoreLog.Log(LogCategory.Platform, $"{logPrefix} 登录成功。");
                return code;
            }
            catch (Exception error)
            {
                string detail = initialization.Status == TaskStatus.RanToCompletion && !(error is NotSupportedException)
                    ? error.ToString()
                    : error.Message;
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 登录失败。{detail}");
                throw;
            }
        }

        /// <summary>播放激励广告，返回用户是否完整观看。</summary>
        public Task<bool> showRewardAdAsync() => playAdAsync(REWARD_AD, showRewardAdCoreAsync);

        /// <summary>展示插屏广告，成功展示并关闭后返回 true。</summary>
        public Task<bool> showInterstitialAdAsync() => playAdAsync(INTERSTITIAL_AD, showInterstitialAdCoreAsync);

        /// <summary>同一平台的所有请求共享一次 SDK 初始化。</summary>
        internal Task initializeAsync() => m_initialization ?? (m_initialization = initializeCoreAsync());

        /// <summary>启动当前平台的 SDK。</summary>
        protected virtual Task initializeSdkAsync() => Task.CompletedTask;

        /// <summary>向当前平台请求临时登录码。</summary>
        protected virtual Task<string> loginCoreAsync() =>
            Task.FromException<string>(new NotSupportedException($"{Type} 不提供原生平台登录。"));

        /// <summary>播放当前平台的激励广告。</summary>
        protected virtual Task<bool> showRewardAdCoreAsync() => unsupportedAd(REWARD_AD);

        /// <summary>播放当前平台的插屏广告。</summary>
        protected virtual Task<bool> showInterstitialAdCoreAsync() => unsupportedAd(INTERSTITIAL_AD);

        /// <summary>记录 SDK 初始化过程，并将同步和异步失败保存在共享任务中。</summary>
        private async Task initializeCoreAsync()
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} SDK 初始化开始。");
            try
            {
                await initializeSdkAsync();
                CoreLog.Log(LogCategory.Platform, $"{logPrefix} SDK 初始化成功。");
            }
            catch (Exception error)
            {
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} SDK 初始化失败。{error}");
                throw;
            }
        }

        /// <summary>等待初始化并限制同一时间只处理一个广告请求。</summary>
        private async Task<bool> playAdAsync(string adName, Func<Task<bool>> play)
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} {adName}请求开始。");
            if (m_adInProgress)
            {
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} {adName}请求被拒绝。已有广告正在播放。");
                return false;
            }
            m_adInProgress = true;

            Task initialization = initializeAsync();
            try
            {
                await initialization;
                return await play();
            }
            catch (Exception error)
            {
                string detail = initialization.Status == TaskStatus.RanToCompletion ? error.ToString() : error.Message;
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} {adName}请求失败。{detail}");
                return false;
            }
            finally
            {
                m_adInProgress = false;
            }
        }

        /// <summary>记录当前平台缺少所请求的广告能力。</summary>
        private Task<bool> unsupportedAd(string adName)
        {
            CoreLog.Warning(LogCategory.Platform, $"{logPrefix} {adName}请求失败。当前平台不支持此广告类型。");
            return Task.FromResult(false);
        }
    }

    /// <summary>为 Windows 和编辑器提供激励广告模拟。</summary>
    internal class PlatformWindows : PlatformBase
    {
        /// <summary>创建桌面模拟平台，Web 可以沿用同样的模拟行为。</summary>
        internal PlatformWindows(PlatformType type = PlatformType.Windows) : base(type) { }

        /// <summary>返回模拟的激励观看结果。</summary>
        protected override Task<bool> showRewardAdCoreAsync()
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} {REWARD_AD}模拟成功。");
            return Task.FromResult(true);
        }
    }

    /// <summary>为普通 WebGL 浏览器构建提供广告模拟。</summary>
    internal sealed class PlatformWeb : PlatformWindows
    {
        /// <summary>创建 Web 平台实例。</summary>
        internal PlatformWeb() : base(PlatformType.Web) { }
    }
}
