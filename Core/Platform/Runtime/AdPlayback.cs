using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using UnityEngine;

namespace Core.Platform
{
    /// <summary>用一个异步结果表示原生广告的一次播放，并清理本次 SDK 监听。</summary>
    internal sealed class AdPlayback
    {
        /// <summary>在 Unity 主线程上执行 SDK 投递的回调，并将其异步异常交给当前广告请求。</summary>
        private sealed class SdkCallContext : SynchronizationContext
        {
            private readonly SynchronizationContext m_parent;
            private readonly AdPlayback m_playback;

            /// <summary>保留 Unity 原有的线程调度和当前请求。</summary>
            internal SdkCallContext(SynchronizationContext parent, AdPlayback playback)
            {
                m_parent = parent;
                m_playback = playback;
            }

            /// <summary>异步安排一项 SDK 工作，包括 async void 抛回的异常。</summary>
            public override void Post(SendOrPostCallback callback, object state) =>
                m_parent.Post(value => invoke(callback, value), state);

            /// <summary>沿用 Unity 原有的同步调度。</summary>
            public override void Send(SendOrPostCallback callback, object state) =>
                m_parent.Send(value => invoke(callback, value), state);

            /// <summary>上下文副本仍属于同一次 SDK 调用。</summary>
            public override SynchronizationContext CreateCopy() => this;

            /// <summary>将异步操作启动通知转发给 Unity。</summary>
            public override void OperationStarted() => m_parent.OperationStarted();

            /// <summary>将异步操作结束通知转发给 Unity。</summary>
            public override void OperationCompleted() => m_parent.OperationCompleted();

            /// <summary>在广告请求的边界内执行一项 SDK 工作，随后恢复 Unity 上下文。</summary>
            private void invoke(SendOrPostCallback callback, object state)
            {
                SynchronizationContext previous = Current;
                SetSynchronizationContext(this);
                try { callback(state); }
                catch (Exception error) { m_playback.fail($"SDK 异步异常。{error}"); }
                finally { SetSynchronizationContext(previous); }
            }
        }

        private readonly TaskCompletionSource<bool> m_result =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string m_logPrefix;
        private Action m_detach;
        private Action m_show;
        private bool m_completed;
        private bool m_loaded;
        private bool m_shown;
        private int m_callbackWait;

        /// <summary>指示本次广告是否已经结算。</summary>
        internal bool IsCompleted => m_completed;

        /// <summary>为本次播放记录渠道和广告类型。</summary>
        internal AdPlayback(PlatformType platform, string adName) => m_logPrefix = $"[Core.Platform] {platform} {adName}";

        /// <summary>创建广告对象并记录初始化结果。</summary>
        internal T initialize<T>(string adUnitId, Func<T> create) where T : class
        {
            CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}初始化开始。");
            if (string.IsNullOrWhiteSpace(adUnitId))
            {
                fail("初始化失败。未配置广告位 ID。");
                return null;
            }

            try
            {
                T ad = create();
                if (ad == null)
                {
                    fail("初始化失败。SDK 未创建广告对象。");
                    return null;
                }
                CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}初始化成功。");
                return ad;
            }
            catch (Exception error)
            {
                fail($"初始化失败。{error}");
                return null;
            }
        }

        /// <summary>启动原生广告，创建和展示阶段的同步错误也会完成本次请求。</summary>
        internal Task<bool> play(Action<AdPlayback> show)
        {
            if (m_completed) return m_result.Task;
            try { show(this); }
            catch (Exception error) { fail($"调用失败。{error}"); }
            return m_result.Task;
        }

        /// <summary>提前创建广告并注册回调，保存实际展示时执行的操作。</summary>
        internal AdPlayback prepare(Func<AdPlayback, Action> setup)
        {
            _ = play(request =>
            {
                Action show = setup(request);
                if (!m_completed) m_show = show;
            });
            return this;
        }

        /// <summary>取出提前创建的广告，创建失败或已使用时重新准备。</summary>
        internal static Task<bool> playPrepared(ref AdPlayback prepared, PlatformType platform, string adName,
            Func<AdPlayback, Action> setup)
        {
            AdPlayback request = prepared;
            prepared = null;
            if (request == null || request.IsCompleted) request = new AdPlayback(platform, adName).prepare(setup);
            return request.play(playback => playback.m_show());
        }

        /// <summary>让本次 SDK 的 async void 调用把异步异常投递给广告请求。</summary>
        internal void observeSdkExceptions(Action call)
        {
            SynchronizationContext original = SynchronizationContext.Current;
            if (original == null) throw new InvalidOperationException("请在 Unity 主线程调用广告 SDK。");

            SynchronizationContext.SetSynchronizationContext(new SdkCallContext(original, this));
            try { call(); }
            finally { SynchronizationContext.SetSynchronizationContext(original); }
        }

        /// <summary>保存移除本次原生广告订阅的操作。</summary>
        internal void onComplete(Action detach) => m_detach = detach;

        /// <summary>记录 SDK 素材加载完成。</summary>
        internal void loaded()
        {
            if (m_completed || m_loaded) return;
            m_loaded = true;
            CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}加载完成。");
        }

        /// <summary>记录即将向 SDK 提交展示。</summary>
        internal void beginShow() => CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}展示开始。");

        /// <summary>记录 SDK 已接收展示调用，等待宿主事件确认展示。</summary>
        internal void submitted()
        {
            if (!m_completed && !m_shown)
                CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}展示请求已提交。");
        }

        /// <summary>记录 SDK 确认展示成功。</summary>
        internal void shown()
        {
            if (m_completed || m_shown) return;
            m_shown = true;
            CoreLog.Log(LogCategory.Platform, $"{m_logPrefix}展示成功。");
        }

        /// <summary>收到激励广告关闭事件后结算看完或取消。</summary>
        internal void closeReward(bool fullyWatched)
        {
            shown();
            finish(fullyWatched, fullyWatched ? "看完。" : "取消。");
        }

        /// <summary>收到插屏关闭事件后结算展示结果。</summary>
        internal void closeInterstitial()
        {
            shown();
            finish(true, "已关闭。");
        }

        /// <summary>记录 SDK 错误并结束本次播放。</summary>
        internal void fail(string message) => finish(false, message, warning: true);

        /// <summary>限制等待宿主回调的时间，开始下一阶段时替换上一次等待。</summary>
        internal void waitForCallback(double seconds, string timeoutMessage) =>
            _ = waitForCallbackAsync(++m_callbackWait, Time.realtimeSinceStartupAsDouble + seconds, timeoutMessage);

        /// <summary>以 Unity 主线程的实时时钟检查超时，支持小游戏和暂停时标。</summary>
        private async Task waitForCallbackAsync(int wait, double deadline, string timeoutMessage)
        {
            while (!m_completed && m_callbackWait == wait)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    fail(timeoutMessage);
                    return;
                }
                await Task.Yield();
            }
        }

        /// <summary>只记录一次终态，解除监听并完成异步广告结果。</summary>
        private void finish(bool success, string message, bool warning = false)
        {
            if (m_completed) return;
            m_completed = true;
            m_show = null;

            if (warning) CoreLog.Warning(LogCategory.Platform, m_logPrefix + message);
            else CoreLog.Log(LogCategory.Platform, m_logPrefix + message);

            try { m_detach?.Invoke(); }
            catch (Exception error) { CoreLog.Warning(LogCategory.Platform, $"{m_logPrefix}监听清理失败。{error}"); }
            finally
            {
                m_detach = null;
                m_result.SetResult(success);
            }
        }
    }
}
