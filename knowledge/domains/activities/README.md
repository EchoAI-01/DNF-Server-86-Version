---
id: domain.activities.overview
title: 活动系统总览
layer: domain
domain: activities
status: active
protocols:
  - 0x016C
  - 0x0233
  - 0x0279
  - 0x0281
  - 0x02B1
  - 0x02BE
  - 0x02CE
  - 0x02CF
  - 0x0441
  - 0x049A
  - 0x04E9
  - NOTI-0x0015
  - NOTI-0x006C
  - NOTI-0x0114
  - NOTI-0x0139
  - NOTI-0x01E8
  - NOTI-0x01E9
  - NOTI-0x01EB
  - NOTI-0x0266
  - NOTI-0x0267
  - NOTI-0x027F
  - NOTI-0x033F
  - NOTI-0x0406
  - NOTI-0x0474
  - NOTI-0x049D
code_roots:
  - Server/src/Dfo.Server.Abstractions/Events
  - Server/src/Dfo.Server.Application/Events
  - Server/src/Dfo.Server.Data/Events
  - Server/src/Dfo.Server.Persistence/Events
  - Server/src/Dfo.Server.Protocol/Game/ManagedEvents
  - Server/src/Dfo.Server.Protocol/Game/EventReward
  - Server/src/Dfo.Server.Protocol/Game/OnlineTicketRefill
  - Server/src/Dfo.Server.GmWeb/ManagedEvents
evidence:
  - Document/ManagedEvents.md
  - eacd6d279731:Document/EventsAndNotifications.md
  - eacd6d279731:Document/TownEventNpcVisibility.md
  - eacd6d279731:Document/WeeklyAttendanceEvents.md
  - Document/JoustEvents.md
  - protocol/patterns/a21-hot-time.md
  - protocol/patterns/flow-circus.md
updated: 2026-12-19
---

# 活动系统总览

本域覆盖由 GM 统一托管生命周期、按服务端查询时刻判定开放的全部运营活动框架与具体活动特性，包括活动配置与期次、城镇动态 NPC 显隐、受控内容门禁、在线刷新与客户端组帧，以及签到/在线/热时/小游戏/限时副本等玩法入口。

> 重点专项活动（赫拉斯 3×3、幸运星武器租赁、骑士团马上比武、牛头怪王国、南部溪谷、幸运角色）详规见 [重点托管活动与限时玩法专题](featured-events.md)。

## 域边界与子系统划分

当前 `Server/src/Dfo.Server.Application/Events/Features/` 中的活动，按形态划分为四类：

| 类别 | 职责边界 | 代表特性目录 |
| --- | --- | --- |
| **托管框架核心 (`ManagedEvents`)** | 声明注册、GM 配置与修订号校验、期次切换与重置、时间边界对账、`IContentGate` 受控内容门禁、统一客户端组帧与在线刷新 | `Application/Events/`、`Protocol/Game/ManagedEvents/`、`GmWeb/ManagedEvents/` |
| **签到 / 在线 / 热时与成长福利** | 每日与累计周签到、疲劳累计领奖、网吧在线点数、热时与活动 Buff、无限疲劳、爆率提升、增幅活动、幸运角色、新手/回归与成长支援、四天一挑战、赛丽亚特殊委托、凤凰武器、幻影强化铁砧 | `DailyAttendance`、`WeeklyAttendance`、`FatigueReward`、`PcRoomTimePoint`、`HotTime`、`UnlimitedFatigue`、`DropRate`、`Amplification`、`LuckyCharacterSchedule`、`GrowthSupport`、`GrowthEquipment`、`FourDayChallenge`、`SeriaCommission`、`PhoenixWeapon`、`PhantomAnvil`、`RecommendedClear`、`HotDeal` |
| **活动小游戏与交互玩法** | 城镇/窗口原生交互小游戏、养成小屋、农场、赛丽亚房间装饰、骑士马战等 | `Bingo`、`DiceBoard`、`Fishing`、`Farm`、`Joust`、`CardGame`、`Mahjong`、`SlotMachine`、`GuessNumber`、`PairPuzzle`、`LuckyPick`、`LuckyBalloon`、`HugePumpkin`、`Beanstalk`、`AdventurerTraining`、`SeriaDecoration`、`JewelryBattle`、`Snorkeling` |
| **定时活动副本与城镇入口 (`*Entrance`)** | 随活动启停开放的副本、任务与活动城镇门禁，复用主干副本/任务/城镇机制 | `SouthernDaleEntrance`、`HerasEntrance`、`SaoTowerEntrance`、`BossTowerEntrance`、`DailyBossTower`、`EpicRoadEntrance`、`RoundTableEntrance`、`TauKingdomEntrance`、`ThreeKingdomsEntrance`、`TreasureCityEntrance`、`MoroLaboratoryEntrance`、`BattleshipGraciaEntrance`、`GothicPartyEntrance`、`HalloweenTrainEntrance`、`GuardianAltarEntrance`、`CaptureAntonie`、`FriendshipHell`、`KronosEntrance`、`YundyRunEntrance`、`TerraRaceEntrance` |

