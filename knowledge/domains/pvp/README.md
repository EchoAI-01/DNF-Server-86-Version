---
id: domain.pvp.overview
title: 决斗场与 PVP 系统总览
layer: domain
domain: pvp
status: active
protocols:
  - 0x000A
  - 0x000B
  - 0x0032
  - 0x0033
  - 0x0034
  - 0x0035
  - 0x0036
  - 0x0037
  - 0x0038
  - 0x0039
  - 0x003A
  - 0x003B
  - 0x0062
  - 0x006E
  - 0x0070
  - 0x00C3
  - 0x012A
  - 0x012B
  - 0x0178
  - 0x0179
  - 0x0209
  - 0x020A
  - 0x020F
  - 0x0210
  - 0x023B
  - 0x023D
  - 0x035E
  - 0x035F
  - 0x0361
  - NOTI-0x0007
  - NOTI-0x000B
  - NOTI-0x000E
  - NOTI-0x0029
  - NOTI-0x002A
  - NOTI-0x002B
  - NOTI-0x002C
  - NOTI-0x002D
  - NOTI-0x002E
  - NOTI-0x002F
  - NOTI-0x0030
  - NOTI-0x0031
  - NOTI-0x0070
  - NOTI-0x0071
  - NOTI-0x0119
  - NOTI-0x011A
  - NOTI-0x0143
  - NOTI-0x01F9
  - NOTI-0x01FA
  - NOTI-0x01FB
  - NOTI-0x01FE
  - NOTI-0x0262
  - NOTI-0x0263
  - NOTI-0x031A
  - NOTI-0x031B
  - NOTI-0x031C
  - NOTI-0x031D
  - NOTI-0x031E
code_roots:
  - Server/src/Dfo.Server.Abstractions/Pvp
  - Server/src/Dfo.Server.Application/Pvp
  - Server/src/Dfo.Server.Application/Sessions/PvpLobbyDomainService.cs
  - Server/src/Dfo.Server.Application/Sessions/PvpLobbyDepartureParticipant.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPvpGradeDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPvpMapDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPvpDailyMissionDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPvpColosseumRuleSource.cs
  - Server/src/Dfo.Server.Persistence/Pvp
  - Server/src/Dfo.Server.Protocol/Game/PvpChannelInfo
  - Server/src/Dfo.Server.Protocol/Game/PvpRoom
  - Server/src/Dfo.Server.Protocol/Game/PvpBattle
  - Server/src/Dfo.Server.Protocol/Game/PvpMatchmaking
  - Server/src/Dfo.Server.Protocol/Game/PvpTotalMatchTeam
  - Server/src/Dfo.Server.Protocol/Game/PvpDailyMission
  - Server/src/Dfo.Server.Protocol/Game/PvpColosseum
  - Server/src/Dfo.Server.Protocol/Game/SelectCharacter/PvpParticipantPublishedNotification.cs
evidence:
  - eacd6d279731:Document/PvpDuel.md
  - Document/tasks/pvp-duel/PK系统总览.md
  - eacd6d279731:Document/tasks/pvp-duel/普通决斗定级赛方案.md
  - eacd6d279731:Document/tasks/pvp-duel/普通决斗擂台赛.md
  - Document/tasks/pvp-duel/王者战可行性方案.md
  - eacd6d279731:Document/tasks/pvp-duel/colosseum-verification.md
  - Document/tasks/pvp-duel/普通决斗场匹配实机测试.md
  - protocol/catalog.md
updated: 2026-12-13
---

# 决斗场与 PVP 系统总览

本域负责 DNF 日服 Act.86（A21）决斗场的服务端权威流程：决斗频道准入与大厅视图、自由房间与综合匹配队列、对局生命周期与判胜、段位经验/RP/GP 结算、巅峰王者战三角色编队、决斗每日任务与斗兽场挑战。战斗内伤害、HP、受击硬直与均衡补正全部由客户端按 PVF 本地 P2P 计算，服务端只负责流程编排、死亡/超时裁决、积分结算与奖励发放。

---

## 1. 边界与职责

