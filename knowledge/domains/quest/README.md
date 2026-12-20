---
id: domain.quest.overview
title: 任务系统总览
layer: domain
domain: quest
status: active
protocols:
  - 0x001F
  - 0x0020
  - 0x0021
  - 0x0022
  - 0x0027
  - 0x0048
  - 0x01FB
  - 0x0204
  - 0x036F
  - NOTI-0x000E
  - NOTI-0x0015
  - NOTI-0x001F
  - NOTI-0x0025
  - NOTI-0x0105
  - NOTI-0x0117
  - NOTI-0x0164
  - NOTI-0x0166
  - NOTI-0x0167
  - NOTI-0x023F
  - NOTI-0x0286
  - NOTI-0x0287
  - NOTI-0x02BC
code_roots:
  - Server/src/Dfo.Server.Abstractions/Quests
  - Server/src/Dfo.Server.Abstractions/Content/QuestContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/QuestKillObjectives.cs
  - Server/src/Dfo.Server.Abstractions/Accounts/IQuestHelperPuppetDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IQuestEnemyDropDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IQuestHelperGroundBonusDomainService.cs
  - Server/src/Dfo.Server.Application/Quests
  - Server/src/Dfo.Server.Application/Accounts/QuestHelperPuppetDomainService.cs
  - Server/src/Dfo.Server.Application/Effects/QuestCompletionEffectHandlers.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfQuestDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/QuestKillObjectiveParser.cs
  - Server/src/Dfo.Server.Persistence/Quests/SqliteQuestDomainStore.cs
  - Server/src/Dfo.Server.Persistence/Quests/SqliteMirrorAradQuestDomainStore.cs
  - Server/src/Dfo.Server.Protocol/Game/QuestAcceptance
  - Server/src/Dfo.Server.Protocol/Game/QuestGiveUp
  - Server/src/Dfo.Server.Protocol/Game/QuestProgress
  - Server/src/Dfo.Server.Protocol/Game/QuestCompletion
  - Server/src/Dfo.Server.Protocol/Game/QuestClearCoupon
  - Server/src/Dfo.Server.Protocol/Game/SaveQuestNotify
  - Server/src/Dfo.Server.Protocol/Game/EplpRechallenge
  - Server/src/Dfo.Server.Protocol/Game/CycleQuestRechallengeProjection.cs
  - Server/src/Dfo.Server.Protocol/Game/MonsterQuestFrames.cs
evidence:
  - Document/QuestProgressEventModel.md
  - Document/QuestKillObjectiveParser-20261010.md
  - eacd6d279731:Document/任务敌人掉落规则.md
  - eacd6d279731:Document/任务完成券实施与验收.md
  - eacd6d279731:Document/转职任务验收.md
  - Document/BlackDragonAndSecondAwakening-20261013.md
  - eacd6d279731:Document/QuestHelperPuppetDailyPeriod.md
  - Document/任务助手每日人偶.md
  - eacd6d279731:Document/任务助手掉落加成.md
  - Document/CycleQuestAutoResolution-20261020.md
  - Document/CycleQuestNativeSubmit-20261020.md
  - eacd6d279731:Document/Gt9600CycleTriggerFix-20261020.md
  - eacd6d279731:Document/tasks/quest-domain-unification/spec.md
  - eacd6d279731:Document/tasks/title-quest-unlock-routing/spec.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestBoardState-20261020.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestCompletionCrash-20261020.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestNativeSubmitDeployment-20261020.md
updated: 2026-12-19
---

# 任务系统总览

任务域负责管理角色全生命周期内的任务定义解释、可接资格裁定、接取/推进/放弃/提交状态机、主线完成券清理、循环任务与任务助手联动，以及转职/觉醒/称号簿等跨系统任务结算编排。

## 1. 边界与职责

- **负责**：
  - PVF 任务脚本定义解析（等级/职业/前置/互斥/分支答案、击杀目标统一解析、敌人任务掉落声明与奖励定义）。
  - 统一只读任务查询（单任务生命周期、有效已接状态列表、NPC 可接列表）与动态条件重算（背包/共享材料/金币/已完成任务依赖）。
  - 权威进度持久化（进行中任务 `trigger` 位段）与多来源进度事实消费（击杀、清房、通关、容器变化、任务完成、受控客户端触发）。
  - 只读完成计划生成（`Prepare` 生成显式消耗、奖励与任务状态变化，由统一结算编排在单事务内执行外部资产写入与事件投递）。
  - 主线任务完成券批量清理、循环任务原生提交触发、镜像阿拉德与每日挑战任务状态、任务助手掉落保底/追加与每日人偶补齐。
