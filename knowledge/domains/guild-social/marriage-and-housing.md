---
id: domain.guild-social.marriage-and-housing
title: 结婚、婚礼预约与婚房系统
layer: domain
domain: guild-social
status: active
protocols:
  - 0x03F0
  - 0x03F1
  - 0x03F2
  - 0x03F3
  - 0x03F4
  - 0x03F5
  - 0x03F6
  - 0x03F7
  - 0x03F8
  - 0x03F9
  - 0x03FA
  - 0x03FB
  - 0x03FC
  - 0x03FD
  - 0x03FE
  - 0x03FF
  - 0x0400
  - 0x0401
  - 0x0402
  - 0x0403
  - 0x0404
  - 0x0405
  - 0x0406
  - NOTI-0x008A
  - NOTI-0x03CD
  - NOTI-0x03CE
  - NOTI-0x03CF
  - NOTI-0x03D0
  - NOTI-0x03D1
  - NOTI-0x03D2
  - NOTI-0x03D3
  - NOTI-0x03D4
  - NOTI-0x03D5
  - NOTI-0x03D6
  - NOTI-0x03D7
  - NOTI-0x03D8
  - NOTI-0x03D9
  - NOTI-0x03DA
  - NOTI-0x03DB
  - NOTI-0x03DC
  - NOTI-0x03DE
  - NOTI-0x03DF
  - NOTI-0x03E0
code_roots:
  - Server/src/Dfo.Server.Abstractions/Marriage
  - Server/src/Dfo.Server.Application/Marriage
  - Server/src/Dfo.Server.Persistence/Marriage
  - Server/src/Dfo.Server.Protocol/Game/MarriageProposal
  - Server/src/Dfo.Server.Protocol/Game/MarriageHousing
  - Server/src/Dfo.Server.Protocol/Game/MarriageTravel
evidence:
  - protocol/patterns/flow-marriage-proposal.md
  - Document/MarriageAggregateDesign-20261017.md
  - eacd6d279731:Document/MarriageAggregateReview-And-DI-Refactor-20261017.md
  - Document/MarriageWeddingFlow-20261016.md
  - Document/MarriageChurchEntry-20261016.md
  - Document/MarriageChurchEntryEvidence-20261016.md
  - Document/MarriageTimeoutProtocolEvidence-20261016.md
  - Document/MarriageWeddingSixIssues-20261017.md
  - eacd6d279731:Document/MarriageWeddingForcedPosition-20261017.md
  - eacd6d279731:Document/MarriageHousing-FinalDesign-20261018.md
  - Document/MarriageHousing-Implementation-20261018.md
  - Document/HousingInteractionFix-20261018.md
  - Document/MarriageCapsules-LoveMagatha-20261018.md
  - eacd6d279731:Document/WeddingTicket-PvfFix-20261018.md
updated: 2026-12-13
---

# 结婚、婚礼预约与婚房系统

本专题是 86JP 服务端统一婚姻系统的权威业务规格，覆盖求婚订婚、婚前试炼任务、普通婚礼预约与结算、离婚、婚房私有实例、个人心意点与婚戒升级、爱情树、爱情成长胶囊、爱之摩伽陀副本以及配偶传送。线级字节布局、RVA 与抓包证据以 `protocol/`（特别是 [flow-marriage-proposal.md](../../../protocol/patterns/flow-marriage-proposal.md)）为准。

---

## 1. 聚合架构与依赖边界

婚姻领域采用**单主聚合 + 共享关系账本 + 独立只读视图**的三层结构（位于 `Server/src/Dfo.Server.Application/Marriage/`），通过 `MarriageArchitectureTests` 守护无环单向依赖（禁止 `Func<>`/`Lazy<>`/`IServiceProvider` 绕环，且每个持久 store 仅有唯一构造器所有者）：

