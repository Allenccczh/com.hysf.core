using System;
using System.IO;
using System.Threading.Tasks;
using Core.Logging;
using Core.Net;
using NUnit.Framework;
using UnityEngine;

namespace Core.Platform.Tests.EditMode
{
    /// <summary>验证短连接两种入口共享传输策略并按各自约定交付响应。</summary>
    public sealed class NetEditModeTests
    {
        private LogConfig m_config;
        private int m_attempts;

        /// <summary>提供不含业务码的请求与响应样本。</summary>
        [Serializable]
        private sealed class Payload
        {
            public int id;
        }

        /// <summary>配置隔离的游戏服务器地址及日志。</summary>
        [SetUp]
        public void setUp()
        {
            m_config = LogConfig.CreateRuntimeDefault();
            m_config.SetAlwaysLogErrors(false);
            m_config.SetEnabled(LogCategory.Net, false);
            CoreLog.Configure(m_config);
            m_attempts = 0;
            ShortConnect.initialize("https://game.test///");
        }

        /// <summary>恢复网络、地址和日志状态。</summary>
        [TearDown]
        public void tearDown()
        {
            HttpTextRequester.transportForTests = null;
            ShortConnect.reset();
            CoreLog.Configure(null);
            UnityEngine.Object.DestroyImmediate(m_config);
        }

        /// <summary>验证通用请求能加载不含业务码的 JSON。</summary>
        [Test]
        public void getConfigWithoutCode()
        {
            HttpTextRequester.transportForTests = (url, options) =>
            {
                Assert.AreEqual("GET", options.method);
                Assert.AreEqual(8000, options.timeoutMs);
                Assert.AreEqual(2, options.retryCount);
                return Task.FromResult("{\"id\":7}");
            };
            Assert.AreEqual(7, HttpJsonRequester.requestJsonAsync<Payload>("https://game.test").GetAwaiter().GetResult().id);
        }

        /// <summary>验证回调与异步调用对正负错误码的处理，业务失败不重试。</summary>
        [TestCase(0)]
        [TestCase(1)]
        [TestCase(-1)]
        public void deliversBusinessResponse(int code)
        {
            var data = new Payload { id = 7 };
            HttpTextRequester.transportForTests = (url, options) =>
            {
                m_attempts++;
                Assert.AreEqual("https://game.test/sc_login", url);
                Assert.AreEqual("POST", options.method);
                Assert.AreEqual("application/json", options.headers["Content-Type"]);
                Assert.AreEqual("{\"id\":7}", options.body);
                Assert.AreEqual(5000, options.timeoutMs);
                Assert.AreEqual(4, options.retryCount);
                return Task.FromResult("{\"code\":" + code + ",\"msg\":\"result\"}");
            };
            BaseAck received = null;
            ShortConnect.sendRequest<BaseAck>(data, ack => received = ack, "/sc_login", true);
            Assert.AreEqual(code, received.code);
            Assert.AreEqual("result", received.msg);
            Task<BaseAck> task = ShortConnect.sendRequestAsync<BaseAck>(data, "sc_login", true);
            if (code == 0) Assert.AreEqual(0, task.GetAwaiter().GetResult().code);
            else
            {
                var error = Assert.Throws<ShortConnectException>(() => task.GetAwaiter().GetResult());
                Assert.AreEqual(code, error.code);
                Assert.AreEqual("result", error.Message);
            }
            Assert.AreEqual(2, m_attempts);
        }

        /// <summary>验证非法或缺失的业务码阻止成功回调。</summary>
        [TestCase("{}")]
        [TestCase("{\"data\":{\"code\":0}}")]
        [TestCase("{\"code\":\"0\"}")]
        [TestCase("{\"code\":null}")]
        [TestCase("{")]
        public void rejectsBadProtocol(string text)
        {
            HttpTextRequester.transportForTests = (url, options) => { m_attempts++; return Task.FromResult(text); };
            bool called = false;
            ShortConnect.sendRequest<BaseAck>(new Payload(), ack => called = true, "/x", true);
            Assert.Catch(() => ShortConnect.sendRequestAsync<BaseAck>(new Payload(), "/x", true).GetAwaiter().GetResult());
            Assert.IsFalse(called);
            Assert.AreEqual(2, m_attempts);
        }

        /// <summary>验证最终异常类型及传输层重试上限。</summary>
        [Test]
        public void retriesOnlyTransport()
        {
            HttpTextRequester.transportForTests = (url, options) =>
            {
                m_attempts++;
                return Task.FromException<string>(new TimeoutException());
            };
            Assert.Throws<TimeoutException>(() => ShortConnect.sendRequestAsync<BaseAck>(new Payload(), "/x", true).GetAwaiter().GetResult());
            Assert.AreEqual(5, m_attempts);
            HttpTextRequester.transportForTests = (url, options) =>
            {
                m_attempts++;
                return Task.FromException<string>(new IOException("HTTP 503"));
            };
            Assert.Throws<IOException>(() => ShortConnect.sendRequestAsync<BaseAck>(new Payload(), "/x").GetAwaiter().GetResult());
            Assert.AreEqual(6, m_attempts);
        }

        /// <summary>自定义重试次数只统计额外尝试，重试不重新序列化请求。</summary>
        [Test]
        public void customRetryUsesOneBodyAndStopsAtTheSpecifiedLimit()
        {
            var payload = new Payload { id = 7 };
            HttpTextRequester.transportForTests = (_, options) =>
            {
                m_attempts++;
                Assert.AreEqual(5000, options.timeoutMs);
                Assert.AreEqual(3, options.retryCount);
                Assert.AreEqual(0, options.retryIntervalMs);
                Assert.AreEqual("{\"id\":7}", options.body);
                payload.id++;
                throw new IOException("offline");
            };
            Assert.Throws<IOException>(() =>
                ShortConnect.sendRequestAsync<BaseAck>(payload, "/save", 3, 0).GetAwaiter().GetResult());
            Assert.AreEqual(4, m_attempts);
        }

        [TestCase("{\"code\":1}")]
        [TestCase("{}")]
        [TestCase("{")]
        public void customRetryDoesNotRepeatBusinessOrProtocolErrors(string response)
        {
            HttpTextRequester.transportForTests = (_, _) => { m_attempts++; return Task.FromResult(response); };
            Assert.Catch(() => ShortConnect.sendRequestAsync<BaseAck>(new Payload(), "/save", 3, 0).GetAwaiter().GetResult());
            Assert.AreEqual(1, m_attempts);
        }

        /// <summary>空回调仍发送，回调异常不触发网络重试。</summary>
        [Test]
        public void handlesIgnoredAndThrowingCallbacks()
        {
            HttpTextRequester.transportForTests = (url, options) => { m_attempts++; return Task.FromResult("{\"code\":0}"); };
            ShortConnect.sendRequest<BaseAck>(new Payload(), null, "/x");
            ShortConnect.sendRequest<BaseAck>(new Payload(), ack => throw new Exception("callback"), "/x", true);
            Assert.AreEqual(2, m_attempts);
        }
    }
}
