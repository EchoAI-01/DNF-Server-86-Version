---
id: domain.dungeon.special-modes
title: 特殊副本模式（深渊、塔、循环、异界与团本）
layer: domain
domain: dungeon
status: active
protocols:
  - 0x0010
  - 0x002D
  - 0x0048
  - 0x009F
  - 0x013D
  - 0x01CA
  - 0x01CB
  - 0x0295
  - 0x0299
  - 0x029B
  - 0x029D
  - 0x029E
  - 0x0308
  - 0x035D
  - 0x0392
  - NOTI-0x0005
  - NOTI-0x001B
  - NOTI-0x001C
  - NOTI-0x008E
  - NOTI-0x008F
  - NOTI-0x0090
  - NOTI-0x0091
  - NOTI-0x0092
  - NOTI-0x00CF
  - NOTI-0x00D0
  - NOTI-0x00D1
  - NOTI-0x00D2
  - NOTI-0x00D3
  - NOTI-0x00D4
  - NOTI-0x00FF
  - NOTI-0x015B
  - NOTI-0x015C
  - NOTI-0x0183
  - NOTI-0x0184
  - NOTI-0x0185
  - NOTI-0x0227
  - NOTI-0x0253
  - NOTI-0x0259
  - NOTI-0x025A
  - NOTI-0x025B
  - NOTI-0x02A7
  - NOTI-0x0319
  - NOTI-0x0326
  - NOTI-0x0333
  - NOTI-0x0334
  - NOTI-0x0335
  - NOTI-0x0336
  - NOTI-0x033F
  - NOTI-0x03E9
  - NOTI-0x04BD
code_roots:
  - Server/src/Dfo.Server.Application/World/HellDungeonEntryDomainService.cs
  - Server/src/Dfo.Server.Application/World/HellRewardDomainService.cs
  - Server/src/Dfo.Server.Application/World/IllusionTower
  - Server/src/Dfo.Server.Application/World/BossTower
  - Server/src/Dfo.Server.Application/World/DespairTowerDomainService.cs
  - Server/src/Dfo.Server.Application/World/SaoTowerDomainService.cs
  - Server/src/Dfo.Server.Application/World/CycleDungeonEntryDomainService.cs
  - Server/src/Dfo.Server.Application/World/DimensionDungeonDomainService.cs
  - Server/src/Dfo.Server.Application/World/TournamentDungeonDomainService.cs
  - Server/src/Dfo.Server.Application/World/AltarDungeonDomainServices.cs
  - Server/src/Dfo.Server.Application/World/GuardianAltarDomainService.cs
  - Server/src/Dfo.Server.Application/World/AntonConquestDomainService.cs
  - Server/src/Dfo.Server.Application/World/AntonConquestRuleService.cs
  - Server/src/Dfo.Server.Application/World/AntonConquestRules.cs
  - Server/src/Dfo.Server.Application/Raids/AntonRaidDomainService.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfAntonConquestContentSource.cs
  - Server/src/Dfo.Server.Protocol/Game/AntonConquest
  - Server/src/Dfo.Server.Protocol/Game/SequentialDungeonInfo
  - Server/src/Dfo.Server.Protocol/Game/IllusionTowerInfo
  - Server/src/Dfo.Server.Protocol/Game/IllusionTowerMap
  - Server/src/Dfo.Server.Protocol/Game/IllusionTowerStage
  - Server/src/Dfo.Server.Protocol/Game/BossTowerInfo
  - Server/src/Dfo.Server.Protocol/Game/BossTowerMap
  - Server/src/Dfo.Server.Protocol/Game/BossTowerReward
  - Server/src/Dfo.Server.Protocol/Game/CycleDungeonEntry
  - Server/src/Dfo.Server.Protocol/Game/Tournament
  - Server/src/Dfo.Server.Protocol/Game/Altar
  - Server/src/Dfo.Server.Protocol/Game/GuardianAltar
  - Server/src/Dfo.Server.Protocol/Game/AntonRaid
  - Server/src/Dfo.Server.Persistence/Characters/SqliteDespairTowerDomainStore.cs
  - Server/src/Dfo.Server.Persistence/Characters/SqliteSaoTowerDomainStore.cs
  - Server/src/Dfo.Server.Persistence/Raids/SqliteAntonRaidRewardLedger.cs
