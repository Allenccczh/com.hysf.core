using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Config;
using Core.Logging;
using Core.Net;
using Core.Platform;
using Core.Save;
using UnityEngine;

namespace Core.Login
{
    /// <summary>一次游戏启动共用的登录参数。未指定的地址从当前 Game ID 的配置下载。</summary>
    public sealed class BackgroundLoginOptions
    {
        /// <summary>兼容旧版启动参数。新项目请调用 SaveManager.setCloudSaveEnabled。</summary>
        public bool enableCloudSave;
        /// <summary>仅用户主动点击登录时开启。后续自动重试始终静默取码。</summary>
        public bool interactiveFirstAttempt;
        public int retryIntervalSeconds = 10;
        public string serverUrl;
        public string portalUrl;
        public string debugAccount;
    }

    public static partial class LoginService
    {
        private static Task<LoginResult> m_background;
        private static CancellationTokenSource m_lifetime;

        /// <summary>使用当前 Game ID 的远程配置启动后台登录，可直接指定编辑器账号和游戏服地址。</summary>
        public static Task<LoginResult> startBackgroundLoginAsync(CancellationToken lifetime,
            string debugAccount = null, string serverUrl = null, bool interactiveFirstAttempt = false) =>
            startBackgroundLoginAsync(new BackgroundLoginOptions
            {
                debugAccount = debugAccount,
                serverUrl = serverUrl,
                interactiveFirstAttempt = interactiveFirstAttempt
            }, lifetime);

        /// <summary>启动一次独立于加载队列的登录。任务在存档处理完毕后完成，令牌覆盖整个游戏生命周期。</summary>
        public static Task<LoginResult> startBackgroundLoginAsync(BackgroundLoginOptions options,
            CancellationToken lifetime)
        {
            if (m_background != null && !m_lifetime.IsCancellationRequested && !m_background.IsFaulted)
                return m_background;
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.retryIntervalSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(options.retryIntervalSeconds));
            clearBackgroundTask();
            SaveManager.useLoginDefault(options.enableCloudSave);
            m_lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            // 先发布共享任务，避免同步完成时的事件回调重复启动登录。
            var completion = new TaskCompletionSource<LoginResult>();
            m_background = completion.Task;
            m_lifetime.Token.Register(() => completion.TrySetCanceled());
            _ = completeLoginAsync(completion, options, m_lifetime.Token);
            return m_background;
        }

        private static async Task completeLoginAsync(TaskCompletionSource<LoginResult> completion,
            BackgroundLoginOptions options, CancellationToken token)
        {
            try
            {
                var result = await runBackgroundAsync(options.serverUrl, options.portalUrl, options.debugAccount,
                    options.interactiveFirstAttempt, options.retryIntervalSeconds, token);
                token.ThrowIfCancellationRequested();
                completion.TrySetResult(result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { completion.TrySetCanceled(); }
            catch (Exception error)
            {
                CoreLog.Error(LogCategory.Login, error);
                completion.TrySetException(error);
            }
        }

        private static void clearBackgroundTask()
        {
            m_lifetime?.Cancel();
            m_lifetime?.Dispose();
            m_lifetime = null;
            m_background = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void resetBackground()
        {
            clearBackgroundTask();
            SaveManager.reset();
            currentLogin = null;
        }

        /// <summary>兼容旧签名，retryIntervalSeconds 仅保留参数校验。存档上传统一使用 SaveManager 的固定重试策略。</summary>
        public static void startCloudSave(CancellationToken lifetime, int retryIntervalSeconds = 10) =>
            SaveManager.startWithLifetime(lifetime, retryIntervalSeconds);

        private static async Task<LoginResult> runBackgroundAsync(string serverUrl, string portalUrl,
            string debugAccount, bool interactiveFirstAttempt, int interval, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var type = PlatformManager.instance.Type;
            bool debug = type == PlatformType.Windows || type == PlatformType.Web;
            if (debug && string.IsNullOrWhiteSpace(debugAccount))
                throw new ArgumentException("编辑器、Windows 或 Web 后台登录需要调试账号。", nameof(debugAccount));

            PortalLoginResult identity = null;
            LoginResult result;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (string.IsNullOrWhiteSpace(serverUrl) || (!debug && string.IsNullOrWhiteSpace(portalUrl)))
                    {
                        var config = await ConfigService.loadAsync(AppConfig.getAppConfig().configUrl, type, token);
                        token.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(serverUrl)) serverUrl = config.serverUrl;
                        if (string.IsNullOrWhiteSpace(portalUrl)) portalUrl = config.portalUrl;
                    }
                    validateAddress(serverUrl, "serverUrl");
                    if (!debug && identity == null)
                    {
                        validateAddress(portalUrl, "portalUrl");
                        bool interactive = interactiveFirstAttempt;
                        interactiveFirstAttempt = false;
                        identity = await PortalLoginService.loginAsync(portalUrl, token, true, interactive);
                    }
                    token.ThrowIfCancellationRequested();
                    ShortConnect.initialize(serverUrl);
                    result = await loginServerAsync(debug ? debugAccount : identity.accountName, identity?.openID, token);
                    break;
                }
                catch (Exception error) when (error is not OperationCanceledException &&
                    error is not ArgumentException && error is not NotSupportedException)
                {
                    token.ThrowIfCancellationRequested();
                    CoreLog.Warning(LogCategory.Login, $"[LoginService] 登录未完成，{interval} 秒后重试。{error}");
                    await waitForLoginRetryAsync(interval, token);
                }
            }

            token.ThrowIfCancellationRequested();
            return result;
        }

        private static async Task waitForLoginRetryAsync(int seconds, CancellationToken token)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + seconds;
            while (Time.realtimeSinceStartupAsDouble < deadline)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            token.ThrowIfCancellationRequested();
        }

        private static void validateAddress(string address, string field)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var url) ||
                (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException($"后台登录缺少有效的 {field}。", field);
        }
    }
}