- **`CoupleLedger`（关系真源，Application 内部）**：对外仅暴露内部接口 `IMarriageRelations`（只读）与 `IMarriageRelationWriter`（读写），不进入 `Abstractions`，协议层无法绕过婚姻用例直接写阶段。独占 `marriage_relations` 与 `marriage_proposals` 的写入，管理阶段 CAS、个人心意点与共享婚戒等级。
- **`MarriageDomainService`（唯一主写聚合，partial 拆分）**：实现 `IMarriageQueryDomainService`、`IMarriageCoupleDomainService`、`IMarriageVenueDomainService` 等门面；按 `.Couple.cs`、`.Venue.cs`、`.Housing.cs`、`.Capsules.cs`、`.Divorce.cs`、`.CharacterDeletion.cs`、`.Query.cs` 组织。内部持有互不依赖的专用组件（`MarriageEligibility`、`ReservationDesk`、`ChurchRooms`、`WeddingSettlement`、`GuestList`、`Guestbook`、`LovePoints`、`HousingOperations`、`GrowthCapsules`、`DivorceDesk`），不直接接触任何 store。
- **`MarriageQuestDomainService`（婚前任务独立服务）**：独立实现 `IMarriageQuestDomainService` 并仅只读依赖 `IMarriageRelations`，避免任务系统 → 婚姻主聚合 → 通用效果执行器 → 任务系统的 DI 环。
- **`HousingReadView` / `CapsuleState`（独立只读视图与状态组件）**：供城镇准入、选角、外观重建与属性派生使用，不依赖完整婚姻写服务或通用效果分发器。
- **`MarriageTravelDomainService`（配偶传送服务）**：只读依赖 `IMarriageRelations`，经两步确认与通用效果管线执行跨区域传送。

---

## 2. 婚姻生命周期状态机

### 2.1 持久化阶段与 `NOTI-0x03D0` 投影

一对角色的阶段唯一落盘在 `marriage_relations.stage`（整数只追加、不重排，`CHECK(stage BETWEEN 0 AND 15)`）。协议层 `MarriageEngagementPayload.WireState` 负责将阶段投影为 `NOTI-0x03D0` 字节：

| 持久化值 | 阶段 (`MarriageStage`) | 业务含义 | `0x03D0` state |
|---:|---|---|---:|
| `0` | `Proposed` | 已求婚，等待对方答复 | `0` |
| `1` | `Engaged` | 已订婚；婚前任务进行中或已完成，未预约 | `1` |
| `2` | `Requested` | 已提交婚礼预约，等待对方确认 | `1` |
| `3` | `Preparing` | 预约已生效，教堂已分配，开场倒计时中 | `2` |
| `4` | `Married` | 婚礼完成，正式已婚 | `4` |
| `5` | `Closed` | 求婚被拒/过期、离婚或角色删除，关系终结 | `0`（无关系） |

> `0x03D0` state `3` 在客户端语义未知，服务端不发送；`6..15` 为预留值。未婚或无关系时同样投影为 `0`。

### 2.2 状态迁移表（`MarriageStageRules`）

| 触发 (`MarriageTrigger`) | 源阶段 → 目标阶段 | 核心守卫与同事务副作用 |
|---|---|---|
| `Propose` | `null → Proposed` | 双方在线、同城同区、等级达标、异性配对、双方均无活跃关系；建关系行与两条 `active=1` 参与者记录。 |
| `AcceptProposal` | `Proposed → Engaged` | 未过期、同城、资格复核通过；成为订婚关系（非已婚），开放婚前任务。 |
| `RefuseProposal` / `ProposalLapsed` | `Proposed → Closed` | 拒绝或超时/任一方下线（惰性过期）；释放 `active=0` 占位。 |
| `RequestCeremony` | `Engaged → Requested` | `tier` 与 `waitIndex` 合法（仅开放普通档）、同城、双方试炼与材料任务均完成且四条绑定全部指向本关系、申请人金币充足；建 `Pending` 预约。 |
| `AcceptCeremony` | `Requested → Preparing` | 未过期且守卫全量复核通过；预约置 `Reserved`。**同一双账号事务内**紧接 `OpenWeddingAsync`：分配教堂、写双方入场许可与持久位置、扣申请者普通婚礼费（50 万金币）、建 `Preparing` 婚礼行；任一步失败整笔回滚。 |
| `CeremonyWithdrawn` | `Requested → Engaged` | 预约被拒绝、超时过期或复核失败；预约置 `Rejected`/`Expired`。 |
| `WeddingCompleted` | `Preparing → Married` | 到点且双方当前会话均在所属教堂并持有入场许可；婚礼行置 `Completed` 并写 `married_at`（库内毫秒、协议秒）；通过系统邮件发放双方普通婚礼化妆箱、扣手续费后平分礼金、发宾客回礼；写入开场站位并清理排队。 |
| `WeddingCancelled` | `Preparing → Engaged` | 到点时任一方缺席；婚礼行置 `Cancelled`、预约置 `Expired`；邮件全额退还申请者婚礼费与宾客已付礼金（已删角色跳过）、释放教堂并将仍在场角色移回广场；保留订婚与已完成婚前任务。 |
| `Divorce` | `Married → Closed` | 支持大司祭处强制离婚（收强制离婚费）与双方同城协议离婚（邀请 + 答复，超时清理）；迁至 `Closed`，退役关联婚前任务绑定并记录离婚冷却。 |
| `ParticipantDeleted` | 任意非 `Closed` → `Closed` | 角色软删除时终结关系并清理关联状态。 |