**域外边界**：角色在交易/副本/决斗中的运行态占用归角色活动准入（`CurrentCharacterFacts`）；在线门票补给框架（`Protocol/Game/OnlineTicketRefill`）以 `ISessionEntryParticipant` 槽位 `TicketRefill` 独立运行；所有活动均不提供聊天文字指令（`!` 开头按普通聊天发送），仅走客户端原生入口。

## 现行核心机制与数据流

普通活动按账号记录通关时，在各自的资格判断后调用 `IEventPersistence.TryRecordConsumedRunAsync`。活动、期次、账号和局 ID 共同判重，记录与本次进度及奖励在同一事务内提交或回滚。每日签到当天已领奖后仍需记录合格的新局，防止次日重放计数。每日副本入场由 `SqliteDailyDungeonEntryLedger` 在一条 SQL 内判断上限并写入，单独保留。

### 1. 声明驱动与主干隔离
- **单一声明源**：每个活动在 `Application/Events/Features/<活动>/` 实现 `IManagedEventDeclaration`，声明唯一数字 `EventId`、稳定 `TypeKey`、初始配置、`Calendar`（日历行）、`ScheduledTargets`（定时行顺序）、`TownNpcs`（动态 NPC 点位）、`ControlledContent`（受控副本/任务/城镇 ID）与 `Deployment`（部署开关 `<分节>:Enable<表层>`）。
- **编译与测试期隔离**：`ManagedEventTrunkIsolationArchitectureTests` 强制主干代码不得引用具体活动；`IManagedEventDeclaration` 仅允许位于 `Application/Events/Features/`；每个目录必须有 `<活动>Registration.cs` 并暴露 `Add<活动>(this IServiceCollection ...)`；修改声明后须同步生成 `Web/gm-admin/src/events/managed-event-types.json`（由 `ManagedEventTypeManifestTests` 守护）。
- **四类扩展点**：活动仅通过**纯声明**、**事件吸收（观察型）**（如 `DungeonClearSettled` → `ManagedEventClearProgressSubscriber<TEvent>` 独立事务幂等记进度）、**登记贡献型**（通关奖励、世界掉落、玩法收益、疲劳豁免/消耗等）与**登记认领型**（NPC 商店、堆叠使用、堆叠动作 `0x0204`、活动城镇、活动任务、副本入场路由、回放状态、装备强化等）接入主干。

### 2. 配置、期次与时间边界对账
- **GM 配置事务**：`ManagedEventConfigurationDomainService` 在写事务内校验修订号、成对有效期（`[开始, 结束)` 半开区间）与展示字段长度，持久化至 `event_configuration`（含修订号、通用配置、专属参数 JSON 与内部状态），并提交领域事件 `ManagedEventConfigurationChanged`。
- **新期次与重置**：支持新建期次生成新期次键并清除冻结状态；需要清理旧进度的活动通过 `IManagedEventSeasonReset` 在换期事务内清理自有表记录。
- **时间边界对账**：`managed-event.reconciliation` 按活动在写事务内对账开放状态并维护 `event_activation_state` 水位，跨越边界时发布 `ManagedEventActivationChanged`；启动恢复在开放端口监听前完成，停机跨过整期不补发历史启停。实际玩法开放始终以查询时刻 `IEventPeriodRuleService` 与声明可用性判定，不依赖通知水位。