evidence:
  - Document/abyss-research-20261007/README.md
  - eacd6d279731:Document/abyss-research-20261007/current-implementation.md
  - Document/IllusionTowerResearch-20261003.md
  - Document/illusion-tower-entry-crash-20261003.md
  - Document/DeathTowerImplementation-20261004.md
  - Document/TowerQuickSlots-20261005.md
  - Document/DespairTower.md
  - Document/SaoTowerEntrance-20261014.md
  - Document/SaoTowerCore-20261015.md
  - eacd6d279731:Document/SaoTowerContent-20261015.md
  - eacd6d279731:Document/SaoTowerStrings-20261015.md
  - eacd6d279731:Document/LordTower-Research-20261019.md
  - Document/LordTower-Design-20261019.md
  - Document/LordTower-Implementation-20261019.md
  - eacd6d279731:Document/LordTower-MoveFix-20261019.md
  - eacd6d279731:Document/LordTower-Deployment-20261019.md
  - eacd6d279731:Document/LordTower-Acceptance-20261019.md
  - Document/LordTower-Closeout-20261019.md
  - eacd6d279731:Document/ScheduledDungeonNotice-PvfFix-20261019.md
  - Document/CycleDungeon-20261009.md
  - Document/CycleDungeonCloseout-20261010.md
  - eacd6d279731:Document/CycleDungeonEntryContentFix-20261020.md
  - Document/DimensionDungeon-20261010.md
  - Document/DimensionDungeonCloseout-20261010.md
  - Document/ch100-sainthorn-20261007.md
  - eacd6d279731:Document/SpecialSoloDungeonsExploration-20261011.md
  - eacd6d279731:Document/AntonRaidDesign.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleDungeonDiagnosis-20261020.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/tower-quickslots-deployment-20261005.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/安图恩团本实现与A21证据-20261119.md
  - E:/Project/DNF/Document/death-tower-acceptance-20261004/部署与验收.md
  - E:/Project/DNF/Document/illusion-tower-acceptance-20261003/验收与采集.md
updated: 2026-12-13
---

# 特殊副本模式（深渊、塔、循环、异界与团本）

本专题汇总地下城域内除标准普通/剧情迷宫外的各类特殊副本模式：深渊派对、五大塔类玩法、循环地下城、融合异界、安徒恩团本，以及素喃大会/祭坛等特殊单人副本的规则、协议与实现边界。总览与共享基础设施见 [地下城与副本域总览](README.md)。

## 1. 模式全景矩阵

