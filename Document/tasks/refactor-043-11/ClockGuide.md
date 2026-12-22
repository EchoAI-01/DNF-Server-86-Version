
# Host 测试时钟

正常启动使用系统时间。测试进程通过 `Clock:Mode=test` 显式选择独立场景时钟。业务服务照常从组合根注入 `TimeProvider`，使用现有的日切规则、调度器、玩法执行器和数据库。

## 启动隔离场景

下面的 PowerShell 示例从仓库根执行，使用独立的临时库和进程实例。示例关闭网络，适合验证 CLI 和时钟边界。使用完整联机测试时，为 Channel、Game 和 HTTP 各自分配隔离端口，并根据测试夹具指定 PVF 和频道脚本。

```powershell
dotnet build Server/src/Dfo.Server.Host/Dfo.Server.Host.csproj
$server = (Resolve-Path Server/src/Dfo.Server.Host/bin/Debug/net10.0/Dfo.Server.Host.dll).Path
$scene = Join-Path ([IO.Path]::GetTempPath()) "dfo-clock-reset-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force $scene | Out-Null
dotnet $server "--Database:Path=$scene/game.db" "--Telemetry:DatabasePath=$scene/telemetry.db" --Networking:Enabled=false --LauncherAuth:Enabled=false --GmWeb:Enabled=false --Clock:Mode=test --Clock:Instance=reset-demo --Clock:InitialTime=2026-12-22T05:59:50+08:00 --Clock:StartPaused=true
```

| 设置 | 语义 |
| --- | --- |
| `Clock:Mode` | 默认 `real`。显式填写 `test` 才启用控制。 |
| `Clock:Instance` | 测试模式必需。1–48 个 ASCII 字母、数字或连字符，大小写等价。本机管道命名空间中已占用的实例名会拒绝启动。 |
| `Clock:InitialTime` | 可选。ISO 8601 日期和时分秒，带 `Z` 或 `±HH:mm`，可带至多七位小数。省略时从进程当下 UTC 开始。 |
| `Clock:StartPaused` | 可选，默认 `false`。设为 `true` 可在固定场景时刻准备 fixture。 |

这些配置也可用环境变量传入，例如 `Clock__Mode=test`。Host 启动时输出模式、实例名、场景 UTC、真实 UTC 和暂停状态。无效的选项、缺失实例名或真实模式下提供场景参数都会中止启动。

## 操作指定实例

在同一用户的另一个本机终端，令 `$server` 指向上面的 DLL。

```powershell
dotnet $server clock --instance reset-demo now
dotnet $server clock --instance reset-demo advance 9s     # 05:59:59 +08:00
dotnet $server clock --instance reset-demo advance 1s     # 06:00:00 +08:00
dotnet $server clock --instance reset-demo advance 10s    # 06:00:10 +08:00
dotnet $server clock --instance reset-demo set 2026-12-22T06:01:00+08:00
dotnet $server clock --instance reset-demo advance 10d
dotnet $server clock --instance reset-demo resume
dotnet $server clock --instance reset-demo pause
```

`advance 20s` 可以从示例起点一次跳到 06:00:10。时长为非负整数，单位为 `ms`、`s`、`m`、`h`、`d`，其中一天为 24 小时。`set` 接受绝对时刻，运行中目标必须至少等于处理时刻的场景时间。暂停时墙钟和单调时间保持在同一刻，支持手动向前推进。恢复从偏移后的场景时间按正常速率继续。组件的时间戳频率为每秒 10,000,000，系统线程调度仍有实际延迟。

CLI 只连接本机的 `dfo-clock-<实例名>` 命名管道。Windows 服务器端 ACL 仅授权当前用户，并拒绝网络登录。Unix 使用本地套接字并校验对端用户，Host 和 CLI 要使用同一个系统临时目录。默认真实模式不创建控制管道。Windows 路径已运行进程外自动化，Unix 路径已核对实现。 [.NET 10 Unix 管道路径](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.IO.Pipes/src/System/IO/Pipes/PipeStream.Unix.cs#L169-L206)

成功时标准输出为一行 JSON，包含 `utcNow`、`paused`，退出码为 `0`。失败时标准错误为一行 JSON，包含 `error`、`detail`，退出码 `2` 表示请求无效，`3` 表示本机目标不可用或交换未完成。进程间调用有真实时间超时。若修改指令丢失响应，先用 `now` 复核场景时间，再决定是否重试，以免相对推进两次。

## 到期工作和日切

业务日继续使用 `Game:DailyResetTime`，默认 UTC+8 的 06:00:00。大部分周期记录在选角、查询或消费时按期号惰性结算。直接跳十天只提交目标时刻，跨过的周期计时器每个合并为一次待处理唤醒。需要断言中间节点时，由测试把这些节点作为独立的推进步骤。

CLI 成功表示场景时间已更新、到期计时器已进入唤醒流程。需要验证玩法结果时，给观测步骤设真实时间上限，再等待对应的回包、投影或可读数据库结果。需要持久化和出站两条证据时分别断言。测试不必排空未来的计时器或等到整个 Host 空闲。仓内示例是 `ScenarioClockHostTests`，推进十天后等待装备解锁原有 NOTI，再检查 SQLite 实际清除了期限。

## 跨重启保存

1. 在选定的检查点执行 `pause`，保存返回的 UTC 时间以及场景使用的配置和素材版本。
2. 等待本步骤对应的回包或持久化条件后，正常停止 Host 并使用一致的 SQLite 快照。单独需要重启留存时，使用 SQLite 备份接口或干净停机后生成副本。
3. 用该快照和保存的 `Clock:InitialTime` 启动新的测试 Host。需要保持检查点时额外指定 `Clock:StartPaused=true`，并为新进程选择独立实例名。
4. 绝对期限、业务日键和时间戳留在数据库里。场景时间和未完成的内存计时器不会自动重建。单调时间戳在新进程重新起算，生产启动和重登路径按现有规则恢复状态。要重跑较早时刻时配套恢复当时的快照。

## 时间来源

| 用途 | 时间来源 |
| --- | --- |
| 日切、配额、活动赛程与时限、装备/邮件期限、副本耗时和业务投影 | Host 业务 `TimeProvider`，持久化继续使用原有 UTC 秒、毫秒、ticks 或 UTC 文本格式 |
| 账号/角色创建、邮件剩余秒数、副本效果补偿租约与结算时间 | Host 业务时间，包括原先直接读系统时间的 SQL 和应用路径 |
| 单机调度器、玩法 `PeriodicTimer`、业务 `Task.Delay`、玩法域事件重试与投递 | Host 业务时钟。跳时沿用到期校验、幂等、事务和投影 |
| Channel 对时、登录凭证与重连宽限、GM/玩家入口认证期限和限流、幽灵连接清理 | 真实时间。场景跳时不影响连接和凭证生命周期 |
| TCP/UDP、IPC 超时、进程启动时间、性能计数、遥测采样与保留、宿主日志 | 真实时间 |
| SQLite 批提交、检查点与行维护用的 `updated_at`、兼容表的默认时间列 | 真实时间或 SQLite 原有默认值。业务期限与账期由应用提供；正常建角、账号注册和邮件写入显式传业务时间 |

公会独立账期仍遵循各规则使用的本地时区，统一业务日的时区固定为 UTC+8。
