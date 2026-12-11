namespace Core.Platform
{
    /// <summary>Hysf Core 支持的 Unity 发布目标。</summary>
    public enum PlatformType
    {
        Windows = 0,
        Web = 1,
        Douyin = 2,
        Wechat = 3
    }

    /// <summary>表示一次启动或切回前台时的平台入口场景信息。</summary>
    public readonly struct PlatformShowInfo
    {
        /// <summary>创建不可变的平台入口场景快照。</summary>
        public PlatformShowInfo(string scene, string launchFrom = null, string location = null,
            bool isFromSidebar = false)
        {
            Scene = scene ?? string.Empty;
            LaunchFrom = launchFrom ?? string.Empty;
            Location = location ?? string.Empty;
            IsFromSidebar = isFromSidebar;
        }

        /// <summary>获取平台报告的入口场景码；无值时为空字符串。</summary>
        public string Scene { get; }

        /// <summary>获取宿主透传的启动来源标识（如抖音的 homepage）；无值时为空字符串。</summary>
        public string LaunchFrom { get; }

        /// <summary>获取宿主透传的入口位置标识（如抖音的 sidebar_card）；无值时为空字符串。</summary>
        public string Location { get; }

        /// <summary>指示本次进入是否来源于侧边栏入口。</summary>
        public bool IsFromSidebar { get; }
    }
}
