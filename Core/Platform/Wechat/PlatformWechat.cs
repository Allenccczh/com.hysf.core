using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;
using WeChatWASM;

[assembly: AlwaysLinkAssembly]

namespace Core.Platform
{
    /// <summary>通过微信官方 C# SDK 提供登录与广告能力。</summary>
    internal sealed class PlatformWechat : PlatformBase
    {
        // 微信 WXSDK 的 Inited 回调使用 200 表示初始化成功。
        private const int SDK_INIT_SUCCESS = 200;
        private const double REWARD_LOAD_TIMEOUT_SECONDS = 12;
        private const double REWARD_CLOSE_TIMEOUT_SECONDS = 90;

        private readonly string m_rewardId;
        private readonly string m_interstitialId;
        private WXRewardedVideoAd m_rewardAd;

        /// <summary>从游戏配置取得微信的广告位。</summary>
        private PlatformWechat(PlatformSettings settings) : base(PlatformType.Wechat)
        {
            m_rewardId = settings.wechatRewardedAdUnitId;
            m_interstitialId = settings.wechatInterstitialAdUnitId;
        }

        /// <summary>在场景启动前注册微信平台工厂。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void register() => PlatformManager.register(PlatformType.Wechat, settings => new PlatformWechat(settings));

        /// <summary>等待官方微信 SDK 返回初始化结果。</summary>
        protected override Task initializeSdkAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            WX.InitSDK(code =>
            {
                if (code == SDK_INIT_SUCCESS) result.TrySetResult(true);
                else result.TrySetException(new InvalidOperationException($"微信 SDK 初始化失败。错误码 {code}。"));
            });
            return result.Task;
        }

        /// <summary>请求微信小游戏临时登录凭证。</summary>
        protected override Task<string> loginCoreAsync()
        {
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            WX.Login(new LoginOption
            {
                success = response =>
                {
                    if (string.IsNullOrEmpty(response?.code))
                        result.TrySetException(new InvalidOperationException("微信 SDK 未返回登录码。"));
                    else
                        result.TrySetResult(response.code);
                },
                fail = error => result.TrySetException(new InvalidOperationException($"微信登录失败。{error?.errMsg}"))
            });
            return result.Task;
        }

        /// <summary>通过微信关闭回调判断是否完整观看，失败后的实例可重新创建。</summary>
        protected override Task<bool> showRewardAdCoreAsync() => new AdPlayback(Type, REWARD_AD).play(request =>
        {
            bool reused = m_rewardAd != null;
            // 微信默认单例在销毁后可能无法重建，使用可销毁的实例支持失败重试。
            var ad = m_rewardAd ?? (m_rewardAd = request.initialize(m_rewardId,
                () => WX.CreateRewardedVideoAd(new WXCreateRewardedVideoAdParam { adUnitId = m_rewardId, multiton = true })));
            if (ad == null) return;

            bool closedBySdk = false;
            bool waitingForClose = false;
            void waitForClose()
            {
                if (waitingForClose || request.IsCompleted) return;
                waitingForClose = true;
                request.waitForCallback(REWARD_CLOSE_TIMEOUT_SECONDS, "等待 SDK 展示结果或关闭回调超时。");
            }

            Action<WXADLoadResponse> loaded = _ =>
            {
                request.loaded();
                waitForClose();
            };
            Action<WXRewardedVideoAdOnCloseResponse> closed = result =>
            {
                closedBySdk = true;
                request.closeReward(result?.isEnded == true);
            };
            Action<WXADErrorResponse> failed = error => request.fail($"SDK 回调失败。错误码 {error?.errCode}。{error?.errMsg}");
            request.onComplete(() =>
            {
                if (!closedBySdk) m_rewardAd = null;
                try
                {
                    ad.OffLoad(loaded);
                    ad.OffClose(closed);
                    ad.OffError(failed);
                }
                finally
                {
                    if (!closedBySdk) ad.Destroy();
                }
            });
            if (reused) waitForClose();
            else request.waitForCallback(REWARD_LOAD_TIMEOUT_SECONDS, "等待 SDK 加载或展示回调超时。");
            ad.OnLoad(loaded);
            ad.OnClose(closed);
            ad.OnError(failed);
            request.beginShow();
            ad.Show(_ =>
            {
                request.shown();
                waitForClose();
            }, error => request.fail($"展示失败。错误码 {error?.errCode}。{error?.errMsg}"));
        });

        /// <summary>展示一次微信插屏广告并在关闭或失败后释放实例。</summary>
        protected override Task<bool> showInterstitialAdCoreAsync() => new AdPlayback(Type, INTERSTITIAL_AD).play(request =>
        {
            var ad = request.initialize(m_interstitialId,
                () => WX.CreateInterstitialAd(new WXCreateInterstitialAdParam { adUnitId = m_interstitialId }));
            if (ad == null) return;

            Action<WXADLoadResponse> loaded = _ => request.loaded();
            Action closed = request.closeInterstitial;
            Action<WXADErrorResponse> failed = error => request.fail($"SDK 回调失败。错误码 {error?.errCode}。{error?.errMsg}");
            request.onComplete(() =>
            {
                ad.OffLoad(loaded);
                ad.OffClose(closed);
                ad.OffError(failed);
                ad.Destroy();
            });
            ad.OnLoad(loaded);
            ad.OnClose(closed);
            ad.OnError(failed);
            request.beginShow();
            ad.Show(_ => request.shown(), error => request.fail($"展示失败。错误码 {error?.errCode}。{error?.errMsg}"));
        });
    }
}