### 3. 通知投影与客户端组帧
- **只读投影边界**：`managed-event.refresh`（配置变更）、`managed-event.activation-refresh`（激活变更）与 `managed-event.progress-refresh`（角色进度变更 `ManagedEventProgressChanged`）均为仅当前实例投递的订阅者，向精确在线会话投影 `EventsChanged`（携带 `EventRefreshReason`：`ConfigurationChanged` / `ActivationChanged` / `EventSignal`）。
- **七类组帧时机与锚点**：活动协议切片通过 `IManagedEventClientParticipant` 在固定锚点输出帧（禁止写状态、开事务或直接发包）：
  1. **选角入场**：`EntryBeforeSkills`、`EntryAfterInformation`、`EntryAfterSchedules`、`EntryFatigueAcceleration`（受发布前事务栅栏保护）
  2. **选角发布后**：`PublishedAfterTown`
  3. **在线刷新**：`RefreshAfterInformation`、`RefreshAfterSchedules`、`RefreshTail`
  4. **回城**：`AfterTownReturn`
  5. **随身库存变动**：`AfterCarriedItemsChanged`（邮件附件入包后）
  6. **疲劳投影**：`AfterFatigue`
  7. **城镇切区**：`AfterTownAreaArrival`
- **城镇活动 NPC 显隐**：同一个点位只允许单一来源（PVF 静态点位 + 原生条件，或 `NOTI 0x027F` 动态点位）。动态点位开放时按“先撤下再显示”、关闭时“只撤下”保证幂等；首次保存 GM 配置前不接管原有显示的点位声明 `TownNpcsAwaitConfiguration`；多活动共用 NPC 使用 `TownNpcsOpenWith`。

### 普通 NPC 增幅活动

