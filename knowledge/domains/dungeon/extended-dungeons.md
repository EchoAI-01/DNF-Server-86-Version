---
id: domain.dungeon.extended-dungeons
title: 扩展特殊地下城与专题玩法
layer: domain
domain: dungeon
status: active
protocols:
  - 0x0009
  - 0x0010
  - 0x002A
  - 0x01CA
  - 0x01CB
  - 0x0204
  - NOTI-0x0227
  - 0x02B6
  - 0x032C
  - 0x032D
  - 0x035D
  - 0x0392
  - 0x0393
  - 0x0394
  - 0x0395
  - 0x0396
  - 0x0397
  - 0x0398
  - 0x0399
  - 0x039A
  - NOTI-0x001F
  - NOTI-0x0021
  - NOTI-0x0073
  - NOTI-0x0183
  - NOTI-0x0184
  - NOTI-0x0185
  - NOTI-0x025B
  - NOTI-0x025C
  - NOTI-0x0278
  - NOTI-0x02F7
  - NOTI-0x02F8
  - NOTI-0x02F9
  - NOTI-0x02FA
  - NOTI-0x02FB
  - NOTI-0x033F
  - NOTI-0x035B
  - NOTI-0x035C
  - NOTI-0x035D
  - NOTI-0x0360
  - NOTI-0x0361
  - NOTI-0x0362
code_roots:
  - Server/src/Dfo.Server.Application/World/LostLandDungeonDomainService.cs
  - Server/src/Dfo.Server.Application/World/LostLandRuleService.cs
  - Server/src/Dfo.Server.Application/World/LostLandConsumableDomainService.cs
  - Server/src/Dfo.Server.Application/World/LostLandDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/LostLandFeverRuleService.cs
  - Server/src/Dfo.Server.Application/World/DarkElfRuinsDomainService.cs
  - Server/src/Dfo.Server.Application/World/DarkElfRuinsRuleService.cs
  - Server/src/Dfo.Server.Application/World/GiantDragonDomainService.cs
  - Server/src/Dfo.Server.Application/World/GiantDragonRuleService.cs
  - Server/src/Dfo.Server.Application/World/GuardianAltarDomainService.cs
  - Server/src/Dfo.Server.Application/World/GuardianAltarRuleService.cs
  - Server/src/Dfo.Server.Application/World/GuardianAltarRuntimeStore.cs
  - Server/src/Dfo.Server.Application/World/AltarDungeonDomainServices.cs
  - Server/src/Dfo.Server.Application/World/AltarDungeonEngine.cs
  - Server/src/Dfo.Server.Application/World/TournamentDungeonDomainService.cs
  - Server/src/Dfo.Server.Application/World/TournamentDungeonRuleService.cs
  - Server/src/Dfo.Server.Application/World/MirrorDungeonEntryDomainService.cs
  - Server/src/Dfo.Server.Application/World/MirrorDungeonRuleService.cs
  - Server/src/Dfo.Server.Protocol/Game/DarkElfRuins
  - Server/src/Dfo.Server.Protocol/Game/MirrorDungeonEntry
  - Server/src/Dfo.Server.Protocol/Game/SequentialDungeonInfo
  - Server/src/Dfo.Server.Protocol/Game/GuardianAltar
  - Server/src/Dfo.Server.Protocol/Game/Tournament
  - Server/src/Dfo.Server.Protocol/Game/Weakness
evidence:
  - Document/tasks/forgotten-land/README.md
  - Document/tasks/giant-dragon/README.md
  - Document/tasks/guardian-altar/README.md
  - eacd6d279731:Document/tasks/yellow-dragon-tournament/spec.md
  - Document/weakness-recovery-price-rule.md
updated: 2026-12-13
---

# 扩展特殊地下城与专题玩法

本文补充 [地下城与副本域总览](README.md) 与 [特殊副本模式](special-modes.md) 之外的独立扩展副本与专题玩法：遗忘之地、暗精灵遗迹、巨龙地下城、守护者祭坛、素喃武道大会（黄龙/青龙/黑龙）、镜像阿拉德入口、序列地下城进度查询，以及金币解除虚弱的 A21 精确计价规则。

