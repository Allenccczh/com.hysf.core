[返回包首页](<../../README.md>)

# Platform：平台登录、广告与侧边栏入口

<a id="support"></a>

## 作用与边界

平台模块统一微信小游戏、抖音小游戏、Windows 和普通 WebGL 的登录、激励广告、插屏广告以及抖音侧边栏复访入口能力。业务代码使用 **`Core.Platform`** 命名空间；自定义业务程序集引用 **`Core.Runtime`**。不要直接依赖具体渠道实现，它们是内部类型，并且只在对应 SDK 与子平台条件满足时编译。

本模块不实现游戏账号服务端，也不负责将平台登录码兑换为业务会话；不提供支付、分享或其他未列出的平台能力。编辑器使用 Windows 模拟行为，不会调用小游戏 SDK。

| 运行目标 | `loginAsync()` | `showRewardAdAsync()` | `showInterstitialAdAsync()` | 侧边栏入口（`checkSidebarAvailableAsync` / `navigateToSidebarAsync` / `isFromSidebar` / `onShow`） |
| --- | --- | --- | --- | --- |
| 编辑器、Windows | 抛出 `NotSupportedException` | 模拟成功，返回 `true` | 不支持，返回 `false` | 不支持，均返回 `false`；不触发 `onShow` |
| 普通 WebGL | 抛出 `NotSupportedException` | 模拟成功，返回 `true` | 不支持，返回 `false` | 不支持，均返回 `false`；不触发 `onShow` |
| 微信小游戏 | 返回官方 SDK 的临时登录码 | 完整观看为 `true`；提前关闭或失败为 `false` | **当前实现已禁用，返回 `false`** | 不支持，均返回 `false` |
| 抖音小游戏 | 返回官方 SDK 的临时登录码 | 完整观看为 `true`；提前关闭或失败为 `false` | 成功展示并关闭为 `true`，否则为 `false` | 支持；冷启动采集与 `TTAppLifeCycle.OnShow` 自动刷新 |

微信插屏禁用是当前实现限制，不是通过填写广告位或 Inspector 开关即可开启。其他运行平台，以及未选择微信/抖音子平台的 MiniGame 构建，不在本模块支持范围内。

## 接入前置

1. 先按 [Log 手册](<../Log/README.md>) 创建日志配置，并在平台调用之前执行 `CoreLog.Configure(config)`。平台日志使用 `LogCategory.Platform`，由配置中的 **Platform Enabled** 控制。
2. 小游戏项目自行安装并锁定目标渠道官方 SDK；Core 包不会自动安装它们。团结引擎 MiniGame 构建需激活对应子平台，每次构建一个渠道。
3. 在业务全局启动脚本中集中定义同一 Unity 项目的所有马甲配置：以正整数 Game ID 为键，同一 ID 的微信、抖音四个广告位放在同一个 `AppConfigItem` 中。
4. **在 Unity 主线程初始化，并等待完成后再开放登录、广告交互。** 不要从工作线程调用 SDK 入口。

渠道编译条件见 [微信程序集](<Wechat/Core.Platform.Wechat.asmdef>) 和 [抖音程序集](<Douyin/Core.Platform.Douyin.asmdef>)：要求非编辑器、对应 `MINIGAME_SUBPLATFORM_*` 宏及 SDK 包条件满足。微信 SDK 包标识为 `com.qq.weixin.minigame`，版本表达式为 `0.1.32`；抖音为 `com.bytedance.starksdk`，版本表达式为 `6.2.1`。编译条件不等于所有后续 SDK 版本均已实测。

