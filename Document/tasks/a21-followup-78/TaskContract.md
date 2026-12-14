# #78 普通征伐进度与觉醒安徒恩专用奖励

## 范围与交付

核对 [Issue 正文与协议补充](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/78#issuecomment-7240508471)，基线为开始核对时的远端 `main` `d51f0f5b367f137ff3db275be73098bd74918fa8`。核对普通频道的征伐进度、觉醒专用奖励，以及两者的入场、次数和归属边界。能从现行资源、A21 或同地区发布规则确定的内容直接记录，接线须有足够证据支撑端到端行为。实机由用户另行安排。本轮在独立任务分支做取证、自动检查和本地提交。

## 证据与当前行为

| 来源 | 可复核结论 |
| --- | --- |
| ContentStatic，ClientStore dev `content:0.3.3-dev.1`，PVF SHA-256 `A97132DDA0970B3E0CE7C3DE8052ACF0BE2664F52E26C819B1D8CB6D427CFCD2` | `town/town.lst` 的 20 号对应 `BattleShip_Normal.twn`，area 2 的 `[dungeon gate]` 是 28，最低 85 级。19 号是攻坚城镇。 |
| 同一 PVF 的 `etc/sequential_dungeon_info.etc`、`dungeon/dungeon.lst` | 普通 key **28** 的顺序是 **225 → 226 → 228 → 229 → 231**。227、233 同属普通资源，未列在这条序列。觉醒 key **41** 的顺序是 **243 → 244 → 245 → 246 → 247**，并且声明了 `[show individual process]`。剧情图 234–238 与攻坚图 210–216、218–224 分别有各自的资源目录。key 26 只有怪物表和掉落类型，105/106/108/109 对应 CHN 活动路径。 |
| 同一 PVF 的觉醒 `.dgn`、任务表与 `.stk` | 243–247 均声明 `[required item] 3341 5 1` 与开局疲劳 8。物品 3341 是魔刹石。觉醒解锁任务 2682 要求先完成 2531。觉醒每日任务 2683 与普通每日任务 12831、12832 各有自己的目标和发奖记录，任务的每日类型只证明任务周期。序列 41 将 247 同时列为例外入场、总是可见和可发专用奖励，三项标记的运行关系需实机核查。奖励配置四组依次为 `915/10157831/0`、`10/10157832/1`、`5/10157833/2`、`70/10157834/1`。对应 `[upgradable legacy]` 的魔能石、灵魂碎片、源助力装备和史诗池。 |
| ClientStatic / WireCaptured | [CMD 0x035D](../../../protocol/game/client-to-server/0x035D.md) 和 [NOTI 0x025B](../../../protocol/game/server-to-client/NOTI-0x025B.md#a21-静态复核与主线投影) 共用客户端序列缓存。现存 A21 线证覆盖选角的 9 字节 0x025B。[NOTI 0x0319](../../../protocol/game/server-to-client/NOTI-0x0319.md) 原生接收按成员标识分发觉醒奖励行。 |
| 日服同期公告 | 普通模式支持 1–4 人及顺序推进。觉醒由苍穹贵族号选图右下切换，日服发布规则给出任务前置、单次 5 魔刹石、五图顺序、精英与领主掉落每日一次、每日 06:00 重置、247 最终奖励每日一次。公告明确以入场日处理跨 06:00 的觉醒黑色火山最终奖励。普通上线公告对 233 的描述与现行序列 28 条目存在范围差异，须按 A21 实际入口确认。 [普通上线公告](https://arad.nexon.co.jp/news/update_view.aspx?no=5909) · [觉醒上线公告](https://arad.nexon.co.jp/news/notice_view.aspx?no=7779) |
| S4A21Reference / 70Reference | 对照 `1870c8586` 与本机参照头 `5ea893b6` 的 `DungeonEntryHandler`、`AntonNormalConquestNotificationSender`、`AntonAwakeningRewardCoordinator`，取得权限、序列快照和觉醒奖励的候选发送关系。2013-07-04 台服 70 PVF（版本 48984）文件索引无 `etc/sequential_dungeon_info.etc` 或 `dungeon/anton` 路径，本轮业务规则由 86 日服证据与现行 PVF 支撑。 |

地区和年代校验采用列表归属及公告日期。PVF 另有团队神经细胞日常任务 `anton_limit_01.qst`、`dungeon/Event/chn_*` 和 `event/raidbuffevent.evt` 等资源。2019 年日服将多种模式整合为「アントン討伐戦」，其六图、全队最低进度与终奖规则属于更晚的版本。 [2019 整合公告](https://arad.nexon.co.jp/update/season7_act2/2_1/)

**CurrentImplementation。** 基线已含攻坚合并提交 `cada01a0e`（#386），本分支已落地普通征伐（序列 `28`：`225→226→228→229→231`）与觉醒安徒恩（序列 `41`：`243→244→245→246→247`）服务端实现，复用统一 [PVF 拆解](../../../Server/src/Dfo.Server.Infrastructure/Content/PvfDungeonDefinitionSource.cs#L310)、[准入及扣费](../../../Server/src/Dfo.Server.Application/World/DungeonAdmissionDomainService.cs)与[物品交付](../../../Server/src/Dfo.Server.Application/Inventory/ItemDeliveryDomainService.cs)：
- **内容源与规则**：[`PvfAntonConquestContentSource`](../../../Server/src/Dfo.Server.Infrastructure/Content/PvfAntonConquestContentSource.cs) 读取 `etc/sequential_dungeon_info.etc`、`[anton dungeon]` / `[designate dungeon difficulty]` 与 `[upgradable legacy]` 奖池 `10157831–10157834`；[`AntonConquestRules`](../../../Server/src/Dfo.Server.Application/World/AntonConquestRules.cs) 与 [`AntonConquestRuleService`](../../../Server/src/Dfo.Server.Application/World/AntonConquestRuleService.cs) 负责解锁任务 `2682`、前置顺序、权限与 `routeMask` 计算及两阶段加权抽奖。`worldmap/AntonNormal.wdm` 已确证 `227`/`233` 仅在剧情任务 `2498`/`2527` 进行中可见，归普通副本路由。
- **领域、持久与每日限制**：[`AntonConquestDomainService`](../../../Server/src/Dfo.Server.Application/World/AntonConquestDomainService.cs) 通过 `DungeonRunKind.AntonConquest` 路由入场（1–4 人、固定难度 2、85 级、开局 8 疲劳、觉醒前置 `2682` 与 5 魔刹石、全队顺序准入检查），冻结入场游戏日 `EntryDay`（跨 `06:00` 归入场日）；Boss 清场经 `IDungeonBossClearHook` 记录当日阶段通关；`[monster index check]` 精英与领主将独立掉落延迟至击杀事务按角色每日首次生成并记账；觉醒 `247` 免费翻牌揭晓后按入场日每角色每日发奖一次（`InventoryThenMail` 满包转邮件）。所有配额经 `UsageQuotaFamily.AntonConquest` 复用 `character_daily_counters`，未升级数据库 Schema。
- **协议与投影**：`SequentialDungeonInfoSlice` 处理 `CMD 0x035D(28/41)`，进度非空时先发 `NOTI 0x0005` 再发 `NOTI 0x025B`（觉醒 `routeMask` 低五位依次对应 `243–247`，与 A21 `VA 0x00A97900` 一致）；`UsageQuotaProjection` 与 `SelectedSessionRefreshTopic.AntonConquest` 在通关及在线跨 `06:00` 时同步；`GameCardCommandHandler` 在觉醒 `247` 免费翻牌揭晓后先发 `NOTI 0x0319`（仅列合格成员）再发 `NOTI 0x00FF(0)` 与背包增量。

## A21 实机验收与自动验证

- **A21 单人实机已验收（ClientVerified，2026-12-13）**：使用 Lv86 角色在苍穹贵族号 `20:2` 实机验证普通序列 `28`（`225→226→228→229→231`）顺序通关与记账；未完成 `2682` 时客户端原生锁灰觉醒切换按钮，于 NPC 奈恩交付 `2682`（100 金色小晶块）后立即解锁；觉醒序列 `41`（`243→244→245→246→247`）逐图扣 5 魔刹石推进、`247` 首通发放觉醒奖励且同日重通不重复发放、重登保留进度；并依据 A21 实机与 `VA 0x00A97900` 反汇编确认觉醒 `routeMask` 须覆盖 `bit 0..4`（`0x1F`），复测确认 `247 暴走：黑色火山` 正常显示「完成 ✓」徽章。多人组队混合进度／跨 `06:00`／满包转邮件由自动化集成测试覆盖。
- **自动验证**：真实 dev PVF + 隔离 SQLite 端到端集成测试（`AntonConquestTests` 5/5）、纯规则单测（`AntonConquestRulesTests` 6/6）、协议编码／配额投影单测（`AntonConquestProtocolTests` 3/3）、全量 `Category=Unit` 与架构守护均通过。