- **不负责**：
  - 被动称号解锁规则与称号簿投影归属称号/成就领域（`grade = Title` 与 `grade = Crack` 走被动解锁，不进入普通任务受理日志）。
  - 副本生命周期、疲劳扣除与翻牌结算归属[地下城域](../dungeon/README.md)；普通地面掉落与背包容器管理归属[掉落域](../drops/README.md)与[背包域](../inventory/README.md)。
  - 账号级契约期限订阅与魔王契约八槽快照归属[契约域](../contracts/README.md)（任务助手 `582 / slot 2` 仅消费契约资格）。
  - 线级字节布局与客户端反汇编证据归属 `protocol/`，本页仅做领域规则映射与引用。

---

## 2. 任务分类与路由边界

PVF `[grade]` 映射为 `QuestGrade`（`QuestContent.cs`），服务端按分类明确隔离受理日志与被动解锁路线，不靠是否存在 NPC 或条件类型猜测归属：

| 分类 (`QuestGrade`) | 存储与管理路线 | 核心规则 |
|---|---|---|
| **主线 (`Epic`)** | 普通任务日志 (`character_active_quests` / `character_invisible_flags`) | 构成剧情主线与副本前置；支持主线任务完成券（`0x0204` action 77）按等级与职业批量标记完成。 |
| **普通 / 支线 / 重复 / 日常 / 紧急 / 婚礼等** (`Normal`, `Training`, `Side`, `Sub`, `CommonUnique`, `Daily`, `DailyRandom`, `SpecialDaily`, `NormallyRepeat`, `Urgent`, `Wedding`, `Challenge`, `System`, `Schedule`, `VillageAttackRevenge`) | 普通任务日志 | 经统一 `QuestAvailabilityRuleService` 判定可接资格，通过 `0x001F` 接取、`0x0022` 提交、`0x0020` 放弃。 |
| **成就任务 (`Achievement`)** | 普通任务日志 | 如 `4303` 为真实需 NPC 受理任务：`0x001F` 接取后才推进计数，达 0 仅表示可提交，正式 `0x0022` 完成写 `cleared` 并发布 `QuestCompleted` 后才驱动称号簿联动；放弃后停止推进。 |
| **被动称号 / 裂缝 (`Title`, `Crack`)** | 被动解锁领域（`QuestDefinition.IsManagedByAchievement`） | 如 `6501`、`6531` 属于被动称号/裂缝规则，**不进入**普通任务受理日志与普通可接列表；`clear quest` 依赖只采信真实已完成任务或合法被动完成，忽略历史残留的自动计数行。 |
| **循环任务 (`Circle`)** | 循环副本绑定 + 普通任务日志 | 不误入普通 NPC 列表；随循环地下城入场绑定，通关后由客户端原生机制触发提交（见第 4 节）。 |
| **镜像阿拉德任务** | 独立运行态表 (`character_mirror_quests` / `character_mirror_daily`) | 按 `RunId` 隔离临时任务与探索进度，清理后不跨场污染，由 `MirrorQuestViewChanged` 推送 `NOTI-0x023F`。 |
| **每日挑战 (`DailyChallenge`)** | 角色进度状态 + 事件订阅 (`DailyChallengeProgressSubscriber`) | 独立下发 `NOTI-0x0286`（状态）、`NOTI-0x0287`（完成令牌）与 `NOTI-0x02BC`（领奖），按业务日周期校验。 |

---

## 3. 核心生命周期：接取、推进、提交与放弃

### 3.1 统一查询与只读完成计划
- **单一事实与只读查询**：`IQuestQueryDomainService` 提供三个无副作用的只读查询——单任务生命周期（未接 / 已接 / 已提交完成，已接优先于历史完成记录，独立表达 `CanComplete`）、有效已接状态列表、可接列表。
- **动态条件单一计算器**：`IQuestStateRuleService` 统一服务于登录同步、持有量刷新、提交前复核与任务助手缺材查询。累积目标（击杀、清房等）以持久化日志为准；持有量目标（材料、金币、`seeking`）始终按持久化主背包、账号共享材料与当前金币重算，不按事件增量盲目累加。
- **只读规划 + 统一原子结算**：任务领域对外部资产（背包、金币、经验、职业、技能）保持只读。`QuestCompletionDomainService` 先生成包含显式消耗、奖励与任务变更的完成计划，再由结算编排（`IQuestCompletionSettlementDomainService`）在单一数据库事务内预演并应用全部效果、写入完成标记并发布领域事件；任一环节失败整单回滚，重复提交不重复发奖，满包走邮件兜底。

