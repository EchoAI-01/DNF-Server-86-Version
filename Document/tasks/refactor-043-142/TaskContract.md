# 任务契约 — 统一任务整批同步的组帧顺序

**请求与目标** — [Issue #142](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/142)，实时原单为打开状态，评论为零。沿用已确认的 A21 发送顺序，在 Protocol 内集中表达五处整批同步共有的约束。来源还包括本会话收到的上游派工说明。

**范围与授权** — 实现、自动测试、自验、独立只读验收和本地提交。保留各入口的数据准备、列表排序、帧发送点、受众、字节、玩法和提交边界。每日挑战帧顺序、空槽、单帧、无帧、选角分阶段和重放语义均纳入验收。范围限于这一对任务消息。#149、#58、并行任务、共享总表、版本、GitHub 和共享运行环境均在授权范围外。测试使用隔离产物、临时库与测试监听地址，工作区留存。

**起点** — 仓内真实 linked worktree，分支 `refactor/043-142`，初始 HEAD 与 `origin/main` 均为 `d136af3fe16955f148891822b7865ddc41d1a20b`，工作区干净。仓内 `Document/tasks`、`Server/src` 和 `Server/tests` 为实际目录。代码与文档写入该仓，原始日志和临时库使用工作区根的独立目录。

## 验收

| 条目 | 可观察条件 | 检查方法 | 结果与证据 |
|---|---|---|---|
| AC1 | 完成券、放弃副职业、完成任务、转职和状态重放复用同一个 Protocol 组帧约束。同时存在时 0x023F 在 0x0164 前 | 五处入口回归与反转反例 | 五处调用 `QuestSynchronizationFrames.Append`。反转方法内两次追加后，完成券、完成任务、重放共 5 项因顺序失败，另外 3 项单帧或无帧用例通过。恢复后 Protocol 100 项、Application 56 项通过，无跳过。 |
| AC2 | 有任务和空任务时均保留字节与列表顺序。完成任务两个条件独立，每日挑战帧位置维持现有语义 | 编码断言、条件分支与基线差异核对 | 完成券及重放分别覆盖非空与空槽。重放对整张完成标志位图和两种 0x023F body 逐字节校验。完成任务覆盖两条件的四种组合，真实 TCP 每日挑战核对 0x0164 中的完成标志及紧随的 0x0286。 |
| AC3 | 单帧、无帧、选角分阶段和重放保持现有语义。发送点、提交边界及受众一致 | 入口回归、TCP 测试与基线差异核对 | 事务、发件箱登记、选角代码及编码器无变更。命令流回归覆盖提交、编码失败与已提交重放，转职回归检查同场观察者只收到公开外观。最终完成券和每日挑战 TCP 回归共 4 项通过，包含单帧放弃与重登选角阶段。扩展选角金样差异已在未修改的基线复现，见下文。 |
| AC4 | 交付只有 #142 的实现、测试与任务记录。独立验收通过后在任务分支提交 | 自验、只读验收、暂存和提交检查 | 项目引用校验通过（14 个生产项目、35 条引用）。独立验收核对了 12 个代码与测试路径，另附本契约和活动记录。交付提交由 `refactor/043-142` 的 Git 历史定位。 |

## 验证方法

从仓库根运行 `dotnet test Server/tests/<项目>/<项目>.csproj -c Release -m:1 -nr:false --filter '<筛选式>'`，PVF 测试使用只读 dev 内容。各项目筛选类如下。原始日志位置见 [活动记录](Activity.md)。

- `Dfo.Server.Protocol.Tests` 包含 `QuestClearCouponCodecTests`、`FinishQuestHandlerTests`、`FinishQuestCommandHandlerTests`、`ReplayStateProjectionTests`、`SupplementalSynchronizationTests`、`SelectCharacterAcceptedTranscriptTests`、`EntryBatchSegmentationTests`、`GiveUpQuestTests`。
- `Dfo.Server.Application.Tests` 包含 `ExpertJobProtocolFlowTests`、`CareerChangeIntegrationTests`、`QuestProtocolCommandFlowTests`。
- `Dfo.Server.Networking.Tests` 包含 `QuestClearMapUnlockWireTests`、`DailyChallengeCharacterizationTests`、`SelectCharacterSuccessCharacterizationTests`。
- 顺序反例仅交换 `QuestSynchronizationFrames.Append` 的两条追加，运行完成券的两项 `FromLog` 回归、`Completion_keeps_progress_and_daily_challenge_conditions_independent`、`Quest_replay_keeps_carried_order_before_visibility_and_offers`，再恢复源文件并重新构建测试。

扩展 TCP 套件 7 项中 6 项通过。唯一失败为 `Login_create_and_select_produce_the_recorded_transcript`，差异起自索引 2，实际序列在原有 0x0166 前出现 0x007F、0x0466。以 `git archive d136af3 global.json Server` 导出隔离基线，使用同一份 PVF 单独运行该项，复现相同首个差异和帧序列。金样差异保留在原范围，比较日志为 `networking.log`、`baseline-selection.log`。

## 独立验收

**通过。** 独立验收者只读复核基线 `d136af3`、候选索引树 `bdc1fef2a5962bc352039243b7c5881de8649ad0`（代码和测试）及自验日志。确认 AC1–AC4 的实现与证据一致，反转用例可区分错序，扩展选角金样首处差异在同 PVF 基线上复现。此次交付依据自动测试和只读独立验收。A21 实机未运行。
