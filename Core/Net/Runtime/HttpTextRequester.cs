using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using UnityEngine;
using UnityEngine.Networking;

namespace Core.Net
{
    /// <summary>配置单次 HTTP 请求与传输失败后的重试策略。</summary>
    public sealed class HttpRequestOptions
    {
        public string method = "GET";
        public Dictionary<string, string> headers = new Dictionary<string, string>();
        public string body;
        public int timeoutMs = 8000;
        public int retryCount = 2;
        public int retryIntervalMs;
        internal bool delayAfterTimeout;
        internal CancellationToken cancellation;
    }

    /// <summary>在 Unity 主线程异步请求文本，每次尝试独立计时并释放请求。</summary>
    public static class HttpTextRequester
    {
        internal static Func<string, HttpRequestOptions, Task<string>> transportForTests;

        /// <summary>按配置执行初次请求及传输重试，最终保留原始异常。</summary>
        public static async Task<string> requestTextAsync(string url, HttpRequestOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("请求地址不能为空。", nameof(url));
            options ??= new HttpRequestOptions();
            int retries = Math.Max(0, options.retryCount);
            var transport = transportForTests ?? sendAsync;
            string target = $"{options.method} {url.Split('?', '#')[0]}";
            for (int attempt = 0; ; attempt++)
            {
                options.cancellation.ThrowIfCancellationRequested();
                double start = Time.realtimeSinceStartupAsDouble;
                string label = $"[Core.Net] {target} 第 {attempt + 1}/{retries + 1} 次";
                CoreLog.Log(LogCategory.Net, label);
                try
                {
                    string text = await transport(url, options);
                    options.cancellation.ThrowIfCancellationRequested();
                    CoreLog.Log(LogCategory.Net, $"{label} 成功，耗时 {(Time.realtimeSinceStartupAsDouble - start) * 1000:F0}ms");
                    return text;
                }
                catch (Exception error) when (error is TimeoutException || error is System.IO.IOException)
                {
                    CoreLog.Warning(LogCategory.Net, $"{label} 失败，耗时 {(Time.realtimeSinceStartupAsDouble - start) * 1000:F0}ms，{error.Message}");
                    if (attempt >= retries) throw;
                    if (options.retryIntervalMs > 0 && (options.delayAfterTimeout || !(error is TimeoutException)))
                    {
                        double next = Time.realtimeSinceStartupAsDouble + options.retryIntervalMs / 1000d;
                        while (Time.realtimeSinceStartupAsDouble < next)
                        {
                            options.cancellation.ThrowIfCancellationRequested();
                            await Task.Yield();
                        }
                    }
                }
            }
        }

        /// <summary>发起一次原生请求，使用实时时钟处理毫秒级超时。</summary>
        private static async Task<string> sendAsync(string url, HttpRequestOptions options)
        {
            using var request = new UnityWebRequest(url, options.method);
            request.downloadHandler = new DownloadHandlerBuffer();
            if (options.body != null)
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(options.body));
            if (options.headers != null)
                foreach (var header in options.headers) request.SetRequestHeader(header.Key, header.Value);

            int timeout = options.timeoutMs > 0 ? options.timeoutMs : 8000;
            double deadline = Time.realtimeSinceStartupAsDouble + timeout / 1000d;
            var operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                if (options.cancellation.IsCancellationRequested)
                {
                    request.Abort();
                    options.cancellation.ThrowIfCancellationRequested();
                }
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    request.Abort();
                    throw new TimeoutException($"请求超时 {timeout}ms。");
                }
                await Task.Yield();
            }

            if (request.result != UnityWebRequest.Result.Success || request.responseCode < 200 || request.responseCode >= 300)
                throw new System.IO.IOException($"HTTP {request.responseCode} {request.error}");
            return request.downloadHandler.text;
        }
    }
}
