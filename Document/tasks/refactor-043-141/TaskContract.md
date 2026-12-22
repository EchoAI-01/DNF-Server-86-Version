# #141 武斗大会与祭坛配额编号收拢

**请求与目标** — 按独立 T3 派工完成 [Issue #141](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/141)。原单开放且无评论。每族用一个不可变来源提供合法编号，使玩法准入、配额校验和历史键读写同步演进。

**范围与授权** — 仅修改武斗大会、无尽与极限祭坛共享的编号判定及其实际调用路径，补自动回归验证并做本地提交。保留现有合法编号、枚举顺序、规范数字字符串、历史键、跨日规则、准入失败、事务行为、时段、上限、剩余投影和协议。#51、其他并行任务、共享总表、版本、远端分支及 Issue 状态均在授权之外。测试使用独立工作树的构建输出、临时数据库和只读内容样本。交付保留工作树。

**起点** — `refactor/043-141`，`d136af3fe16955f148891822b7865ddc41d1a20b`，等于起始 `origin/main`，工作树干净。T3 的仓库、`Server` 和仓内 `Document` 均为实体目录。工作区外层 `Document` 等链接指向共享目录，任务记录在仓内。Git 公共元数据位于 E 盘主仓，当前索引属于 G 盘工作树。

## 验收

| 编号 | 可观察条件 | 核对方式 | 结果与证据 |
|---|---|---|---|
| AC1 | 两族各有一个不可变编号来源。应用与存储复用现有分层，两族新增一个同族编号只改这一处合法编号定义。 | 审核准入、祭坛窗口、内容源、读写和投影的调用路径。用临时编号及测试夹具验证后恢复。 | 自验通过。临时加入 123 与 11008，准入和旧键更新用例 8 项通过，正式候选已恢复。细节见 [Activity.md](Activity.md)。 |
| AC2 | 原合法编号能读写，其他编号、跨族和非规范数字字符串保持原拒绝或异常。拒绝时无配额行及刷新事件，也无其他族计数变化。 | 走真实 SQLite 存储和领域事件，用例覆盖现有及非法编号。 | 自验通过。5 个原合法编号的旧行在更新并重开数据库后保持原键。跨族、无效编号、前导零、正号、空格和尾随 NUL 的拒绝均覆盖。 |
| AC3 | 旧键往返、跨日重置、组队失败回滚及剩余投影保持原行为与顺序。 | 运行 UsageQuotaTests、TournamentDungeonTests、AltarLifecycleTests 及相关规则、内容和投影测试。 | 自验通过。两族跨日和剩余投影通过，祭坛组队在第二位队员写入失败后无计数、刷新事件及实例残留，移除注入后重试各扣 1 次。 |
| AC4 | 候选限于 #141，隔离运行，只有本地提交。 | 检查基线差异、分支和暂存，保留可复跑命令。 | 自验通过。候选仅含两族编号来源、调用点、回归测试和本任务记录，构建与测试均在隔离目录。独立验收通过后按原授权完成本地提交。 |

## 独立验收

**通过。** 独立验收者以暂存树 `c2183bcc123b3a378ea7a6296943a286ff42d175` 核对 AC1–AC4。确认编号来源贯穿准入、祭坛类型与开放窗口、PVF 内容、旧键读写和剩余投影，并核对临时扩号 8 项与正式候选 145 项证据。使用独立临时目录复跑 UsageQuotaTests 和祭坛组队落账失败用例，共 25 项通过，无跳过。通过的实现与测试随本契约提交。

## 自验复跑

工作目录为当前仓库根。以下筛选共通过 145 项，无跳过。Application 76 项，Infrastructure 5 项，Protocol 57 项，Host 架构守护 7 项。

```powershell
$lab = (Resolve-Path 'Server/artifacts/refactor-043-141').Path
$env:PVF_ARCHIVE_PATH = Join-Path $lab 'Script.pvf'
$env:TEMP = Join-Path $lab 'tmp'
$env:TMP = $env:TEMP
dotnet test Server/tests/Dfo.Server.Application.Tests -c Release -m:1 -nr:false --filter 'FullyQualifiedName~UsageQuotaTests|FullyQualifiedName~TournamentDungeonTests|FullyQualifiedName~TournamentDungeonRuleServiceTests|FullyQualifiedName~.World.AltarLifecycleTests|FullyQualifiedName~AltarDungeonRuleServiceTests|FullyQualifiedName~.World.AltarProtocolFlowTests'
dotnet test Server/tests/Dfo.Server.Infrastructure.Tests -c Release -m:1 -nr:false --filter 'FullyQualifiedName~PvfTournamentDungeonContentSourceTests|FullyQualifiedName~PvfAltarDungeonContentTests'
dotnet test Server/tests/Dfo.Server.Protocol.Tests -c Release -m:1 -nr:false --filter 'FullyQualifiedName~UsageQuotaProjectionTests|FullyQualifiedName~TournamentPayloadTests|FullyQualifiedName~.Game.AltarProtocolTests|FullyQualifiedName~AltarProjectionFailureTests'
dotnet test Server/tests/Dfo.Server.Host.Tests -c Release -m:1 -nr:false --filter 'FullyQualifiedName~ContentBoundaryArchitectureTests|FullyQualifiedName~RegistrationArchitectureTests'
```

实机状态为未执行。当前证据来自 .NET 自动测试、真实 PVF 样本和临时 SQLite。

## PR 合并前单元验证

[PR #203 首轮 Linux CI](https://github.com/Gloria-GK-406/DNF-Server-86-Version/actions/runs/50948355426/job/157281321784) 发现执行器守护表仍引用旧方法签名。同步 `GameplayWriteEntryTableTests` 中 `AltarDungeonEngine` 的两条记录，入场保留写分类，配额读取保留读分类。独立只读复核通过。

在 Windows 运行 `dotnet test Server/86JP.Server.slnx -c Release -m:1 -nr:false --filter 'Category=Unit'`，通过 3567 项，失败 0 项，跳过 3 项需要 PVF 的 Host 用例。生产代码与已验收候选一致。