- **负责**：
  - **房间与对局唯一 owner**：`PvpRoomDomainService` 维护进程内自由房、匹配队列、临时匹配房、对局阶段、截止时间、已终局待结算结论（`PvpMatchConclusion`）及停服标志。
  - **频道与模式规则**：频道类型路由（自动匹配 / 巅峰王者战 / 传统决斗 / 自由决斗）、地图池、分队/轮换/判胜策略（个人、团队、3v3 接力/擂台、巅峰王者战 3 角色轮换）以及观战座位规则。
  - **结算与长期数据**：幂等对局结算（`PvpSettlementDomainService`）、角色段位经验与战绩、普通决斗 20 场定级与 RP、巅峰王者战账号编队与 GP、每日决斗任务进度与「胜利的证明」、斗兽场入场扣费与奖池发放。
  - **协议投影与调度**：大厅增量投影（`PvpRoomLobbyFrames`）、结果界面座位延后（`PvpResultScreenDeferrals`）、离场投影队列（`PvpDepartureProjectionQueue`）、截止调度器与优雅停服防误判逃离。
- **不负责（相邻域边界）**：
  - **组队与 P2P 基础设施**：在线队伍聚合、UDP `12311/12312` NAT 探测与端点编码复用 [组队、匹配与 P2P 域](../party-p2p/README.md)（[P2P 与托管 NPC 边界](../party-p2p/p2p-and-companions.md)）。决斗房间通过 `NOTI 0x000B` 复用组队端点编码器下发对手地址，并与组队保持严格互斥（在队不可建/进决斗房，在决斗房不可发起或接受组队）。
  - **公会与社交关系**：好友、公会与社交外围归 [公会与社交域](../guild-social/README.md)；决斗房间邀请（`0x000A`/`0x000B` type 2）在 `Party/` 切片内按 `reqType == 2` 分派给本域；城镇街决斗（`0x000A` type 4，见 [street-assault.md](../../../protocol/patterns/street-assault.md)）与公会擂台战（type 13）均独立于本域房间引擎。
  - **角色技能树底层存储与城镇移动**：决斗技能点/换槽存储归 [角色技能与成长](../character/skills-and-progression.md)，本域仅通过 `PvpSkillEditPolicy` 按频道类型和候场阶段控制编辑权限；进房离城/退房回城调用城镇位置服务，在事务 `Commit` 阶段执行。
  - **背包资产与系统邮件**：斗兽场与任务发放的实物装备、虚拟货币（胜利的证明）同步及满包转寄分别委托 [背包与装备域](../inventory/README.md) 与 [邮件域](../mail/README.md)。

---

## 2. 决斗频道、模式与技能权限

### 2.1 频道类型与登录环境

频道入口由 `IChannelEntryDomainService` 根据频道目录解析 `ChannelEntryKind`：

| 频道类型 | 登录环境 / 配置 | 典型频道 | 主要玩法与权益 |
|---|---|---|---|
| `MatchmakingDuel`（普通自动匹配） | 环境 `8`（默认） | CH60–64 | 综合匹配 1vs1、3v3 擂台赛、普通斗兽场、普通每日任务；记 20 场定级与 RP，走完整加载与 P2P 连通链 |
| `TotalMatchDuel`（巅峰王者战） | 环境 `8` + `ChannelEntry:TotalMatchmakingChannelIds` | CH81–86（客户端硬检查 81–86） | 巅峰王者战 3 角色匹配、巅峰斗兽场、总力战每日任务；按账号记 20 场定级与 GP，按实际出场角色计正式决斗经验 |
| `TraditionalDuel`（传统决斗） | 环境 `24` | CH50–54 | 自由房间（个人/团队/接力）；记录战绩并计段位经验（每日额度内）；开局直接进 Fighting |
| `FreeDuel`（自由决斗） | 环境 `13` | CH68 / CH70 | 自由房间（含自由王者战模式 8）；保存对局历史但不计战绩与经验；开局直接进 Fighting |

