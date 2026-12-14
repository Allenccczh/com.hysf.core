// // 复制到使用方项目的全局启动脚本，取消外层注释并填写实际配置。
// // 在 Unity 主线程调用 initializeAsync() 一次，等待完成后再使用登录和广告。
//
// using System.Threading.Tasks;
// using Core.Platform;
//
// /// <summary>集中定义同一 Unity 项目的所有马甲包，并初始化当前平台。</summary>
// public static class AppConfigBootstrapExample
// {
//     private const int MAIN_GAME_ID = 1001;
//     private const string CONFIG_URL = ""; // 项目共用的完整配置地址，不使用时留空。
//
//     /// <summary>解析当前 Game ID 对应的配置，返回平台初始化任务。</summary>
//     public static Task initializeAsync()
//     {
// #if UNITY_EDITOR || UNITY_STANDALONE_WIN || (UNITY_WEBGL && !MINIGAME_SUBPLATFORM_WEIXIN && !MINIGAME_SUBPLATFORM_DOUYIN)
//         // 编辑器、Windows 和普通 WebGL 使用指定的预览 ID。
//         return PlatformManager.initializeAsync(resolveAppConfig, fallbackGameID: MAIN_GAME_ID);
// #else
//         // 微信和抖音读取 Build Profile 写入包内的 Game ID。
//         return PlatformManager.initializeAsync(resolveAppConfig);
// #endif
//     }
//
//     /// <summary>只创建命中的配置，同一 ID 的微信和抖音广告位放在同一个分支。</summary>
//     private static AppConfigItem resolveAppConfig(int gameID) => gameID switch
//     {
//         MAIN_GAME_ID => new AppConfigItem(gameID, "主包",
//             configUrl: CONFIG_URL,
//             wechatRewardedAdUnitId: "主包微信激励广告位 ID",
//             wechatInterstitialAdUnitId: "主包微信插屏广告位 ID",
//             douyinRewardedAdUnitId: "主包抖音激励广告位 ID",
//             douyinInterstitialAdUnitId: "主包抖音插屏广告位 ID"),
//         1002 => new AppConfigItem(gameID, "马甲包",
//             configUrl: CONFIG_URL,
//             wechatRewardedAdUnitId: "马甲包微信激励广告位 ID",
//             wechatInterstitialAdUnitId: "马甲包微信插屏广告位 ID",
//             douyinRewardedAdUnitId: "马甲包抖音激励广告位 ID",
//             douyinInterstitialAdUnitId: "马甲包抖音插屏广告位 ID"),
//         _ => null
//     };
// }
