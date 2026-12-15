using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.Login;
using Core.Net;
using Core.Records;
using Core.Stage;

namespace Core.Save
{
    /// <summary>统一控制 Stage 和 Record 的云同步。所有调用在 Unity 主线程进行。</summary>
    public static class SaveManager
    {
        internal const int SAVE_RETRY_COUNT = 3;
        internal const int SAVE_RETRY_INTERVAL_MS = 2000;

        private static bool? m_enabled;
        private static CancellationTokenSource m_cloudLifetime;
        private static LoginResult m_appliedLogin;
        private static CancellationToken m_loginLifetime;

        /// <summary>本次运行的开关值，默认关闭。开启后仍需等游戏服登录成功才能同步。</summary>
        public static bool isCloudSaveEnabled => m_enabled == true;

        /// <summary>可在登录前后调用，关闭只取消云同步，不清除本地存档或登录身份。</summary>
        public static void setCloudSaveEnabled(bool enabled)
        {
            bool changed = isCloudSaveEnabled != enabled;
            m_enabled = enabled;
            if (!enabled) stopSync();
            else if (LoginService.isLoggedIn && !m_loginLifetime.IsCancellationRequested)
                startSync(LoginService.currentLogin, m_loginLifetime);
            else if (changed) CoreLog.Log(LogCategory.Login, "[SaveManager] 云存档已开启，等待游戏服登录。");
        }

        // 仅兼容旧项目的启动参数，显式设置始终优先。
        internal static void useLoginDefault(bool enabled)
        {
            if (enabled) m_enabled ??= true;
        }

        internal static void onLogin(LoginResult login, CancellationToken lifetime)
        {
            stopSync();
            m_appliedLogin = null;
            m_loginLifetime = lifetime;
            if (isCloudSaveEnabled) startSync(login, lifetime);
            else CoreLog.Log(LogCategory.Login, "[SaveManager] 云存档已关闭，跳过本次登录的存档合并。");
        }

        internal static void reset()
        {
            stopSync();
            m_enabled = null;
            m_appliedLogin = null;
            m_loginLifetime = default;
        }

        private static void stopSync()
        {
            m_cloudLifetime?.Cancel();
            m_cloudLifetime?.Dispose();
            m_cloudLifetime = null;
        }

        // 保留 LoginService.startCloudSave 的调用方令牌语义。
        internal static void startWithLifetime(CancellationToken lifetime, int retryIntervalSeconds)
        {
            lifetime.ThrowIfCancellationRequested();
            var login = LoginService.currentLogin ?? throw new InvalidOperationException("请先登录游戏服。");
            if (retryIntervalSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(retryIntervalSeconds));
            m_enabled = true;
            startSync(login, lifetime);
        }

        private static void startSync(LoginResult login, CancellationToken lifetime)
        {
            if (m_cloudLifetime != null && !m_cloudLifetime.IsCancellationRequested) return;
            bool resume = m_appliedLogin == login;
            m_cloudLifetime?.Dispose();
            m_cloudLifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var session = new CloudSession(login.playerID, m_cloudLifetime.Token);
            // 同一次登录只合并一次，重新开启时沿用最近的上传确认，避免重放初始快照。
            var stage = StageControl.Instance;
            int previous = stage.getProgress();
            if (login.stage.HasValue) stage.applyLogin(login.stage.Value, session, resume);
            else CoreLog.Warning(LogCategory.Stage, "缺少有效的 stage，本次保留本地关卡进度。");
            // 业务可以在进度通知中关闭同步，不能因此取消已成功的登录。
            if (session.lifetime.IsCancellationRequested) return;
            if (login.recordList != null) RecordControl.Instance.applyLogin(login.recordList, session, resume);
            else CoreLog.Warning(LogCategory.Login, "缺少有效的 recordList，本次保留本地记录。");
            m_appliedLogin = login;
            if (!login.stage.HasValue || login.recordList == null || session.lifetime.IsCancellationRequested) return;
            if (resume)
                CoreLog.Log(LogCategory.Login, $"[SaveManager] 云存档同步已恢复，playerID={login.playerID}。");
            else
                CoreLog.Log(LogCategory.Login, $"[SaveManager] 云存档加载完成，playerID={login.playerID}，" +
                    $"云端关卡={login.stage.Value}，本地关卡={previous} -> {stage.getProgress()}，云端 Record={login.recordList.Count} 条。");
        }
    }

    /// <summary>登录成功后两个存档模块共享的短连接上下文，不持久化玩家身份。</summary>
    internal sealed class CloudSession
    {
        internal readonly int playerID;
        internal readonly CancellationToken lifetime;

        internal CloudSession(int playerID, CancellationToken lifetime)
        {
            this.playerID = playerID;
            this.lifetime = lifetime;
        }

        internal Task<BaseAck> sendAsync(object data, string path) =>
            ShortConnect.sendRequestAsync<BaseAck>(data, path, SaveManager.SAVE_RETRY_COUNT,
                SaveManager.SAVE_RETRY_INTERVAL_MS, lifetime);
    }

    /// <summary>每个模块在每次同步会话中独立持有一条队列。队首留到请求结束，避免并发启动第二个消费者。</summary>
    internal sealed class CloudUploadQueue<T>
    {
        private readonly Queue<T> m_pending = new Queue<T>();
        private readonly CloudSession m_session;
        private readonly string m_path;
        private readonly Func<T, bool> m_canSend;
        private readonly Action<T> m_confirm;

        internal CloudUploadQueue(CloudSession session, string path, Func<T, bool> canSend, Action<T> confirm)
        {
            m_session = session;
            m_path = path;
            m_canSend = canSend;
            m_confirm = confirm;
            session.lifetime.Register(m_pending.Clear);
        }

        internal void enqueue(T request)
        {
            if (m_session.lifetime.IsCancellationRequested) return;
            m_pending.Enqueue(request);
            if (m_pending.Count == 1) _ = drainAsync();
        }

        private async Task drainAsync()
        {
            var token = m_session.lifetime;
            while (!token.IsCancellationRequested && m_pending.Count > 0)
            {
                T request = m_pending.Peek();
                try
                {
                    if (m_canSend(request))
                    {
                        await m_session.sendAsync(request, m_path);
                        token.ThrowIfCancellationRequested();
                        m_confirm(request);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    CoreLog.Warning(LogCategory.Net, $"[CloudSave] {m_path} 当前任务失败，保留本地数据。{error}");
                }
                if (token.IsCancellationRequested) return;
                m_pending.Dequeue();
            }
        }
    }
}
