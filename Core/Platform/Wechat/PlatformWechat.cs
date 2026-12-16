using System;
using System.Threading.Tasks;
using Core.Common.Storage;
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

        private static readonly bool m_interstitialAdEnabled = false;
        private readonly string m_rewardId;
        private readonly string m_interstitialId;
        private WXRewardedVideoAd m_rewardAd;
        private AdPlayback m_preparedReward;
        private AdPlayback m_preparedInterstitial;

        /// <summary>从游戏配置取得微信的广告位。</summary>
        private PlatformWechat(AppConfigItem config) : base(PlatformType.Wechat)
        {
            m_rewardId = config.wechatRewardedAdUnitId;
            m_interstitialId = config.wechatInterstitialAdUnitId;
        }

        /// <summary>在场景首次读取关卡前接入微信存储，不等待联网或登录。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void register()
        {
            LocalStorage.storage = new WechatStorage();
            PlatformManager.register(PlatformType.Wechat, config => new PlatformWechat(config));
        }

        private sealed class WechatStorage : ILocalStorage
        {
            public void setInt(string key, int value) => WX.StorageSetIntSync(key, value);
            public int getInt(string key) => WX.StorageGetIntSync(key, 0);
            public void setFloat(string key, float value) => WX.StorageSetFloatSync(key, value);
            public float getFloat(string key) => WX.StorageGetFloatSync(key, 0);
            public bool hasKey(string key) => WX.StorageHasKeySync(key);
            public void deleteKey(string key) => WX.StorageDeleteKeySync(key);

            // 微信 SDK 用空串表示缺键。只转义空串和以转义符开头的值，保持 Record 原格式。
            public void setString(string key, string value) =>
                WX.StorageSetStringSync(key, value.Length == 0 || value[0] == '|' ? "|" + value : value);

            public string getString(string key)
            {
                string value = WX.StorageGetStringSync(key, "");
                return value.Length > 0 && value[0] == '|' ? value.Substring(1) : value;
            }
        }

        /// <summary>等待微信 SDK 初始化后准备激励和插屏广告。</summary>
        protected override async Task initializeSdkAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            WX.InitSDK(code =>
            {
                if (code == SDK_INIT_SUCCESS) result.TrySetResult(true);
                else result.TrySetException(new InvalidOperationException($"微信 SDK 初始化失败。错误码 {code}。"));
            });
            await result.Task;
            m_preparedReward = new AdPlayback(Type, REWARD_AD).prepare(prepareRewardAd);
            m_preparedInterstitial = new AdPlayback(Type, INTERSTITIAL_AD).prepare(prepareInterstitialAd);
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
        protected override Task<bool> showRewardAdCoreAsync() =>
            AdPlayback.playPrepared(ref m_preparedReward, Type, REWARD_AD, prepareRewardAd);

        /// <summary>创建或复用激励广告实例，并在加载前绑定本次广告回调。</summary>
        private Action prepareRewardAd(AdPlayback request)
        {
            // 微信默认单例在销毁后可能无法重建，使用可销毁的实例支持失败重试。
            var ad = m_rewardAd ?? (m_rewardAd = request.initialize(m_rewardId,
                () => WX.CreateRewardedVideoAd(new WXCreateRewardedVideoAdParam { adUnitId = m_rewardId, multiton = true })));
            if (ad == null) return null;

            bool closedBySdk = false;
            Action<WXADLoadResponse> loaded = _ => request.loaded();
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
            ad.OnLoad(loaded);
            ad.OnClose(closed);
            ad.OnError(failed);

            return () =>
            {
                request.beginShow();
                ad.Show(_ => request.shown(), error => request.fail($"展示失败。错误码 {error?.errCode}。{error?.errMsg}"));
            };
        }

        /// <summary>展示一次微信插屏广告并在关闭或失败后释放实例。</summary>
        protected override Task<bool> showInterstitialAdCoreAsync()
        {
            if (!m_interstitialAdEnabled)
                return new AdPlayback(Type, INTERSTITIAL_AD).play(request => request.fail("已禁用。"));

            return AdPlayback.playPrepared(ref m_preparedInterstitial, Type, INTERSTITIAL_AD, prepareInterstitialAd);
        }

        /// <summary>创建一次性插屏广告实例并绑定加载、关闭和失败回调。</summary>
        private Action prepareInterstitialAd(AdPlayback request)
        {
            var ad = request.initialize(m_interstitialId,
                () => WX.CreateInterstitialAd(new WXCreateInterstitialAdParam { adUnitId = m_interstitialId }));
            if (ad == null) return null;

            Action<WXADLoadResponse> loaded = _ => request.loaded();
            Action closed = request.closeInterstitial;
            Action<WXADErrorResponse> failed = error => request.fail($"SDK 回调失败。错误码 {error?.errCode}。{error?.errMsg}");
            request.onComplete(() =>
            {
                try
                {
                    ad.OffLoad(loaded);
                    ad.OffClose(closed);
                    ad.OffError(failed);
                }
                finally
                {
                    ad.Destroy();
                }
            });
            ad.OnLoad(loaded);
            ad.OnClose(closed);
            ad.OnError(failed);

            return () =>
            {
                request.beginShow();
                ad.Show(_ => request.shown(), error => request.fail($"展示失败。错误码 {error?.errCode}。{error?.errMsg}"));
            };
        }
    }
}
