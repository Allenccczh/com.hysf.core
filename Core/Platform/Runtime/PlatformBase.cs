using System;
using System.Threading.Tasks;
using Core.Logging;

namespace Core.Platform
{
    /// <summary>提供业务统一使用的登录、广告与侧边栏入口能力。</summary>
    public abstract class PlatformBase
    {
        protected const string REWARD_AD = "激励广告";
        protected const string INTERSTITIAL_AD = "插屏广告";

        private Task m_initialization;
        private bool m_adInProgress;
        private PlatformShowInfo m_lastShowInfo = new PlatformShowInfo(string.Empty);

        /// <summary>获取当前运行渠道，供诊断和测试使用。</summary>
        public PlatformType Type { get; }

        /// <summary>获取最近一次冷启动或切回前台时的入口场景码；无值时为空字符串。</summary>
        public string EnterScene => m_lastShowInfo.Scene;

        /// <summary>获取最近一次冷启动或切回前台时的完整入口快照。</summary>
        public PlatformShowInfo LastShowInfo => m_lastShowInfo;

        /// <summary>当小游戏从后台切回前台并刷新入口信息后触发，等价于 Cocos 的 CHECK_SCENE 通知。</summary>
        public event Action<PlatformShowInfo> onShow;

        /// <summary>标识通用平台日志所属的渠道。</summary>
        protected string logPrefix => $"[Core.Platform] {Type}";

        /// <summary>初始化指定平台的公共状态。</summary>
        protected PlatformBase(PlatformType type) => Type = type;

        /// <summary>等待 SDK 初始化后取得供业务服务端使用的登录码。</summary>
        public Task<string> loginAsync() => loginAsync(false);

        internal async Task<string> loginAsync(bool background)
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} 登录开始。");
            Task initialization = initializeAsync();
            try
            {
                await initialization;
                string code = await (background ? loginSilentlyAsync() : loginCoreAsync());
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

        /// <summary>检查当前宿主环境是否支持侧边栏入口场景。</summary>
        public async Task<bool> checkSidebarAvailableAsync()
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} 检查侧边栏入口开始。");
            Task initialization = initializeAsync();
            try
            {
                await initialization;
                bool available = await checkSidebarAvailableCoreAsync();
                CoreLog.Log(LogCategory.Platform, $"{logPrefix} 检查侧边栏入口完成。结果：{available}。");
                return available;
            }
            catch (Exception error)
            {
                string detail = initialization.Status == TaskStatus.RanToCompletion ? error.ToString() : error.Message;
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 检查侧边栏入口失败。{detail}");
                return false;
            }
        }

        /// <summary>请求宿主跳转到侧边栏入口场景。</summary>
        public async Task<bool> navigateToSidebarAsync()
        {
            CoreLog.Log(LogCategory.Platform, $"{logPrefix} 跳转侧边栏开始。");
            Task initialization = initializeAsync();
            try
            {
                await initialization;
                bool navigated = await navigateToSidebarCoreAsync();
                if (navigated)
                {
                    CoreLog.Log(LogCategory.Platform, $"{logPrefix} 跳转侧边栏成功。");
                }
                return navigated;
            }
            catch (Exception error)
            {
                string detail = initialization.Status == TaskStatus.RanToCompletion ? error.ToString() : error.Message;
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 跳转侧边栏失败。{detail}");
                return false;
            }
        }

        /// <summary>判断当前最近一次冷启动或切回前台是否来源于侧边栏入口。</summary>
        public bool isFromSidebar() => m_lastShowInfo.IsFromSidebar;

        /// <summary>同一平台的所有请求共享一次 SDK 初始化。</summary>
        internal Task initializeAsync() => m_initialization ?? (m_initialization = initializeCoreAsync());

        /// <summary>启动当前平台的 SDK。</summary>
        protected virtual Task initializeSdkAsync() => Task.CompletedTask;

        /// <summary>向当前平台请求临时登录码。</summary>
        protected virtual Task<string> loginCoreAsync() =>
            Task.FromException<string>(new NotSupportedException($"{Type} 不提供原生平台登录。"));

        /// <summary>后台重试不得强制弹出宿主登录界面。</summary>
        protected virtual Task<string> loginSilentlyAsync() => loginCoreAsync();

        /// <summary>播放当前平台的激励广告。</summary>
        protected virtual Task<bool> showRewardAdCoreAsync() => unsupportedAd(REWARD_AD);

        /// <summary>播放当前平台的插屏广告。</summary>
        protected virtual Task<bool> showInterstitialAdCoreAsync() => unsupportedAd(INTERSTITIAL_AD);

        /// <summary>向当前平台查询宿主是否支持侧边栏入口场景。</summary>
        protected virtual Task<bool> checkSidebarAvailableCoreAsync() => Task.FromResult(false);

        /// <summary>向当前平台发起侧边栏场景跳转。</summary>
        protected virtual Task<bool> navigateToSidebarCoreAsync()
        {
            CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 跳转侧边栏失败。当前平台不支持侧边栏入口。");
            return Task.FromResult(false);
        }

        /// <summary>根据渠道规则判断给定入口信息是否属于侧边栏进入。</summary>
        protected virtual bool isFromSidebarCore(string scene, string launchFrom, string location) => false;

        /// <summary>记录冷启动时的入口场景信息，不触发回前台事件。</summary>
        protected void updateLaunchScene(string scene, string launchFrom = null, string location = null)
        {
            m_lastShowInfo = createShowInfo(scene, launchFrom, location);
            CoreLog.Log(LogCategory.Platform,
                $"{logPrefix} 冷启动场景已记录。scene={m_lastShowInfo.Scene}, launchFrom={m_lastShowInfo.LaunchFrom}, location={m_lastShowInfo.Location}, isFromSidebar={m_lastShowInfo.IsFromSidebar}。");
        }

        /// <summary>在切回前台时刷新入口场景快照并安全派发 onShow 事件。</summary>
        protected void notifyShow(string scene, string launchFrom = null, string location = null)
        {
            PlatformShowInfo info = createShowInfo(scene, launchFrom, location);
            m_lastShowInfo = info;
            CoreLog.Log(LogCategory.Platform,
                $"{logPrefix} 切回前台。scene={info.Scene}, launchFrom={info.LaunchFrom}, location={info.Location}, isFromSidebar={info.IsFromSidebar}。");

            Delegate[] listeners = onShow?.GetInvocationList();
            if (listeners == null)
            {
                return;
            }

            for (int i = 0; i < listeners.Length; i++)
            {
                try
                {
                    ((Action<PlatformShowInfo>)listeners[i]).Invoke(info);
                }
                catch (Exception error)
                {
                    CoreLog.Error(LogCategory.Platform, $"{logPrefix} 处理切回前台事件失败。{error}");
                }
            }
        }

        /// <summary>组装不可变入口快照并同步计算侧边栏进入标识。</summary>
        private PlatformShowInfo createShowInfo(string scene, string launchFrom, string location)
        {
            string normalizedScene = scene ?? string.Empty;
            string normalizedLaunchFrom = launchFrom ?? string.Empty;
            string normalizedLocation = location ?? string.Empty;
            bool fromSidebar = isFromSidebarCore(normalizedScene, normalizedLaunchFrom, normalizedLocation);
            return new PlatformShowInfo(normalizedScene, normalizedLaunchFrom, normalizedLocation, fromSidebar);
        }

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
