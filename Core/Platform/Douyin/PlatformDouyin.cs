using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Core.Common.Storage;
using Core.Logging;
using TTSDK;
using TTSDK.UNBridgeLib.LitJson;
using UnityEngine;
using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly]

namespace Core.Platform
{
    /// <summary>通过抖音官方 C# SDK 提供登录、广告与侧边栏入口能力。</summary>
    internal sealed class PlatformDouyin : PlatformBase
    {
        private const double AD_LOAD_TIMEOUT_SECONDS = 12;
        private const double AD_CLOSE_TIMEOUT_SECONDS = 90;
        private const string SIDEBAR_SCENE_VALUE = "sidebar";

        private readonly string m_rewardId;
        private readonly string m_interstitialId;
        private TTRewardedVideoAd m_rewardAd;
        private AdPlayback m_preparedReward;
        private AdPlayback m_preparedInterstitial;
        private bool m_lifeCycleSubscribed;

        /// <summary>从游戏配置取得抖音的广告位。</summary>
        private PlatformDouyin(AppConfigItem config) : base(PlatformType.Douyin)
        {
            m_rewardId = config.douyinRewardedAdUnitId;
            m_interstitialId = config.douyinInterstitialAdUnitId;
        }

        /// <summary>在场景首次读取存档前注册抖音平台和本地存储。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void register()
        {
            PlatformManager.register(PlatformType.Douyin, config => new PlatformDouyin(config));
            // TT.PlayerPrefs 依赖 TT.InitSDK 回调。启动阶段直接使用同步存储，不支持的宿主保留默认实现。
            if (!TTFileSystemManager.CanUseLocalStorage()) return;
            TTFileSystemManager.MigratingData();
            LocalStorage.storage = new DouyinStorage();
        }

        private sealed class DouyinStorage : ILocalStorage
        {
            public void setInt(string key, int value) => TTStorage.SetIntSync(key, value);
            public int getInt(string key) => TTStorage.GetIntSync(key, 0);
            public void setFloat(string key, float value) => TTStorage.SetFloatSync(key, value);
            public float getFloat(string key) => TTStorage.GetFloatSync(key, 0);
            public void setString(string key, string value) => TTStorage.SetStringSync(key, value);
            public string getString(string key) => TTStorage.GetStringSync(key, "");
            public bool hasKey(string key) => TTStorage.HasKeySync(key);
            public void deleteKey(string key) => TTStorage.DeleteKeySync(key);
        }

        /// <summary>等待抖音 SDK 初始化后采集启动场景、监听切回前台并准备激励和插屏广告。</summary>
        protected override async Task initializeSdkAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TT.InitSDK((code, _) =>
            {
                if (code == 0) result.TrySetResult(true);
                else result.TrySetException(new InvalidOperationException($"抖音 SDK 初始化失败。错误码 {code}。"));
            });
            await result.Task;
            captureInitialLaunchScene();
            subscribeAppLifeCycle();
            m_preparedReward = new AdPlayback(Type, REWARD_AD).prepare(prepareRewardAd);
            m_preparedInterstitial = new AdPlayback(Type, INTERSTITIAL_AD).prepare(prepareInterstitialAd);
        }

        /// <summary>查询当前抖音宿主是否支持跳转到侧边栏入口场景。</summary>
        protected override Task<bool> checkSidebarAvailableCoreAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TT.CheckScene(
                TTSideBar.SceneEnum.SideBar,
                isExist => result.TrySetResult(isExist),
                () => result.TrySetResult(false),
                (errCode, errMsg) =>
                {
                    CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 检查侧边栏入口失败。错误码 {errCode}。{errMsg}");
                    result.TrySetResult(false);
                });
            return result.Task;
        }

        /// <summary>调用抖音官方接口跳转到侧边栏入口场景。</summary>
        protected override Task<bool> navigateToSidebarCoreAsync()
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var data = new JsonData
            {
                ["scene"] = SIDEBAR_SCENE_VALUE
            };
            TT.NavigateToScene(
                data,
                () => result.TrySetResult(true),
                () => result.TrySetResult(false),
                (errCode, errMsg) =>
                {
                    CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 跳转侧边栏失败。错误码 {errCode}。{errMsg}");
                    result.TrySetResult(false);
                });
            return result.Task;
        }

        /// <summary>依据抖音场景码及启动来源字段判定是否从侧边栏进入。</summary>
        protected override bool isFromSidebarCore(string scene, string launchFrom, string location) =>
            DouyinSidebarRules.isSidebarEntry(scene, launchFrom, location);

        /// <summary>读取冷启动参数及宿主来源字段并写入初始入口状态。</summary>
        private void captureInitialLaunchScene()
        {
            string scene = string.Empty;
            try
            {
                scene = TT.GetLaunchOptionsSync()?.Scene ?? string.Empty;
            }
            catch (Exception error)
            {
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 读取冷启动参数失败。{error}");
            }

            string launchFrom = string.Empty;
            string location = string.Empty;
            try
            {
                JsonData appInfo = TT.GetAppInfoSync();
                if (appInfo != null && appInfo.IsObject)
                {
                    launchFrom = appInfo.OptGetString("launchFrom", string.Empty);
                    location = appInfo.OptGetString("location", string.Empty);
                }
            }
            catch (Exception error)
            {
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 读取宿主应用信息失败。{error}");
            }

            updateLaunchScene(scene, launchFrom, location);
        }

        /// <summary>注册一次抖音切回前台回调，用于刷新侧边栏复访场景。</summary>
        private void subscribeAppLifeCycle()
        {
            if (m_lifeCycleSubscribed)
            {
                return;
            }

            try
            {
                TTAppLifeCycle lifeCycle = TT.GetAppLifeCycle();
                if (lifeCycle == null)
                {
                    CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 无法获取生命周期管理器，未注册切回前台监听。");
                    return;
                }

                lifeCycle.OnShow += handleAppShow;
                m_lifeCycleSubscribed = true;
            }
            catch (Exception error)
            {
                CoreLog.Warning(LogCategory.Platform, $"{logPrefix} 注册切回前台监听失败。{error}");
            }
        }

        /// <summary>响应抖音切回前台回调，更新入口场景并通知业务层。</summary>
        private void handleAppShow(Dictionary<string, object> param)
        {
            DouyinSidebarRules.extractShowFields(param, out string scene, out string launchFrom, out string location);
            notifyShow(scene, launchFrom, location);
        }

        /// <summary>按用户主动发起的登录请求取得抖音登录码。</summary>
        protected override Task<string> loginCoreAsync() => requestLoginAsync(true);

        protected override Task<string> loginSilentlyAsync() => requestLoginAsync(false);

        private static Task<string> requestLoginAsync(bool forceLogin)
        {
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            TT.Login((code, _, _) =>
            {
                if (string.IsNullOrEmpty(code))
                    result.TrySetException(new InvalidOperationException("抖音 SDK 未返回登录码。"));
                else
                    result.TrySetResult(code);
            }, error => result.TrySetException(new InvalidOperationException($"抖音登录失败。{error}")), forceLogin);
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
