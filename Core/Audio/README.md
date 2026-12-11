# Audio：背景音乐与音效

[返回使用导航](<../../README.md>) · [资源管理](<../Resource/README.md>) · [日志](<../Log/README.md>)

[AudioManager](<Runtime/AudioManager.cs>) 是由业务场景提供的唯一音频组件，命名空间 **`Core.Audio`**，程序集 **`Core.Runtime`**。它通过 ResourceManager 加载并持有 `AudioClip`，不需要 ModuleManager 驱动。与 `AudioManager.Instance` 不同，`TryGetInstance(out ...)` 在组件尚未就绪时不会抛出异常。

## 场景接线

通过 Hierarchy 的 **GameObject → Hysf Core → Audio Resident (2D Only)** 创建二维音频节点，或选择 **Audio Resident (2D + 3D)** 增加 16 个三维发声器。也可导入 [Quick Start](<../../Samples~/QuickStart/README.md>) 后拖入 `AudioResident.prefab`，示例预制体配置为二维模式。要跨场景播放，由业务宿主管理节点的常驻和销毁。

| Inspector 配置 | 行为 |
| --- | --- |
| **Sound 3D Pool Size**（`sound3DPoolSize`） | 默认 16。设为 0 时仅使用二维音频，`PlaySound3D` 立即返回 `false`；正数指定最大三维同时播放数。 |
| **Auto Create Missing Components**（`autoCreateMissingComponents`） | 默认开启，运行时优先复用组件，再补齐根节点的两个二维源、三维子节点以及受管理的监听器。关闭后须手动绑定引用，配置无效会抛出异常。 |
| **Manage Audio Listener**（`manageAudioListener`） | 默认开启，由子节点上的 [AutoAudioListenerFollower](<Runtime/AutoAudioListenerFollower.cs>) 同步监听器到可用的 `MainCamera`。关闭时可继续使用场景已有的监听器。 |

手动接线时，音乐源与二维音效源使用 Manager 同节点上的两个独立 `AudioSource`。三维池启用时，在不同子节点绑定与容量匹配的发声器，设置有限的正数距离且最小值不超过最大值，默认 5／50 Unity 世界单位。启用监听器管理时，场景中只保留一个生效的 `AudioListener`，并在监听器所在节点挂载跟随组件。

播放前将音频标记为 Addressable 并配置地址和内容。从 Unity 主线程在 `AudioManager` 就绪后调用播放接口，可先按[资源文档](<../Resource/README.md>)初始化。重复的 `AudioManager` 会被禁用并通过 `LogCategory.Audio` 报告。

## 最小示例

配置 `Audio/Music`、`Audio/Click`、`Audio/Impact` 三个示例地址，或改为项目自己的地址。从已完成场景接线的业务脚本 `await` 调用；`false` 表示相应请求未成功提交，不一定是加载错误。

```csharp
using System.Threading.Tasks;
using Core.Audio;
using UnityEngine;

// 演示音乐启动、二维提示音和三维命中音效。
public static class AudioExample
{
    // 预热提示音，再启动可循环的背景音乐。
    public static async Task<bool> startMusicAsync()
    {
        if (!AudioManager.TryGetInstance(out AudioManager audio)) return false;
        if (!await audio.PreloadClipAsync("Audio/Click")) return false;
        audio.SetMusicVolume(0.6f);
        return await audio.PlayMusic("Audio/Music", loop: true);
    }

    // 同一播放帧内，合并启用此选项的同地址二维提示音请求。
    public static Task<bool> playClickAsync() =>
        AudioManager.Instance.PlaySound2D("Audio/Click", oncePerFrame: true);

    // 在给定世界坐标提交一次三维播放，不跟随移动目标。
    public static Task<bool> playImpactAsync(Vector3 worldPosition) =>
        AudioManager.Instance.PlaySound3D("Audio/Impact", worldPosition);
}
```

后两个示例假定调用点已有有效 Manager；调用点可能跨场景或早于初始化时，改用 `TryGetInstance` 并处理缺失。业务不需要自己释放预热的音频句柄，组件会在停用时回收。

## API 与行为

| API | 行为 |
| --- | --- |
| `Instance` / `TryGetInstance(out audio)` / `IsStarted` | 获取或检查当前已启用并初始化的组件。 |
| `SpatialSourceCapacity` | 已配置的三维发声器数量，二维模式为 0。 |
| `PreloadClipAsync(address)` | 加载并缓存 Clip，不播放。 |
| `PlayMusic(path, loop = true)` | 最新有效请求才可提交；相同 Clip 和循环设置已在播放或暂停时保留进度。 |
| `PlaySound2D(path, oncePerFrame = false)` | 在二维源上叠加一次音效。 |
| `PlaySound3D(path, worldPosition, oncePerFrame = false)` | 在有限的世界坐标播放一次；池关闭或用满时返回 `false`，保留正在播放的声音。 |
| `PauseMusic()` / `ResumeMusic()` / `StopMusic()` | 只影响音乐；暂停保留进度，停止还会使未完成的音乐请求失效。 |
| `SetMusicVolume(volume)` / `SetSoundVolume(volume)` | 音量范围 `0..1`；可通过 `MusicVolume`、`SoundVolume` 读取，不自动持久化。 |

`Play*` 返回 `true` 表示已经提交播放或保留当前同一首音乐，不代表音频已播放完，也不保证设备可听。`oncePerFrame` 只约束启用该选项的同地址请求，二维与三维分别统计，在加载后检查实际播放帧，不在请求发起帧检查。

## 清理与排错

- Clip 按大小写敏感的地址共享缓存和资源占用。加载失败也会保留至本次启用周期结束；修复地址或资源后，重新启用组件可建立新一轮缓存。
- 停用或销毁会停止播放、取消当前等待并归还句柄。组件停用期间不接受播放；业务全局关闭时，先停用音频，再关闭 ResourceManager。
- 无声时依次检查：返回值 → Manager 是否启用且引用齐全 → 地址和内容构建 → 监听器及 `MainCamera` → 音量和三维距离。音频警告使用 `LogCategory.Audio`，资源加载细节可通过 `LogCategory.Resource` 查看。
- 手工回归建议覆盖：音乐切换与暂停恢复、重复二维请求、三维池满、切场景后相机跟随，以及停用时是否有迟到播放。
