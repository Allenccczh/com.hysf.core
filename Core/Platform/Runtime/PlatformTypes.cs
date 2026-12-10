using System;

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

    /// <summary>游戏启动时提供的渠道广告位配置。</summary>
    [Serializable]
    public sealed class PlatformSettings
    {
        public string wechatRewardedAdUnitId;
        public string wechatInterstitialAdUnitId;
        public string douyinRewardedAdUnitId;
        public string douyinInterstitialAdUnitId;
    }
}