- **启动校验（`PvpStartupVerification`）**：有 PVF 时在内容预热前执行，遍历「监听端口 ∪ 频道广告端口」下所有决斗频道，确认权益可解析并强制加载 `etc/pvp_ref.etc`（段位表）与 `etc/pvpmapbasicdata.etc`（地图表）；任一失败即阻止主机启动。
- **决斗技能权限（`PvpSkillEditPolicy`）**：三类决斗频道共用决斗技能组（`character_skills` 中 `mode='pvp'`，最多 2 页）。传统决斗允许加点、退点、换槽与切页；自动匹配决斗与自由决斗允许给当前页加点和退点；所有技能操作需通过会话与候场状态校验，对局与结算期间一律锁定。学习条件按角色自身等级判定，退点免费（见[角色技能与成长](../character/skills-and-progression.md)）。

### 2.2 对局模式清单（服务端现行）

| 模式值 | 名称 | 入口 | 判胜与轮换规则 |
|---|---|---|---|
| `1` | 个人战 / 1vs1 | 自由房；CH60 1vs1 匹配 | 场上仅剩 1 名存活者胜，或超时判胜/判平 |
| `2` | 团队战 | 自由房 | 两队人数须相等；剩一队存活胜，或超时判平 |
| `3` | 接力 / 擂台赛（3v3） | 自由房；CH60 擂台匹配 | 每队轮流出战（`PvpRelayBattleRules`），空缺优先选存活且申请出战者（`0x0070`），次按座位序；首轮 7 s / 补位 3 s 延时；耗尽一队终局 |
| `8` | 巅峰王者战（总力战） | CH68 自由房；CH81+ 巅峰匹配 | 两名代表各携 3 名同账号候选（须穿齐武器、称号、5 防具、3 首饰）；`PvpTotalMatchBattleRules` 管理每轮选人（`0x031E` 5 s 倒计时 → `0x0361` → `0x031D`）与补位，耗尽一方或代表离场整场结算 |

---

## 3. 房间、大厅与匹配流程

### 3.1 房间 owner 与事务不变量

- **内存真源与两阶段提交**：房间、队列、邀请与待结算结论均只驻留 `PvpRoomDomainService` 内存；写操作必须加入外层可写事务，变更暂存于参与者 `Changes`，`Prepare` 做乐观校验、`Commit` 应用（`CommitCanFail = false`，SQLite 为唯一可失败参与者）。外层事务回滚时，房间与队列状态完整复原。
- **城镇移动边界**：进房离城、退房回城在事务参与者 `Commit` 内调用非事务化的城镇位置服务，移动结果经 `IPvpTownMoves` 回填，**只能在 `WriteAsync` 返回后读取**，避免写库失败留下"既不在城也不在房"的孤立会话。
- **身份与编号**：领域唯一身份为 `PvpRoomId` / `PvpMatchId`（Guid）；`u16` 房间号仅为大厅显示编号。
- **与组队互斥**：决斗房侧在写事务内校验无组队；组队侧在 `GameRequestPeerCommandHandler` / `GameResponsePeerCommandHandler`（type 0）写入前经 `IPartyAdmissionDomainService.SeatConflict` 校验不在决斗座位。
- **观战座位**：个人、团队、擂台等待房允许切换观战；观战占房间座位并清除准备，房主观战仍可开局；分队、开战人数与战绩统计仅看参战座位，观战者退出不判负。

### 3.2 大厅就绪名单与增量投影

- **按监听端口隔离**：`IPvpLobbyDomainService` 位于 `Application/Sessions/`，仅维护同监听端口的就绪会话集合（房内成员仍在受众内）。
- **空座编码 `0xFFFF`（SA-2）**：占用座位写会话 uid，空座与关闭座位统一写 `0xFFFF`（集中于 `SupplementalSynchronizationCodec.PvpSeatUserId`）。客户端以 `0xFFFF` 判无人，写 `0` 会导致房间人数误显 `8/8`。
- **快照与增量一致性**：`PvpRoomLobbyFrames.For(before, after)` 是唯一增量映射——建房发 `0x0029`，座位/模式变动发 `0x002B`，房主/地图/状态变动发 `0x002A`，销毁先发空座再发 `0x002A(state=0)`。不变量：大厅客户端累积增量得到的视图恒等于新会话入大厅收到的 `0x0029` 全量快照。
- **退房帧序**：退房/被踢者先完成城镇回归（`ownState: false`），再收房间变化；大厅其余人先收 `USER_STATE(离开者, 0)` 再收房间帧。

