# Stage 主线进度

[返回包首页](../../README.md)

在 Unity 主线程使用 `Core.Stage.StageControl.Instance`。进度表示已解锁到的主线序号，初始为 1，完成第一关后传 2。实际关卡 ID、循环顺序和失败次数由游戏维护。

```csharp
var stage = Core.Stage.StageControl.Instance;
int unlocked = stage.getProgress();
stage.setProgress(unlocked + 1); // 仅在通过当前最高关卡后调用
```

`setProgress` 只接受更大的序号，立即持久化。重玩时传入已解锁的真实序号，避免重复推进。

## 云端进度

通过 [SaveManager](../Save/README.md) 启用统一云存档。登录前和关闭同步时 `getCloudProgress()` 返回 null。登录后读取的是本次登录或最近上传成功时确认的进度。

- 云端领先时触发 `onCloudProgressAvailable`，游戏继续使用本地进度。可在回到主页时调用 `canRestore()` 判断是否提示，即使错过通知也可恢复。
- 玩家确认后调用 `restoreCloudProgress()`。仅在云端仍领先时返回 true 并更新本地，业务自行刷新关卡。该操作不修改 Record。
- 每次进度增加都立即保存本地。同步已启用时按顺序提交至 `/sc_stage/updateStage`，出队时以最近确认的云端进度为准。追平或落后时跳过，领先超过 50 关时保留本地并告警，不拆分请求。详见[上传队列和重试](../Save/README.md#上传队列和重试)。
- 服务器允许低进度覆盖高进度，客户端只能保护本次已知进度。两台设备同时游玩时无法保证云端进度单调递增。
