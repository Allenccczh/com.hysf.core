using System;
using Core.Common.Singletons;
using Core.Common.Storage;
using Core.Logging;
using Core.Save;
using UnityEngine;

namespace Core.Stage
{
    /// <summary>记录从 1 开始的主线解锁进度，关卡 ID 和玩法状态由业务维护。</summary>
    public sealed class StageControl : Singleton<StageControl>
    {
        internal const string STORAGE_KEY = "core.stage.progress";
        private int m_progress = Math.Max(1, LocalStorage.GetInt(STORAGE_KEY) ?? 1);
        private int? m_cloudProgress;
        private CloudSession m_session;
        private CloudUploadQueue<StageRequest> m_uploads;
        private bool m_overLimit;

        [Serializable]
        private sealed class StageRequest
        {
            public int playerID;
            public int stage;
        }

        private StageControl() { }

        public static StageControl Instance => GetOrCreate(() => new StageControl());

        /// <summary>登录发现更高进度时通知一次。后注册的业务可直接调用 canRestore。</summary>
        public event Action onCloudProgressAvailable;

        public int getProgress() => m_progress;

        public int? getCloudProgress() =>
            m_session != null && !m_session.lifetime.IsCancellationRequested ? m_cloudProgress : null;

        public bool canRestore() => getCloudProgress() > m_progress;

        /// <summary>仅接受更高进度，先保存本地，再按登录状态决定上传。</summary>
        public void setProgress(int progress)
        {
            if (progress <= m_progress) return;
            LocalStorage.SetInt(STORAGE_KEY, progress);
            m_progress = progress;
            enqueueProgress();
        }

        public bool restoreCloudProgress()
        {
            if (!canRestore()) return false;
            setProgress(m_cloudProgress.Value);
            return true;
        }

        internal void applyLogin(int progress, CloudSession session, bool resume = false)
        {
            m_session = session;
            if (!resume || !m_cloudProgress.HasValue) m_cloudProgress = progress;
            m_overLimit = false;
            m_uploads = new CloudUploadQueue<StageRequest>(session, "/sc_stage/updateStage", canSend, confirm);
            if (!canRestore())
            {
                enqueueProgress();
                return;
            }
            if (resume) return;
            try { onCloudProgressAvailable?.Invoke(); }
            catch (Exception error) { CoreLog.Error(LogCategory.Stage, error); }
        }

        private void enqueueProgress()
        {
            if (m_session == null || m_session.lifetime.IsCancellationRequested || m_progress <= m_cloudProgress) return;
            m_uploads.enqueue(new StageRequest { playerID = m_session.playerID, stage = m_progress });
        }

        // 等到出队时再检查上限，前一项成功可能已缩小与服务器的进度差。
        private bool canSend(StageRequest request)
        {
            if (request.stage <= m_cloudProgress) return false;
            if (request.stage - m_cloudProgress <= 50) return true;
            if (!m_overLimit)
                CoreLog.Warning(LogCategory.Stage, $"关卡进度从 {m_cloudProgress} 到 {request.stage} 超过 50，暂不补传。");
            m_overLimit = true;
            return false;
        }

        private void confirm(StageRequest request)
        {
            m_cloudProgress = request.stage;
            CoreLog.Log(LogCategory.Stage, $"[StageControl] 关卡进度上传成功，stage={request.stage}。");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void reset()
        {
            var current = GetExistingInstance();
            if (current != null) ClearInstance(current);
        }
    }
}
