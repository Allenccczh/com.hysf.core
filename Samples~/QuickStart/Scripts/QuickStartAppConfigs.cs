using Core.Platform;

namespace Hysf.Core.Samples.QuickStart
{
    /// <summary>集中配置项目的所有马甲 Game ID 与各渠道广告位。</summary>
    public static class QuickStartAppConfigs
    {
        /// <summary>主包示例 Game ID，同时作为编辑器默认预览 ID。</summary>
        public const int MainGameId = 1001;

        /// <summary>马甲包示例 Game ID。</summary>
        public const int VariantGameId = 1002;

        /// <summary>按当前运行的 Game ID 返回对应马甲配置；未匹配时返回 null 以暴露配置遗漏。</summary>
        public static AppConfigItem Resolve(int gameId) => gameId switch
        {
            MainGameId => new AppConfigItem(
                MainGameId,
                "主包",
                wechatRewardedAdUnitId: "替换为微信激励广告位 ID",
                wechatInterstitialAdUnitId: "替换为微信插屏广告位 ID",
                douyinRewardedAdUnitId: "替换为抖音激励广告位 ID",
                douyinInterstitialAdUnitId: "替换为抖音插屏广告位 ID"),
            VariantGameId => new AppConfigItem(
                VariantGameId,
                "马甲包",
                wechatRewardedAdUnitId: "替换为马甲微信激励广告位 ID",
                wechatInterstitialAdUnitId: "替换为马甲微信插屏广告位 ID",
                douyinRewardedAdUnitId: "替换为马甲抖音激励广告位 ID",
                douyinInterstitialAdUnitId: "替换为马甲抖音插屏广告位 ID"),
            _ => null
        };
    }
}
