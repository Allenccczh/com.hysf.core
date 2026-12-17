# SaveManager 云存档开关

[返回包首页](../../README.md)

正式项目和 PlatformSdkTest 都通过 `Core.Save.SaveManager` 统一控制 [Stage](../Stage/README.md) 和 [Record](../Record/README.md)。

[日志配置](../Log/README.md)中的 `Save` 控制云存档解析、合并与上传结果，`Net` 控制 HTTP 请求和重试明细。关闭日志不改变云存档开关。

```csharp
using Core.Save;

SaveManager.setCloudSaveEnabled(true);
bool enabled = SaveManager.isCloudSaveEnabled;
```

- 在 Unity 主线程设置。默认关闭，设置只对本次运行有效。
- 登录前或登录中开启，先使用本地存档，等游戏服登录成功后按最新开关同步。开关本身不发起登录。
- 登录后开启，直接使用 [LoginService.currentLogin](../Login/README.md#background)。重复开启不会重复合并。同一登录期间重新开启时只补传未确认的修改。
- 调用 `SaveManager.setCloudSaveEnabled(false)` 取消在途上传和等待重试，清空两个队列。登录身份和本地存储保持有效。
- `isCloudSaveEnabled` 表示开关选择。登录状态读取 `LoginService.isLoggedIn`。开启不代表服务器已经确认所有写入。

## 上传队列和重试

- 登录成功并应用云档后，Stage 和 Record 各有一条先进先出队列，可以同时上传。每个模块同一时间只发送一个任务。所有 Record 共用一条队列。
- 每次符合条件的保存都保留自己的快照。通过 [ShortConnect](../Net/README.md) 发送，单次超时 5 秒，传输失败或超时后等待 2 秒，最多额外重试 3 次。业务码失败或响应格式错误直接结束当前任务。
- 成功时只确认该次提交的快照。次数耗尽后保留未同步的本地修改，继续处理下一项。网络恢复不会单独重建已失败的任务，后续修改、重新开启或下次登录会按同步规则处理。
- 队列只保存在内存。断网期间连续保存会积压任务，每项连续超时约占用队列 26 秒。退出或关闭同步后再次启用，只会根据最新本地进度和记录补传。
- 登录重试间隔仅用于登录。旧版 `LoginService.startCloudSave` 的间隔参数保留兼容，上传始终使用上述固定策略。

## 测试场景

PlatformSdkTest 中拨动开关立即生效，返回首页不会关闭。开启后直接点首页“测试登录”即可加载存档，无需填写输入框或点“同步”。已登录时开启会使用本次登录快照。“同步”按钮只提交手动输入的内容，未登录且开关开启时沿用共享登录流程。

测试场景在云端关卡领先时主动调用 `restoreCloudProgress()`。Core 保留业务决定恢复时机的行为。Console 搜索 `[SaveManager]` 查看开关、加载完成或跳过合并的日志。加载完成表示登录快照已处理，关卡上传成功另有 `[StageControl]` 日志。

兼容旧版的 `BackgroundLoginOptions.enableCloudSave = true` 和 `LoginService.startCloudSave(token)`。显式设置过开关后，旧登录参数不会覆盖它。