### 3.2 接取 (`CMD 0x001F`) 与放弃 (`CMD 0x0020`)
- **接取**：校验等级、职业/成长类型、前置/OR/互斥分支、宠物与答案条件；击杀目标若解析为 `Invalid` / `Unsupported` 则以 `UnsupportedObjective` 拒绝接取。
  - 初值由 `QuestTrigger.FromRemainingCounts` 唯一构造（最多 3 通道，每通道占 9 位、合法范围 `1..511`，严禁掩码截断或 stride 猜测）。
  - 同事务写入 `character_active_quests` 及接取时间戳 `character_quest_acceptance_times`（用于清房事件防迟接/重接污染）。
  - 若接取 `clear quest` 任务时实际已满足部分或全部依赖，先回 `CMD 0x001F`（携带 PVF 声明初值），紧接补发 `NOTI-0x023F` 校正快照。
- **放弃**：从 `character_active_quests` 与 `character_quest_acceptance_times` 删除记录，不发放奖励；回复 `CMD 0x0020` 后同步最新 `NOTI-0x023F`（进行中任务快照）与 `NOTI-0x0015`（可接任务列表）。

### 3.3 任务进度事件入口与击杀目标统一解析
任务进度只有一份持久状态（进行中任务 `trigger`）。业务域只报告已成立的事实，由任务服务或可靠订阅者匹配 PVF 并决定通道变更；达标（`PackedTrigger == 0`）与提交发奖严格分离。

| 进度事实 | 来源与路径 | 任务服务处理与投影 |
|---|---|---|
| `ClientQuestTriggerReport` | `CMD 0x0021` (`SET_QUEST_TRIGGER`) | 仅允许客户端计数的目标（如 `hunt enemy` 被动物件，且校验当前副本/任务绑定/状态/地图/难度/通道）；回复 `CMD 0x0021`，不再为同次变更补发 `NOTI-0x023F`。 |
| `QuestEnemyDefeated` | 地下城服务端确认并占用的死亡事务 | 统一读取 `QuestDefinition.KillObjectives`（单次遍历所有通道）：普通四字段 `[副本, 难度, 怪物选择器, 数量]`（最低难度）、区域五字段 `[-2, 世界地图ID, 难度, 怪物选择器, 数量]`（最低难度）、`hunt enemy` 五字段 `[副本, 难度, 对象编号, 对象类型, 数量]`（精确难度）；怪物选择器 `-1/-2/-3` 分别对应普通/精英/Boss。同次击杀合并为一次 `NOTI-0x023F`。 |
| `QuestDungeonCleared` | Boss 房最终 Boss 确认死亡 | 匹配已解析的 subtype 6 `condition under clear`；不含队伍证据，不处理 subtype 5，不由后到 `BOSS_DIE_CHECK` 触发。 |
| `DungeonMapCleared` | 异步 Reliable Outbox（普通房首清或塔层首清，随死亡事务入队） | 冻结 `RunId`、副本/难度/地图 ID、清房时间与参与者；跳过清房后才接取的任务；推进 `clear map`（单值/双值首项为目标地图，如觉醒 975 → 地图 30030）与 subtype 5 通关（副本/难度/1–4 最少人数），以及镜像任务；提交后发 `NOTI-0x023F`。 |
| `InventoryContentsChanged` | 提交后跟进（`DomainEventFollowUps`，同一作业内独立事务，失败丢弃不重试；见 [运行时规范 §3](../../architecture/runtime-and-clock.md)）；角色 `Main` 与账号 `SharedMaterial` 容器持久化变更 | 筛选 `SeekingItems` 与变化物品 ID 相交的已接任务（共享材料检查该账号全部角色），按持久化库存与金币重算 `trigger`；材料移走或丢弃可令 `trigger` 从 0 回退；无实际变化不写库不发包，有变化发 `NOTI-0x023F`。 |
| `QuestHoldingsChanged` | 拾取、击杀直发任务物、起始物品、交任务奖励、NPC 购买、丢弃同步校准 | 同事务按当前持有量重算 `seeking`，有变化发 `NOTI-0x023F`（与异步路径幂等去重）。 |
| `QuestCleared` | 任务正式交付事务成功 | 重算仍未完成的 `clear quest` 依赖及奖励引起的持有量变化；在 `CMD 0x0022` 回复后若有其他任务变化，追加一次 `NOTI-0x023F`。 |

- **登录异常计数校正**：选角入场同步（`QuestSynchronizationEntryParticipant`）会校正历史上区域型击杀任务因旧算法留下的异常剩余量（如 `509`），将其恢复至目标需求量，保留已有合法进度。