| 模式 | 运行引擎 | 入口标识 / 频道 | 核心特征与当前状态 |
|---|---|---|---|
| **深渊派对** | `Ordinary`（`DungeonRunKind.Hell`） | 普通 `0x0010` + 深渊标志 | 主动深渊已接入统一准入/门票合并扣除与深渊掉落服务；随机深渊蓄积与触发规则留有扩展边界。 |
| **迷妄之塔** | `IllusionTower` | DGN `11001` | 15 层、最低 40 级、门票 `4183 ×1`，使用普通快捷栏，无塔内临时掉落。 |
| **死亡之塔** | `IllusionTower` | DGN `11000` | 45 层、最低 50 级、门票 `4183 ×1`；独立 6 格内存快捷栏（类型 `29`），清层等待 `0x002D` 换层，已实机验收。 |
| **绝望之塔** | `Ordinary`（`DespairTower`） | DGN `11008–11107` | 100 层单人（70 级+、免疲劳），`1→100→1` 循环进度持久化，每日首入免费、再入扣 `4473 ×1`、日限通关 3 层，100→1 循环已实机验收。 |
| **SAO 共享塔** | `Ordinary`（`SaoTower`） | 活动 `214` / DGN `3600+` | 全服赛季共享 100 层循环，首通队同事务发 `10004331` 袖珍罐（`InventoryThenMail`），`NOTI 0x03E9` 同步轮次与层数。 |
| **领主之塔** | `BossTower` | DGN `3505`（活动 `2329`） | 8 阶段加权随机 MAP 池，60 级、免疲劳禁复活、每人扣 `2749110 ×1`；`NOTI 0x033F` 开放入口，专用 `0x0333–0x0336`。 |
| **循环地下城** | `Ordinary` | `CMD 0x0308` → `0x001F` → `0x0010` | 选区域循环配对与任务，按请求难度就近选已解锁难度进入，支持再次挑战与职业条件 Circle 奖励；单人闭环已验收。 |
| **融合异界** | `Ordinary` | CH100 圣者之鸣号（`town 17`）/ DGN `7100` | 70 级登船，每日 5 次（`character_daily_counters`），`NOTI 0x0326` 同步剩余次数，跨职业异界装备/碎片掉落；单人基础已验收。 |
| **安徒恩普通与觉醒** | `Ordinary`（`DungeonRunKind.AntonConquest`） | 普通频道 苍穹贵族号（`town 20 / area 2`） | 普通序列 `28`（`225→226→228→229→231`）与觉醒序列 `41`（`243→244→245→246→247`，需完成 `2682` 与 5 魔刹石）；每日 `06:00` 重置阶段进度、精英／领主独立掉落与觉醒 `247` 专用奖励（跨 `06:00` 归入场日）；A21 单人实机已验收（组队及跨日为自动测试覆盖）。 |
| **安徒恩团本** | 攻坚实例 + 多 `Ordinary` 小队 `DungeonRun` | CH200（环境 23，`town 19`） | 最多 20 人、两阶段（阻截 `210–216` / 灭杀 `218–224`），向 `PartyService` 租借小队容器复用普通下图；服务端领域已落地，A21 完整实机待取证。 |
| **素喃大会 / 祭坛** | `Ordinary`（专用 `Mode` + 定时源） | 黄/青/黑龙 `120–122`、无尽/极限 `11006–11007`、守护者 `3511–3523` | 大会 16 强四轮赛程；无尽/极限祭坛服务端定时刷波；守护者祭坛独立召唤与能量状态机。 |

---

## 2. 深渊派对（主动与随机）

- **维度分离**：必须区分三类独立概念——普通地下城难度（`0..4`）、深渊强度（`hellparty` A/B/C/D）、波次/演员组（MAP `groupId, rate, order`），不可混为一谈。
- **准入与门票合并**：
  - 主动深渊通过 `IDungeonAdmissionDomainService` 与普通入场要求合并规划；普通材料可共用账号共享材料，主动深渊门票仅从角色随身容器扣除。
  - 若同一物品同时作为普通入场材料与深渊门票，在同一资源池内合并分配后统一扣除，避免重复消费或覆盖。
- **奖励与掉落边界**：
  - 深渊奖励按**合资格演员组清零**结算一次（非每击杀一名 APC 发放整组），且深渊清场与普通 Boss 通关为两个独立事件。
  - 掉率由装备门命中 × 稀有度门 × 等级/权重池组成，另区分史诗碎片独立抽取；随机深渊蓄积值（`NOTI 0x00CF`）归属队伍生命周期。
- **关联协议**：`CMD 0x0010`（深渊标志位）、`NOTI 0x001B`/`0x001C`/`0x001D`（权限与深渊房布局）、`NOTI 0x00CF`（随机蓄积）、`NOTI 0x02A7`（深渊怪物信息 `count + N*(u32 hellIndex, u32 level)`）。

---

## 3. 塔类副本全家桶

### 3.1 迷妄之塔（11001）与死亡之塔（11000）

两座塔共用 `IllusionTower` 引擎（`IIllusionTowerDomainService`），不进入普通 `DungeonRunKind`，与领主之塔在 Protocol 层共享 `TowerActionProjection` / `TowerPartyDeparture` / `CoordinateTowerPartyAsync`，差异由 `ITowerRunKind` 表达：

