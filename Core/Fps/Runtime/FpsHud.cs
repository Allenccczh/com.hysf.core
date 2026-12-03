using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Core.Fps
{
    /// <summary>独立统计实际帧间隔并在屏幕安全区右上角显示FPS及最近一秒最长帧耗时；生命周期由挂载对象管理，不依赖业务相机或输入。</summary>
    [DisallowMultipleComponent]
    public sealed class FpsHud : MonoBehaviour
    {
        /// <summary>刷新FPS文本的实际时间间隔，单位秒。</summary>
        private const double FpsRefreshInterval = 0.5;
        /// <summary>保留最长帧间隔样本的滚动窗口，单位秒。</summary>
        private const double FpsPeakWindow = 1.0;
        /// <summary>本组件拥有的最近一秒实际帧样本，容量足够时不产生逐帧托管分配。</summary>
        private readonly Queue<FrameSample> fpsSamples = new Queue<FrameSample>(256);
        /// <summary>最近一次实际Update时钟，单位秒，不受timeScale影响。</summary>
        private double previousFrameTime;
        /// <summary>当前FPS窗口累积的有效帧间隔，单位秒。</summary>
        private double fpsElapsed;
        /// <summary>当前FPS窗口完成的有效帧间隔数量。</summary>
        private int fpsFrameCount;
        /// <summary>是否需要跳过刚启用或恢复前台时的第一个不完整帧间隔。</summary>
        private bool awaitingFirstFpsFrame = true;
        /// <summary>低频更新并供OnGUI复用的两行显示文本，未完成采样时显示占位符。</summary>
        private string fpsText = "FPS: --\nMAX (1s): -- ms";
        /// <summary>首次绘制时创建的FPS文字样式，由本组件复用。</summary>
        private GUIStyle fpsStyle;
        /// <summary>一个已完成的实际帧间隔，时间戳用于逐出一秒窗口之外的旧样本。</summary>
        private readonly struct FrameSample
        {
            /// <summary>本帧结束的实际时钟，单位秒。</summary>
            public readonly double EndTime;
            /// <summary>有效的正帧间隔，单位秒。</summary>
            public readonly double Duration;

            /// <summary>保存一个完整的实际帧间隔。</summary>
            /// <param name="endTime">本帧结束的实际时钟，单位秒。</param>
            /// <param name="duration">有效的正帧间隔，单位秒。</param>
            public FrameSample(double endTime, double duration)
            {
                EndTime = endTime;
                Duration = duration;
            }
        }

        /// <summary>重新启用时清空统计，跳过第一个不完整帧间隔。</summary>
        private void OnEnable()
        {
            ResetFpsSamples();
        }

        /// <summary>在屏幕安全区右上角绘制不拦截输入的帧率和最长帧耗时，并恢复其他IMGUI控件的绘制层级。</summary>
        private void OnGUI()
        {
            int previousDepth = GUI.depth;
            GUI.depth = -100;
            DrawFps();
            GUI.depth = previousDepth;
        }

        /// <summary>使用不受timeScale影响的实际时钟逐帧采样，暂停游戏时继续刷新。</summary>
        private void Update()
        {
            RecordFpsFrame(Time.realtimeSinceStartupAsDouble);
        }
        /// <summary>记录实际帧间隔并逐出过期样本，每半秒更新FPS及最近一秒最长帧间隔文本。</summary>
        /// <param name="now">本次Update的实际时钟，单位秒，不受timeScale影响。</param>
        private void RecordFpsFrame(double now)
        {
            double duration = now - previousFrameTime;
            previousFrameTime = now;
            if (awaitingFirstFpsFrame)
            {
                awaitingFirstFpsFrame = false;
                return;
            }
            if (duration <= 0.0) return;
            fpsSamples.Enqueue(new FrameSample(now, duration));
            while (fpsSamples.Count > 0 && fpsSamples.Peek().EndTime <= now - FpsPeakWindow) fpsSamples.Dequeue();
            fpsElapsed += duration;
            fpsFrameCount++;
            if (fpsElapsed < FpsRefreshInterval) return;
            double longest = 0.0;
            foreach (FrameSample sample in fpsSamples)
                if (sample.Duration > longest) longest = sample.Duration;
            fpsText = string.Format(CultureInfo.InvariantCulture, "FPS: {0:0.0}\nMAX (1s): {1:0.0} ms",
                fpsFrameCount / fpsElapsed, longest * 1000.0);
            fpsElapsed = 0.0;
            fpsFrameCount = 0;
        }

        /// <summary>将FPS面板固定在屏幕安全区右上角，使用GUI左上角坐标；窄安全区内收缩面板。</summary>
        /// <param name="safeArea">以屏幕左下角为原点的安全区，单位像素。</param>
        /// <param name="screenHeight">完整屏幕高度，单位像素，用于转换GUI坐标。</param>
        /// <returns>安全区内带8像素边距、最大170×48像素的显示矩形。</returns>
        private static Rect CalculateFpsRect(Rect safeArea, int screenHeight)
        {
            float width = Mathf.Max(0f, Mathf.Min(170f, safeArea.width - 16f));
            float height = Mathf.Max(0f, Mathf.Min(48f, safeArea.height - 16f));
            return new Rect(safeArea.xMax - width - 8f, screenHeight - safeArea.yMax + 8f, width, height);
        }

        /// <summary>绘制不拦截输入的FPS背景及缓存文本，复用文字样式并恢复GUI颜色。</summary>
        private void DrawFps()
        {
            if (fpsStyle == null)
            {
                fpsStyle = new GUIStyle(GUI.skin.label);
                fpsStyle.fontSize = 14;
                fpsStyle.alignment = TextAnchor.MiddleLeft;
                fpsStyle.padding = new RectOffset(8, 8, 4, 4);
                fpsStyle.normal.textColor = Color.white;
            }
            Rect rect = CalculateFpsRect(Screen.safeArea, Screen.height);
            Color previous = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.7f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(rect, fpsText, fpsStyle);
            GUI.color = previous;
        }

        /// <summary>清除旧计数和峰值，重建实际时钟起点并显示占位符，恢复后首帧不计入统计。</summary>
        private void ResetFpsSamples()
        {
            fpsSamples.Clear();
            previousFrameTime = Time.realtimeSinceStartupAsDouble;
            fpsElapsed = 0.0;
            fpsFrameCount = 0;
            awaitingFirstFpsFrame = true;
            fpsText = "FPS: --\nMAX (1s): -- ms";
        }

        /// <summary>恢复前台时重新采样，避免把后台停留时间计为游戏卡顿。</summary>
        /// <param name="paused">进入后台时为真，恢复前台时为假。</param>
        private void OnApplicationPause(bool paused)
        {
            if (!paused) ResetFpsSamples();
        }

        /// <summary>重新获得桌面窗口焦点时清空统计，排除失焦期间的不完整帧间隔。</summary>
        /// <param name="focused">获得窗口焦点时为真，失去焦点时为假。</param>
        private void OnApplicationFocus(bool focused)
        {
            if (focused) ResetFpsSamples();
        }
    }
}
