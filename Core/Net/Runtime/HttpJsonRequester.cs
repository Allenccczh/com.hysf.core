using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Core.Net
{
    /// <summary>将 HTTP 响应反序列化为指定的可序列化对象。</summary>
    public static class HttpJsonRequester
    {
        /// <summary>获取通用 JSON 对象，不依赖游戏服务器协议。</summary>
        public static async Task<T> requestJsonAsync<T>(string url, HttpRequestOptions options = null)
        {
            string text = await HttpTextRequester.requestTextAsync(url, options);
            if (string.IsNullOrWhiteSpace(text)) throw new FormatException("JSON 响应为空。");
            T result = JsonUtility.FromJson<T>(text);
            if (result == null) throw new FormatException("无效的 JSON 响应。");
            return result;
        }

        // 跳过字符串中的转义引号和括号，仅定位最外层的整数字段。
        private static readonly Regex m_tokens = new Regex(@"""(?:[^""\\]|\\.)*""|[{}\[\]]");
        private static readonly Regex m_integer = new Regex(@"\G\s*:\s*(-?(?:0|[1-9][0-9]*))\s*(?=[,}])");

        /// <summary>校验指定对象的整数字段，避免 JsonUtility 将字符串、空值或小数隐式转为整数。</summary>
        internal static void requireInteger(string text, string name, int expected, string parent = null)
        {
            int depth = 0;
            int targetDepth = parent == null ? 1 : 2;
            int objectStart = -1;
            bool inTarget = parent == null;
            string key = "\"" + name + "\"";
            string parentKey = "\"" + parent + "\"";
            for (Match token = m_tokens.Match(text); token.Success; token = token.NextMatch())
            {
                char first = text[token.Index];
                if (first == '{' || first == '[')
                {
                    depth++;
                    if (depth == 2 && parent != null) inTarget = token.Index == objectStart && first == '{';
                    continue;
                }
                if (first == '}' || first == ']')
                {
                    if (depth == targetDepth && inTarget) break;
                    depth--;
                    continue;
                }
                bool isParent = parent != null && depth == 1 && token.Value == parentKey;
                if (!isParent && !(inTarget && depth == targetDepth && token.Value == key)) continue;
                int offset = token.Index + token.Length;
                while (offset < text.Length && char.IsWhiteSpace(text[offset])) offset++;
                if (offset >= text.Length || text[offset] != ':') continue;
                if (isParent)
                {
                    objectStart = offset + 1;
                    while (objectStart < text.Length && char.IsWhiteSpace(text[objectStart])) objectStart++;
                    continue;
                }
                Match number = m_integer.Match(text, offset);
                if (number.Success && int.TryParse(number.Groups[1].Value, NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out int value) && value == expected) return;
                break;
            }
            throw new FormatException($"响应缺少有效的整数字段 {name}。");
        }

        /// <summary>发送 JSON 请求并校验响应业务码，只反序列化一次。</summary>
        internal static async Task<T> requestAckAsync<T>(string url, object data, int timeoutMs, int retryCount,
            CancellationToken cancellation = default, int retryIntervalMs = 0)
            where T : BaseAck
        {
            string text = await HttpTextRequester.requestTextAsync(url, new HttpRequestOptions
            {
                method = "POST",
                headers = { ["Content-Type"] = "application/json" },
                body = JsonUtility.ToJson(data),
                timeoutMs = timeoutMs,
                retryCount = retryCount,
                retryIntervalMs = retryIntervalMs,
                delayAfterTimeout = retryIntervalMs > 0,
                cancellation = cancellation
            });
            var ack = JsonUtility.FromJson<T>(text);
            if (ack == null) throw new FormatException("无效的业务响应。");
            ack.validate(text);
            return ack;
        }
    }
}