- **迷妄之塔（11001）**：15 层有序 MAP，最低 40 级，入场扣 `4183 ×1`，关闭塔内物品掉落（`[tower item drop] 0`），沿用普通快捷栏；第 3、9 层含随机 APC 预算池，第 5、8 层为纯固定 APC。
- **死亡之塔（11000）**：45 层有序 MAP，最低 50 级，入场扣 `4183 ×1`。
  - **独立 6 格快捷栏（ClientVerified）**：选角时注册空内存容器 `InventoryContainerType.QuickSlot = 29`（业务空间 `TowerQuickSlot`，线级槽号 `3..8`）；入塔通过 `ReplaceDefault` 替换为本局临时容器，跨层保留，退塔/断线换回空容器。原 Main 背包与账号共享材料绑定保持不变。
  - **塔物品隔离**：仅允许带 `Tower` 标志的塔无色（`6515`）与塔药剂（`6516..6525`）入栏；7 种实际掉落竞争 6 格，满格可合堆、新种类拒绝拾取（提示「物品栏已满」），不溢出到普通背包。配套 ClientHack `0180_TowerInventory` 仅对 `11000` 恢复原生清空/备份。
  - **清层与换层时序**：收到 `CMD 0x009F(mode=2)`（17B）清层上报时保留本层与地面掉落，**不自动推进**；等待玩家走向右侧入口发送合法 `CMD 0x002D`（`MOVE_MAP`）后立即推进下一层。
  - **拾取顺序**：`CMD 0x002B` 成功 → `NOTI 0x0027` 地面移除/入包 → `NOTI 0x000E`（类型 29 绝对数量刷新）。
- **专用协议**：`NOTI 0x008E`（8B 塔总体信息）、`NOTI 0x008F`（层地图/Actor/物品行）、`NOTI 0x0090`（结算排行）、`NOTI 0x0091`（4 组奖励卡）、`NOTI 0x0092`（继续/退出控制）、`CMD 0x009F`（`1`=开战、`2`=清层）。

### 3.2 绝望之塔（11008–11107）

