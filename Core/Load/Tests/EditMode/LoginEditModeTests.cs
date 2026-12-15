using System;
using System.Threading.Tasks;
using Core.Common.Commands;
using Core.Config;
using Core.Common.Modules;
using Core.Logging;
using Core.Login;
using Core.Net;
using Core.Platform;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Core.Loading.Tests.EditMode
{
    /// <summary>验证平台到游戏服的请求顺序、身份字段和命令终态。</summary>
    public sealed class LoginEditModeTests
    {
        private const string PORTAL = "https://portal.test/login";
        private const string SERVER = "https://game.test";
        private LogConfig m_config;

        /// <summary>模拟当前小游戏渠道返回的登录凭证。</summary>
        private sealed class FakePlatform : PlatformBase
        {
            private readonly string m_code;

            /// <summary>指定平台与临时登录码。</summary>
            internal FakePlatform(PlatformType type, string code) : base(type) => m_code = code;

            /// <summary>返回本次测试凭证。</summary>
            protected override Task<string> loginCoreAsync() => Task.FromResult(m_code);
        }

        /// <summary>建立隔离的网络、平台和命令环境。</summary>
        [SetUp]
        public void setUp()
        {
            LoginService.resetBackground();
            ModuleManager.ResetForTesting();
            LoadProgressTracker.Instance.Reset();
            PlatformManager.reset();
            m_config = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(m_config);
            ShortConnect.initialize(SERVER);
        }

        /// <summary>释放本次测试的静态状态。</summary>
        [TearDown]
        public void tearDown()
        {
            LoginService.resetBackground();
            HttpTextRequester.transportForTests = null;
            ShortConnect.reset();
            PlatformManager.reset();
            ModuleManager.ResetForTesting();
            LoadProgressTracker.Instance.Reset();
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(m_config);
        }

        /// <summary>通过正式渠道选择入口安装可控的平台实现。</summary>
        private static void setupPlatform(PlatformType type, string code = "temporary")
        {
            PlatformManager.register(type, _ => new FakePlatform(type, code));
            AppConfig.register(new AppConfigItem(1001, "Test"));
            PlatformManager.initializeFromAppConfigAsync(type, 1001).GetAwaiter().GetResult();
        }

        /// <summary>核对两种 Portal 请求、临时凭证隔离和游戏服账号。</summary>
        [TestCase(PlatformType.Wechat, 1)]
        [TestCase(PlatformType.Douyin, 66)]
        public void exchangesPlatformCode(PlatformType type, int channel)
        {
            setupPlatform(type);
            string account = channel + "@1001@user";
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) =>
            {
                if (++calls == 1)
                {
                    Assert.AreEqual(PORTAL, url);
                    Assert.AreEqual(10000, options.timeoutMs);
                    Assert.AreEqual(0, options.retryCount);
                    StringAssert.Contains("\"portalAppID\":1001", options.body);
                    StringAssert.Contains("\"code\":\"temporary\"", options.body);
                    Assert.AreEqual(channel == 1, options.body.Contains("\"chid\":1"));
                    Assert.AreEqual(channel == 1, options.body.Contains("\"subchid\":\"\""));
                    return Task.FromResult("{\"code\":0,\"username\":\"" + account + "\"}");
                }
                Assert.AreEqual(SERVER + "/sc_login", url);
                Assert.AreEqual(4, options.retryCount);
                Assert.AreEqual("{\"accountName\":\"" + account + "\",\"platform\":" + channel + "}", options.body);
                return Task.FromResult("{\"code\":0,\"data\":{\"id\":12}}");
            };
            Assert.Throws<PlatformNotSupportedException>(() => LoginService.debugLoginAsync("user").GetAwaiter().GetResult());
            LoginResult result = LoginService.loginAsync(PORTAL).GetAwaiter().GetResult();
            Assert.AreSame(result, LoginService.currentLogin);
            Assert.IsTrue(LoginService.isLoggedIn);
            Assert.IsFalse(LoginService.isLoggingIn);
            Assert.AreEqual(2, calls);
            Assert.AreEqual(account, result.accountName);
            Assert.AreEqual("user", result.openID);
            Assert.AreEqual(12, result.playerID);
        }

        /// <summary>平台凭证无效时不得发出网络请求。</summary>
        [Test]
        public void rejectsEmptyCode()
        {
            setupPlatform(PlatformType.Wechat, "");
            HttpTextRequester.transportForTests = (url, options) => throw new AssertionException("意外的网络请求");
            Assert.Throws<InvalidOperationException>(() => LoginService.loginAsync(PORTAL).GetAwaiter().GetResult());
        }

        /// <summary>Portal 业务失败或账号格式错误时终止流程。</summary>
        [Test]
        public void stopsAtPortal()
        {
            setupPlatform(PlatformType.Wechat);
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) => Task.FromResult(++calls == 1
                ? "{\"code\":-3,\"message\":\"denied\"}" : "{\"code\":0,\"username\":\"bad\"}");
            var error = Assert.Throws<PortalException>(() => LoginService.loginAsync(PORTAL).GetAwaiter().GetResult());
            Assert.AreEqual(-3, error.code);
            Assert.AreEqual("denied", error.Message);
            Assert.Throws<FormatException>(() => LoginService.loginAsync(PORTAL).GetAwaiter().GetResult());
            Assert.AreEqual(2, calls);
        }

        /// <summary>调试登录直连游戏服并拒绝无效的玩家编号。</summary>
        [TestCase("{\"code\":0}")]
        [TestCase("{\"code\":0,\"data\":{\"id\":0}}")]
        [TestCase("{\"code\":0,\"data\":{\"id\":-1}}")]
        [TestCase("{\"code\":0,\"data\":{\"id\":1.5}}")]
        [TestCase("{\"code\":0,\"data\":{\"id\":\"123\"}}")]
        public void rejectsBadPlayer(string response)
        {
            setupPlatform(PlatformType.Windows);
            HttpTextRequester.transportForTests = (url, options) =>
            {
                Assert.AreEqual(SERVER + "/sc_login", url);
                Assert.AreEqual("{\"accountName\":\"test\",\"platform\":-1}", options.body);
                return Task.FromResult(response);
            };
            Assert.Throws<FormatException>(() => LoginService.debugLoginAsync("test").GetAwaiter().GetResult());
            Assert.IsNull(LoginService.currentLogin);
            Assert.IsFalse(LoginService.isLoggingIn);
        }

        /// <summary>调度首帧并返回命令所在的调度器。</summary>
        private static CommandScheduler start(LoadCommand command)
        {
            var scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(command);
            scheduler.Tick(0);
            return scheduler;
        }

        /// <summary>命令仅在游戏服成功后公开结果并累计一次进度。</summary>
        [TestCase(0)]
        [TestCase(2)]
        public void commandEndsWithServerResponse(int code)
        {
            setupPlatform(PlatformType.Web);
            HttpTextRequester.transportForTests = (url, options) =>
                Task.FromResult("{\"code\":" + code + ",\"msg\":\"db\",\"data\":{\"id\":123}}");
            var command = new LoginCommand("test");
            LogAssert.Expect(LogType.Log, "[LoginCommand] 开始游戏服登录。");
            LogAssert.Expect(LogType.Log, "[LoginService] 请求游戏服登录，platform=-1。");
            if (code == 0)
            {
                LogAssert.Expect(LogType.Log, "[LoginService] 游戏服登录成功，playerID=123。");
                LogAssert.Expect(LogType.Log, "[LoginCommand] 游戏服登录完成。");
            }
            else
            {
                LogAssert.Expect(LogType.Warning, $"[LoginCommand] 登录失败，游戏服 code={code}。");
            }
            start(command).Tick(0);
            Assert.AreEqual(code == 0 ? 1f : 0f, LoadProgressTracker.Instance.Progress);
            if (code == 0)
            {
                Assert.AreEqual(CommandState.Succeeded, command.State);
                Assert.AreEqual(123, command.result.playerID);
                Assert.AreSame(command.result, LoginService.currentLogin);
                Assert.AreEqual("", command.result.openID);
            }
            else
            {
                Assert.AreEqual(CommandState.Failed, command.State);
                Assert.IsNull(command.result);
                Assert.AreEqual(code, ((ShortConnectException)command.Failure).code);
                Assert.AreEqual("db", command.Failure.Message);
            }
        }

        [Test]
        public void cancelledServerCommandDoesNotPublishLateIdentity()
        {
            setupPlatform(PlatformType.Web);
            var pending = new TaskCompletionSource<string>();
            HttpTextRequester.transportForTests = (_, _) => pending.Task;
            var scheduler = start(new LoginCommand("cancelled"));
            Assert.IsTrue(LoginService.isLoggingIn);
            scheduler.Stop();
            pending.SetResult("{\"code\":0,\"data\":{\"id\":123}}");
            Assert.IsNull(LoginService.currentLogin);
            Assert.IsFalse(LoginService.isLoggedIn);
            Assert.IsFalse(LoginService.isLoggingIn);
        }

        /// <summary>取消后迟到的 Portal 响应不得触发登录或累计加载进度。</summary>
        [Test]
        public void cancelsDuringPortal()
        {
            setupPlatform(PlatformType.Douyin);
            var pending = new TaskCompletionSource<string>();
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) => { calls++; return pending.Task; };
            var command = new PortalLoginCommand(PORTAL);
            LogAssert.Expect(LogType.Log, "[PortalLoginCommand] 平台登录已取消。");
            start(command).Stop();
            pending.SetResult("{\"code\":0,\"username\":\"66@1001@test\"}");
            Assert.AreEqual(1, calls);
            Assert.AreEqual(CommandState.Canceled, command.State);
            Assert.AreEqual(0f, LoadProgressTracker.Instance.Progress);
            Assert.IsNull(command.result);
        }

        /// <summary>缺少地址时由 Core 报告原因，既不请求网络也不调用后续登录。</summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        public void missingConfigUrlStopsLogin(string url)
        {
            int requests = 0;
            HttpTextRequester.transportForTests = (address, options) =>
            {
                requests++;
                return Task.FromResult("{}");
            };
            var config = new ConfigCommand(url, PlatformType.Windows);
            var login = new LoginCommand("test");
            var scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(config);
            scheduler.AddCommand(login);
            LogAssert.Expect(LogType.Warning, "[ConfigService] Windows 未配置 configUrl，请先配置远程配置地址。");
            scheduler.Tick(0);
            Assert.AreEqual(CommandState.Failed, config.State);
            Assert.AreEqual("configUrl", ((ArgumentException)config.Failure).ParamName);
            Assert.AreEqual(CommandState.Canceled, login.State);
            Assert.AreEqual(0, requests);
            Assert.AreEqual(0f, LoadProgressTracker.Instance.Progress);
        }

        /// <summary>独立配置命令无需平台初始化，不能更改已经设置的游戏服。</summary>
        [TestCase(PlatformType.Wechat, "wx")]
        [TestCase(PlatformType.Douyin, "tt")]
        [TestCase(PlatformType.Windows, "")]
        [TestCase(PlatformType.Web, "")]
        public void configOnly(PlatformType type, string expected)
        {
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) =>
            {
                calls++;
                Assert.AreEqual("GET", options.method);
                Assert.AreEqual(2000, options.timeoutMs);
                Assert.AreEqual(5, options.retryCount);
                Assert.AreEqual(1000, options.retryIntervalMs);
                return Task.FromResult("{\"serverUrl\":\"other\",\"portal_wx_url\":\"wx\",\"portal_url\":\"tt\"}");
            };
            var config = new ConfigCommand("https://config.test", type);
            start(config);
            Assert.AreEqual(1, calls);
            Assert.AreEqual("other", config.result.serverUrl);
            Assert.AreEqual(expected, config.result.portalUrl);
            HttpTextRequester.transportForTests = (url, options) =>
            {
                Assert.AreEqual(SERVER + "/check", url);
                return Task.FromResult("{\"code\":0}");
            };
            ShortConnect.sendRequestAsync<BaseAck>(new LoginReq(), "/check").GetAwaiter().GetResult();
        }

        /// <summary>只兑换平台身份时无需配置游戏服。</summary>
        [Test]
        public void portalOnly()
        {
            setupPlatform(PlatformType.Wechat);
            ShortConnect.reset();
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) =>
            {
                Assert.AreEqual(PORTAL, url);
                calls++;
                return Task.FromResult("{\"code\":0,\"username\":\"1@1001@user\"}");
            };
            var command = new PortalLoginCommand(PORTAL);
            start(command);
            Assert.AreEqual("1@1001@user", command.result.accountName);
            Assert.AreEqual("user", command.result.openID);
            Assert.AreEqual(1, calls);
        }

        /// <summary>已有账号可跳过不提供凭证的 SDK，拒绝旧构造方式传入的 URL。</summary>
        [Test]
        public void serverOnly()
        {
            setupPlatform(PlatformType.Wechat, "");
            int calls = 0;
            HttpTextRequester.transportForTests = (url, options) =>
            {
                calls++;
                Assert.AreEqual(SERVER + "/sc_login", url);
                Assert.AreEqual("{\"accountName\":\"known\",\"platform\":1}", options.body);
                return Task.FromResult("{\"code\":0,\"data\":{\"id\":71}}");
            };
            Assert.Throws<ArgumentException>(() => LoginService.loginServerAsync(PORTAL).GetAwaiter().GetResult());
            Assert.Throws<ArgumentException>(() => LoginService.loginServerAsync(" ").GetAwaiter().GetResult());
            var command = new LoginCommand("known", openID: "user");
            start(command);
            Assert.AreEqual("user", command.result.openID);
            Assert.AreEqual(71, command.result.playerID);
            Assert.AreEqual(1, calls);
        }

        /// <summary>三个步骤提前登记权重，前置失败时不得读取下一阶段参数。</summary>
        [TestCase("config", 1)]
        [TestCase("provider", 1)]
        [TestCase("portal", 2)]
        [TestCase("success", 3)]
        public void sequentialStages(string outcome, int expectedCalls)
        {
            setupPlatform(PlatformType.Wechat);
            ShortConnect.reset();
            int calls = 0, readPortal = 0, readLogin = 0;
            HttpTextRequester.transportForTests = (url, options) =>
            {
                calls++;
                if (url == "https://config.test")
                    return Task.FromResult(outcome == "config" ? "{" :
                        "{\"serverUrl\":\"https://game.test\",\"portal_wx_url\":\"https://portal.test/login\"}");
                if (url == PORTAL)
                    return Task.FromResult(outcome == "portal" ? "{\"code\":-2,\"message\":\"denied\"}" :
                        "{\"code\":0,\"username\":\"1@1001@user\"}");
                Assert.AreEqual(SERVER + "/sc_login", url);
                return Task.FromResult("{\"code\":0,\"data\":{\"id\":42}}");
            };
            var config = new ConfigCommand("https://config.test", PlatformType.Wechat);
            var portal = PortalLoginCommand.createDeferred(() =>
            {
                readPortal++;
                if (outcome == "provider") throw new FormatException("地址无效");
                return config.result.portalUrl;
            });
            var login = LoginCommand.createDeferred(() =>
            {
                readLogin++;
                ShortConnect.initialize(config.result.serverUrl);
                return (portal.result.accountName, portal.result.openID);
            });
            var scheduler = CommandScheduler.Instance;
            ModuleManager.Instance.Start();
            scheduler.AddCommand(config);
            scheduler.AddCommand(portal);
            scheduler.AddCommand(login);
            Assert.AreEqual(0, readPortal + readLogin + calls);
            for (int i = 0; i < 4 && scheduler.HasPendingCommands; i++) scheduler.Tick(0);
            Assert.AreEqual(expectedCalls, calls);
            Assert.AreEqual(outcome == "config" ? 0 : 1, readPortal);
            Assert.AreEqual(outcome == "success" ? 1 : 0, readLogin);
            if (outcome == "success")
            {
                Assert.AreEqual(42, login.result.playerID);
                Assert.AreEqual("user", login.result.openID);
                Assert.AreEqual(1f, LoadProgressTracker.Instance.Progress);
            }
            else
            {
                Assert.AreEqual(CommandState.Canceled, login.State);
                Assert.IsNull(login.result);
                if (outcome == "portal") Assert.AreEqual(-2, ((PortalException)portal.Failure).code);
            }
        }
    }
}