### 2.3 全局不变量与惰性过期

- **唯一活跃关系**：一个角色至多持有一条活跃关系（`ux_marriage_proposal_character`）。
- **单点写阶段与 CAS**：仅 `CoupleLedger` 写入 `stage`，所有迁移均带 `WHERE revision = @expected`。改子记录前若阶段不接受该触发，返回 `Stale`；子记录已改后由 `MustCommitAsync` 提交，CAS 冲突则抛异常整笔回滚。
- **惰性过期**：求婚与预约过期由访问时按时钟或下线状态触发；**写路径**在事务内真实提交过期迁移，**读路径**（`IMarriageQueryDomainService`）绝不写库，仅投影有效阶段。
- **客户端超时兼容约束**：原生 A21 共享窗口超时 dispatcher 遗漏婚礼 `action=2`，客户端 `0200_GameplayCompatibility.dll` 恢复了 `action=2` 路由并将超时 `outcome` 改发 `1`（普通拒绝），以复用服务端拒绝分支并正常关闭申请方等待窗。

---

## 3. 婚礼仪式、请柬、礼金与祝词簿

### 3.1 普通婚礼预约与教堂入场

- **档位边界**：当前仅开放普通婚礼；铂金/豪华档拒绝。暂不启用每日申请次数限制。
- **开场倒计时**：预约确认时按 PVF `waitIndex` 固定为 300 / 600 / 900 秒，重登不顺延；服务重启后调度器（`MarriageWeddingScheduler`）继续推进过期准备场次。
- **入场与装扮**：预约确认成功后自动进入教堂，开场前可自由离场并通过 `0x03F7`（flag 0）重入；婚礼装扮仅通过 `NOTI-0x03CF` 临时投影，不改动真实装备，离场自动恢复。
- **新娘/新郎槽位与开场站位**：A21 仪式动画中 `flag=0` 为新娘、`flag=1` 为新郎，因此 `NOTI-0x03D4`/`0x03CF`/`0x03D7` 统一按**女方在前、男方在后**排列（不影响付款人归属）。开场事务按 PVF `[force move]` 坐标 `(670,330)` / `(685,360)` 落盘，提交后先广播原生 `NOTI-0x008A` 强制站位，再发 `NOTI-0x03D7` 触发仪式动画。

### 3.2 请柬、礼金与祝词簿

- **请柬（`0x03F6`）**：普通婚礼双方各有 10 份请柬（取自 PVF），支持定向邀请同频道在线角色或随机派送；同一宾客在同一场婚礼仅占 1 份额度，开场前 60 秒停止派送（PVF `[noti end]`）。发完同步 `NOTI-0x03D6` 已邀请名单，向受邀人推 `NOTI-0x03D5`。
- **礼金（`0x03F2`）与宾客入场（`0x03F7` flag 1）**：礼金上下限与手续费取自 PVF。同额重发幂等不二次扣款，不同金额重发拒绝。宾客入场校验真实受邀记录、同频道、匹配 area 且已付礼金，普通换区 `0x0024` 不能绕过许可。
- **祝词簿（`0x03F8`/`0x03F9`/`0x03FA`）**：新人（`Engaged` 及之后，校验账号与角色归属）可读可删；已入场且婚礼未取消的宾客可写。
- **资产交付**：化妆箱、礼金分成、宾客回礼与取消退款全部通过系统邮件交付，避免结算期背包满导致半失败。

---

## 4. 婚房系统、心意点、婚戒与爱情树

### 4.1 婚房准入与实例隔离

