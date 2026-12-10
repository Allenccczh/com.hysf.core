[返回包首页](<../../README.md>)

# Fps：轻量帧率 HUD

## 接入

组件 **`Core.Fps.FpsHud`** 属于 **`Core.Runtime`**，源码见 [FpsHud](<Runtime/FpsHud.cs>)。把它挂到业务场景的一个启用 GameObject 上即可开始采样与显示，无需初始化调用、配置资产、Canvas、业务相机或输入模块。

- 没有公开的配置字段、Inspector 参数、数据查询 API 或自定义显示接口。
- 通过组件/对象的启用、停用或销毁控制显示，不必编写接入脚本。
- 不自动创建对象、不自动跨场景常驻，也不是全局单例。`DisallowMultipleComponent` 只限制同一 GameObject 重复添加；不要在多个对象上同时挂载，以免 HUD 重叠。

## 指标含义

| 显示 | 含义 |
| --- | --- |
| `FPS` | 根据真实 Update 间隔计算的近期平均帧率，约每 0.5 秒更新 |
| `MAX (1s)` | 最近约 1 秒内最长的单次 Update 间隔，单位为毫秒；不是最高 FPS |
| `--` | 刚启用或重置后尚无足够的完整采样，属正常状态 |

采样使用 `Time.realtimeSinceStartupAsDouble`，不依赖 `Time.timeScale`；即使 `timeScale = 0`，只要 Unity 继续执行 Update，仍会采样。它衡量应用观察到的帧间隔，不区分脚本、渲染或等待时间，**不是精确 CPU/GPU 耗时分析器**，也不会设置 `Application.targetFrameRate`。

启用组件、从暂停恢复或重新获得焦点时会清空历史，并跳过首个不完整间隔，避免把后台等待时间误计为长帧。

## 显示与限制

HUD 使用 IMGUI 绘制在屏幕安全区右上角，边距 8 像素、最大区域 170×48 像素、字号 14。它不创建可交互控件、不处理输入；位置、字号、刷新周期和样式都是实现内的固定值，不是可调 Inspector 设置。

- 看不到 HUD：检查对象和组件是否启用，以及是否已有其他 IMGUI 内容遮挡。
- 出现重叠文字：检查场景中是否存在多个 HUD 对象，尤其是自行设为常驻的对象与新场景对象同时存在时。
- 切回应用后暂时显示 `--`：等待重新采样，不需要额外初始化。
- 数值与 Profiler 不同：两者统计窗口和含义不同；定位性能瓶颈仍应使用 Unity Profiler 和目标设备工具。
- 固定像素布局不随业务 CanvasScaler 缩放，不应当作可主题化的业务 UI 面板。

## 关联与验证

本组件不依赖 [UIManager](<../UI/README.md>)，也不需要 [LogConfig](<../Log/README.md>)。若需要业务 UI 安全区容器，参见 UI 模块的 SafeAreaFitter，两者不是同一个布局组件。

接入后可人工确认启停显示、`timeScale = 0`、后台/焦点恢复、屏幕旋转和安全区边界。开发工程与通用验证说明见 [开发与验证](<../../Documentation~/Development.md>)；这些检查建议不是已完成真机或性能验证的声明。
