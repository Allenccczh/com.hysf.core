using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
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
            public string loginError;
            public Func<Task<bool>> rewardPlayback;
            public Func<Task<bool>> interstitial;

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
        }

        /// <summary>为单个测试会话配置并捕获平台日志。</summary>
        [SetUp]
        public void setUp()
        {
            PlatformManager.reset();
            m_logConfig = ScriptableObject.CreateInstance<LogConfig>();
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
            PlatformManager.initializeAsync(type, new PlatformSettings()).GetAwaiter().GetResult();
            Assert.That(PlatformManager.instance.GetType(), Is.EqualTo(expected));
            Assert.That(PlatformManager.instance.showRewardAdAsync().GetAwaiter().GetResult(), Is.True);
            Assert.That(PlatformManager.instance.showInterstitialAdAsync().GetAwaiter().GetResult(), Is.False);
            Assert.Throws<NotSupportedException>(() => PlatformManager.instance.loginAsync().GetAwaiter().GetResult());
        }

        /// <summary>两个小游戏渠道都使用原生工厂，缺少 SDK 时提示设置错误。</summary>
        [TestCase(PlatformType.Wechat)]
        [TestCase(PlatformType.Douyin)]
        public void selectsOnlyRegisteredChannel(PlatformType type)
        {
            var settings = new PlatformSettings();
            Assert.Throws<InvalidOperationException>(() => PlatformManager.initializeAsync(type, settings));
            var platform = new TestPlatform(type);
            PlatformManager.register(type, provided =>
            {
                Assert.That(provided, Is.SameAs(settings));
                return platform;
            });
            PlatformManager.initializeAsync(type, settings);
            Assert.That(PlatformManager.instance, Is.SameAs(platform));
        }

        /// <summary>登录和广告等待同一次初始化，两个广告方法共享播放状态。</summary>
        [UnityTest]
        public IEnumerator waitsForInitializationAndBlocksOverlappingAds()
        {
            var platform = new TestPlatform(PlatformType.Wechat);
            PlatformManager.register(PlatformType.Wechat, _ => platform);
            var settings = new PlatformSettings();
            Task init = PlatformManager.initializeAsync(PlatformType.Wechat, settings);
            Assert.That(PlatformManager.initializeAsync(PlatformType.Wechat, settings), Is.SameAs(init));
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

        /// <summary>SDK 没有回调时结束等待，解除监听，并允许业务发起下一次广告请求。</summary>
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
                request.waitForCallback(0.05, "等待 SDK 加载回调超时。");
            });
            Task<bool> first = platform.showInterstitialAdAsync();
            Assert.That(first.IsCompleted, Is.False);

            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (!first.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(first.IsCompleted, Is.True);
            Assert.That(first.GetAwaiter().GetResult(), Is.False);
            Assert.That(detached, Is.EqualTo(1));
            playback.closeInterstitial();
            Assert.That(m_messages.FindAll(message => message.Contains("等待 SDK 加载回调超时。")), Has.Count.EqualTo(1));
            Assert.That(m_messages, Does.Not.Contain("[Core.Platform] Douyin 插屏广告已关闭。"));

            platform.interstitial = () => Task.FromResult(true);
            Assert.That(platform.showInterstitialAdAsync().GetAwaiter().GetResult(), Is.True);
        }

        /// <summary>激励广告先收到 SDK 错误，重试无回调时也能失败解锁。</summary>
        [UnityTest]
        public IEnumerator rewardedErrorAndSilentRetryBothCompleteWithoutReward()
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
                request.waitForCallback(0.05, "等待 SDK 展示结果或关闭回调超时。");
            });
            Task<bool> pending = platform.showRewardAdAsync();
            Assert.That(pending.IsCompleted, Is.False);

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

            SynchronizationContext original = SynchronizationContext.Current;
            Task<bool> first = platform.showInterstitialAdAsync();
            Assert.That(SynchronizationContext.Current, Is.SameAs(original));
            double deadline = Time.realtimeSinceStartupAsDouble + 3;
            while (!first.IsCompleted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Assert.That(first.IsCompleted, Is.True);
            Assert.That(first.GetAwaiter().GetResult(), Is.False);
            Assert.That(detached, Is.EqualTo(1));
            Assert.That(m_messages.FindAll(message => message.Contains("SDK 异步异常。interstitial ad is not created")),
                Has.Count.EqualTo(1));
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

        /// <summary>广告在 SDK 初始化失败时记录请求失败，保留 SDK 原因。</summary>
        [Test]
        public void failedSdkInitializationExplainsAdFailure()
        {
            var platform = new TestPlatform(PlatformType.Wechat);
            platform.ready.SetException(new InvalidOperationException("SDK 连接失败"));

            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.False);
            Assert.That(platform.adCalls, Is.Zero);
            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Wechat 激励广告请求开始。",
                "[Core.Platform] Wechat SDK 初始化开始。",
                "[Core.Platform] Wechat SDK 初始化失败。SDK 连接失败",
                "[Core.Platform] Wechat 激励广告请求失败。SDK 连接失败"
            }));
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

            Assert.That(m_messages, Is.EqualTo(new[]
            {
                "[Core.Platform] Wechat 登录开始。",
                success ? "[Core.Platform] Wechat 登录成功。" : "[Core.Platform] Wechat 登录失败。SDK 错误码 400"
            }));
        }

        /// <summary>单独使用 Platform 开关过滤初始化、登录和广告日志。</summary>
        [Test]
        public void platformToggleFiltersAllPlatformLogs()
        {
            typeof(LogConfig).GetField("platformEnabled", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(m_logConfig, false);
            var platform = new TestPlatform(PlatformType.Wechat);
            platform.ready.SetResult(true);
            platform.ad.SetResult(true);

            Assert.That(platform.loginAsync().GetAwaiter().GetResult(), Is.EqualTo("test-code"));
            Assert.That(platform.showRewardAdAsync().GetAwaiter().GetResult(), Is.True);
            new AdPlayback(PlatformType.Wechat, "插屏广告").play(request => request.closeInterstitial());
            Assert.That(m_messages, Is.Empty);
        }
    }
}