### 3.4 提交 (`CMD 0x0022`) 与任务敌人掉落
- **提交校验**：交付 `seeking` 类任务前按当前持久化库存再次核对，防止旧 `trigger == 0` 但材料已移走时误发奖；确认 `PackedTrigger == 0` 后经统一结算编排执行扣料、发奖、写 `character_invisible_flags` 完成标记与刷新 `NOTI-0x0015` / `NOTI-0x0025` / `NOTI-0x000E`。
- **`reward type = title` 承接**：称号型任务奖励不经普通背包重复发放，确认由称号簿映射规则承接后再允许完成；完成事件 `QuestCompleted` 驱动被动 `Title` 成就，再由 `AchievementCompleted` 解锁称号簿。
- **任务敌人掉落（`IQuestEnemyDropDomainService`）**：
  - PVF `[monster reward item]`（7 字段，隐含 Monster）与 `[enemy reward item]`（8 字段：`敌人编号, 类型(Monster=1/APC=2/PassiveObject=3), 地下城, 难度, 物品, 次数, 概率%, 库存上限`）统一解析；重复声明以后者覆盖前者。
  - 每个有效任务独立抽取：筛候选 → 等概率选一条候选 → 执行 `Count` 次独立百分比抽取 → 全未命中直接结束（不重抽其他候选）→ 命中但已达库存上限则剔除候选重试剩余候选 → 未满按剩余空间与任务需求上限截断，生成归属该角色的直接任务物品奖励（不掉地面）。普通怪物与 APC 在房间生成时预生成，死亡事务复核归属与库存后直发入包。

### 3.5 主线任务完成券 (`CMD 0x0204`)
- 适用道具：`10006007`「任务完成券(Lv1~84)」（`CMD 0x0204` action 77、19B 变体）。
- **本服清理策略**：仅清理最低等级不高于角色当前等级、且职业/成长类型匹配的 `Epic` 主线任务（不因超出原可接等级上限漏清）；不阻断选择题、互斥分支、前置门禁或 NPC 展示，已有非零完成标记保留不覆盖；不纳入普通/支线/转职/觉醒/永久属性任务。
- **原子结算与回包**：按背包槽校验真实物品与条件，无可清目标则拒绝且不扣券；单事务写完成标记、移除对应进行中与追踪槽、重算依赖并消耗 1 张券（不发经验/金币/任务奖励）；提交后按 `CMD 0x0204 ACK → NOTI-0x000E（扣券库存）→ NOTI-0x023F（进行中任务；空列表编码为单条 0xFFFF 空槽占位，避免触发 A21 RVA 0x00D624BE 清空已完成映射）→ NOTI-0x0164（完成标记全量）→ NOTI-0x0015（可接任务）` 顺序投递。

---

### 直接完成

同一事务里调用 `DirectQuestCompletionDomainService.CompleteDirectlyAsync`，调用方指定 `DirectQuestTarget` 并可带入已校验的扣券效果。普通 NPC 交付仍由 `QuestCompletionDomainService` 处理。直接完成不模拟接取、刷怪、交材料或逐条发布日常交付事件。

- `Single` 要求前置已完成，`Chain` 仅补唯一可确定的前置路径。职业分支由终点指定，循环、冲突、答案不符或需要猜分支时拒绝。首次转职与普通交付共用技能和职业写入，付费换职独立。
- `Grade`、`Listed` 和 `Awakening` 沿用原券选取规则。觉醒按职业阶段处理，专用链不会跨到其他玩法。
- `Titles` 按角色等级和称号簿映射筛选，`AcceptedEpic` 只给所选主线的经验。通用补齐保留永久属性、称号和职业效果，不代领常规物品与金币。
- `QuestClearancePlanRuleService` 只写新增完成标记，清理已接和追踪并重算依赖。批次写入后按完成事实核对称号簿。无新增目标拒绝扣券。

## 4. 循环任务与任务助手机制

### 4.1 循环任务原生提交通知链路
- **撤回服务端代办与崩溃根因**：早期在 Boss 清场后由服务端自动完成/取消循环任务的方案已撤回。客户端 `CMD 0x0022` 接收处理（RVA `0x00D40810`）要求当前已接任务表（`manager+4`）仍存在该任务对象；若异步进度投影先下发空 `NOTI-0x023F` 清空列表再收到 `CMD 0x0022`，客户端在 RVA `0x00D417BD` 解引用空指针崩溃。
- **循环看板显示逻辑**：循环看板单例在结果分支仅依据完成确认位 `+0x10B` 决定绘制「任务完成」（=1）或「任务失败」（=0），与目标进度是否为 0 独立；`+0x10B` 仅在收到匹配任务 ID 的成功 `CMD 0x0022` 应答时置 1。
- **现行原生触发协议**：
  1. 循环副本清场且绑定任务有效时，逐参与者按 `NOTI-0x001F → NOTI-0x0117 → [已达标时先发全量 NOTI-0x023F] → NOTI-0x0105 (body=9)` 顺序推送（`CycleQuestRechallengeProjection`）。
  2. 客户端收到 `NOTI-0x0105` 后自行校验目标并主动发送 `CMD 0x0022` 完成提交，随后看板切换「任务完成」（该核心自动提交与看板显示链路已通过 2026-10-20 实机验收）。
  3. 若 `clear-map` 或材料进度在通关附近异步达标，`QuestProgressViewChangedHandler` 在校验当前会话与循环副本仍有效后，再次按 `NOTI-0x023F → NOTI-0x0105` 邀请客户端检查；未达标任务不自动取消，也不由服务端代发奖励。
