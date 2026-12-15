using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using UnityEngine;

namespace Core.Net
{
    /// <summary>游戏服短连接响应的公共字段。</summary>
    [Serializable]
    public class BaseAck
    {
        public int code;
        public string msg;

        /// <summary>核对服务端业务码的原始 JSON 类型。</summary>
        internal virtual void validate(string text) => HttpJsonRequester.requireInteger(text, "code", code);
    }

    /// <summary>保留游戏服务器返回的非零业务码和消息。</summary>
    public sealed class ShortConnectException : Exception
    {
        public int code { get; }

        /// <summary>根据服务器的业务失败响应创建异常。</summary>
        public ShortConnectException(int code, string msg) : base(msg ?? string.Empty) => this.code = code;
    }

    /// <summary>向当前游戏服务器发送 JSON 短连接请求。</summary>
    public static class ShortConnect
    {
        private const int DEFAULT_RETRY_COUNT = 4;
        private static string m_serverUrl;

        /// <summary>配置游戏服务器根地址。</summary>
        public static void initialize(string serverUrl)
        {
            m_serverUrl = serverUrl?.Trim().TrimEnd('/');
            ensureInitialized();
        }

        /// <summary>在发起平台登录或游戏请求前检查地址。</summary>
        internal static void ensureInitialized()
        {
            if (string.IsNullOrWhiteSpace(m_serverUrl))
                throw new InvalidOperationException("请先调用 ShortConnect.initialize 配置游戏服务器地址。");
        }

        /// <summary>在新播放会话清除上次使用的服务器地址。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void reset() => m_serverUrl = null;

        /// <summary>回调接收所有有效业务响应，允许忽略返回值。</summary>
        public static void sendRequest<T>(object data, Action<T> callback, string urlSuffix, bool needRetry = false)
            where T : BaseAck
        {
            _ = dispatchAsync(data, callback, urlSuffix, needRetry);
        }

        /// <summary>隔离传输异常和业务回调异常，不重发已经结束的请求。</summary>
        private static async Task dispatchAsync<T>(object data, Action<T> callback, string urlSuffix, bool needRetry)
            where T : BaseAck
        {
            try
            {
                T ack = await doRequestAsync<T>(data, urlSuffix, needRetry ? DEFAULT_RETRY_COUNT : 0, 0, CancellationToken.None);
                if (callback != null) callback(ack);
                else if (ack.code != 0) CoreLog.Warning(LogCategory.Net, $"短连接业务失败，code={ack.code}");
            }
            catch (Exception error)
            {
                CoreLog.Error(LogCategory.Net, error);
            }
        }

        /// <summary>仅返回成功响应，业务失败时抛出包含原始错误码的异常。</summary>
        public static Task<T> sendRequestAsync<T>(object data, string urlSuffix, bool needRetry = false)
            where T : BaseAck => sendRequestAsync<T>(data, urlSuffix, needRetry, CancellationToken.None);

        internal static Task<T> sendRequestAsync<T>(object data, string urlSuffix, bool needRetry,
            CancellationToken cancellation) where T : BaseAck =>
            sendRequestAsync<T>(data, urlSuffix, needRetry ? DEFAULT_RETRY_COUNT : 0, 0, cancellation);

        /// <summary>按指定的额外次数和间隔重试传输失败及超时。业务错误和响应解析错误不会重发。</summary>
        public static async Task<T> sendRequestAsync<T>(object data, string urlSuffix, int retryCount,
            int retryIntervalMs, CancellationToken cancellation = default) where T : BaseAck
        {
            if (retryCount < 0) throw new ArgumentOutOfRangeException(nameof(retryCount));
            if (retryIntervalMs < 0) throw new ArgumentOutOfRangeException(nameof(retryIntervalMs));
            T ack = await doRequestAsync<T>(data, urlSuffix, retryCount, retryIntervalMs, cancellation);
            if (ack.code != 0) throw new ShortConnectException(ack.code, ack.msg);
            return ack;
        }

        /// <summary>拼接游戏服路径并执行一次带传输重试策略的请求。</summary>
        private static Task<T> doRequestAsync<T>(object data, string urlSuffix, int retryCount, int retryIntervalMs,
            CancellationToken cancellation) where T : BaseAck
        {
            ensureInitialized();
            string url = m_serverUrl + "/" + urlSuffix.TrimStart('/');
            return HttpJsonRequester.requestAckAsync<T>(url, data, 5000, retryCount, cancellation, retryIntervalMs);
        }
    }
}