### 3.3 综合匹配与斗兽场

- **普通 1vs1 / 3v3 擂台匹配（CH60）**：按监听端口与模式维护独立队列，以精确选角会话登记、按入队顺序在不同账号间配对（1vs1 为 2 人，擂台为 6 人两队）；排队、配对与建临时房在同一事务提交。临时房不入房间列表、不接受快速加入或邀请；全员确认（`0x023B`）后进入加载（`0x012A` → `NOTI 0x0119`）与全员对手 P2P 连通（`0x012B` → `NOTI 0x011A`），就绪后复用个人/擂台对局与结算，入场超时或断线释放席位且不记结果。
- **巅峰王者战匹配（CH81+）**：两名不同账号的代表会话排队，配对时重新读取并冻结双方三角色候选资料；加载连通后复用模式 8 选人、轮换与整场结算。
- **斗兽场（Colosseum）**：依附于普通 1vs1 与巅峰王者战匹配之上的一轮逐场挑战，规则读自 PVF `etc/pvpcolosseum.etc`（当前入场费 200 胜利的证明，10 胜或 3 负结轮，基准每日上限 10 轮）。普通要求角色完成定级且达 RP 门槛，巅峰要求账号完成定级且代表/三角色装备合规；扣费与开轮同事务，允许与未开挑战的普通对手混排；结轮时按最终胜场抽取并持久化奖池，确认领奖（`0x0210`）一次性发放，满包或离场判负结轮的实物转系统邮件。

---

## 4. 对局阶段、截止调度、离场与停服

### 4.1 房间与对局状态机

| 阶段 | 进入条件 | 离开条件 | 截止时间（`PvpRoomRules`） |
|---|---|---|---|
| `Waiting` | 建房、结算回等待 | 房主开局（≥2 参战者、非房主全就绪、团队/接力两队等人数） | 无 |
| `Fighting` | 自由房开局即入（SA-1）；匹配房加载并 P2P 连通后入 | 终局（剩一人/一队）或判平 | CH60 1vs1：4.64 s 倒计时 + PVF 赛事普通时长 + 30 s 兜底；自由房：PVF 时长 + 30 s 兜底；接力：按每轮重算（覆盖 180 s + 4.64 s + 30 s）；心跳 `0x006E` 30 s 超时记逃离 |
| `AwaitRank` | 终局冻结 `PvpMatchConclusion` | 全员 `0x003A` 或截止 → 结算 | 10 s（由结论 `SettleBy` 驱动） |
| `AwaitResult` | 结算写库完成 | 全员 `0x0039` 或截止 → 自由房回 `Waiting`，临时匹配房回大厅 | 自由房 10 s；自动匹配 20 s |

- **SA-1 结论**：环境 24/13 自由房客户端开局后不发 `0x012A`/`0x012B`，因此自由房开局直接进入 `Fighting`；环境 8 自动匹配通道仍走完整加载与连通链。
- **超时判胜（`0x0038`）**：CH60 普通匹配 1vs1 到点后按双方客户端超时累计值较小者胜、等值判平，兜底超时判平；自由房普通对局保留 5 s 时钟漂移余量并到点判平；接力与王者战按每轮计时，超时走本地淘汰并重算下轮兜底。
- **独立冻结结论**：`PvpMatchConclusion` 独立于房间生命周期——即使全员离场导致房间销毁，已冻结的终局仍由调度器完成结算。

### 4.2 离场、结果界面延后与停服