- **循环副本物件上报**：`QuestTriggerDomainService` 已解除原先仅限 `QuestLinked` 用途的限制，允许循环副本（`Cycle`）内匹配绑定任务的被动物件（如 GT-9600 任务 `15262`）通过 `CMD 0x0021` 推进。

### 4.2 任务助手（魔王契约 `582 / slot 2`）
数据源自 PVF `etc/chn_characpremium.etc [quest_helper]`（`364 100 70 30 2681922 2681923 2681924 2681925`，跳过首字段 `364`），包含三条独立机制：

1. **个人任务栏道具逐次保底概率**（本服设计）：
   - 领取者本人任务助手有效且物品属于任务栏时，前三次抽取的有效概率为 `max(原始概率, 下限)`（下限 `100% / 70% / 30%`），第 4 次起维持原始概率；不增加尝试次数，房间 PendingLoot 生成时冻结资格，保留原任务需求与库存上限。
2. **共享地面材料任务并集追加**（本服设计，`IQuestHelperGroundBonusDomainService`）：
   - 房间基础掉落生成后、发布前执行：冻结参与者中**任意一人**持有任务助手即生效（多人不叠加）。
   - 调用 `GetOutstandingMaterialIdsAsync` 取全队已接任务尚缺普通材料的并集（按主背包真实持有量计算，排除金币与任务栏直发物）。
   - 已命中的怪物/APC/物件共享地面材料命中并集时，经 `DrawQuestHelperBonusCount` 按 `100% / 70% / 30%` 独立抽三次，每次成功追加 1 个数量（同源同物仅生效一轮，未命中不凭空生成，不按个人缺口截断）。
3. **每日 4 种人偶邮件补齐与业务日清理**（`QuestHelperPuppetDomainService`）：
   - 模板清单为 `2681922` 希苏拉、`2681923` 死亡之纳特亚、`2681924` 娜塔莉娅·休勒、`2681925` 阿甘左。
   - 按北京时间每日 `06:00` 业务日结算：新生成人偶与系统邮件（发件 ID=0，来源键 `quest-helper:<periodStartUnixSeconds>` 存 `mailbox_messages.delivery_key`）共同绑定至下一 `06:00` 绝对 Unix 秒截止，领取/重登/换槽不延长。
   - 登录在「通用过期清理 → 人偶整理 → 加载角色/邮箱快照」顺序中执行，在线跨日定时任务复用同一整理逻辑：同事务清理上一期背包/快捷栏/个人仓库人偶并作废上一期系统邮件（不统计账号金库），再在契约有效且本业务日未检查（`character_daily_counters` 键 `quest_helper_puppets_checked`）时补齐缺失种类并合并为一封系统邮件。当日消耗/领取不重复补发；无契约仍清理旧批次但不发新福利。

---

## 5. 转职与觉醒任务联动