`npc-amplification`（本服编号 61038）默认关闭。GM 设置起止时间、成功率加成 `successBonusPoints`（百分点）和失败保护概率 `failureProtectionPercent`（%），两项均需填写 0 至 100 的整数。活动日历随配置显示两项数值。[结算与保护券顺序](../inventory/equipment-and-disjoint.md#3-强化增幅与保护券0x0050)由装备规则维护。

[增幅活动投影](../../../Server/src/Dfo.Server.Protocol/Game/Amplification/AmplificationRegistration.cs)在选角、入图和本人回城时补发有效图标。配置变更或时间边界对账触发在线添加或移除，换角色和重新连接时重新读取。图标可能延迟一个调度周期，权益按结算时刻生效。「幸运增幅」图标需配套 [PVF 与 dstr.dat](../../../Document/tasks/amplification-event-138/user-test.md#专属图标)。显示与验收边界见 [NOTI 0x01E8](../../../protocol/game/server-to-client/NOTI-0x01E8.md#增幅活动-138)。

## 关联协议表

以下列出活动框架核心协议及代表性活动入口（各小游戏专属协议页归于对应特性子主题）：

| 协议号 | 方向 | 名称 / 用途 | 协议页 |
| --- | --- | --- | --- |
| `NOTI 0x006C` | S2C | `EVENT_INFO`：活动日历行、详细说明、标记行与开关状态 | [NOTI-0x006C](../../../protocol/game/server-to-client/NOTI-0x006C.md) |
| `NOTI 0x033F` | S2C | 定时副本、定时任务与活动调度状态行（关闭时亦下发关闭态） | [NOTI-0x033F](../../../protocol/game/server-to-client/NOTI-0x033F.md) |
| `NOTI 0x027F` | S2C | `EVENT_NPC_DYNAMIC_DISPLAY`：城镇活动 NPC 动态摆放与撤下 | [NOTI-0x027F](../../../protocol/game/server-to-client/NOTI-0x027F.md) |
| `NOTI 0x0015` | S2C | 可接任务列表刷新（活动启停同步活动任务可见性） | [NOTI-0x0015](../../../protocol/game/server-to-client/NOTI-0x0015.md) |
| `NOTI 0x049D` | S2C | 综合活动数据同步（每日签到、浮潜等共用承载） | [NOTI-0x049D](../../../protocol/game/server-to-client/NOTI-0x049D.md) |
| `NOTI 0x0406` / `0x01EB` | S2C | 幸运角色名单 / 疲劳加速与燃烧状态 | [NOTI-0x0406](../../../protocol/game/server-to-client/NOTI-0x0406.md) · [NOTI-0x01EB](../../../protocol/game/server-to-client/NOTI-0x01EB.md) |
| `0x0233` | C2S | 幸运角色疲劳燃烧勾选开关（A21 客户端 86 级角色跳过显示） | [0x0233](../../../protocol/game/client-to-server/0x0233.md) |
| `0x04E9` / `0x0441` | C2S | 每日签到 / 累计周签到领奖 | [0x04E9](../../../protocol/game/client-to-server/0x04E9.md) · [0x0441](../../../protocol/game/client-to-server/0x0441.md) |
| `0x0281` / `0x0279` | C2S | 消耗疲劳累计领奖 / 网吧在线点数领奖 | [0x0281](../../../protocol/game/client-to-server/0x0281.md) · [0x0279](../../../protocol/game/client-to-server/0x0279.md) |
| `0x02CE` / `0x02CF` | C2S | 四天一挑战选择 / 领奖 | [0x02CE](../../../protocol/game/client-to-server/0x02CE.md) · [0x02CF](../../../protocol/game/client-to-server/0x02CF.md) |
| `0x016C` / `NOTI 0x0139`, `0x0114` | C2S / S2C | 赛丽亚特殊委托检查 / 状态与欢迎通知 | [0x016C](../../../protocol/game/client-to-server/0x016C.md) · [NOTI-0x0139](../../../protocol/game/server-to-client/NOTI-0x0139.md) · [NOTI-0x0114](../../../protocol/game/server-to-client/NOTI-0x0114.md) |
| `0x02B1` | C2S | 通用活动领奖入口（当前承载幻影强化铁砧武器/每日领取） | [0x02B1](../../../protocol/game/client-to-server/0x02B1.md) |
| `0x049A` / `NOTI 0x0474` | C2S / S2C | 活动限时特卖购买 / 登录浮动条公告 | [0x049A](../../../protocol/game/client-to-server/0x049A.md) · [NOTI-0x0474](../../../protocol/game/server-to-client/NOTI-0x0474.md) |
| `NOTI 0x0266` / `0x0267` | S2C | 副本捕获目标任务开始 / 进度与结算（抓住安图妮） | [NOTI-0x0266](../../../protocol/game/server-to-client/NOTI-0x0266.md) · [NOTI-0x0267](../../../protocol/game/server-to-client/NOTI-0x0267.md) |
| `0x02BE` | C2S | 农场活动操作 | [0x02BE](../../../protocol/game/client-to-server/0x02BE.md) |

## 服务端代码入口

- **框架核心**：
  - 契约：`Server/src/Dfo.Server.Abstractions/Events/`（含 `Features/` 下 31 个特性契约子目录）
  - 领域与注册：`Server/src/Dfo.Server.Application/Events/`（含 `Features/` 下各托管活动特性目录）
  - 数据模型：`Server/src/Dfo.Server.Data/Events/`
  - 持久化：`Server/src/Dfo.Server.Persistence/Events/`（`event_configuration`、`event_activation_state` 及各特性表）
- **协议投影与公共切片**：
  - `Server/src/Dfo.Server.Protocol/Game/ManagedEvents/`：`ManagedEventMessages.cs`、`ManagedEventClientParticipant.cs`、`ManagedEventClientProjection.cs`、`EventsChangedHandler.cs`、`ManagedEventPublishedEntryParticipant.cs`、`ManagedEventReplayFrames.cs`、`ManagedEventsRegistration.cs`
  - `Server/src/Dfo.Server.Protocol/Game/EventReward/EventRewardRegistration.cs`
  - `Server/src/Dfo.Server.Protocol/Game/OnlineTicketRefill/`：`OnlineTicketRefillEntryParticipant.cs`、`TicketRefillInventoryProjection.cs`
  - 各玩法独立切片：`Server/src/Dfo.Server.Protocol/Game/<玩法>/`（如 `WeeklyAttendance/`、`DailyAttendance/`、`FatigueReward/`、`HotDeal/`、`HotTime/`、`PcRoomTimePoint/`、`FourDayChallenge/`、`SeriaCommission/`、`Joust/`、`Bingo/`、`DiceBoard/` 等）
- **GM 管理端点**：
  - `Server/src/Dfo.Server.GmWeb/ManagedEvents/GmEventsEndpoints.cs`
  - 玩法专属端点：`Server/src/Dfo.Server.GmWeb/ManagedEvents/Features/Joust/GmJoustEndpoints.cs`、`WeeklyAttendance/GmWeeklyAttendanceEndpoints.cs`

## 已知边界与待拆分子主题清单

- **65 项活动派发实机验收**：`#547` 批次 65 个活动 Issue 已完成代码首版与隔离演练说明，其中四天一挑战（`#543`）已关闭，其余 64 项待逐项实机验收定案。
- **1123 托管活动重构预验遗留项**：
  - 骑士马战投注页余额滞后（需重开窗口更新）、决赛阶段未下发赛果动画；
  - 冒险家养成小屋取消命名后，同会话重入因旧 dev PVF 0 岁心情档缺失不再弹取名框；
  - 适正通关 29530 配置在隔离种子库（schema 103）缺 `event_recommended_clear_runs` 表导致 500，切换现用部署库前须复核表结构与旧每日挑战待投递事件；
  - 通用进门浮动字幕显示异常（`#652`）、超堆叠旧道具整理断线（`#651`）。
- **回归基线保护**：`ManagedEventBaselineTests` 守护五份线上字节与 GM 行为录制；任何改变关闭态定时行或公共帧序的改动须显式重录并审阅 diff。
- **建议拆分的子主题页**：
  1. `managed-events-framework.md`（声明能力、扩展点表、对账与组帧锚点细则）
  2. `attendance-online-hottime.md`（日签/周签、疲劳领奖、网吧点数、热时、幸运角色与成长支援）
  3. `event-minigames.md`（宾果、大富翁、钓鱼、农场、马战、卡牌、麻将、老虎机、养成小屋等）
  4. `event-dungeons-and-npcs.md`（定时副本入口、`0x027F` 动态 NPC 与活动城镇准入）

## 历史证据回链

- **仓库内文档**：
  - 框架与规范：`Document/ManagedEvents.md`、`eacd6d279731:Document/EventsAndNotifications.md`、`eacd6d279731:Document/TownEventNpcVisibility.md`、`eacd6d279731:Document/ManagedEventsArchitectureBaseline.md`、`eacd6d279731:Document/ManagedEventsRefactoringPlan.md`
  - 专项活动与流程：`eacd6d279731:Document/WeeklyAttendanceEvents.md`、`Document/JoustEvents.md`、[a21-hot-time.md](../../../protocol/patterns/a21-hot-time.md)、[flow-circus.md](../../../protocol/patterns/flow-circus.md)
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-activity-dispatch-20261203.md`（`#547` 65 项活动派发总账）
  - `E:/Project/DNF/Document/managed-events-refactor-1123/实机验收流程.md`（1123 托管活动重构高风险预验记录）
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/掉落活动实现方案-231.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/TauKingdom-Event69-75-Investigation-20261015.md`
