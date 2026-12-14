using Core.Platform;

namespace Hysf.Core.Samples.QuickStart
{
    /// <summary>集中配置项目的远程地址和各马甲的渠道广告位。</summary>
    public static class QuickStartAppConfigs
    {
        /// <summary>主包与马甲包共用的远程配置 JSON 地址，不使用时留空。</summary>
        private const string CONFIG_URL = "";

        /// <summary>主包示例 Game ID，同时作为编辑器默认预览 ID。</summary>
        public const int MainGameId = 1001;

        /// <summary>按当前运行的 Game ID 返回对应马甲配置；未匹配时返回 null 以暴露配置遗漏。</summary>
        public static AppConfigItem Resolve(int gameId) => gameId switch
        {
            MainGameId => new AppConfigItem(
                gameId,
                "主包",
                configUrl: CONFIG_URL,
                wechatRewardedAdUnitId: "替换为微信激励广告位 ID",
                wechatInterstitialAdUnitId: "替换为微信插屏广告位 ID",
                douyinRewardedAdUnitId: "替换为抖音激励广告位 ID",
                douyinInterstitialAdUnitId: "替换为抖音插屏广告位 ID"),
            1002 => new AppConfigItem(
                gameId,
                "马甲包",
                configUrl: CONFIG_URL,
                wechatRewardedAdUnitId: "替换为马甲微信激励广告位 ID",
                wechatInterstitialAdUnitId: "替换为马甲微信插屏广告位 ID",
                douyinRewardedAdUnitId: "替换为马甲抖音激励广告位 ID",
                douyinInterstitialAdUnitId: "替换为马甲抖音插屏广告位 ID"),
            _ => null
        };
    }
}