- **离场语义（`PvpRoomDepartureParticipant`）**：`Waiting` 按退房处理（房主移交/空房销毁）；`Fighting` 记阵亡且逃离（无击杀者，逃离者判负）；`AwaitRank`/`AwaitResult` 仅从确认等待移除，不改结果。会话结束（断线/回选角/被踢顶）必让出座位且不回城；心跳超时只记逃离并保留座位。
- **离场投影队列**：已提交离场交 `IPvpRoomDepartureSink` → `PvpDepartureProjectionQueue` 并信号唤醒调度器；调度器每轮**先**认领离场投影再扫描截止，保证离场帧先于同轮结算/超时帧。
- **结果界面座位延后（`PvpResultScreenDeferrals`）**：`Fighting` 起至关闭结果界面前，空出座位不对尚未确认 `0x0039` 的在座者立即广播（避免客户端清空结算角色视图）；待该会话 `0x0039` 被受理、下一局开局、退房或被踢时补发合成的一帧 8 座位 `0x002B` + `0x002A`（不附 `USER_LEAVE`）。
- **优雅停服（`PvpShutdownService.StoppingAsync`）**：必须在任何托管服务 `StopAsync`（尤其是 TouchSocket 断开连接）**之前**执行，顺序为：认领离场投影 → 取消一切未终局对局并置停服标志（拒绝后续开局 `ShuttingDown`）→ 结算全部已终局待结算结论。切勿挂在 `IGameplayProducerDrain`（晚于断线派发，会导致对战中玩家被误判逃离）。详见 [运行时与时钟规范](../../architecture/runtime-and-clock.md)。

---

## 5. 结算、段位、积分与每日任务

### 5.1 幂等结算与容错

- **幂等键**：`pvp_matches.match_id` 为唯一幂等键；重复结算回读既有结果（`AlreadySettled`），不改战绩、不重发 `pvp.match-settled` v1 领域事件。写库失败则房间阶段不前进。
- **重试与放弃**：结算失败按「最早逾期项已逾期时长的 1/4（夹在 1–30 s）」退避重试；逾期超过 5 分钟触发 `AbandonPvpSettlementCommand` 删除结论、将仍停在 `AwaitRank` 的房间退回 `Waiting` 并记 Error。

### 5.2 段位经验、RP 与 GP 规则

- **频道权益与每日额度**：传统决斗与巅峰王者战正式匹配记录战绩并计段位经验（每游戏日前 50 胜加经验、前 10 负扣经验，按开局时刻归属游戏日，两种模式共用角色每日额度）；自由决斗（含 CH68 自由王者战）只存对局历史，经验变化为 0。
- **段位经验（`PvpGradeRules` + `etc/pvp_ref.etc`）**：空经验按当前段位下限读；0 段首胜直升 1 段下限；满段胜不加；负按段位扣且不低于 0；逃离按负；平局不变。巅峰王者战按实际进入战斗的出场角色（去重）各自依据整场胜负与自身段位结算一次。旧库段位高于 PVF 满级时只记 Warning 并按满级边界投影，不抛错。
- **普通决斗 RP 与巅峰 GP**：
  - 两者均采用 20 场定级 + 初始 1000 分 + ELO 公式：$E = \frac{1}{1 + 10^{(\text{对手分} - \text{本人分})/400}}$，$\text{新分} = \max(100, \text{赛前分} + \operatorname{round}(K \cdot (S - E)))$（定级期 $K = 40$，转正后 $K = 20$，胜 1 / 平 0.5 / 负 0）。
  - **普通 RP** 按 `(角色, 赛季)` 存储（`Pvp:RatingSeasonId`，默认 1），1vs1 与 3v3 擂台共用（擂台按两队赛前三角色平均 RP 算 $E$，整场计 1 次）。
  - **巅峰 GP** 按 `(账号, 赛季)` 存储，同账号更换代表继承本赛季定级与 GP，独立于普通 RP。
  - 排队取消、加载/首轮开打前中断、服务端取消或双方逃离均不计分。

### 5.3 决斗每日任务

- 普通自动匹配大厅读 PVF `[casual daily mission]`，巅峰大厅读 `[total match daily mission]`；按 `(角色, 游戏日, 任务池, 组号)` 权重抽取，已有当日进度优先固定该组。
- 参赛、胜场、职业、击倒、连胜与巅峰队员结果取自冻结结算结论；无色技能（消费物 `3037`）、HP 条件（`0x0178`）与胜利姿势（`0x0179`）由客户端上报并经会话/阶段校验后合并进同一次 SQLite 事务提交。
- 进大厅与整局返回推送 `NOTI 0x0143`（活动 2207 关闭时每项 10 字节）；发奖同步「胜利的证明」虚拟槽余额（`NOTI 0x000E`）。