- **准入条件**：仅当前有效 `Married` 关系中的本人或配偶可经原生赛丽亚房门（`CMD 0x0024` 进 `town 101 / area 0`）进入；配偶离线亦可进入；不开放访客模式。
- **私有场景实例**：每段关系在 `marriage_housing_rooms` 拥有稳定整数 `couple_no`，服务端场景键按 `(channel, town=101, area=0, instance=couple_no)` 隔离（普通城镇 `instance=0`）。同夫妻同频道共享在场与移动，跨频道共享家具/树资产而不跨频道合并人物，不同夫妻完全隔离。
- **返回位置保护**：入房前保存合法返回位置；婚房内运行位置不覆盖普通城镇持久存档（覆盖移动、定时保存、退出与选角全路径）；若历史存档为 `101/0`，重登安全回落至合法城镇。

### 4.2 个人心意点与婚戒升级

- **个人钱包（`marriage_personal_points`）**：按 `(relation_id, character_id)` 独立存储，上限 **999**，带 `revision`。
  - **获取**：已婚角色每个游戏日首次选角登录 +1（`marriage_daily_points` 按 `(character_id, period)` 去重）；使用「心意通」（`0x03F5`，模板 `10002901`）经 `ConsumeFromContainerEffect` 同事务 +1（仅加使用者，满 999 不溢出）。
  - **消费**：商店购买家具（PVF 费用符号 `10002606`）或婚戒升级券时仅扣购买者个人余额，购买家具进入夫妻共享保管箱。
- **共享婚戒（`marriage_ring_state`）**：初始 0 级，最高 5 级，夫妻共享。购买升级券时结算心意点/金币；`0x03F4` 升级时校验本人券槽、真实券 ID 与相邻等级（禁止跳级/重复吞券），合法升级必定成功。
- **通知与静默恢复边界**：`NOTI-0x03D1` 为带全屏升级公告副作用的事件，**仅**在真实升级时向在线配偶推送一次（本人由 `CMD 0x03F4` 触发一次提示）；选角、跨房、外观重建与重放统一走 `NOTI-0x03D0` 静默恢复（婚戒等级位于 `0x03D0` 正文偏移 `14`，`body[5]` 保持 `0`）。客户端 `0200_GameplayCompatibility.dll`（`housing_interaction_fix.c`）修正了升级弹窗条件跳转与保管箱未开时的家具 hover 命中。

### 4.3 家具商店、保管箱与房间属性

- **容量与配置**：75 件 PVF 家具、40 格夫妻共享装饰保管箱（`marriage_housing_storage`，槽位 `0..39`）、28 个摆放锚点（`marriage_housing_placements`，槽位 `0..27`）。保管箱仅接纳 PVF 婚房家具，不作为通用装备/材料共享仓库，不开放 120 格扩容。
- **编辑租约（`0x03FD`）**：打开保管箱获取服务端精确会话编辑租约，另一方并发打开被拒绝；关闭、离房、切角、掉线精确释放。摆放/收回/删除/内部移动（`0x03FE`/`0x03FF`）在排序后的双账号锁与单事务内校验锚点互斥（窗户/窗帘互斥）与库存版本。壁纸/地板不可收回，已占用壁纸/地板槽暂拒绝替换以避免未知去向。
- **房间属性**：按**当前已摆放**有效家具的 PVF 装饰值汇总（七档表）与共享婚戒等级只读派生，不写入角色永久基础属性；决斗场返回零加成。

### 4.4 爱情树（`0x0400`–`0x0403`）

- **规则**：支持 3 种树，种植有效期 30 天；普通水 +10、强力水 +20，成熟阈值 30；夫妻共享每日浇水上限 **2 次**（成功扣壶才计次），满成长不再耗水。
- **可循环收获**：收获后**保留同一棵树与原到期日**，成长值清零、不重置当日浇水次数，可继续浇水收获。每轮收获双方各按 PVF 权重独立抽一次，两封系统邮件与轮次记录（`marriage_housing_harvests` 主键 `(planting_id, round)`）同事务落盘，防重放与并发重抽。
- **到期处理**：读路径按时钟惰性派生枯萎状态（无每秒写库定时任务）；到期保留枯树，清理后方可重新种植。

---

## 5. 爱情成长胶囊、爱之摩伽陀与配偶传送

### 5.1 爱情成长胶囊（`0x0404`–`0x0406`、`NOTI-0x03DF`/`0x03E0`）