**觉醒任务完成券**　[一觉动作 118](../../../protocol/game/client-to-server/0x0204.md#一觉任务完成券动作-118) 和[二觉动作 120](../../../protocol/game/client-to-server/0x0204.md#二觉任务完成券动作-120) 通过 `AwakeningCouponRules` 选择本角色的任务链，复用 `QuestClearancePlanRuleService` 的清理和 `AwakeningEffects` 的技能合并。此入口单独区分职业 9、10。魔枪士（13）由共享的 `CharacterJobFamilies` 匹配 `[demonic lancer]`。普通任务奖励不随券发放。二觉券要求角色已一觉。阶段达标时可以补缺失的一觉标记，反向不一致时拒绝并记录警告。外传只处理自我觉醒任务。

- **普通转职（`[grow type]`，`CareerChangeQuests.cs`）**：
  - 转职最终任务提交在单事务内完成职业写入、统一技能整理（保留通用技能与快捷栏、裁剪失效技能、赠送转职技能与可学技能树）、重算基础属性并刷新公共身份外观（同区/同副本仅广播公共身份，私有任务与技能不发给他人）。
  - 回包严格遵守先技能同步后 `CMD 0x0022` 特殊 ACK 的顺序（角色 234 任务 `7840` 转职与学技能已实机验收）。
- **一觉与二觉（`[awakening type]`，`AwakeningChallengeDomainService.cs`）**：
  - 仅允许严格顺序进阶 `0 → 1`、`1 → 2`，禁止跳级、重复、降级或与转职奖励混写（如剑圣 packed grow type `17 → 33` 保留低 4 位转职方向）。
  - 走独立觉醒结算路径：消耗、任务完成、经验/金币、职业阶段与新增免费技能同事务提交，**保留**原技能等级、槽位、扩展数据、多方案加点与解锁状态，不触发转职技能重建。
  - `CMD 0x0022` 保持 `chain = 2, reserved = 0` 及提交后两页压缩技能，阶段由当前角色身份投影同步。
  - **黑龙大会联动（DGN `122`）**：二觉收集任务（如 `4730` 收集 `4831` 黑龙之息 ×30）在黑龙大会 4 轮 APC 生成时经通用 `IQuestEnemyDropDomainService` 预生成任务掉落，受任务需求封顶；大会冠军材料牌奖励独立于任务掉落封顶。

---

## 6. 关联协议表

| 协议号 | 方向 / 形态 | 在任务域中的用途 | 协议资料 |
|---|---|---|---|
| `0x001F` | C2S / S2C CMD | `ACCEPT_QUEST`：接取任务及下发初始状态 | [0x001F.md](../../../protocol/game/client-to-server/0x001F.md) |
| `0x0020` | C2S / S2C CMD | `GIVEUP_QUEST`：放弃已接任务 | [0x0020.md](../../../protocol/game/client-to-server/0x0020.md) |
| `0x0021` | C2S / S2C CMD | `SET_QUEST_TRIGGER`：客户端上报受控进度（如剧情/循环副本被动物件） | [0x0021.md](../../../protocol/game/client-to-server/0x0021.md) |
| `0x0022` | C2S / S2C CMD | `FINISH_QUEST`：提交任务与奖励/转职/觉醒确认应答 | [0x0022.md](../../../protocol/game/client-to-server/0x0022.md) |
| `0x01FB` | C2S CMD | `SAVE_QUEST_NOTIFY`：保存任务追踪栏选择（最多 4 槽，无回包；选角 `CMD 0x0004` ACK 按槽位顺序回填） | [0x01FB.md](../../../protocol/game/client-to-server/0x01FB.md) |
| `0x0204` | C2S / S2C CMD | 物品特殊动作；action 77 19B 变体为主线任务完成券 | [0x0204.md](../../../protocol/game/client-to-server/0x0204.md) |
| `0x0027` | C2S CMD | 怪物死亡上报，触发服务端击杀计数与任务敌人直发掉落 | [0x0027.md](../../../protocol/game/client-to-server/0x0027.md) |
| `0x0048` | C2S CMD | `EPLP_COMMAND`：副本结算退场（关联循环任务离场清理） | [0x0048.md](../../../protocol/game/client-to-server/0x0048.md) |
| `0x036F` | C2S / S2C CMD | 魔王契约八槽快照（含 slot 2 任务助手状态同步） | [0x036F.md](../../../protocol/game/client-to-server/0x036F.md) |
| `NOTI-0x0015` | S2C NOTI | NPC 可接任务列表同步 | [NOTI-0x0015.md](../../../protocol/game/server-to-client/NOTI-0x0015.md) |
| `NOTI-0x0164` | S2C NOTI | 已完成任务可见性/标记位全量同步 | [NOTI-0x0164.md](../../../protocol/game/server-to-client/NOTI-0x0164.md) |
| `NOTI-0x023F` | S2C NOTI | 已接取任务与当前 `trigger` 完整快照同步 | [NOTI-0x023F.md](../../../protocol/game/server-to-client/NOTI-0x023F.md) |
| `NOTI-0x0105` | S2C NOTI | `EPLP_RECHALLENGE`（body `0x09`）：循环通关后邀请客户端原生检查并提交循环任务 | [NOTI-0x0105.md](../../../protocol/game/server-to-client/NOTI-0x0105.md) |
| `NOTI-0x0286` / `0x0287` / `0x02BC` | S2C NOTI | 每日挑战进度快照、完成令牌与领奖通知 | [NOTI-0x0286.md](../../../protocol/game/server-to-client/NOTI-0x0286.md) · [NOTI-0x0287.md](../../../protocol/game/server-to-client/NOTI-0x0287.md) · [NOTI-0x02BC.md](../../../protocol/game/server-to-client/NOTI-0x02BC.md) |
| `NOTI-0x000E` / `0x0025` | S2C NOTI | 任务道具/消耗品库存变更与任务经验/等级同步 | [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) · [NOTI-0x0025.md](../../../protocol/game/server-to-client/NOTI-0x0025.md) |
| `NOTI-0x001F` / `0x0117` | S2C NOTI | 副本清场与秘密商店通知（循环副本位于 `NOTI-0x0105` 之前） | [NOTI-0x001F.md](../../../protocol/game/server-to-client/NOTI-0x001F.md) · [NOTI-0x0117.md](../../../protocol/game/server-to-client/NOTI-0x0117.md) |
| `NOTI-0x0166` / `0x0167` | S2C NOTI | 称号簿与被动成就状态同步（承接任务完成后的 `Title` 联动） | [NOTI-0x0166.md](../../../protocol/game/server-to-client/NOTI-0x0166.md) · [NOTI-0x0167.md](../../../protocol/game/server-to-client/NOTI-0x0167.md) |

- 关联流程文档：[flow-item-effects.md](../../../protocol/patterns/flow-item-effects.md)

---

## 7. 服务端代码入口

| 层级 | 核心文件 / 目录 | 职责 |
|---|---|---|
| **Abstractions** | `Server/src/Dfo.Server.Abstractions/Quests/`<br>`Server/src/Dfo.Server.Abstractions/Content/QuestContent.cs`<br>`Server/src/Dfo.Server.Abstractions/Content/QuestKillObjectives.cs`<br>`Server/src/Dfo.Server.Abstractions/Accounts/IQuestHelperPuppetDomainService.cs`<br>`Server/src/Dfo.Server.Abstractions/World/IQuestEnemyDropDomainService.cs`<br>`Server/src/Dfo.Server.Abstractions/World/IQuestHelperGroundBonusDomainService.cs` | 任务分类/奖励/击杀目标契约、查询/接取/推进/完成/完成券接口、任务助手与敌人掉落接口 |
| **Application** | `Server/src/Dfo.Server.Application/Quests/`（含 `QuestQueryDomainService.cs`、`QuestStateRuleService.cs`、`QuestAvailabilityRuleService.cs`、`QuestAcceptanceDomainService.cs`、`QuestTriggerDomainService.cs`、`QuestProgressDomainService.cs`、`QuestMapClearSubscriber.cs`、`SeekingQuestProgressDomainService.cs`、`QuestCompletionDomainService.cs`、`QuestClearCouponRuleService.cs`、`CareerChangeQuests.cs`、`AwakeningChallengeDomainService.cs`、`CycleQuestSubmission.cs`、`MirrorAradQuestDomainService.cs`、`DailyChallengeDomainService.cs` 等）<br>`Server/src/Dfo.Server.Application/Accounts/QuestHelperPuppetDomainService.cs`<br>`Server/src/Dfo.Server.Application/Effects/QuestCompletionEffectHandlers.cs` | 领域规则、只读查询与完成规划、异步事件订阅者、转职/觉醒/循环/镜像/每日挑战服务、任务助手人偶整理与任务结算效果处理 |
| **Infrastructure** | `Server/src/Dfo.Server.Infrastructure/Content/PvfQuestDefinitionSource.cs`<br>`Server/src/Dfo.Server.Infrastructure/Content/QuestKillObjectiveParser.cs` | 读取 A21 PVF 任务定义、参数表与统一击杀目标解析 |
| **Persistence** | `Server/src/Dfo.Server.Persistence/Quests/SqliteQuestDomainStore.cs`<br>`Server/src/Dfo.Server.Persistence/Quests/SqliteMirrorAradQuestDomainStore.cs` | 任务日志、接取时间、完成标记、追踪槽与镜像任务 SQLite 持久化 |
| **Protocol** | `Server/src/Dfo.Server.Protocol/Game/QuestAcceptance/`<br>`Server/src/Dfo.Server.Protocol/Game/QuestGiveUp/`<br>`Server/src/Dfo.Server.Protocol/Game/QuestProgress/`<br>`Server/src/Dfo.Server.Protocol/Game/QuestCompletion/`<br>`Server/src/Dfo.Server.Protocol/Game/QuestClearCoupon/`<br>`Server/src/Dfo.Server.Protocol/Game/EplpRechallenge/`<br>`Server/src/Dfo.Server.Protocol/Game/CycleQuestRechallengeProjection.cs`<br>`Server/src/Dfo.Server.Protocol/Game/MonsterQuestFrames.cs` | `0x001F`/`0x0020`/`0x0021`/`0x0022`/`0x0204` 编解码与命令处理、`NOTI-0x023F`/`0x0105`/`0x0015`/`0x0286` 视图投影与入场同步参与者 |

---

## 8. 持久化与表归属

| 表名 | 写入归属 | 用途 |
|---|---|---|
| `character_active_quests` | 任务域（`SqliteQuestDomainStore`） | 角色进行中任务槽位、任务 ID 与打包后的 `trigger_value` |
| `character_quest_acceptance_times` | 任务域（`SqliteQuestDomainStore`） | 接取时间戳，与接取/放弃/完成同事务维护，隔离清房前迟接或重接任务 |
| `character_invisible_flags` | 任务域（`SqliteQuestDomainStore`） | 已完成任务标记位（支持 30,000 槽位投影至 `NOTI-0x0164`） |
| `character_quest_notify_selections` | 任务域（`SqliteQuestDomainStore`） | 客户端任务追踪槽位选择 |
| `character_mirror_quests` / `character_mirror_daily` | 任务域（`SqliteMirrorAradQuestDomainStore`） | 镜像阿拉德按 `run_id` 隔离的运行任务快照与每日进出/通关/领奖计数 |
| `character_daily_counters`（键 `quest_helper_puppets_checked`） | 任务助手人偶服务共享读写 | 记录角色当前业务日的人偶补齐检查时间（`last_consumed_at`） |
| `mailbox_messages.delivery_key` | 邮箱域持久化、任务助手提供来源键 | `quest-helper:<periodStartUnixSeconds>` 标识每日人偶系统邮件批次，供跨日原子作废 |

---

## 9. 已知边界与待决事项

- **区域与推荐等级击杀上下文缺口**：`QuestKillObjectiveParser` 已统一解析区域五字段（`-2`）与推荐等级副本选择器（`-3`），但生产死亡事件发布点尚未补充 `WorldMapId` 与 `IsRecommendedDungeon`，因此镜像阿拉德区域击杀等任务尚无法推进；未定语义选择器（`-4`、`-5`、`-11` 等）保持 `Unsupported` 并拒绝新接取。
- **无法解析的任务定义被排除**：`[grade]` 或 `[job]` 含未识别标记的任务整条排除出任务目录（未能解读的限制不等于无限制），启动构建目录时按原因汇总成一条 warning。当前 PVF 排除 116 个，其中账号成就 11301–11400 共 100 个，另有 `[blackhole]` 1680–1683 等；各类去留见 [#115](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/115)。
- **纯金币变动通用事件未接入**：持久化容器变化（`InventoryContentsChanged`）已覆盖邮件领取、仓库存取、售卖与消耗，但纯金币变动仍依赖既有同步校准路径，未新增通用异步事件。
- **放弃任务未自动回收专属任务道具**：`CMD 0x0020` 仅清除任务日志与刷新列表，尚未实现上游“回收仅属于该任务的专属任务道具”逻辑。
- **实机验收覆盖边界**：
  - 循环任务原生提交的核心达标自动提交与看板成功已实机通过；未达标、异步延迟边界与 GT-9600 物件上报尚未逐项单独实机复验。
  - 任务助手每日人偶首领与过期时间已实机确认，但**在线跨 06:00 清旧发新与界面刷新**（`#176`）及**任务助手个人保底/共享地面追加**仍待实机验收。
  - 异步清房（含死亡之塔 30 层觉醒任务 `975`）、黑龙大会二觉全流程与全量 `0x023F` UI 表现仍以自动化回归为证，未整体标为 `ClientVerified`。
- **单任务完成券与外传券**：`CMD 0x0204` 当前仅覆盖 `10006007` 主线批量完成券（action 77），单任务 `[quest clear coupon]` 及其他动作变体未在现行范围。

---

## 10. 历史证据回链

- **仓库内文档（`Document/`）**：
  - 进度模型与击杀解析：`Document/QuestProgressEventModel.md`、`Document/QuestKillObjectiveParser-20261010.md`、`eacd6d279731:Document/任务敌人掉落规则.md`
  - 任务域统一与称号路由：`eacd6d279731:Document/tasks/quest-domain-unification/spec.md`、`eacd6d279731:Document/tasks/title-quest-unlock-routing/spec.md`
  - 主线完成券：`eacd6d279731:Document/任务完成券实施与验收.md`
  - 转职与二觉：`eacd6d279731:Document/转职任务验收.md`、`Document/BlackDragonAndSecondAwakening-20261013.md`
  - 任务助手：`eacd6d279731:Document/任务助手掉落加成.md`、`Document/任务助手每日人偶.md`、`eacd6d279731:Document/QuestHelperPuppetDailyPeriod.md`
  - 循环任务：`Document/CycleQuestAutoResolution-20261020.md`、`Document/CycleQuestNativeSubmit-20261020.md`、`eacd6d279731:Document/Gt9600CycleTriggerFix-20261020.md`
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestBoardState-20261020.md`
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestCompletionCrash-20261020.md`
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleQuestNativeSubmitDeployment-20261020.md`