---

## 6. 关联协议

> 字节布局、偏移与实机样本统一维护在 `protocol/`（详见 [protocol/catalog.md](../../../protocol/catalog.md)），本表仅索引业务触发点与本域消费关系。

### 6.1 频道与自由房间

| 方向 | 协议号 | 业务职责 |
|---|---|---|
| C2S | [0x00C3](../../../protocol/game/client-to-server/0x00C3.md) | 查询决斗频道是否开放 |
| C2S | [0x0032](../../../protocol/game/client-to-server/0x0032.md) / [0x0033](../../../protocol/game/client-to-server/0x0033.md) / [0x0062](../../../protocol/game/client-to-server/0x0062.md) | 建房、按房号/密码进房、大厅快速加入 |
| C2S | [0x0034](../../../protocol/game/client-to-server/0x0034.md) / [0x0035](../../../protocol/game/client-to-server/0x0035.md) / [0x0036](../../../protocol/game/client-to-server/0x0036.md) / [0x003B](../../../protocol/game/client-to-server/0x003B.md) | 改座位/踢人/切观战、准备/开局、切模式、选地图 |
| C2S / S2C | [0x000A](../../../protocol/game/client-to-server/0x000A.md) / [0x000B](../../../protocol/game/client-to-server/0x000B.md) / [NOTI-0x0007](../../../protocol/game/server-to-client/NOTI-0x0007.md) | 决斗房间邀请与接受（`reqType == 2`，在 `Party/` 切片内分派） |
| S2C | [NOTI-0x0029](../../../protocol/game/server-to-client/NOTI-0x0029.md) / [NOTI-0x002A](../../../protocol/game/server-to-client/NOTI-0x002A.md) / [NOTI-0x002B](../../../protocol/game/server-to-client/NOTI-0x002B.md) / [NOTI-0x002C](../../../protocol/game/server-to-client/NOTI-0x002C.md) / [NOTI-0x002D](../../../protocol/game/server-to-client/NOTI-0x002D.md) | 大厅房间全量快照、房间状态/房主/地图变更、座位状态（空座 `0xFFFF`）、准备状态、开局 |
| S2C | [NOTI-0x000B](../../../protocol/game/server-to-client/NOTI-0x000B.md) | 开局/匹配阶段下发对手 P2P UDP 端点表（复用组队编码器） |

### 6.2 对局上报与结算

| 方向 | 协议号 | 业务职责 |
|---|---|---|
| C2S | [0x012A](../../../protocol/game/client-to-server/0x012A.md) / [0x012B](../../../protocol/game/client-to-server/0x012B.md) | 战斗加载完成、对手 P2P 连通状态（环境 8 匹配链驱动；自由房仅记日志） |
| C2S | [0x006E](../../../protocol/game/client-to-server/0x006E.md) / [0x0070](../../../protocol/game/client-to-server/0x0070.md) | 对局心跳（30 s 超时逃离）、接力赛替补申请出战 |
| C2S | [0x0037](../../../protocol/game/client-to-server/0x0037.md) / [0x0038](../../../protocol/game/client-to-server/0x0038.md) / [0x003A](../../../protocol/game/client-to-server/0x003A.md) / [0x0039](../../../protocol/game/client-to-server/0x0039.md) | 角色死亡上报（5 B）、超时上报（32 B）、排名界面确认、结果界面关闭 |
| S2C | [NOTI-0x0119](../../../protocol/game/server-to-client/NOTI-0x0119.md) / [NOTI-0x011A](../../../protocol/game/server-to-client/NOTI-0x011A.md) | 匹配加载完成通知、全员 P2P 连通完成通知 |
| S2C | [NOTI-0x002E](../../../protocol/game/server-to-client/NOTI-0x002E.md) / [NOTI-0x0070](../../../protocol/game/server-to-client/NOTI-0x0070.md) / [NOTI-0x0071](../../../protocol/game/server-to-client/NOTI-0x0071.md) | 角色阵亡/逃离广播、接力出战选手通知、接力出战申请标记 |
| S2C | [NOTI-0x0031](../../../protocol/game/server-to-client/NOTI-0x0031.md) / [NOTI-0x002F](../../../protocol/game/server-to-client/NOTI-0x002F.md) / [NOTI-0x0030](../../../protocol/game/server-to-client/NOTI-0x0030.md) | 打开排名、结算界面（`26 + 19n` B）、个人决斗战绩（含选角后补发） |