- **100 层循环进度（ClientVerified 100→1）**：70 级以上单人普通模式，免疲劳。角色进度持久化于 `character_despair_tower`（记录最近通关层，`100` 通关后下一目标映射为 `1`，待再次通关第 1 层才改写为 `1`）。客户端无论提交塔内哪个 DGN ID，均由服务端改写为下一目标层，禁止跳层。
- **每日规则**：按游戏日（UTC+8 `06:00`）重置。每日首入免费（`NOTI 0x0227` 同步免费余量 `1/1 → 0/1`）；同日再入（含失败重试或继续爬层）消耗随身 `4473 绝望之邀请函 ×1`；每日最多通关 3 层（`UsageQuotaDomainService` 同事务记账）。
- **通关券与直达券**（[CMD 0x0204](../../../protocol/game/client-to-server/0x0204.md#绝望之塔通关与直达券)）。城镇或赛丽亚房间用动作 124 跳过当前挑战层（1–99），动作 137 按模板直达更高的挑战层。50 层券写入已通关 49 层。上轮已通关 100 时从第 1 层计算。扣券、道具自身每日限次及进度条件更新在同一事务，保留最后一次实战标识。不消耗挑战次数和邀请函，不发奖励或通关广播。重新选图读取新进度。
- **场景楼层牌与结算**：`NOTI 0x001C` 小地图组后首个 `u16` 携带冻结计划的实际层数以驱动墙面被动物件 `10386`；战斗复用普通 Cell/APC 机制，通关后同事务发奖、推进层数、计次并下发 `NOTI 0x015B`（APC 资料）/`NOTI 0x015C`（专用奖励），关闭普通翻牌。满包奖励自动转邮件。

### 3.3 SAO 共享塔（活动 214）

- **全服共享进度**：按赛季存于 `sao_tower_progress`（`round`/`next_floor`/`revision`），`100` 层通关后轮次 `+1` 回到 `1`。入场每人消耗 1 张克雷娅的庇护，免疲劳、无每日 3 次硬限。
- **首通同事务发奖**：在 Boss 房清场的有效 death claim 同一事务内原子抢占首通（`sao_first_clears` 唯一约束），通过统一 `ItemDelivery`（`InventoryThenMail`）向首通队每人发放 `10004331` 封弊者的袖珍罐；落后同层队伍走普通结算。
- **协议**：`NOTI 0x03E9` 下发 `u32 TryRound + u32 TryFloor`。

### 3.4 领主之塔（3505）

- **活动入口投影**：通过受管活动 `2329` → `ScheduledDungeonState(3505, Open)` → `NOTI 0x033F`（16B：`category=0, state=1, contentId=3505, opaque=0`）使亡者峡谷入口可见；关闭时显式发 `state=0`。
- **专用 `BossTower` 引擎（8 阶段）**：最低 60 级、1–4 人、每人扣邀请函 `2749110 ×1`（每日 `06:00` 补足 3 张）、免疲劳、禁复活币与人偶、退出/全灭不施加虚弱。
- **推进与结算**：8 阶段从 29 张 MAP 加权池抽取，整层清空后等待合法 `0x002D` 推进；第 k 层全灭按当前到达层 k 结算（最多 10 格奖励），`NOTI 0x0335` 固定 8 成员槽位投影，`NOTI 0x0336` 与 `CMD 0x0048` 控制重试/别图/回城。塔内 NPC `1010`（商店 `1118`）由 Boss 域签发绑定当前 `run + roomVersion + session` 的临时授权。
- **专用协议**：`NOTI 0x0333`（塔信息）、`NOTI 0x0334`（阶段地图）、`NOTI 0x0335`（成员奖励组）、`NOTI 0x0336`（EPLP 控制）、`NOTI 0x033F`（调度开放）。

---

## 4. 循环地下城（Cycle Dungeon）

- **三步入场握手**：
  1. `CMD 0x0308`（`u32 dungeonId + u32 questId`）：`PrepareCycleDungeonEntryCommand` 校验真实 PVF `etc/circledungeoninfo.etc` 区域配对、开放任务与角色前置，绑定连接代际所属的 `(dungeonId, questId)`（不接任务、不建房、不扣疲劳），成功回 `01 + u32(1) + u32 questId`。再次挑战时允许同区域候选池内的旧 `Directed` 绑定安全替换为新 `Cycle` 绑定。
  2. `CMD 0x001F`：客户端自动接取已准备的循环任务（同绑定幂等，不重置进度）。
  3. `CMD 0x0010`：按循环意图分流，以请求难度为期望，经 `DungeonDifficultyRuleService.NearestUnlockedAsync` 在该图支持且已解锁的难度中取距离最近者（等距取低），精确选中该任务的 active quest maze 并复用统一准入与普通 Cell 运行时。
- **关键修复与内容边界**：
  - `PvfQuestDefinitionSource` 已支持 Circle 奖励中的 `[job]` 条件结构（恢复 42 条此前被静默排除的任务）；`PvfDungeonDefinitionSource` 仅将非 `AA` 格纳入拓扑，避免额外地图声明（如雾都 `14825`）阻断合法路线。
  - 循环任务完成（`0x0022`）同事务扣除收集材料并发放区域礼盒与经验，Circle 任务可无限重复接取。

---

## 5. 融合异界与 CH100 圣者之鸣号

- **CH100 圣者之鸣号（ClientVerified 往返切换）**：`ChannelEntryKind.SaintHorn`（默认 CH100 / 端口 `10100` / 最低 70 级 / `town 17`）。船上出生点取自 `town 17` 的 `[gate]`，会话内临时保存位置**不覆盖**普通频道持久化城镇；普通频道与 `town 17` 双向隔离，违规换区回退原位置并提示切频道。
- **融合异界（DGN `7100`，单人基础 ClientVerified）**：
  - 通过 PVF `[dimension dungeon]` 识别并分流，复用统一准入、结构规则与普通 Cell 运行时。
  - **每日次数**：PVF 默认普通 5 次 + 额外 0 次（先扣普通），通过 `DimensionEntryRecorded` → `UsageQuota` 写入 `character_daily_counters`（键 `dimension.entries:yyyy-MM-dd`，UTC+8 `06:00` 重置），`NOTI 0x0326` 同步两个 `u32` 剩余次数。
  - **掉落策略**：采用全职业去重装备池、类别权重与难度概率掉落，精英与 Boss 独立掉落异界装备与碎片（`3311`），普通/付费翻牌同步使用全职业异界池。抗魔不足的属性削减由客户端本地执行。

---

## 6. 安徒恩普通、觉醒与攻坚团本

### 6.1 安徒恩普通征伐与觉醒安徒恩（#78）

- **内容源与序列边界**：`PvfAntonConquestContentSource` 读取 `etc/sequential_dungeon_info.etc`、`[anton dungeon]` / `[designate dungeon difficulty]` 与 `[upgradable legacy]` 奖励表（`10157831–10157834`）：
  - **普通征伐（序列 `28`）**：`225 → 226 → 228 → 229 → 231`，固定难度 `Tier2`（`2`）、85 级、开局 8 疲劳、`[monster index check]` 21 名精英／领主；`227`/`233` 仅在剧情任务 `2498`/`2527` 进行中于 `worldmap/AntonNormal.wdm` 可见，保持普通副本路由。
  - **觉醒安徒恩／暴走安徒恩（序列 `41`）**：`243 → 244 → 245 → 246 → 247`，需先完成解锁任务 `2682`（前置 `2531`），每名入场成员消耗 `3341` 魔刹石 `×5` 与开局 8 疲劳，`[monster index check]` 19 名精英／领主，最终图 `247` 声明四组加权奖励（`915 / 10 / 5 / 70`）。
- **日结与入场日归属**：所有阶段通关（`clear.*`）、精英／领主每日首次独立掉落（`drop.*`）及觉醒 `247` 每日一次专用奖励（`reward.*`）统一通过 `UsageQuotaFamily.AntonConquest` 持久化在 `character_daily_counters`（UTC+8 `06:00` 重置），入场时冻结 `Plan.EntryDay`，跨 `06:00` 结算的进度与奖励归属入场日。组队入场校验全队成员的前置阶段通关记录。
- **核心协议（ClientVerified 单人实机 / CurrentImplementation）**：`CMD 0x035D(28/41)` 进度非空时先发 `NOTI 0x0005` 再发 `NOTI 0x025B`（普通 `routeMask=0`，觉醒低 5 位依次对应 `243–247`，对应 A21 `VA 0x00A97900` 驱动全部五图「完成 ✓」徽章），[安徒恩入口选图](../../../protocol/game/server-to-client/NOTI-0x025B.md#安徒恩选图与在线刷新)在 `0x001B` 前恢复两组进度，`SelectedSessionRefreshTopic.AntonConquest` 仅在仍处于该选图界面时跨日刷新；觉醒 `247` 免费翻牌揭晓后由 `GameCardCommandHandler` 先发 `NOTI 0x0319`（仅列合格成员行）再发 `NOTI 0x00FF(0)` 与背包增量，满包转邮件。A21 单人实机已验收普通 5 图推进、`2682` 解锁切换、5 魔刹石扣费、觉醒 5 图 `完成 ✓` 标记及 `247` 首通发奖与同日防重发。

### 6.2 安徒恩攻坚团本（Anton Raid）

- **三层成员与小队容器租借**：
  - **团员**归攻坚实例（`IAntonRaidDomainService`），**小队成员**归向 `PartyService` 独占租借的空小队容器（保留稳定 `PartyKey` 与共享角色归属索引，过滤公开队伍目录），**出战成员**归每次进图的普通 `DungeonRun`。
  - 团本保留「副本内掉线回城」约定：掉线经 `AntonRaidLeaseDepartureParticipant`（排在 `PartyDepartureParticipant` 之前）先移出容器再结束本局，团员身份保留于攻坚实例，由 `CMD 0x029D`（`REJOIN_RAID`）恢复。
  - 攻坚实例守住不变量：**正在选图或出战的非空小队恰有一名队长**；收尾时按「停止编队与入场 → 结束各局 → 清空容器 → 凭租借凭据归还注销」顺序执行。
- **两阶段配置（`etc/raid/anton.etc`）**：CH200（环境 23，`town 19 / area 2`）、最多 20 人、最低 10 人开团、门票 `10096296 ×1`、每阶段 2400 秒、间歇 600 秒。一阶段「阻截安徒恩」（`210–216`：黑雾 4 次开震颤/擎天/舰炮，擎天 A/B 各 2 次通关）；二阶段「灭杀安徒恩」（`218–224`：能量/火山/孵化场共享屏障与感染，火山后开心脏 `220` 5 次通关）。
- **核心协议**：`NOTI 0x04BD`（到场空包）、`CMD 0x0299`（建团）、`CMD 0x029B`（开团空包）、`CMD 0x029E`（团长编队）、`CMD 0x029D`（重入）、`CMD 0x0295`（翻牌）、`NOTI 0x0253`（准备开始）、`NOTI 0x0259`/`0x025A`（奖励列表与结果）。A21 完整双向包序与实机验证仍待首轮取证。

---

## 7. 其他特殊单人副本与活动边界

- **黄龙 / 青龙 / 黑龙大会（`120` / `121` / `122`）**：单人 16 强四轮赛程，每轮独立扣疲劳（黑龙免疲劳），由 `TournamentDungeonDomainService` 管理抽签、NPC 对局与轮次推进；专用协议 `NOTI 0x0183`–`0x0185`、`CMD 0x01CA`/`0x01CB`。
- **无尽的祭坛（`11006`）与极限的祭坛（`11007`）**：服务端经 `DungeonDeadlineScheduler` 按阶段定时器分波刷怪（`NOTI 0x00D2`），支持极限祭坛每轮难度选择（`CMD 0x013D`）与专用排名/奖励（`NOTI 0x00D0`/`0x00D1`/`0x00D3`/`0x00D4`）。
- **守护者祭坛（`3511–3523`）**：独立召唤槽、单位、能量升级与星级关卡玩法（`GuardianAltarDomainService` / `GuardianAltarRuntimeStore`，`CMD 0x0392` 等）。
- **运营活动副本**（南部溪谷、镜像阿拉德、巨龙、赫拉斯、金银角、遗忘之地、暗精灵遗迹、财宝之城等）：准入与活动开放排期跨接 [活动域](../activities/README.md)，局内运行统一通过 `DungeonRunKind`、`DungeonRunCapabilities` 与 `DungeonDeadlineScheduler` 接入普通引擎。

---

## 8. 历史证据回链

- 深渊：`Document/abyss-research-20261007/README.md`、`eacd6d279731:Document/abyss-research-20261007/current-implementation.md`
- 迷妄/死亡之塔：`Document/IllusionTowerResearch-20261003.md`、`Document/illusion-tower-entry-crash-20261003.md`、`Document/DeathTowerImplementation-20261004.md`、`Document/TowerQuickSlots-20261005.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/tower-quickslots-deployment-20261005.md`、`E:/Project/DNF/Document/death-tower-acceptance-20261004/部署与验收.md`、`E:/Project/DNF/Document/illusion-tower-acceptance-20261003/验收与采集.md`（静态协议参考：[tower-quickslots.md](../../../protocol/patterns/tower-quickslots.md)）
- 绝望/SAO/领主之塔：`Document/DespairTower.md`、`Document/SaoTowerEntrance-20261014.md`、`Document/SaoTowerCore-20261015.md`、`eacd6d279731:Document/SaoTowerContent-20261015.md`、`eacd6d279731:Document/SaoTowerStrings-20261015.md`、`eacd6d279731:Document/LordTower-Research-20261019.md`、`Document/LordTower-Design-20261019.md`、`Document/LordTower-Implementation-20261019.md`、`eacd6d279731:Document/LordTower-MoveFix-20261019.md`、`eacd6d279731:Document/LordTower-Deployment-20261019.md`、`eacd6d279731:Document/LordTower-Acceptance-20261019.md`、`Document/LordTower-Closeout-20261019.md`、`eacd6d279731:Document/ScheduledDungeonNotice-PvfFix-20261019.md`
- 循环与融合异界：`Document/CycleDungeon-20261009.md`、`Document/CycleDungeonCloseout-20261010.md`、`eacd6d279731:Document/CycleDungeonEntryContentFix-20261020.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/CycleDungeonDiagnosis-20261020.md`、`Document/DimensionDungeon-20261010.md`、`Document/DimensionDungeonCloseout-20261010.md`、`Document/ch100-sainthorn-20261007.md`
- 安徒恩与特殊单人副本：`eacd6d279731:Document/AntonRaidDesign.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/安图恩团本实现与A21证据-20261119.md`、`eacd6d279731:Document/SpecialSoloDungeonsExploration-20261011.md`