官方安装说明：[微信 SDK](<https://docs.unity.cn/cn/tuanjiemanual/Manual/WechatSDK.html>)、[抖音 SDK](<https://docs.unity.cn/cn/tuanjiemanual/Manual/DouyinSDK.html>)。开发工程使用的具体 SDK 版本与真机验证步骤见 [开发与验证](<../../Documentation~/Development.md>)，不要把验证工程的本地 SDK 目录当成包内资源。

## 最小初始化示例

把下面类型放到使用方项目，在全局启动流程中调用并等待 `GamePlatformBootstrap.initializeAsync()`。Game ID 与广告位均需替换为项目自己的配置；桌面预览只模拟激励成功，不能验证这些广告位是否有效。

```csharp
using System.Threading.Tasks;
using Core.Platform;

// 集中解析当前马甲，并启动对应渠道平台。
public static class GamePlatformBootstrap
{
    private const int PREVIEW_GAME_ID = 1001;
    private const string CONFIG_URL = ""; // 主包和马甲包共用的远程配置地址。

    // 在 Unity 主线程调用；包内有 Game ID 时，备用 ID 不会覆盖它。
    public static Task initializeAsync()
    {
        return PlatformManager.initializeAsync(
            resolveAppConfig,
            fallbackGameID: PREVIEW_GAME_ID);
    }

    // 只创建命中的配置，同一 ID 的两个渠道广告位写在一个分支中。
    private static AppConfigItem resolveAppConfig(int gameID)
    {
        return gameID switch
        {
            PREVIEW_GAME_ID => new AppConfigItem(gameID, "主包",
                configUrl: CONFIG_URL,
                wechatRewardedAdUnitId: "替换为微信激励广告位",
                wechatInterstitialAdUnitId: "替换为微信插屏广告位",
                douyinRewardedAdUnitId: "替换为抖音激励广告位",
                douyinInterstitialAdUnitId: "替换为抖音插屏广告位"),
            1002 => new AppConfigItem(gameID, "马甲包",
                configUrl: CONFIG_URL,
                wechatRewardedAdUnitId: "替换为马甲微信激励广告位",
                douyinRewardedAdUnitId: "替换为马甲抖音激励广告位"),
            _ => null
        };
    }
}
```

包内的 [全局启动模板](<Examples/AppConfigBootstrapExample.cs>) 还展示了按编译条件区分预览 ID 和小游戏包内 ID 的写法。**该模板全部被注释，不会自动执行**：复制到业务工程，取消外层注释并填写实际配置后再接入启动流程。备用 ID 也可以用于有意未绑定 Game ID 的小游戏；若要求小游戏必须绑定 ID，就像模板一样不向小游戏入口传入备用值。

初始化完成后，在已有的异步业务方法中使用：

```csharp
// 登录仅适用于微信、抖音；失败会抛出异常，由业务边界处理。
string code = await PlatformManager.instance.loginAsync();
// 将 code 交给游戏服务端兑换会话，不把它当作长期用户身份。

// 广告失败与提前关闭都可能返回 false；只有 true 才发放本次观看奖励。
bool completed = await PlatformManager.instance.showRewardAdAsync();
```

### 抖音侧边栏复访接入示例

```csharp
using System.Threading.Tasks;
using Core.Platform;

// 1. 大厅初始化后，检测当前宿主是否支持侧边栏入口，决定是否显示侧边栏按钮。
bool showSidebarEntry = await PlatformManager.instance.checkSidebarAvailableAsync();

// 2. 打开侧边栏弹窗时，根据当前是否从侧边栏进入切换按钮状态（“领取奖励”或“去侧边栏”）。
bool canClaimReward = PlatformManager.instance.isFromSidebar();

// 3. 弹窗打开期间订阅 onShow，玩家点击“去侧边栏”并从侧边栏卡片复访切回时实时刷新状态。
void handlePlatformShow(PlatformShowInfo info)
{
    if (info.IsFromSidebar)
    {
        // 切换按钮为可领奖状态
    }
}
PlatformManager.instance.onShow += handlePlatformShow;

// 4. 点击“去侧边栏”按钮时发起宿主跳转。
bool navigated = await PlatformManager.instance.navigateToSidebarAsync();

// 5. 弹窗关闭时记得退订事件。
PlatformManager.instance.onShow -= handlePlatformShow;
```

## Game ID 与 Build Profile

Game ID 是业务马甲标识，不是渠道 AppID，也不是广告位 ID。

在支持 MiniGame Build Profile 的团结编辑器中：

1. 在 **File → Build Settings → MiniGame** 激活微信或抖音渠道。
2. 创建并选择对应渠道的 Build Profile，在 Inspector 填写该渠道 AppID、导出目录，以及与解析函数匹配的 **Game ID**。
3. 只启用本次要构建的 Profile，使用编辑器原生的普通 **Build**，不要选择 Build Scripts Only；Game ID 必须随游戏数据导出。包的编辑器扩展会在构建时把绑定的 Game ID 写入游戏 Resources，构建结束后清理临时资源。
4. 在渠道开发者工具或真机核对 `AppConfig.getGameID()` 与 `PlatformManager.instance.Type`，再验证登录与广告。

Game ID 必须为正整数；Profile 填 `0` 表示清除绑定、沿用未绑定流程。该 Inspector 扩展针对团结引擎的小游戏 Profile API，不表示普通 Unity 2022.3 具有相同构建界面。无需手工在只读包目录内创建或修改构建 ID 资源。

启动选择规则：

- 微信、抖音优先读取包内 Game ID；没有包内 ID 才使用 `fallbackGameID`。
- 编辑器、Windows、普通 WebGL 不读取小游戏包内 ID，可传入备用 ID。
- 没有可用 ID、ID 非正整数、解析返回 `null`、返回配置的 ID 不匹配，都会导致初始化失败。
- 已通过旧入口预选配置时会复用它，但与包内 Game ID 冲突会报错；备用 ID 不会替换已选配置。

## 公共 API 速查

| 入口 | 用途 |
| --- | --- |
| `PlatformManager.initializeAsync(resolveConfig, fallbackGameID = null)` | 解析并初始化本次运行的平台，返回 `Task` |
| `PlatformManager.initializeAsync()` | 使用已注册/选择的配置初始化，兼容旧接入方式 |
| `PlatformManager.instance` | 获取已创建的 `PlatformBase`；未创建时抛 `InvalidOperationException` |
| `PlatformBase.Type` | 获取 `PlatformType`：`Windows`、`Web`、`Douyin`、`Wechat` |
| `PlatformBase.EnterScene` | 获取最近一次冷启动或切回前台的入口场景码；无值时为空字符串 |
| `PlatformBase.LastShowInfo` | 获取 `PlatformShowInfo`（含 `Scene`、`LaunchFrom`、`Location`、`IsFromSidebar`） |
| `PlatformBase.onShow` | 切回前台并刷新入口信息后触发的 `Action<PlatformShowInfo>` 事件 |
| `loginAsync()` | `Task<string>`，取得临时登录码；不支持或失败时抛异常 |
| `showRewardAdAsync()` | `Task<bool>`，完整观看成功才为 `true` |
| `showInterstitialAdAsync()` | `Task<bool>`，成功展示并关闭才为 `true`，受支持矩阵限制 |
| `checkSidebarAvailableAsync()` | `Task<bool>`，检查宿主是否支持侧边栏入口；不支持渠道返回 `false` |
| `navigateToSidebarAsync()` | `Task<bool>`，请求跳转到侧边栏入口场景；不支持或失败返回 `false` |
| `isFromSidebar()` | `bool`，判断最近一次冷启动或回前台是否来自侧边栏（抖音匹配 `021001`/`021036`/`101001`/`101036` 或 `launchFrom == "homepage" && location == "sidebar_card"`） |
| `new AppConfigItem(gameID, name, ...)` | 提供马甲信息、四个可选渠道广告位和可选的完整 `configUrl`。地址参数追加在构造函数末尾，默认空字符串，公开属性只读 |
| `AppConfig.getAppConfig().configUrl` | 取得当前 Game ID 的配置文件地址。由业务决定是否[下载配置](../Config/README.md)或[登录](../Login/README.md) |
| `AppConfig.getGameID()` / `getAppConfig()` | 取得当前马甲；尚未选择时抛异常 |
| `AppConfig.register(item)` | 兼容注册入口；ID 必须为唯一正整数 |
| `AppConfig.setCurrentGameID(gameID)` | 从已注册配置中选择本次马甲；平台绑定后不能切换 |

API 定义见 [PlatformManager](<Runtime/PlatformManager.cs>)、[PlatformBase](<Runtime/PlatformBase.cs>)、[AppConfig](<Runtime/AppConfig.cs>)。

### 兼容的注册方式

已有项目仍可先为每个马甲调用 `AppConfig.register(new AppConfigItem(...))`。编辑器、Windows 和 Web 先 `AppConfig.setCurrentGameID(id)`，再等待无参 `PlatformManager.initializeAsync()`；小游戏可由包内 Game ID 从已注册配置中选择。不要在每次场景加载时重复注册同一 ID。

## 生命周期、失败与排错

- 同一次运行只创建一个平台实例；创建后锁定当前 Game ID，不能运行中切马甲。重复初始化复用配置和 SDK 初始化任务。初始化失败任务同样会复用，重复调用不是重试 SDK 的接口。
- 平台初始化完成不代表广告必然可播放。初始化过程会准备广告，广告位缺失、SDK 创建失败或渠道限制会另行记录广告诊断；没有配置的广告类型不可依赖。
- 激励与插屏共享广告互斥状态；一个广告请求尚未完成时，另一个请求直接返回 `false`，不会排队。
- 登录异常向上传递；广告 SDK 错误通常记录后返回 `false`。业务仍需处理启动配置错误和登录异常，不能只检查广告布尔值。
- 抖音插屏首次展示及相邻展示受宿主频率限制。被拒绝时查看日志错误码，不要连续点击当作强制重试。[抖音插屏接口](<https://developer.open-douyin.com/docs/resource/zh-CN/mini-game/develop/api/c-api/ads/interstitial-ad>)。
- 出现“未加载官方 C# SDK 或渠道程序集”：检查 SDK 是否由游戏工程安装、目标子平台是否激活以及对应程序集条件是否满足。
- 出现“缺少/未找到/不匹配 gameID”：核对 Profile 绑定、解析分支及预览备用 ID；不要用 AppID 替代 Game ID。
- 看不到诊断：检查 [Log 配置](<../Log/README.md>) 的 Platform Enabled；编辑器广告模拟成功不是 SDK 真机验证结果。

<a id="migration-020"></a>

## 0.2.0 迁移

0.2.0 新增按 Game ID 解析配置的初始化入口，只创建并复用当前马甲配置。迁移时：

1. 删除对已移除类型 **`PlatformSettings`** 和属性 **`AppConfigItem.platformSettings`** 的引用；广告位直接由 `AppConfigItem` 的四个对应属性提供。
2. 将原 `AppConfigItem` 构造时传入的嵌套配置，改成直接传入 `wechatRewardedAdUnitId`、`wechatInterstitialAdUnitId`、`douyinRewardedAdUnitId`、`douyinInterstitialAdUnitId` 四个参数。建议使用命名参数，避免混淆渠道和广告类型。
3. 将已移除的 **`PlatformManager.initializeAsync(PlatformSettings)`** 调用改为本页的解析入口。按 Game ID 返回一个 `AppConfigItem`，为编辑器/桌面/普通 WebGL 配好备用 ID，为小游戏绑定 Profile Game ID。
4. 如果继续使用旧的注册流程，`AppConfig.register()`、`AppConfig.setCurrentGameID()` 和无参 `PlatformManager.initializeAsync()` 仍可保留，但构造 `AppConfigItem` 的代码同样要改成四个直接广告位参数。
5. 场景/Prefab 中已序列化的旧嵌套广告位会在反序列化时迁移到新字段；已填写的新字段优先。**序列化迁移不替代上述 C# 调用代码适配**，也不会自动生成游戏的配置解析函数。

## 关联文档

- [Log](<../Log/README.md>)：平台诊断分类与启动配置。
- [开发与验证](<../../Documentation~/Development.md>)：开发工程 SDK 锁定、测试场景接线、构建与真机验证。该工程的测试场景、脚本、日志资产和本地 SDK 目录不是发布 UPM 包自带内容。