### 6.3 综合匹配、巅峰王者战、斗兽场与每日任务

| 方向 | 协议号 | 业务职责 |
|---|---|---|
| C2S | [0x0209](../../../protocol/game/client-to-server/0x0209.md) / [0x020A](../../../protocol/game/client-to-server/0x020A.md) / [0x023B](../../../protocol/game/client-to-server/0x023B.md) / [0x023D](../../../protocol/game/client-to-server/0x023D.md) | 加入综合匹配、取消排队、确认对阵、查询排队人数 |
| S2C | [NOTI-0x01F9](../../../protocol/game/server-to-client/NOTI-0x01F9.md) / [NOTI-0x01FA](../../../protocol/game/server-to-client/NOTI-0x01FA.md) / [NOTI-0x01FB](../../../protocol/game/server-to-client/NOTI-0x01FB.md) / [NOTI-0x01FE](../../../protocol/game/server-to-client/NOTI-0x01FE.md) | 对阵名单、匹配完成、匹配状态变更、各模式排队人数 |
| C2S | [0x035E](../../../protocol/game/client-to-server/0x035E.md) / [0x035F](../../../protocol/game/client-to-server/0x035F.md) / [0x0361](../../../protocol/game/client-to-server/0x0361.md) | 保存巅峰王者战 3 人编队、校验队名、提交本轮出战候选 |
| S2C | [NOTI-0x031A](../../../protocol/game/server-to-client/NOTI-0x031A.md) / [NOTI-0x031B](../../../protocol/game/server-to-client/NOTI-0x031B.md) / [NOTI-0x031C](../../../protocol/game/server-to-client/NOTI-0x031C.md) / [NOTI-0x031D](../../../protocol/game/server-to-client/NOTI-0x031D.md) / [NOTI-0x031E](../../../protocol/game/server-to-client/NOTI-0x031E.md) | 巅峰候选角色档案、编队信息、双方队伍总览、出战通知、开始 5 s 选人 |
| C2S / S2C | [0x020F](../../../protocol/game/client-to-server/0x020F.md) / [0x0210](../../../protocol/game/client-to-server/0x0210.md) / [NOTI-0x0262](../../../protocol/game/server-to-client/NOTI-0x0262.md) / [NOTI-0x0263](../../../protocol/game/server-to-client/NOTI-0x0263.md) | 斗兽场买票入场、确认领奖、斗兽场状态推送、奖品列表推送 |
| C2S / S2C | [0x0178](../../../protocol/game/client-to-server/0x0178.md) / [0x0179](../../../protocol/game/client-to-server/0x0179.md) / [NOTI-0x0143](../../../protocol/game/server-to-client/NOTI-0x0143.md) / [NOTI-0x000E](../../../protocol/game/server-to-client/NOTI-0x000E.md) | 每日任务 HP/胜利姿势上报、任务快照推送、胜利的证明余额同步 |

---

## 7. 代码入口与持久化归属

- **领域契约**：`Server/src/Dfo.Server.Abstractions/Pvp/`（房间、对局、模式、匹配、段位、积分、王者编队、每日任务、斗兽场契约）。
- **应用与规则服务**：
  - `Server/src/Dfo.Server.Application/Pvp/`：`PvpRoomDomainService`（含 `.Matchmaking.cs`）、`PvpDuelDomainService`、`PvpTraditionalDuelDomainService`、`PvpSettlementDomainService`、`PvpColosseumDomainService`、`PvpTotalMatchTeamDomainService`、`PvpDailyMissions`、`PvpDeadlineScheduler`（含 `PvpShutdownService`）、`PvpStartupVerification` 及各 `*Rules`/`*RuleService`。
  - `Server/src/Dfo.Server.Application/Sessions/PvpLobbyDomainService.cs`、`PvpLobbyDepartureParticipant.cs`。
