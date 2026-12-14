using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Platform.Tests.EditMode
{
    /// <summary>验证四端入口、初始化顺序和广告结果。</summary>
    public sealed class PlatformEditModeTests
    {
        private readonly List<string> m_messages = new List<string>();
        private LogConfig m_logConfig;

        /// <summary>通过可控任务模拟小游戏 SDK 完成初始化和广告。</summary>
        private sealed class TestPlatform : PlatformBase
        {
            public readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>();
            public readonly TaskCompletionSource<bool> ad = new TaskCompletionSource<bool>();
            public int initializeCalls;
            public int loginCalls;
            public int adCalls;
            public int checkSidebarCalls;
            public int navigateSidebarCalls;
            public string loginError;
            public Func<Task<bool>> rewardPlayback;
            public Func<Task<bool>> interstitial;
            public Func<Task<bool>> checkSidebar;
            public Func<Task<bool>> navigateSidebar;
            public bool useDouyinSidebarRules;

            /// <summary>模拟指定渠道。</summary>
            public TestPlatform(PlatformType type) : base(type) { }

            /// <summary>记录原生初始化次数。</summary>
            protected override Task initializeSdkAsync()
            {
                initializeCalls++;
                return ready.Task;
            }

            /// <summary>在初始化之后返回固定的登录码。</summary>
            protected override Task<string> loginCoreAsync()
            {
                loginCalls++;
                return loginError == null
                    ? Task.FromResult("test-code")
                    : Task.FromException<string>(new InvalidOperationException(loginError));
            }

            /// <summary>记录当前正在播放的广告。</summary>
            protected override Task<bool> showRewardAdCoreAsync()
            {
                adCalls++;
                return rewardPlayback?.Invoke() ?? ad.Task;
            }

            /// <summary>由测试提供插屏广告的异步行为。</summary>
            protected override Task<bool> showInterstitialAdCoreAsync() =>
                interstitial?.Invoke() ?? base.showInterstitialAdCoreAsync();

            /// <summary>由测试提供侧边栏可用性查询行为。</summary>
            protected override Task<bool> checkSidebarAvailableCoreAsync()
            {
                checkSidebarCalls++;
                return checkSidebar?.Invoke() ?? base.checkSidebarAvailableCoreAsync();
            }

            /// <summary>由测试提供侧边栏跳转行为。</summary>
            protected override Task<bool> navigateToSidebarCoreAsync()
            {
                navigateSidebarCalls++;
                return navigateSidebar?.Invoke() ?? base.navigateToSidebarCoreAsync();
            }

            /// <summary>按需启用抖音侧边栏判定规则。</summary>
            protected override bool isFromSidebarCore(string scene, string launchFrom, string location) =>
                useDouyinSidebarRules
                    ? DouyinSidebarRules.isSidebarEntry(scene, launchFrom, location)
                    : base.isFromSidebarCore(scene, launchFrom, location);

            /// <summary>模拟冷启动阶段采集场景信息。</summary>
            public void simulateLaunch(string scene, string launchFrom = null, string location = null) =>
                updateLaunchScene(scene, launchFrom, location);

            /// <summary>模拟从后台切回前台并刷新场景信息。</summary>
            public void simulateShow(string scene, string launchFrom = null, string location = null) =>
                notifyShow(scene, launchFrom, location);
        }

        /// <summary>为单个测试会话配置并捕获平台日志。</summary>
        [SetUp]
        public void setUp()
        {
            PlatformManager.reset();
            m_logConfig = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(m_logConfig);
            m_messages.Clear();
            Application.logMessageReceived += captureLog;
        }

        /// <summary>解除平台日志捕获并清理测试配置。</summary>
        [TearDown]
        public void tearDown()
        {
            Application.logMessageReceived -= captureLog;
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(m_logConfig);
            PlatformManager.reset();
        }

        /// <summary>只收集被测平台发出的日志。</summary>
        private void captureLog(string message, string _, LogType __)
        {
            if (message.StartsWith("[Core.Platform] ", StringComparison.Ordinal)) m_messages.Add(message);
        }

        /// <summary>Windows 和 Web 分别取得对应实例并保留已确认的模拟行为。</summary>
        [TestCase(PlatformType.Windows, typeof(PlatformWindows))]
        [TestCase(PlatformType.Web, typeof(PlatformWeb))]
        public void desktopResults(PlatformType type, Type expected)
        {
            AppConfig.register(new AppConfigItem(1, "主包"));
            AppConfig.setCurrentGameID(1);
            PlatformManager.initializeFromAppConfigAsync(type, null).GetAwaiter().GetResult();
            Assert.That(PlatformManager.instance.GetType(), Is.EqualTo(expected));
            Assert.That(PlatformManager.instance.showRewardAdAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(PlatformManager.instance.showInterstitialAdAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(PlatformManager.instance.checkSidebarAvailableAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(PlatformManager.instance.navigateToSidebarAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(PlatformManager.instance.isFromSidebar(), Is.False);
            Assert.That(PlatformManager.instance.EnterScene, Is.EqualTo(string.Empty));
            Assert.Throws<NotSupportedException>(() => PlatformManager.instance.loginAsync().GetAwaiter().GetResult());
        }

        /// <summary>两个小游戏渠道都使用原生工厂，缺少 SDK 时提示设置错误。</summary>
        [TestCase(PlatformType.Wechat)]
        [TestCase(PlatformType.Douyin)]
        public void selectsOnlyRegisteredChannel(PlatformType type)
        {
            var config = new AppConfigItem(1, "主包");
            AppConfig.register(config);
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeFromAppConfigAsync(type, 1));
            var platform = new TestPlatform(type);
            PlatformManager.register(type, provided =>
            {
                Assert.That(provided, Is.SameAs(config));
                return platform;
            });
            PlatformManager.initializeFromAppConfigAsync(type, 1);
            Assert.That(PlatformManager.instance, Is.SameAs(platform));
        }

        [Test]
        public void registersVariantsAndResetsTheSelectionForANewSession()
        {
            var first = new AppConfigItem(1, "主包");
            var second = new AppConfigItem(2, "马甲包");

            Assert.Throws<InvalidOperationException>(() => AppConfig.getAppConfig());
            Assert.Throws<ArgumentOutOfRangeException>(() => AppConfig.register(new AppConfigItem(0, "无效包")));
            AppConfig.register(first);
            AppConfig.register(second);
            Assert.That(Assert.Throws<InvalidOperationException>(() => AppConfig.register(first)).Message, Does.Contain("gameID 1"));
            Assert.That(Assert.Throws<InvalidOperationException>(() => AppConfig.setCurrentGameID(3)).Message, Does.Contain("gameID 3"));

            AppConfig.setCurrentGameID(1);
            Assert.That(AppConfig.getAppConfig(), Is.SameAs(first));
            AppConfig.setCurrentGameID(2);
            Assert.That(AppConfig.getGameID(), Is.EqualTo(2));
            Assert.That(AppConfig.getAppConfig(), Is.SameAs(second));

            PlatformManager.reset();
            Assert.Throws<InvalidOperationException>(() => AppConfig.getGameID());
            Assert.Throws<InvalidOperationException>(() => AppConfig.setCurrentGameID(2));
            Assert.DoesNotThrow(() => AppConfig.register(second));
        }

        /// <summary>平台初始化按 Game ID 选取完整配置地址，留空不影响启动。</summary>
        [TestCase(1, "https://example.com/main.json?channel=wx")]
        [TestCase(2, "https://example.com/variant.json")]
        [TestCase(3, "")]
        public void selectsOptionalConfigUrl(int gameID, string expected)
        {
            AppConfig.register(new AppConfigItem(1, "主包", configUrl: "https://example.com/main.json?channel=wx"));
            AppConfig.register(new AppConfigItem(2, "马甲包", configUrl: "https://example.com/variant.json"));
            AppConfig.register(new AppConfigItem(3, "无远程配置"));
            AppConfig.setCurrentGameID(gameID);
            PlatformManager.initializeAsync().GetAwaiter().GetResult();

            var selected = AppConfig.getAppConfig();
            Assert.That(selected.configUrl, Is.EqualTo(expected));
            var reloaded = JsonUtility.FromJson<AppConfigItem>(JsonUtility.ToJson(selected));
            Assert.That(reloaded.configUrl, Is.EqualTo(expected));
        }

        /// <summary>每个渠道从选中的马甲读取自己的激励和插屏广告位。</summary>
        [TestCase(PlatformType.Wechat, 1, "wx-a", "wx-interstitial-a")]
        [TestCase(PlatformType.Wechat, 2, "wx-b", "wx-interstitial-b")]
        [TestCase(PlatformType.Douyin, 1, "tt-a", "tt-interstitial-a")]
        [TestCase(PlatformType.Douyin, 2, "tt-b", "tt-interstitial-b")]
        public void combinesThePackagedGameIDWithTheActiveChannel(PlatformType type, int gameID,
            string rewardId, string interstitialId)
        {
            AppConfig.register(new AppConfigItem(1, "主包",
                "wx-a", "wx-interstitial-a", "tt-a", "tt-interstitial-a", configUrl: "https://example.com/1.json"));
            AppConfig.register(new AppConfigItem(2, "马甲包",
                "wx-b", "wx-interstitial-b", "tt-b", "tt-interstitial-b", configUrl: "https://example.com/2.json"));
            var platform = new TestPlatform(type);
            PlatformManager.register(type, config =>
            {
                Assert.That(type == PlatformType.Wechat ? config.wechatRewardedAdUnitId : config.douyinRewardedAdUnitId,
                    Is.EqualTo(rewardId));
                Assert.That(type == PlatformType.Wechat ? config.wechatInterstitialAdUnitId : config.douyinInterstitialAdUnitId,
                    Is.EqualTo(interstitialId));
                return platform;
            });

            Task initialization = PlatformManager.initializeFromAppConfigAsync(type, gameID);
            Assert.That(AppConfig.getGameID(), Is.EqualTo(gameID));
            Assert.That(AppConfig.getAppConfig().configUrl, Is.EqualTo($"https://example.com/{gameID}.json"));
            Assert.That(PlatformManager.instance, Is.SameAs(platform));
            Assert.That(PlatformManager.initializeFromAppConfigAsync(type, gameID), Is.SameAs(initialization));
            Assert.That(platform.initializeCalls, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => AppConfig.setCurrentGameID(gameID == 1 ? 2 : 1));
            platform.ready.SetResult(true);
        }

        /// <summary>旧版嵌套广告位在 Unity 反序列化后仍可从马甲配置直接读取。</summary>
        [Test]
        public void migratesSerializedAdUnitIds()
        {
            const string serialized = @"{
                ""m_gameID"": 1,
                ""m_name"": ""主包"",
                ""m_wechatRewardedAdUnitId"": ""wx-new"",
                ""m_platformSettings"": {
                    ""wechatRewardedAdUnitId"": ""wx-old"",
                    ""wechatInterstitialAdUnitId"": ""wx-interstitial"",
                    ""douyinRewardedAdUnitId"": ""tt-reward"",
                    ""douyinInterstitialAdUnitId"": ""tt-interstitial""
                }
            }";

            AppConfigItem config = JsonUtility.FromJson<AppConfigItem>(serialized);
            AppConfigItem reloaded = JsonUtility.FromJson<AppConfigItem>(JsonUtility.ToJson(config));

            Assert.That(reloaded.configUrl, Is.Empty);
            Assert.That(reloaded.wechatRewardedAdUnitId, Is.EqualTo("wx-new"));
            Assert.That(reloaded.wechatInterstitialAdUnitId, Is.EqualTo("wx-interstitial"));
            Assert.That(reloaded.douyinRewardedAdUnitId, Is.EqualTo("tt-reward"));
            Assert.That(reloaded.douyinInterstitialAdUnitId, Is.EqualTo("tt-interstitial"));
        }

        [Test]
        public void rejectsAConflictingOrUnknownPackagedGameIDBeforeCreatingAPlatform()
        {
            AppConfig.register(new AppConfigItem(1, "主包"));
            AppConfig.register(new AppConfigItem(2, "马甲包"));
            var platform = new TestPlatform(PlatformType.Wechat);
            PlatformManager.register(PlatformType.Wechat, _ => platform);

            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeFromAppConfigAsync(PlatformType.Wechat, 3));
            AppConfig.setCurrentGameID(1);
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeFromAppConfigAsync(PlatformType.Wechat, 2));
            Assert.That(platform.initializeCalls, Is.Zero);

            AppConfig.setCurrentGameID(2);
            PlatformManager.initializeFromAppConfigAsync(PlatformType.Wechat, 2);
            Assert.That(platform.initializeCalls, Is.EqualTo(1));
            platform.ready.SetResult(true);
        }

        /// <summary>编辑器使用显式选择的游戏 ID 并复用初始化任务。</summary>
        [Test]
        public void usesExplicitSelectionInTheEditor()
        {
            AppConfig.register(new AppConfigItem(1, "主包"));
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeFromAppConfigAsync(PlatformType.Windows, null));
            AppConfig.setCurrentGameID(1);
            Task initialization = PlatformManager.initializeAsync();
            initialization.GetAwaiter().GetResult();
            Assert.That(PlatformManager.instance.Type, Is.EqualTo(PlatformType.Windows));
            Assert.That(PlatformManager.initializeAsync(), Is.SameAs(initialization));
        }

        /// <summary>微信和抖音只解析一次生效的 ID，并与已有初始化入口共享结果。</summary>
        [TestCase(PlatformType.Wechat, true)]
        [TestCase(PlatformType.Wechat, false)]
        [TestCase(PlatformType.Douyin, true)]
        [TestCase(PlatformType.Douyin, false)]
        public void resolvesOnlyTheSelectedGameID(PlatformType type, bool hasPackagedID)
        {
            int? packagedID = hasPackagedID ? 1 : null;
            int expectedID = hasPackagedID ? 1 : 2;
            var platform = new TestPlatform(type);
            AppConfigItem resolved = null;
            int lookups = 0;
            Func<int, AppConfigItem> resolve = gameID =>
            {
                lookups++;
                Assert.That(gameID, Is.EqualTo(expectedID));
                return resolved = new AppConfigItem(gameID, "马甲包");
            };
            PlatformManager.register(type, config =>
            {
                Assert.That(config, Is.SameAs(resolved));
                return platform;
            });

            Task initialization = PlatformManager.initializeFromAppConfigAsync(type, packagedID, resolve, 2);
            Assert.That(PlatformManager.initializeFromAppConfigAsync(type, packagedID, resolve, 2), Is.SameAs(initialization));
            Assert.That(PlatformManager.initializeFromAppConfigAsync(type, packagedID), Is.SameAs(initialization));
            Assert.DoesNotThrow(() => AppConfig.setCurrentGameID(expectedID));
            Assert.That(AppConfig.getAppConfig(), Is.SameAs(resolved));
            Assert.That(lookups, Is.EqualTo(1));
            Assert.That(platform.initializeCalls, Is.EqualTo(1));
            platform.ready.SetResult(true);
        }

        /// <summary>编辑器使用备用 ID，配置解析失败后可重新发起初始化。</summary>
        [Test]
        public void canRetryAfterInvalidResolvedConfig()
        {
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeAsync(_ => null));
            Assert.Throws<ArgumentOutOfRangeException>(() => PlatformManager.initializeAsync(_ => null, 0));
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeAsync(_ => null, 1));
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeAsync(_ => new AppConfigItem(2, "冲突包"), 1));
            Assert.Throws<InvalidOperationException>(() => AppConfig.getAppConfig());

            PlatformManager.initializeAsync(id => new AppConfigItem(id, "主包"), 1).GetAwaiter().GetResult();
            Assert.That(AppConfig.getGameID(), Is.EqualTo(1));
            Assert.That(PlatformManager.instance.Type, Is.EqualTo(PlatformType.Windows));
        }

        [TestCase("")]
        [TestCase("0")]
        [TestCase("abc")]
        public void rejectsInvalidPackagedGameID(string value)
        {
            Assert.Throws<InvalidOperationException>(() => AppConfig.parseBuildGameID(value));
            Assert.That(AppConfig.parseBuildGameID("2"), Is.EqualTo(2));
        }

        /// <summary>登录和广告等待同一次初始化，两个广告方法共享播放状态。</summary>
        [UnityTest]
        public IEnumerator waitsForInitializationAndBlocksOverlappingAds()
        {
            var platform = new TestPlatform(PlatformType.Wechat);
            PlatformManager.register(PlatformType.Wechat, _ => platform);
            AppConfig.register(new AppConfigItem(1, "主包"));
            Task init = PlatformManager.initializeFromAppConfigAsync(PlatformType.Wechat, 1);
            Assert.That(PlatformManager.initializeFromAppConfigAsync(PlatformType.Wechat, 1), Is.SameAs(init));
            Assert.That(platform.initializeCalls, Is.EqualTo(1));

            Task<string> login = PlatformManager.instance.loginAsync();
            Task<bool> reward = PlatformManager.instance.showRewardAdAsync();
            Task<bool> interstitial = PlatformManager.instance.showInterstitialAdAsync();
            Assert.That(platform.loginCalls, Is.Zero);
            Assert.That(platform.adCalls, Is.Zero);
            Assert.That(interstitial.GetAwaiter().GetResult(), Is.False);
            platform.ready.SetResult(true);

            for (int frame = 0; frame < 60 && (platform.adCalls == 0 || !login.IsCompleted); frame++)
                yield return null;
            Assert.That(platform.adCalls, Is.EqualTo(1));
            Assert.That(login.IsCompleted, Is.True);
            Assert.That(login.GetAwaiter().GetResult(), Is.EqualTo("test-code"));
            Assert.That(m_messages.FindAll(message => message.Contains("SDK 初始化开始。")), Has.Count.EqualTo(1));
            Assert.That(m_messages.FindAll(message => message.Contains("SDK 初始化成功。")), Has.Count.EqualTo(1));
            Assert.That(m_messages, Does.Contain("[Core.Platform] Wechat 插屏广告请求被拒绝。已有广告正在播放。"));
            platform.ad.SetResult(true);
            for (int frame = 0; frame < 60 && !reward.IsCompleted; frame++)
                yield return null;
            Assert.That(reward.IsCompleted, Is.True);
            Assert.That(reward.GetAwaiter().GetResult(), Is.True);
        }

        /// <summary>完整和提前关闭采用首次结果，后续回调不会改变结算。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void firstCloseWins(bool fullyWatched)
        {
            var playback = new AdPlayback(PlatformType.Douyin, "激励广告");
            int detachCount = 0;
            Task<bool> result = playback.play(request =>
            {
                request.initialize("ad-id", () => new object());
                request.onComplete(() => detachCount++);
                request.beginShow();
                request.submitted();
                request.loaded();
                request.loaded();
            });
            playback.closeReward(fullyWatched);
            playback.closeReward(!fullyWatched);
            playback.fail("重复错误");
            Assert.That(result.GetAwaiter().GetResult(), Is.EqualTo(fullyWatched));
            Assert.That(detachCount, Is.EqualTo(1));
            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Douyin 激励广告初始化开始。",
                "[Core.Platform] Douyin 激励广告初始化成功。",
                "[Core.Platform] Douyin 激励广告展示开始。",
                "[Core.Platform] Douyin 激励广告展示请求已提交。",
                "[Core.Platform] Douyin 激励广告加载完成。",
                "[Core.Platform] Douyin 激励广告展示成功。",
                fullyWatched ? "[Core.Platform] Douyin 激励广告看完。" : "[Core.Platform] Douyin 激励广告取消。"
            }));
        }

        /// <summary>原生失败先到时广告保持失败，迟到的关闭结果不会发放奖励。</summary>
        [Test]
        public void failureWinsOverLateClose()
        {
            var playback = new AdPlayback(PlatformType.Wechat, "激励广告");
            Task<bool> result = playback.play(request =>
            {
                request.beginShow();
                request.fail("展示失败。错误码 1004。广告暂不可用。");
            });
            playback.closeReward(true);
            playback.shown();
            Assert.That(result.GetAwaiter().GetResult(), Is.False);
            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Wechat 激励广告展示开始。",
                "[Core.Platform] Wechat 激励广告展示失败。错误码 1004。广告暂不可用。"
            }));
        }

        /// <summary>插屏关闭时只记录一次展示成功和已关闭。</summary>
        [Test]
        public void interstitialLogsShownAndClosedOnce()
        {
            var playback = new AdPlayback(PlatformType.Wechat, "插屏广告");
            Task<bool> result = playback.play(request =>
            {
                request.beginShow();
                request.shown();
                request.closeInterstitial();
            });
            playback.closeInterstitial();
            Assert.That(result.GetAwaiter().GetResult(), Is.True);
            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Wechat 插屏广告展示开始。",
                "[Core.Platform] Wechat 插屏广告展示成功。",
                "[Core.Platform] Wechat 插屏广告已关闭。"
            }));
        }

        /// <summary>提前准备只创建实例，展示时复用有效实例或重新创建失败实例。</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void preparedAdIsUsedOnceOrRecreatedAfterFailure(bool preparationFailed)
        {
            AdPlayback displaying = null;
            int creations = 0;
            int cleanups = 0;
            Func<AdPlayback, Action> setup = request =>
            {
                creations++;
                request.onComplete(() => cleanups++);
                return () => displaying = request;
            };
            var prepared = new AdPlayback(PlatformType.Douyin, "插屏广告").prepare(setup);
            AdPlayback first = prepared;
            if (preparationFailed) prepared.fail("预初始化失败。");

            Assert.That(creations, Is.EqualTo(1));
            Assert.That(displaying, Is.Null);

            Task<bool> result = AdPlayback.playPrepared(ref prepared, PlatformType.Douyin, "插屏广告", setup);
            Assert.That(prepared, Is.Null);
            Assert.That(result.IsCompleted, Is.False);
            Assert.That(ReferenceEquals(displaying, first), Is.EqualTo(!preparationFailed));
            Assert.That(creations, Is.EqualTo(preparationFailed ? 2 : 1));

            displaying.closeInterstitial();
            Assert.That(result.GetAwaiter().GetResult(), Is.True);
            Assert.That(cleanups, Is.EqualTo(creations));
        }

        /// <summary>抖音插屏没有回调时超时，解除监听并允许发起下一次广告请求。</summary>
        [UnityTest]
        public IEnumerator interstitialTimeoutReleasesPlatformForNextRequest()
        {
            var platform = new TestPlatform(PlatformType.Douyin);
            platform.ready.SetResult(true);
            var playback = new AdPlayback(PlatformType.Douyin, "插屏广告");
            int detached = 0;
            platform.interstitial = () => playback.play(request =>
            {
                request.onComplete(() => detached++);
                request.waitForCallback(0.05, "等待 SDK 加载或展示回调超时。");
            });
            Task<bool> first = platform.showInterstitialAdAsync();
            Assert.That(first.IsCompleted, Is.False);

            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (!first.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(first.IsCompleted, Is.True);
            Assert.That(first.GetAwaiter().GetResult(), Is.False);
            Assert.That(detached, Is.EqualTo(1));
            playback.closeInterstitial();
            Assert.That(m_messages.FindAll(message => message.Contains("等待 SDK 加载或展示回调超时。")), Has.Count.EqualTo(1));
            Assert.That(m_messages, Does.Not.Contain("[Core.Platform] Douyin 插屏广告已关闭。"));

            platform.interstitial = () => Task.FromResult(true);
            Assert.That(platform.showInterstitialAdAsync().GetAwaiter().GetResult(), Is.True);
        }

        /// <summary>激励广告重试时继续等待，收到 SDK 错误后才释放请求。</summary>
        [UnityTest]
        public IEnumerator rewardedRetryWaitsForSdkFailure()
        {
            var platform = new TestPlatform(PlatformType.Douyin);
            platform.ready.SetResult(true);
            int detached = 0;
            platform.rewardPlayback = () => new AdPlayback(PlatformType.Douyin, "激励广告").play(request =>
            {
                request.onComplete(() => detached++);
                request.fail("SDK 回调失败。错误码 1002。");
            });
            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.False);

            var retry = new AdPlayback(PlatformType.Douyin, "激励广告");
            platform.rewardPlayback = () => retry.play(request =>
            {
                request.onComplete(() => detached++);
                request.loaded();
            });
            Task<bool> pending = platform.showRewardAdAsync();
            yield return null;
            Assert.That(pending.IsCompleted, Is.False);

            retry.fail("SDK 回调失败。错误码 1002。");
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (!pending.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(pending.IsCompleted, Is.True);
            Assert.That(pending.GetAwaiter().GetResult(), Is.False);
            Assert.That(detached, Is.EqualTo(2));
            retry.closeReward(true);
            Assert.That(m_messages, Does.Not.Contain("[Core.Platform] Douyin 激励广告看完。"));

            platform.rewardPlayback = () => Task.FromResult(true);
            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(platform.adCalls, Is.EqualTo(3));
        }

        /// <summary>SDK 抛出异步异常时及时返回失败，无需等待关闭回调或超时。</summary>
        [UnityTest]
        public IEnumerator asynchronousSdkExceptionReleasesInterstitialRequest()
        {
            var platform = new TestPlatform(PlatformType.Douyin);
            platform.ready.SetResult(true);
            var playback = new AdPlayback(PlatformType.Douyin, "插屏广告");
            int detached = 0;
            platform.interstitial = () => playback.play(request =>
            {
                request.onComplete(() => detached++);
                request.waitForCallback(15, "等待 SDK 回调超时。");
                request.observeSdkExceptions(() => _ = invokeSdkAfterCreateAsync());
            });

            LogAssert.Expect(LogType.Warning, new Regex("SDK 异步异常。System.InvalidOperationException: interstitial ad is not created"));
            SynchronizationContext original = SynchronizationContext.Current;
            Task<bool> first = platform.showInterstitialAdAsync();
            Assert.That(SynchronizationContext.Current, Is.SameAs(original));
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (!first.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(first.IsCompleted, Is.True);
            Assert.That(first.GetAwaiter().GetResult(), Is.False);
            Assert.That(detached, Is.EqualTo(1));
            var failures = m_messages.FindAll(message => message.Contains("SDK 异步异常。"));
            Assert.That(failures, Has.Count.EqualTo(1));
            Assert.That(failures[0], Does.Contain(nameof(throwSdkErrorAfterYield)));
            Assert.That(m_messages, Does.Not.Contain("[Core.Platform] Douyin 插屏广告等待 SDK 回调超时。"));

            platform.interstitial = () => Task.FromResult(true);
            Assert.That(platform.showInterstitialAdAsync().GetAwaiter().GetResult(), Is.True);
        }

        /// <summary>模拟等待 SDK 提交创建后再调用展示。</summary>
        private static async Task invokeSdkAfterCreateAsync()
        {
            await Task.Yield();
            throwSdkErrorAfterYield();
        }

        /// <summary>模拟广告 SDK 在异步 void 调用返回后抛出异常。</summary>
        private static async void throwSdkErrorAfterYield()
        {
            await Task.Yield();
            throw new InvalidOperationException("interstitial ad is not created");
        }

        /// <summary>加载后开始展示会替换加载计时，实际关闭前不会被旧的超时打断。</summary>
        [UnityTest]
        public IEnumerator newAdStageReplacesPreviousTimeout()
        {
            var playback = new AdPlayback(PlatformType.Douyin, "插屏广告");
            Task<bool> result = playback.play(request =>
            {
                request.waitForCallback(0.03, "加载超时。");
                request.waitForCallback(3, "关闭超时。");
            });

            double afterLoadDeadline = Time.realtimeSinceStartupAsDouble + 0.08;
            while (Time.realtimeSinceStartupAsDouble < afterLoadDeadline) yield return null;
            Assert.That(result.IsCompleted, Is.False);
            playback.closeInterstitial();
            Assert.That(result.GetAwaiter().GetResult(), Is.True);
            Assert.That(m_messages.FindAll(message => message.Contains("超时。")), Is.Empty);
        }

        /// <summary>初始化失败既给出原因也结算广告请求。</summary>
        [Test]
        public void missingAdUnitLogsInitializationFailure()
        {
            var playback = new AdPlayback(PlatformType.Wechat, "激励广告");
            Task<bool> result = playback.play(request => request.initialize<object>("", () => new object()));
            Assert.That(result.GetAwaiter().GetResult(), Is.False);
            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Wechat 激励广告初始化开始。",
                "[Core.Platform] Wechat 激励广告初始化失败。未配置广告位 ID。"
            }));
        }

        /// <summary>SDK 初始化堆栈只输出一次，广告与登录仍分别报告失败原因。</summary>
        [Test]
        public void failedSdkInitializationExplainsAdFailure()
        {
            var platform = new TestPlatform(PlatformType.Wechat);
            platform.ready.SetException(new InvalidOperationException("SDK 连接失败"));
            LogAssert.Expect(LogType.Warning, new Regex("SDK 初始化失败。System.InvalidOperationException: SDK 连接失败"));

            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.False);
            Assert.Throws<InvalidOperationException>(() => platform.loginAsync().GetAwaiter().GetResult());
            Assert.That(platform.adCalls, Is.Zero);
            Assert.That(platform.loginCalls, Is.Zero);
            Assert.That(platform.initializeCalls, Is.EqualTo(1));
            var exceptionLogs = m_messages.FindAll(message => message.Contains("System.InvalidOperationException"));
            Assert.That(exceptionLogs, Has.Count.EqualTo(1));
            Assert.That(exceptionLogs[0], Does.Contain("initializeCoreAsync"));
            Assert.That(m_messages, Does.Contain("[Core.Platform] Wechat 激励广告请求失败。SDK 连接失败"));
            Assert.That(m_messages, Does.Contain("[Core.Platform] Wechat 登录失败。SDK 连接失败"));
        }

        /// <summary>登录终态只记录成功状态或明确的失败原因。</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void loginLogsStartAndOutcome(bool success)
        {
            var platform = new TestPlatform(PlatformType.Wechat) { loginError = success ? null : "SDK 错误码 400" };
            platform.ready.SetResult(true);
            platform.initializeAsync().GetAwaiter().GetResult();
            m_messages.Clear();

            if (success) Assert.That(platform.loginAsync().GetAwaiter().GetResult(), Is.EqualTo("test-code"));
            else Assert.Throws<InvalidOperationException>(() => platform.loginAsync().GetAwaiter().GetResult());

            Assert.That(m_messages, Has.Count.EqualTo(2));
            Assert.That(m_messages[0], Is.EqualTo("[Core.Platform] Wechat 登录开始。"));
            if (success) Assert.That(m_messages[1], Is.EqualTo("[Core.Platform] Wechat 登录成功。"));
            else Assert.That(m_messages[1], Does.StartWith("[Core.Platform] Wechat 登录失败。System.InvalidOperationException: SDK 错误码 400"));
        }

        /// <summary>单独使用 Platform 开关过滤初始化、登录和广告日志。</summary>
        [Test]
        public void platformToggleFiltersAllPlatformLogs()
        {
            m_logConfig.SetEnabled(LogCategory.Platform, false);
            m_logConfig.SetAlwaysLogErrors(false);
            var platform = new TestPlatform(PlatformType.Wechat);
            platform.ready.SetResult(true);
            platform.ad.SetResult(true);

            Assert.That(platform.loginAsync().GetAwaiter().GetResult(), Is.EqualTo("test-code"));
            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(platform.checkSidebarAvailableAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(platform.navigateToSidebarAsync().GetAwaiter().GetResult(), Is.False);
            platform.simulateLaunch("021036");
            platform.simulateShow("021036", "homepage", "sidebar_card");
            new AdPlayback(PlatformType.Wechat, "插屏广告").play(request => request.closeInterstitial());
            new AdPlayback(PlatformType.Wechat, "插屏广告").play(_ => throw new InvalidOperationException("SDK 调用失败"));
            Assert.That(m_messages, Is.Empty);
        }

        /// <summary>侧边栏查询与跳转会等待初始化完成，并在异常或初始化失败时安全降级为 false。</summary>
        [UnityTest]
        public IEnumerator sidebarCallsWaitForInitializationAndDegradeSafely()
        {
            var platform = new TestPlatform(PlatformType.Douyin)
            {
                checkSidebar = () => Task.FromResult(true),
                navigateSidebar = () => Task.FromResult(true)
            };

            Task<bool> available = platform.checkSidebarAvailableAsync();
            Task<bool> navigated = platform.navigateToSidebarAsync();
            Assert.That(platform.checkSidebarCalls, Is.Zero);
            Assert.That(platform.navigateSidebarCalls, Is.Zero);

            platform.ready.SetResult(true);
            for (int frame = 0; frame < 60 && (!available.IsCompleted || !navigated.IsCompleted); frame++)
                yield return null;

            Assert.That(available.GetAwaiter().GetResult(), Is.True);
            Assert.That(navigated.GetAwaiter().GetResult(), Is.True);
            Assert.That(platform.checkSidebarCalls, Is.EqualTo(1));
            Assert.That(platform.navigateSidebarCalls, Is.EqualTo(1));

            platform.checkSidebar = () => Task.FromException<bool>(new InvalidOperationException("CheckScene 异常"));
            platform.navigateSidebar = () => throw new InvalidOperationException("Navigate 异常");
            Assert.That(platform.checkSidebarAvailableAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(platform.navigateToSidebarAsync().GetAwaiter().GetResult(), Is.False);

            var failedInitPlatform = new TestPlatform(PlatformType.Douyin);
            failedInitPlatform.ready.SetException(new InvalidOperationException("SDK 初始化失败"));
            LogAssert.Expect(LogType.Warning, new Regex("SDK 初始化失败"));
            Assert.That(failedInitPlatform.checkSidebarAvailableAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(failedInitPlatform.navigateToSidebarAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(failedInitPlatform.checkSidebarCalls, Is.Zero);
            Assert.That(failedInitPlatform.navigateSidebarCalls, Is.Zero);
        }

        /// <summary>冷启动只记录状态不触发 onShow；回前台整体刷新状态并隔离单个监听者异常。</summary>
        [Test]
        public void launchAndOnShowRefreshSidebarStateAndIsolateListenerErrors()
        {
            var platform = new TestPlatform(PlatformType.Douyin) { useDouyinSidebarRules = true };
            var received = new List<PlatformShowInfo>();
            platform.onShow += info => received.Add(info);

            platform.simulateLaunch("021036");
            Assert.That(platform.EnterScene, Is.EqualTo("021036"));
            Assert.That(platform.isFromSidebar(), Is.True);
            Assert.That(platform.LastShowInfo.IsFromSidebar, Is.True);
            Assert.That(received, Is.Empty);

            platform.simulateShow("021002");
            Assert.That(platform.EnterScene, Is.EqualTo("021002"));
            Assert.That(platform.isFromSidebar(), Is.False);
            Assert.That(received, Has.Count.EqualTo(1));
            Assert.That(received[0].Scene, Is.EqualTo("021002"));
            Assert.That(received[0].IsFromSidebar, Is.False);

            bool secondListenerCalled = false;
            platform.onShow += _ => throw new InvalidOperationException("业务回调异常");
            platform.onShow += info => secondListenerCalled = info.IsFromSidebar;

            LogAssert.Expect(LogType.Error, new Regex("处理切回前台事件失败。System.InvalidOperationException: 业务回调异常"));
            platform.simulateShow("999999", "homepage", "sidebar_card");

            Assert.That(platform.EnterScene, Is.EqualTo("999999"));
            Assert.That(platform.LastShowInfo.LaunchFrom, Is.EqualTo("homepage"));
            Assert.That(platform.LastShowInfo.Location, Is.EqualTo("sidebar_card"));
            Assert.That(platform.isFromSidebar(), Is.True);
            Assert.That(secondListenerCalled, Is.True);
            Assert.That(received, Has.Count.EqualTo(2));
            Assert.That(received[1].IsFromSidebar, Is.True);
        }

        /// <summary>验证抖音侧边栏场景码集合与官方 launchFrom/location 双条件并集规则。</summary>
        [TestCase("021001", null, null, true)]
        [TestCase("021036", null, null, true)]
        [TestCase("101001", null, null, true)]
        [TestCase("101036", null, null, true)]
        [TestCase(" 021036 ", "", "", true)]
        [TestCase("021002", "homepage", "sidebar_card", true)]
        [TestCase("", "homepage", "sidebar_card", true)]
        [TestCase("021002", "homepage", "other_card", false)]
        [TestCase("021002", "other", "sidebar_card", false)]
        [TestCase("021002", null, null, false)]
        [TestCase("", "", "", false)]
        [TestCase(null, null, null, false)]
        public void douyinSidebarRulesEvaluateKnownScenesAndOfficialLaunchLocation(
            string scene, string launchFrom, string location, bool expected)
        {
            Assert.That(DouyinSidebarRules.isSidebarEntry(scene, launchFrom, location), Is.EqualTo(expected));
        }

        /// <summary>验证 TTSDK OnShow 字典提取逻辑兼容缺失键、下划线回退及非字符串值。</summary>
        [Test]
        public void douyinSidebarExtractShowFieldsHandlesMissingAndMixedValues()
        {
            DouyinSidebarRules.extractShowFields(null, out string scene, out string launchFrom, out string location);
            Assert.That(scene, Is.EqualTo(string.Empty));
            Assert.That(launchFrom, Is.EqualTo(string.Empty));
            Assert.That(location, Is.EqualTo(string.Empty));

            var standard = new Dictionary<string, object>
            {
                ["scene"] = "021036",
                ["launchFrom"] = "homepage",
                ["location"] = "sidebar_card"
            };
            DouyinSidebarRules.extractShowFields(standard, out scene, out launchFrom, out location);
            Assert.That(scene, Is.EqualTo("021036"));
            Assert.That(launchFrom, Is.EqualTo("homepage"));
            Assert.That(location, Is.EqualTo("sidebar_card"));

            var fallback = new Dictionary<string, object>
            {
                ["scene"] = 21036,
                ["launch_from"] = "homepage",
                ["location"] = null
            };
            DouyinSidebarRules.extractShowFields(fallback, out scene, out launchFrom, out location);
            Assert.That(scene, Is.EqualTo("21036"));
            Assert.That(launchFrom, Is.EqualTo("homepage"));
            Assert.That(location, Is.EqualTo(string.Empty));
        }
    }
}
