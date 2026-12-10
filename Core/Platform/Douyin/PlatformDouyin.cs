using System;
using System.Threading.Tasks;
using TTSDK;
using UnityEngine;
using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly]

namespace Core.Platform
{
    /// <summary>通过抖音官方 C# SDK 提供登录与广告能力。</summary>
    internal sealed class PlatformDouyin : PlatformBase
    {
        private const double AD_LOAD_TIMEOUT_SECONDS = 12;
        private const double AD_CLOSE_TIMEOUT_SECONDS = 90;

        private readonly string m_rewardId;
        private readonly string m_interstitialId;
        private TTRewardedVideoAd m_rewardAd;
        private AdPlayback m_preparedReward;
        private AdPlayback m_preparedInterstitial;

        /// <summary>从游戏配置取得抖音的广告位。</summary>
        private PlatformDouyin(PlatformSettings settings) : base(PlatformType.Douyin)
        {
            m_rewardId = settings.douyinRewardedAdUnitId;
            m_interstitialId = settings.douyinInterstitialAdUnitId;
        }

        /// <summary>在场景启动前注册抖音平台工厂。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void register() => PlatformManager.register(PlatformType.Douyin, settings => new PlatformDouyin(settings));

        /// <summary>等待抖音 SDK 初始化后准备激励和插屏广告。</summary>
        protected override async Task initializeSdkAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TT.InitSDK((code, _) =>
            {
                if (code == 0) result.TrySetResult(true);
                else result.TrySetException(new InvalidOperationException($"抖音 SDK 初始化失败。错误码 {code}。"));
            });
            await result.Task;
            m_preparedReward = new AdPlayback(Type, REWARD_AD).prepare(prepareRewardAd);
            m_preparedInterstitial = new AdPlayback(Type, INTERSTITIAL_AD).prepare(prepareInterstitialAd);
        }

        /// <summary>按用户主动发起的登录请求取得抖音登录码。</summary>
        protected override Task<string> loginCoreAsync()
        {
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            TT.Login((code, _, _) =>
            {
                if (string.IsNullOrEmpty(code))
                    result.TrySetException(new InvalidOperationException("抖音 SDK 未返回登录码。"));
                else
                    result.TrySetResult(code);
            }, error => result.TrySetException(new InvalidOperationException($"抖音登录失败。{error}")), true);
            return result.Task;
        }

        /// <summary>通过抖音关闭事件判断用户是否完整观看激励视频。</summary>
        protected override Task<bool> showRewardAdCoreAsync() =>
            AdPlayback.playPrepared(ref m_preparedReward, Type, REWARD_AD, prepareRewardAd);

        /// <summary>准备激励广告实例并监听回调，失败的实例由下次请求重建。</summary>
        private Action prepareRewardAd(AdPlayback request)
        {
            TTRewardedVideoAd ad = m_rewardAd;
            if (ad == null)
            {
                request.observeSdkExceptions(() => ad = request.initialize(m_rewardId,
                    () => TT.CreateRewardedVideoAd(new CreateRewardedVideoAdParam { AdUnitId = m_rewardId })));
                m_rewardAd = ad;
            }
            if (ad == null) return null;

            bool closedBySdk = false;
            AdLoadDelegate loaded = request.loaded;
            RewardedAdClosedDelegate closed = (isEnded, _) =>
            {
                closedBySdk = true;
                request.closeReward(isEnded);
            };
            AdErrorDelegate failed = (code, message) => request.fail($"SDK 回调失败。错误码 {code}。{message}");
            request.onComplete(() =>
            {
                if (!closedBySdk) m_rewardAd = null;
                try
                {
                    ad.OnLoad -= loaded;
                    ad.OnClose -= closed;
                    ad.OnError -= failed;
                }
                finally
                {
                    if (!closedBySdk) request.observeSdkExceptions(ad.Destroy);
                }
            });
            ad.OnClose += closed;
            ad.OnError += failed;
            ad.OnLoad += loaded;
            return () => request.observeSdkExceptions(() => _ = showAdAfterCreateAsync(ad.Show, request));
        }

        /// <summary>展示插屏广告，并处理 SDK 回调或 SDK 抛回 Unity 主线程的异步异常。</summary>
        protected override Task<bool> showInterstitialAdCoreAsync() =>
            AdPlayback.playPrepared(ref m_preparedInterstitial, Type, INTERSTITIAL_AD, prepareInterstitialAd);

        /// <summary>创建一次性插屏并绑定回调，展示请求发起后再开始计时。</summary>
        private Action prepareInterstitialAd(AdPlayback request)
        {
            TTInterstitialAd ad = null;
            request.observeSdkExceptions(() => ad = request.initialize(m_interstitialId,
                () => TT.CreateInterstitialAd(new CreateInterstitialAdParam { InterstitialAdId = m_interstitialId })));
            if (ad == null) return null;

            bool waitingForLoad = false;
            AdLoadDelegate loaded = () =>
            {
                request.loaded();
                if (!waitingForLoad || request.IsCompleted) return;
                waitingForLoad = false;
                request.waitForCallback(AD_CLOSE_TIMEOUT_SECONDS, "等待 SDK 展示结果或关闭回调超时。");
            };
            AdCloseDelegate closed = request.closeInterstitial;
            AdErrorDelegate failed = (code, message) => request.fail($"SDK 回调失败。错误码 {code}。{message}");
            request.onComplete(() =>
            {
                ad.OnLoad -= loaded;
                ad.OnClose -= closed;
                ad.OnError -= failed;
            });
            ad.OnClose += closed;
            ad.OnError += failed;
            ad.OnLoad += loaded;

            return () => request.observeSdkExceptions(() =>
            {
                waitingForLoad = true;
                request.waitForCallback(AD_LOAD_TIMEOUT_SECONDS, "等待 SDK 加载或展示回调超时。");
                if (ad.IsLoaded()) loaded();
                _ = showAdAfterCreateAsync(ad.Show, request);
            });
        }

        /// <summary>让 SDK 先提交异步创建，再在同一个异常监控范围中提交展示。</summary>
        private static async Task showAdAfterCreateAsync(Action show, AdPlayback request)
        {
            // TTSDK 的创建调用会先让出 Unity 调度周期，再向宿主创建广告。
            await Task.Yield();
            if (request.IsCompleted) return;

            try
            {
                request.beginShow();
                show();
                request.submitted();
            }
            catch (Exception error)
            {
                request.fail($"展示失败。{error}");
            }
        }
    }
}