- **能量累计**：已婚角色通关推荐地下城（不限是否与配偶组队，优先读 DGN `[recommended level]`）每次 +2，上限 10。由 `CapsuleClearSubscriber` 订阅 Boss 通关并按 `marriage_capsule_clears(character_id, run_id)` 去重；早于当前婚姻成立的通关不记账，满能量通关也记账防制作后补领。
- **制作 / 赠送 / 领取**：10 能量制作 1 个（`0x0404`，持有上限 10）；`0x0405` 每次赠配偶 1 个（待领容量 10，支持对方离线）；`0x0406` 在本人婚房云清处每次领 1 个入包（物品 `10002910`，30–84 级使用 +30000 经验，账号绑定），满包回滚保留待领数。与账号通用成长胶囊完全隔离。

### 5.2 爱之摩伽陀（夫妻副本 `3541`）

- **准入与消耗**：入口位于暗黑城格兰之森山麓（`dungeon gate 14`），已婚角色自动获得临时 `(3541, 难度 2)` 选图权限。要求已婚夫妻恰好 2 人同频道组队、等级 ≥ 30，每人消耗 3 张「爱之摩伽陀邀请函」（`10002609`），不消耗疲劳；缺一方门票则双方均不扣。
- **掉落与脚本修正**：复用公共地下城与独立掉落表（`64760`/`64761`/`64762`）；物品 `10002915`「爱相随守护券」原 PVF 重复 `[stackable type]` 缺陷已通过 `Tool/PvfWeddingTicketRepair` 在发行 PVF 中修正。

### 5.3 配偶传送（`0x03FB` / `0x03FC`）

- 由 `MarriageTravelDomainService` 实现两步确认：
  1. `0x03FB`（`CHECK_MOVE_TO_PARTNER`）：校验双方为 `Married`、同频道、目标在公开共享城镇区域（客户端与服务端均禁止往返婚房）、传送道具可用且满足目标区域等级与前置任务要求；登记 1 分钟有效的会话内 `Offer` 并返回目标频道与坐标。
  2. `0x03FC`（`MOVE_TO_PARTNER`）：核对 `Offer` 坐标、关系、会话与道具未变化后，经 `ConsumeFromContainerEffect` + `MoveToTownEffect` + `StartItemCooldownEffect` 同事务提交扣券与瞬移。

---

## 6. 持久化表归属

以下表全部归属 `Dfo.Server.Persistence/Marriage/`，均在单一玩法执行器内的统一 SQLite 事务中写入（婚姻写命令实现 `IProtocolCommand<bool>`，经 `ICommandWorkUnits.WriteAsync(...)` 传入 `marriage.CoupleAccountsAsync(...)` 声明双方账号写范围）：

| 分组 | 数据库表 | 职责 |
|---|---|---|
| 关系与求婚 | `marriage_relations`、`marriage_proposals`、`marriage_proposal_participants` | 关系主表（权威 `stage`、`revision`、`married_at`）、求婚记录与单角色唯一活跃占位 |
| 婚前任务与离婚 | `marriage_quest_bindings`、`marriage_trial_clears`、`marriage_divorce_invitations`、`marriage_divorce_cooldowns` | 试炼/材料任务绑定、试炼通关计数、协议离婚邀请与离婚冷却 |
| 预约与婚礼现场 | `marriage_ceremonies`、`marriage_church_rooms`、`marriage_church_admissions`、`marriage_weddings`、`marriage_wedding_guests`、`marriage_wedding_cleanup`、`marriage_guest_comments` | 预约单、教堂房间与入场许可、婚礼场次明细、请柬/礼金、离场清理队列与祝词簿 |
| 婚房、经济与胶囊 | `marriage_housing_rooms`、`marriage_personal_points`、`marriage_daily_points`、`marriage_points_migration_audit`、`marriage_ring_state`、`marriage_housing_storage`、`marriage_housing_placements`、`marriage_housing_trees`、`marriage_housing_harvests`、`marriage_capsules`、`marriage_capsule_clears` | 夫妻房号 `couple_no`、个人心意点与日领去重、婚戒等级、40 格保管箱、28 槽摆放、爱情树与轮次收获、成长胶囊与通关去重 |

---

## 7. 关联协议速查