- **PVF 内容源**：`Server/src/Dfo.Server.Infrastructure/Content/PvfPvp{Grade,Map,DailyMission,Colosseum}*.cs`。
- **协议切片**：`Server/src/Dfo.Server.Protocol/Game/` 下的 `PvpChannelInfo/`、`PvpRoom/`、`PvpBattle/`、`PvpMatchmaking/`、`PvpTotalMatchTeam/`、`PvpDailyMission/`、`PvpColosseum/`，以及选角补发 `SelectCharacter/PvpParticipantPublishedNotification.cs`。
- **SQLite 持久化归属**（`Server/src/Dfo.Server.Persistence/Pvp/` 与 `Schema/CharacterDatabaseSchema.cs`）：
  - **对局与战绩**：`character_pvp_record`（段位/经验/胜负平/连胜）、`pvp_matches`（幂等主表）、`pvp_match_results`（逐人战报与经验变更）、`character_pvp_legacy`（仅供旧库迁移审计，业务不读写，禁止用于补算现行战绩）。
  - **排位与巅峰**：`pvp_match_rating_results`（普通决斗分赛季定级与 RP 流水）、`account_pvp_total_match_teams`（账号三角色编队与队名）、`account_pvp_total_match_rating_results`（巅峰分赛季定级与 GP 流水）。
  - **任务与斗兽场**：`pvp_daily_missions`、`pvp_daily_mission_metrics`、`character_pvp_missions`、`pvp_colosseum_runs`。
  - **技能状态（跨角色域共享读取）**：`character_pvp_skill_state`、`character_skills`（`mode = 'pvp'`）。

---

## 8. 已知边界、待决事项与证据回链

1. **频道与段位双口径历史差异**：服务端 `channel_info.etc` 沿用环境 `8 / 13 / 24`（PVF 内另有 `etc/(r)pvpchannellist.etc` 按新手/初级/中级/高级/至尊分档，含强化归零与经验倍率，当前未接入）；段位刻度在 `pvp_ref.etc`（0–20）与频道/任务表（0–29/30）间存在两套口径。
2. **未开放或独立外围模式**：
   - 死斗（模式 4/5）、最强者战、录像观战在 A21 PVF/客户端无开放入口。
   - 练习决斗（模式 6）、控偶（模式 7）、锦标赛预选（`preTournament`）、赛季段位结算奖励与定级第 20 场完成面板（`NOTI 0x0261`）尚未接入生产。
   - 城镇街决斗（`0x000A` type 4）与公会擂台战（type 13）作为独立流程跟踪，不进入本域房间引擎。
3. **待 A21 实机复测项**：
   - 每日任务非零进度、无色技能/HP/胜利姿势上报与连胜分组的原版对齐。
   - 斗兽场 CH60/CH81 全流程（含 10 胜/3 负奖品列、领奖确认、巅峰混排及第二每日上限条件）。
   - 自由房多项细节（`0x0037` 长度边界、团队 `0x002F` 胜方座位、欠帧补发无 `USER_LEAVE`、改图/改模式自动取消准备等），逐条以 [protocol/catalog.md](../../../protocol/catalog.md) 与对应协议页为准。
4. **原始设计文档与证据回链**（只读归档）：
   - `eacd6d279731:Document/PvpDuel.md`（服务端规则、事务、离场、停服与投影权威说明）
   - `Document/tasks/pvp-duel/PK系统总览.md`（A21 PK 模式全景与 PVF/客户端调研）
   - `eacd6d279731:Document/tasks/pvp-duel/普通决斗定级赛方案.md`、`普通决斗擂台赛.md`、`王者战可行性方案.md`、`colosseum-verification.md`、`普通决斗场匹配实机测试.md`