---

## 1. 遗忘之地（Lost Land，DGN `4000`）

- **内容身份与入口**：DGN `4000`（`dungeon/Fun_test/Fun_test2.dgn`，类型 `lost land`；注意 `forgotten_land.dgn` 为「失落的神殿」，不可混接）。通过暗黑城（`Underfoot.twn` 区域 2/3，`[dungeon gate] 101` → `golden_road.wdm`）NPC 乔安（NPC `146`）打开原生选图页进入。
- **准入与次数**：
  - 最低 25 级、单人、禁止练习、难度固定 `0`、不消耗疲劳、可零疲劳进入、无放弃虚弱。
  - 基础每日 1 次，且复用疲劳账本 `ConsumedToday`（同一游戏日内每消耗 100 疲劳增加 1 次额度，疲劳返还不抹除累计消耗）；已用次数经 `UsageQuotaKey.LostLand(period)` 落库。
  - **本服次数道具规则**。当日上限为基础次数、累计疲劳整百奖励和船票次数之和。可疑之息药水 10092903 将已用次数减一，未用过时拒绝并保留药水。两种乔安船票 10147358、10093452 均将上限加一，满次数也能使用。已用与追加分别记入角色当天的 `lost-land.4000.entries`、`lost-land.4000.bonus`，随疲劳周期重置。两个计数均与异界独立。
  - `LostLandEntryItemDomainService` 校验模板、目标、等级、期限和使用条件。次数与道具同事务提交，失败一起回滚。无限次测试模式和剩余次数已达 255 时拒绝消费。使用及重放均投影当前剩余次数。参见[药水及船票实测](../../../protocol/game/client-to-server/0x0204.md#遗忘之地入场药水与船票)和[剩余次数通知](../../../protocol/game/server-to-client/NOTI-0x0227.md)。
- **拓扑与运行时（`DungeonRunMode.LostLand`）**：
  - 10×10 迷宫共 86 个占用格，起点 `(9,6)` 绑定 MAP `11200`；Boss 格 `(9,0)` 无法通过普通相邻门遍历抵达，因此由 `LostLandRuleService` 走专用探索拓扑校验（校验 85 张显式 MAP、拒绝进入无 MAP 标记格），并按 DGN 声明的 50 组 `source/dest` 传送表裁决跨区跳转（保留 `(-1,-1)` 声明但不将其视作任意传送授权）。
  - **限时探索与结算**：由 Host 配置 `LostLand:LimitSecondsOverride=1200`（20 分钟）控制本局时限，首房加载完成冻结截止时间（切房不重置），经 `NOTI-0x025C` 同步限时；到时触发 `NOTI-0x001F` 弹出原生总结界面并回城，客户端主动退出发送空体 `CMD 0x002A`。
  - **局内专属机制**：支持本服击杀热血（Fever）累计与倍率掉落（`LostLandFeverRuleService`、`LostLandDropRuleService`）、瞬移胶囊/变身药水/修理券等专用消耗品（`CMD 0x0204`，`LostLandConsumableDomainService`）。

---

## 2. 暗精灵遗迹（Dark Elf Ruins，DGN `5006–5029`）

- **准入与轮换**：
  - 适用 DGN `5006–5029`，最低 40 级、1–4 人组队、不消耗疲劳、禁止练习、需完成前置任务 `2656`、复活上限 4 次。
  - 开放副本按星期（`DayOfWeek`）轮换，星级/执照等级（`License`）决定可选副本与战斗难度，并持久化每日/每月入场次数与月度骨龙（守护者）遭遇次数（`IDarkElfRuinsDomainStore`，支持乐观 `Revision` CAS）。
- **选图同步与结算链**：
  - 选角/选图期通过 `DarkElfRuinsEntryParticipant` 与 `RuinsProjection.Selection` 推送 `NOTI-0x02F8`（星期索引）、`NOTI-0x02FB`（今日剩余次数）、`NOTI-0x02F7`（执照等级、各遗迹通关计数）与 `NOTI-0x02FA`（状态字节）。
  - 入场时全队只掷一次骨龙（怪物代码 `61379`，`[groop]`）迷宫概率（默认 `DarkElfRuinsOptions.DefaultGuardianAppearancePercent = 15%`，且要求全员未达月度骨龙上限）；动态随机物件组与房内传送点在 `DarkElfRuinsRuleService.PrepareLayout` 中按种子冻结，怪物等级锁定为队伍最高等级。
  - 击杀 Boss 房后由 `DarkElfRuinsDomainService.CompleteClearAsync` 原子冻结奖励（骨龙额外掉落按 10,000 基数权重表含空尾抽取，且必须实际击杀 `61379` 才计入），经 `NOTI-0x0073` + `NOTI-0x001F` 开结算；客户端上报玩法结果 `CMD 0x032C`（5 + count×6 字节，`count <= 8`）与领奖请求 `CMD 0x032D`，服务端返回 `NOTI-0x02F9`（21B，含骨龙标志、耗时、每日奖与通关奖）及刷新后的 `NOTI-0x02F7`。
  - 关联流程：[flow-darkelf-ruins.md](../../../protocol/patterns/flow-darkelf-ruins.md)。

---

## 3. 巨龙地下城（Giant Dragon，DGN `3200–3202` 与恢复变体 `3536–3540`）

- **两套入口与变体矩阵**：

| DGN 范围 | 开关控制 | 入口位置 | 等级 / 人数 | 成本与前置 | 结构与特性 |
|---|---|---|---|---|---|
| `3200–3202`（念气/双子/巨龙） | `GiantDragon:Enabled`（默认 `true`） | `town 18 / area 0` → `worldmap 30` | 84 级 / 1–3 人 | 仅入场扣 8 疲劳，无门票 | 固定难度 1；Boss 分别为 `69037` / `69033` / `69761`；原生计时奖励与通关增益卡 |
| `3536–3540`（国服恢复变体） | `GiantDragon:RestoredVariantsEnabled`（默认 `false`） | `town 100 / area 2` → `worldmap 98` | 80–84 级 / 1–3 人（`3540` 单人） | `3536–3539` 逐房疲劳；`3538` 耗任务物 `10002520×1`、`3539` 耗 `10002519×1`；`3540` 无票无疲劳 | 绑定恢复任务 `20720` / `20722` / `20728` / `20727`（`3538` 允许 `20728` 进行中以防死锁；`3540` 走 `QuestLinked` 定向两房） |

- **普通巨龙（`3200–3202`）计时奖励与增益卡**：
  - Boss 击杀按耗时结算未精炼的念气结晶（`10094602`）：前 100 秒保持满额 9 个，第 145 秒起每满 45 秒减 1 个，最低保底 2 个（`GiantDragonTimeRewardRules.CountFor`）；`3326` 气息走原生怪物掉落。每日任务 `8557` 在白鸣处支持用 10 个未精炼结晶兑换深渊派对通行证。
  - 通关翻牌可抽取巨龙增益卡（`110–115`），入场携带生效卡可按副本放大对应产出：`3200`（卡 `110` +50%、`111` +100%）加成未精炼结晶数量，`3201`（`112` +100%、`113` +200%）加成气息数量，`3202`（`114` +100%、`115` +200%）加成 Boss `69761` 宝珠掉率。

---

## 4. 守护者祭坛（Guardian Altar，DGN `3511–3523`）

- **与无尽/极限祭坛的隔离**：守护者祭坛（Advance Altar，DGN `3511–3523`）拥有独立领域服务（`GuardianAltarDomainService`、`GuardianAltarRuleService`、`GuardianAltarRuntimeStore`），与无尽/极限祭坛（DGN `11006` / `11007`，由 `AltarDungeonEngine` 承载）在状态、调度与协议上完全分离。
- **入口与调度**：
  - 最低 50 级，通过 A21 底栏按钮/主菜单触发 `CNRDBaseInterface::startAdvanceAltar` 发送空体 `CMD 0x0392` 进入原生大厅；开放开关由受管活动 `119` 控制，经 `NOTI-0x033F` 推送通用调度四元组 `(category=4, state=1/0, contentId=10, 0)`。
- **玩法与协议闭环**：
  - 包含 12 关三档难度与 99 轮生存模式；不耗疲劳、无放弃虚弱；每日按 06:00 日切补足 3 次免费领奖次数（仅在成功领取一轮奖励时扣次，失败或放弃不扣，额外次数保留）。
  - 完整指令覆盖：`CMD 0x0392`（打开大厅/重入）、`0x0393`（购买/升级单位·技能·塔）、`0x0394`（装备/交换槽位）、`0x0395`（能量升级）、`0x0396`（召唤友军，服务端校验 STK/槽位/能量/CD 后由客户端执行友军效果）、`0x0397`（交换/结算相关）、`0x0398`（暂停/恢复）、`0x0399`（领取一次性成就奖励）、`0x039A`（金币洗星重置，类型 1 道具洗星当前拒绝）。
  - 实时战况与结果经 `NOTI-0x035B`、`NOTI-0x035C`、`NOTI-0x035D`、`NOTI-0x0360`、`NOTI-0x0361`、`NOTI-0x0362` 推送；结果页 50 秒超时自动回城，持久进度与防重结算存表 `character_guardian_altar` 与 `guardian_altar_settlements`。
  - 关联流程：[flow-guardian-altar.md](../../../protocol/patterns/flow-guardian-altar.md)。

---

## 5. 素喃武道大会（黄龙 `120` / 青龙 `121` / 黑龙 `122`）

- **范围与准入**：`TournamentDungeonRuleService` 支持 DGN `120`（黄龙大会）、`121`（青龙大会）、`122`（黑龙大会）。单人入场、禁止深渊与练习模式、按 PVF 校验最低等级与一次性资格材料（如黄龙为 69 级 + `4726×1`，固定难度 2）；每开始一轮按 PVF 扣除 2 点疲劳（不叠加普通首房疲劳，入场需有疲劳，后续轮次扣至 0 不中断已收费赛程）。
- **四轮淘汰赛程与协议时序**：
  - 入场时从 PVF 候选池（≥15 名有效对手）均匀洗牌生成 16 强签表（NPC 对决按 `Strength` 权重抽签），冻结玩家四轮对手与非保留 Actor ID，一次推送 `NOTI-0x0183`（260B 四轮对阵与对手）和 `NOTI-0x0184`（竞技场地图）。
  - 加载完成后逐轮战斗，仅接受当前轮次合法且未死亡对手的击杀上报；角色死亡保留 10 秒复活窗口，超时按已胜轮数直接进入失败结算。
  - 四轮全部获胜或中途失败后生成 `NOTI-0x0185`（经验与奖牌数据，冠军含上下两行各 2 张牌，失败仅上行），客户端通过 `CMD 0x01CA`（奖励状态）与 `CMD 0x01CB`（每行至多选 1 张，过早/越轮/重放拒绝，背包满走邮件兜底）领奖，超时由 `TournamentRewardSweepService` 定时清扫。

---

## 6. 镜像阿拉德入口与序列地下城进度

### 6.1 镜像阿拉德入口（`CMD 0x02B6` / `NOTI-0x0278`）

- 客户端选定镜像阿拉德历史副本与次元裂缝任务后发送 8 字节 `CMD 0x02B6`（`u32 dungeonId + u32 questId`），由 `MirrorDungeonEntryDecoder` 转为带 `MirrorQuestId` 的 `SelectDungeonRequest` 并路由至 `MirrorDungeonEntryDomainService`。
- **准入与定级规则**：
  - 1–4 人组队、禁止练习与非普通模式；校验 `(dungeonId, questId)` 位于 PVF 镜像目录且任务为 `QuestGrade.Crack`（含 `CrackOfDimension` 奖励），校验每日配额 `UsageQuotaFamily.MirrorDungeon`。
  - 忽略角色历史地图难度解锁账本，直接取目标历史 DGN 声明的最高难度；全队共享怪物等级与基础等级统一按**队伍最高角色等级**冻结（`MirrorDungeonRuleService.ResolveRunLevel`）。
  - 入场后经 `NOTI-0x0278`（4B `u32 questId`）同步当前镜像任务号；结算交由 `QuestCompletionSettlementService` 统一原子的 Crack 任务分支处理。

### 6.2 序列地下城进度查询（`CMD 0x035D` / `NOTI-0x025B`）

- 客户端发送 4 字节 `CMD 0x035D`（`i32 sequenceKey`）查询多阶段顺序副本进度，当前由 `GameSequentialDungeonInfoCommandHandler` 承接圆桌骑士团（普通/公会序列）与三国志（`ThreeKingdomsProgress.SequenceKey`），返回 9 字节 `NOTI-0x025B`（`i32 sequenceKey + u8 progress + u32 clearedMask`）。

---

## 7. 虚弱恢复计价规则补充（A21 取证）

与 [疲劳、死亡、复活币、虚弱与回城](fatigue-weakness-revive.md) 配套，A21 客户端金币解除虚弱（`CMD 0x0009`，`body=0x0000`）的精确计价公式已通过客户端只读静态分析与运行期内存核实（Confirmed）：

```text
cost = basePrice[min(level, 99) - 1] * (100 - staminaPercent) / 90   （正整数除法截断小数）
```

- `staminaPercent` 为角色当前虚弱状态百分比（`0..100`；`100` 表示已恢复，费用为 `0`；`10%` 支付完整基价）。
- **1–99 级基价表（金币）**：
  - `1–19` 级：`0`；`20` 级：`5000`；`30` 级：`7100`；`40` 级：`11230`；`50` 级：`17530`；`60` 级：`26830`；`70` 级：`40030`；`80` 级：`52280`；`85` 级：`56530`；`90` 级：`59530`；`99` 级：`61780`（完整 99 项数组存证于 `Document/weakness-recovery-price-rule.md` 并落为服务端规则表）。
- **服务端事务边界**：付费请求提交时以服务端实时状态重新报价（避免打开窗口后自然恢复造成旧价错扣），在单一受保护事务内完成报价、扣金币与解除，提交后投影金币、`NOTI-0x0021{100}` 与 `CMD 0x0009` ACK；不处于虚弱返回错误码 `18`，金币不足返回 `22`，地下城内/过期会话或未支持模式返回 `4`。

---

## 8. 关联协议与代码落点

### 8.1 关联协议表

| 协议号 | 方向 | 所属专题与用途 | 协议资料 |
|---|---|---|---|
| `0x0204` / `NOTI-0x025C` | C2S / S2C | 遗忘之地专用消耗品（瞬移胶囊等）与限时倒计时通知 | [0x0204.md](../../../protocol/game/client-to-server/0x0204.md) · [NOTI-0x025C.md](../../../protocol/game/server-to-client/NOTI-0x025C.md) |
| `0x032C` / `0x032D` | C2S | 暗精灵遗迹玩法结果上报与领奖请求 | [0x032C.md](../../../protocol/game/client-to-server/0x032C.md) · [0x032D.md](../../../protocol/game/client-to-server/0x032D.md) |
| `NOTI-0x02F7`–`0x02FB` / `NOTI-0x0073` | S2C | 暗精灵遗迹执照/星期/次数/结算通知与 Boss 击杀前置 | [NOTI-0x02F7.md](../../../protocol/game/server-to-client/NOTI-0x02F7.md) · [NOTI-0x02F8.md](../../../protocol/game/server-to-client/NOTI-0x02F8.md) · [NOTI-0x02F9.md](../../../protocol/game/server-to-client/NOTI-0x02F9.md) · [NOTI-0x02FA.md](../../../protocol/game/server-to-client/NOTI-0x02FA.md) · [NOTI-0x02FB.md](../../../protocol/game/server-to-client/NOTI-0x02FB.md) · [NOTI-0x0073.md](../../../protocol/game/server-to-client/NOTI-0x0073.md) |
| `0x0392`–`0x039A` | C2S / S2C | 守护者祭坛大厅、升级、槽位、能量、召唤、暂停、成就与洗星 | [0x0392.md](../../../protocol/game/client-to-server/0x0392.md) · [0x0393.md](../../../protocol/game/client-to-server/0x0393.md) · [0x0394.md](../../../protocol/game/client-to-server/0x0394.md) · [0x0395.md](../../../protocol/game/client-to-server/0x0395.md) · [0x0396.md](../../../protocol/game/client-to-server/0x0396.md) · [0x0397.md](../../../protocol/game/client-to-server/0x0397.md) · [0x0398.md](../../../protocol/game/client-to-server/0x0398.md) · [0x0399.md](../../../protocol/game/client-to-server/0x0399.md) · [0x039A.md](../../../protocol/game/client-to-server/0x039A.md) |
| `NOTI-0x033F` / `NOTI-0x035B`–`0x035D` / `0x0360`–`0x0362` | S2C | 守护者祭坛通用调度开关（`4, 1/0, 10, 0`）与局内波次/结果同步 | [NOTI-0x033F.md](../../../protocol/game/server-to-client/NOTI-0x033F.md) · [NOTI-0x035B.md](../../../protocol/game/server-to-client/NOTI-0x035B.md) · [NOTI-0x035C.md](../../../protocol/game/server-to-client/NOTI-0x035C.md) · [NOTI-0x035D.md](../../../protocol/game/server-to-client/NOTI-0x035D.md) · [NOTI-0x0360.md](../../../protocol/game/server-to-client/NOTI-0x0360.md) · [NOTI-0x0361.md](../../../protocol/game/server-to-client/NOTI-0x0361.md) · [NOTI-0x0362.md](../../../protocol/game/server-to-client/NOTI-0x0362.md) |
| `NOTI-0x0183`–`0x0185` / `0x01CA` / `0x01CB` | S2C / C2S | 武道大会（黄/青/黑龙）四轮赛程、竞技场地图、结算与选牌领奖 | [NOTI-0x0183.md](../../../protocol/game/server-to-client/NOTI-0x0183.md) · [NOTI-0x0184.md](../../../protocol/game/server-to-client/NOTI-0x0184.md) · [NOTI-0x0185.md](../../../protocol/game/server-to-client/NOTI-0x0185.md) · [0x01CA.md](../../../protocol/game/client-to-server/0x01CA.md) · [0x01CB.md](../../../protocol/game/client-to-server/0x01CB.md) |
| `0x02B6` / `NOTI-0x0278` | C2S / S2C | 镜像阿拉德入场与次元裂缝任务号同步 | [0x02B6.md](../../../protocol/game/client-to-server/0x02B6.md) · [NOTI-0x0278.md](../../../protocol/game/server-to-client/NOTI-0x0278.md) |
| `0x035D` / `NOTI-0x025B` | C2S / S2C | 序列地下城（圆桌/三国）进度与通关掩码查询 | [0x035D.md](../../../protocol/game/client-to-server/0x035D.md) · [NOTI-0x025B.md](../../../protocol/game/server-to-client/NOTI-0x025B.md) |
| `0x0009` / `NOTI-0x0021` | C2S / S2C | 金币解除虚弱与虚弱百分比状态投影 | [0x0009.md](../../../protocol/game/client-to-server/0x0009.md) · [NOTI-0x0021.md](../../../protocol/game/server-to-client/NOTI-0x0021.md) |

### 8.2 历史证据回链

- 遗忘之地：`Document/tasks/forgotten-land/README.md`、`eacd6d279731:Document/tasks/forgotten-land/DropPolicy.md`、`Document/tasks/forgotten-land/AcceptanceOverrides.md`
- 巨龙地下城：`Document/tasks/giant-dragon/README.md`、`Document/tasks/giant-dragon/TimeAttackReward.md`
- 守护者祭坛：`Document/tasks/guardian-altar/README.md`、`eacd6d279731:Document/tasks/guardian-altar/closeout.md`
- 素喃武道大会：`eacd6d279731:Document/tasks/yellow-dragon-tournament/spec.md`、`eacd6d279731:Document/tasks/yellow-dragon-tournament/implementation-report.md`
- 虚弱计价：`Document/weakness-recovery-price-rule.md`