| 流程 | C2S CMD | S2C NOTI / 关键推送 | 协议文档 |
|---|---|---|---|
| 求婚 / 预约 / 离婚 | `0x03F0`（申请）、`0x03F1`（答复） | `NOTI-0x03CD`、`NOTI-0x03CE`、`NOTI-0x03D0`、`NOTI-0x03D2` | [0x03F0](../../../protocol/game/client-to-server/0x03F0.md) · [0x03F1](../../../protocol/game/client-to-server/0x03F1.md) · [NOTI-0x03D0](../../../protocol/game/server-to-client/NOTI-0x03D0.md) · [NOTI-0x03D2](../../../protocol/game/server-to-client/NOTI-0x03D2.md) |
| 配偶资料 / 婚礼仪式 | `0x03F3`（配偶资料）、`0x03F6`（请柬）、`0x03F2`（礼金）、`0x03F7`（入教堂） | `NOTI-0x03D4`、`NOTI-0x03CF`、`NOTI-0x03D5`、`NOTI-0x03D6`、`NOTI-0x008A`、`NOTI-0x03D7` | [0x03F3](../../../protocol/game/client-to-server/0x03F3.md) · [0x03F6](../../../protocol/game/client-to-server/0x03F6.md) · [0x03F7](../../../protocol/game/client-to-server/0x03F7.md) · [NOTI-0x03D7](../../../protocol/game/server-to-client/NOTI-0x03D7.md) |
| 祝词簿 / 心意通 | `0x03F8`（写）、`0x03F9`（删）、`0x03FA`（读）、`0x03F5`（心意通） | `NOTI-0x03D3`（心意点） | [0x03F5](../../../protocol/game/client-to-server/0x03F5.md) · [0x03F8](../../../protocol/game/client-to-server/0x03F8.md) · [NOTI-0x03D3](../../../protocol/game/server-to-client/NOTI-0x03D3.md) |
| 婚房与婚戒 | `0x03FD`（编辑租约）、`0x03FE`（摆放/收回/移位）、`0x03FF`（删除）、`0x03F4`（婚戒升级） | `NOTI-0x03D8`、`NOTI-0x03D9`、`NOTI-0x03DA`、`NOTI-0x03DB`、`NOTI-0x03D1` | [0x03F4](../../../protocol/game/client-to-server/0x03F4.md) · [0x03FD](../../../protocol/game/client-to-server/0x03FD.md) · [0x03FE](../../../protocol/game/client-to-server/0x03FE.md) · [NOTI-0x03D8](../../../protocol/game/server-to-client/NOTI-0x03D8.md) |
| 爱情树与成长胶囊 | `0x0400`–`0x0403`（树种/浇水/收获/清理）、`0x0404`–`0x0406`（胶囊制作/赠送/领取） | `NOTI-0x03DC`、`NOTI-0x03DE`、`NOTI-0x03DF`、`NOTI-0x03E0` | [0x0400](../../../protocol/game/client-to-server/0x0400.md) · [0x0404](../../../protocol/game/client-to-server/0x0404.md) · [NOTI-0x03DC](../../../protocol/game/server-to-client/NOTI-0x03DC.md) · [NOTI-0x03DF](../../../protocol/game/server-to-client/NOTI-0x03DF.md) |
| 配偶传送 | `0x03FB`（查位置）、`0x03FC`（确认传送） | 复用城镇移动通知 | [0x03FB](../../../protocol/game/client-to-server/0x03FB.md) · [0x03FC](../../../protocol/game/client-to-server/0x03FC.md) |

---

## 8. 已知边界与待决事项

- **未开放玩法**：高级/豪华婚礼档位、婚房访客模式、120 格保管箱扩容与普通装备共享仓库。
- **待实机细化项**：爱情树 `NOTI-0x03DC` 尾部 `i8` 当前投影当日已用浇水次数；已占用壁纸/地板槽暂拒替换，待确认旧件去向后放开；婚房装饰值/婚戒属性目前只读派生，完整服务端战斗属性聚合消费者尚未接入。
- **跨文档参考**：协议编排细节见 [flow-marriage-proposal.md](../../../protocol/patterns/flow-marriage-proposal.md)；客户端婚房 hover 与婚戒提示补丁位于 `DNF-JP-86-ClientHack` 的 `0200_GameplayCompatibility` 插件。
