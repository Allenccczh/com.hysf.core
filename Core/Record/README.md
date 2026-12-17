# Record 整数记录、周期有效期与云存档

[返回包首页](../../README.md)

Record 为整数计数提供本地持久化、日/周/月截止时间和可选的云同步，例如活动次数、关卡尝试次数和累计计数。

## 前置条件与入口

- 准确 namespace 为 **`Core.Records`**，不是 `Core.Record`；程序集为 **`Core.Runtime`**，业务自定义 asmdef 引用该程序集。
- 在 **Unity 主线程**访问控制器及记录。无需初始化、`ModuleManager.Start()` 或每帧 Tick，也没有业务 Dispose/Flush 入口。
- 唯一取得入口为 `RecordControl.Instance.GetRecord(key, customKey = "")`。控制器和 Record 均不能由业务直接 new。
- 周期时间来自 [Common / TimeAssit](../Common/README.md#time-assit) 的设备系统时间与本地时区；不适用于服务器权威限次或安全校验。

## 业务日志上报

[游戏服登录](../Login/README.md)成功后，在 Unity 主线程调用静态方法 `RecordControl.doRecord(string reason, string customReason = "", object customData = null)`。业务自行决定上报时机和事件名称。

```csharp
using Core.Records;

// 在业务方法中调用
RecordControl.doRecord("LOGIN");
RecordControl.doRecord("STAGE", "startStage", new { stageID = 1001, difficulty = 2 });
```

每次调用通过 [ShortConnect](../Net/README.md) 向 `/sc_doRecord` 发送一次 JSON POST。请求包含当前登录的 `playerID`、事件名 `reason`、子类型 `customReason` 和 JSON 字符串 `customData`。直接传入匿名对象、字典或嵌套数据即可，库使用 Newtonsoft.Json 序列化。省略数据或传入 null 时发送 `"{}"`。

上报不读写计数，也不依赖云存档开关。未登录或事件名为空白时会记录警告并跳过。调用不等待回包，失败由 CoreLog 记录，不弹窗、不重试、不补发。

开启 `Record` 分类后，在 Console 搜索 `[doRecord]` 可查看上报开始和业务结果。仅当服务端返回 `code=0` 时输出“上报成功”。关闭 `Net` 不影响这些日志。排查传输失败或超时时，开启 `Net` 并查看 `[Core.Net]`。日志不打印 `customData`。

## 最小示例：每日次数与永久计数

将以下类型放入业务脚本，在主线程业务方法中调用。示例自定义类不属于包内 API。

```csharp
using Core.Records;

/// <summary>记录本地每日尝试次数和累计完成次数。</summary>
public static class ActivityRecordExample
{
    private const string DAILY_ATTEMPTS_KEY = "activityDailyAttempts";
    private const string TOTAL_COMPLETIONS_KEY = "activityTotalCompletions";
    private const int DAILY_LIMIT = 3;

    /// <summary>读取当前仍在有效期内的尝试次数，过期后自动表现为零。</summary>
    public static int getDailyAttempts(string activityId)
    {
        return RecordControl.Instance
            .GetRecord(DAILY_ATTEMPTS_KEY, activityId)
            .GetValue();
    }

    /// <summary>在本地额度允许时增加一次，所有增量都显式使用 Day 周期。</summary>
    public static bool tryConsumeAttempt(string activityId)
    {
        Record attempts = RecordControl.Instance
            .GetRecord(DAILY_ATTEMPTS_KEY, activityId);
        if (attempts.GetValue() >= DAILY_LIMIT)
        {
            return false;
        }

        attempts.Increment(RecordType.Day, count: 1);
        return true;
    }

    /// <summary>记录永久累计的成功次数。</summary>
    public static void recordCompletion(string activityId)
    {
        RecordControl.Instance
            .GetRecord(TOTAL_COMPLETIONS_KEY, activityId)
            .Increment(RecordType.Normal, count: 1);
    }
}
```

`activityId` 是 `customKey`，用来隔离同类记录的不同活动。不需要第二维度时直接 `GetRecord("progressTotalWins")`。

**注意：记录对象并不绑定固定周期。每次 Increment 都应明确传入预期的 RecordType。**默认参数是 Normal；对日记录省略周期，会把新状态改为永久有效。

## 主要公开 API

| API | 用法与约定 |
| --- | --- |
| `RecordControl.Instance` | 当前 Unity 会话惰性创建的唯一控制器。 |
| `GetRecord(string key, string customKey = "")` | 取得键组合对应的唯一记录，首次访问从本地存储恢复。 |
| `getLocalValue(string key, string customKey = "")` | 只读预览本地值，未保存或损坏返回 null，过期返回 0。查询不创建记录、不写索引、不触发上传。 |
| `Record.Key` / `CustomKey` | 只读身份信息，均大小写敏感。 |
| `Record.GetValue()` | 永久有效或尚未截止时返回整数值，到期时返回 0。 |
| `Increment(RecordType type = Normal, int count = 1)` | 有效值加上 count，再设置本次周期截止时间并立即持久化；过期旧值按 0 参与累加。 |
| `Reset(long deadline, int value)` | 以完整的新截止时间和值覆盖并立即持久化；**第一个参数是截止时间，不是计数值**。 |

| RecordType | 本次 Increment 后的有效期 |
| --- | --- |
| `Normal` | 永久，截止时间为 0。 |
| `Day` | 到下一个设备本地零点。 |
| `Week` | 到下一个设备本地周一零点。 |
| `Month` | 到下个月首日的设备本地零点。 |

count 可为零或负数，Record 不是天然非负的计数器。即使增量为 0，也会按本次 RecordType 重新设置截止时间。结果超出 Int32 范围时抛 `OverflowException`，非法枚举值抛 `ArgumentOutOfRangeException`。

### 自定义截止时间与完整覆盖

下面的方法展示 Reset 的参数顺序和 Unix **秒**单位：

```csharp
using Core.Common;
using Core.Records;

/// <summary>演示自定义有效期和永久记录覆盖。</summary>
public static class TemporaryRecordExample
{
    private const string BONUS_KEY = "activityTemporaryBonus";

    /// <summary>把奖励值设为 5，持续一小时；不是本地日历周期。</summary>
    public static void grantForOneHour(string activityId)
    {
        long deadline = TimeAssit.GetCurrentTime() + 3600L;
        RecordControl.Instance.GetRecord(BONUS_KEY, activityId)
            .Reset(deadline: deadline, value: 5);
    }

    /// <summary>把值覆盖为永久零，不是删除本地记录。</summary>
    public static void clearBonus(string activityId)
    {
        RecordControl.Instance.GetRecord(BONUS_KEY, activityId)
            .Reset(deadline: 0, value: 0);
    }
}
```

- `deadline == 0` 表示永久，不是立即到期。
- `deadline <= 当前 Unix 秒` 且非零时，GetValue 立即返回 0；Reset 仍保存传入的原始值。
- Reset 是完整覆盖，不保留之前周期或数值。需要周期累加时使用 Increment，不要自己复制日期边界算法。

## 生命周期、持久化和所有权

1. 同一会话中，相同 `key + customKey` 返回同一个 Record 实例，后续取得不会重新读取存储。不同大小写、不同 customKey 相互隔离。
2. 主键 key 不可为 null、空串或纯空白；customKey 可为空串但不可为 null。键不会自动统一大小写或去除前后空白，应由业务保持身份稳定。
3. 首次访问惰性恢复本地状态，缺少或无法解析的存储内容按值 0、永久有效处理。恢复失败本身不会立即写回；下次 Increment/Reset 会保存新状态。
4. GetValue 到期返回 0，**不删除存储、不写回零、不触发回调**。下一次 Increment 才从零开始新的累加，UI 需要自行重新读取。
5. Increment/Reset 经 [LocalStorage](../Common/README.md#storage) 立即保存，业务不必额外调用 PlayerPrefs.Save，也不应每帧重复写入。
6. Unity 子系统初始化时自动清理控制器会话缓存和单例槽，但保留本地记录。不要跨 Play Session 复用旧 Record 引用；不存在公开的缓存重置或记录删除 API。
7. 不要直接修改 Record 内部使用的本地存储键。直接修改可能与已缓存对象不一致，也把业务绑定到非公开存储格式。业务“清零”应通过 Reset/Increment 定义清楚是否保留周期。

## 云端合并和上传

[SaveManager](../Save/README.md) 同时控制关卡和记录。业务仍调用 `Increment` 和 `Reset`。登录前使用本地值，登录后逐条比较原始 value 和 deadline。

| 登录时的情况 | 处理 |
|---|---|
| 两端一致 | 确认快照，不发请求 |
| 云端与上次同步快照一致，本地有变化 | 保留并上传本地 |
| 云端已变或没有快照，且云端有该记录 | 原地更新已有实例并保存云端快照 |
| 云端没有该记录 | 补传有效的本地记录，跳过只读默认值和已过期记录 |

合并后触发 `RecordControl.Instance.onCloudRecordsApplied`，界面可重新取值。所有记录按保存顺序串行提交到 `/sc_record/updateRecord`，请求中的 `custom` 对应 `CustomKey`。同一记录连续写入 100、150、180 会依次提交三次。每次重试使用原任务的值和截止时间，出队时已过期的任务会跳过。只有成功回包才保存对应快照。详见[上传队列和重试](../Save/README.md#上传队列和重试)。

旧档保持原键和 `value|deadline` 格式。首次访问有效旧档或写入记录时建立索引，已索引记录在重启时可自动补传。旧版本从未登记且本次未访问的记录无法通过 LocalStorage 枚举。

云端沿用原键名。key 和 customKey 不能包含点号、空字符或以美元符号开头，customKey 不能为 `value` 或 `deadline`。服务端整数范围之外的截止时间只保存在本地。

同一 key 的云端结构由登录返回的数据决定。例如云端已有 `test/`，它仍可正常同步，`test/t` 仅保存在本地。若云端已有 `test/t`，则 `test/t` 和新增的 `test/u` 都可同步，`test/` 仅保存在本地。关闭再开启同步沿用本次登录的判断。

云端尚无该 key 时，首次发送决定本次会话采用的结构。如果首次发送前本地已保存了两种结构，保留两者在本地，避免按遍历顺序覆盖。仅读取过、没有保存的记录不会阻止上传。

同步快照无法识别云端改动后又恢复原值的情况。两台设备同时修改同一条记录时，服务端可能接受后到达的写入。

## 常见问题与限制

| 现象 | 检查事项 |
| --- | --- |
| 每日记录突然永久累计 | 是否有一次 Increment 省略了 type，使用了默认 Normal。 |
| 旧数据似乎消失，下一次只从本次增量开始 | 已经过期；GetValue 返回 0，Increment 按零重新累计是预期行为。 |
| 切换活动/账号后仍读到相同值 | 是否使用了相同 key/customKey；切换业务身份不会自动切换存储分区。 |
| 重置后仍然看不到刚设置的值 | Reset 第一个参数是否传成计数；截止是否已过去；是否把毫秒当秒传入。 |
| 周期截止与服务器不一致 | 本模块使用设备本地时区和系统时钟，改时间/时区会影响结果。 |
| 需要删除、迁移或批量导出记录 | 当前没有对应公共能力，不应把内部辅助方法当业务 API。 |

本地存储仅用于非敏感、无需防篡改的数据。不要依靠它保存密码/凭证，也不要将本地限次作为支付、发奖或服务器风控的唯一依据。

## 依赖与关联模块

- [Common / Singletons](../Common/README.md#singletons)：控制器实例存储。
- [Common / Storage](../Common/README.md#storage)：微信、抖音小游戏与其他平台的本地读写方式。
- [Common / TimeAssit](../Common/README.md#time-assit)：Unix 秒及本地日/周/月截止边界。
- [包首页](../../README.md)：安装和统一的 Core.Runtime 引用方式。

源码：[Record](Runtime/Record.cs) · [RecordControl](Runtime/RecordControl.cs)。
