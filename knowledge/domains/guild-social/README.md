---
id: domain.guild-social.overview
title: 公会、结婚婚房与社交
layer: domain
domain: guild-social
status: active
protocols:
  - 0x0011
  - 0x0043
  - 0x0044
  - 0x0076
  - 0x0077
  - 0x0078
  - 0x007E
  - 0x008C
  - 0x0097
  - 0x0098
  - 0x0099
  - 0x009A
  - 0x009B
  - 0x009C
  - 0x00B3
  - 0x00E0
  - 0x00F7
  - 0x00F8
  - 0x00F9
  - 0x0105
  - 0x0106
  - 0x0122
  - 0x0123
  - 0x012F
  - 0x0153
  - 0x0154
  - 0x0155
  - 0x0156
  - 0x015A
  - 0x015C
  - 0x015D
  - 0x015E
  - 0x015F
  - 0x0160
  - 0x016D
  - 0x0170
  - 0x01A3
  - 0x01A5
  - 0x01A6
  - 0x01A9
  - 0x01B3
  - 0x02A3
  - 0x02E2
  - 0x02E3
  - 0x02E4
  - 0x02E7
  - 0x02E8
  - 0x02E9
  - 0x02EA
  - 0x02EB
  - 0x02EC
  - 0x02F1
  - 0x02F2
  - 0x02F3
  - 0x02F4
  - 0x02F5
  - 0x02F6
  - 0x02F7
  - 0x02F8
  - 0x02F9
  - 0x02FA
  - 0x02FB
  - 0x02FC
  - 0x02FD
  - 0x02FE
  - 0x02FF
  - 0x0300
  - 0x0301
  - 0x0302
  - 0x0303
  - 0x0312
  - 0x0323
  - 0x0328
  - 0x0329
  - 0x033B
  - 0x033D
  - 0x0358
  - 0x04EC
  - 0x04ED
  - 0x04EE
  - 0x04EF
  - 0x04F0
  - NOTI-0x000C
  - NOTI-0x003D
  - NOTI-0x0040
  - NOTI-0x0041
  - NOTI-0x0046
  - NOTI-0x0047
  - NOTI-0x0056
  - NOTI-0x0076
  - NOTI-0x007F
  - NOTI-0x008C
  - NOTI-0x008D
  - NOTI-0x0093
  - NOTI-0x0094
  - NOTI-0x0095
  - NOTI-0x0097
  - NOTI-0x00BF
  - NOTI-0x00DA
  - NOTI-0x00ED
  - NOTI-0x0111
  - NOTI-0x0112
  - NOTI-0x0134
  - NOTI-0x016A
  - NOTI-0x016E
  - NOTI-0x016F
  - NOTI-0x0173
  - NOTI-0x0174
  - NOTI-0x0175
  - NOTI-0x01F7
  - NOTI-0x025F
  - NOTI-0x02AE
  - NOTI-0x02C3
  - NOTI-0x02C4
  - NOTI-0x02C5
  - NOTI-0x02E5
  - NOTI-0x02E6
  - NOTI-0x04BC
code_roots:
  - Server/src/Dfo.Server.Abstractions/Guilds
  - Server/src/Dfo.Server.Abstractions/Chat
  - Server/src/Dfo.Server.Abstractions/Relations
  - Server/src/Dfo.Server.Abstractions/ServerBroadcast
  - Server/src/Dfo.Server.Abstractions/Marriage
  - Server/src/Dfo.Server.Application/Guilds
  - Server/src/Dfo.Server.Application/Chat
  - Server/src/Dfo.Server.Application/Relations
  - Server/src/Dfo.Server.Application/ServerBroadcast
  - Server/src/Dfo.Server.Application/Marriage
  - Server/src/Dfo.Server.Persistence/Guilds
  - Server/src/Dfo.Server.Persistence/Relations
  - Server/src/Dfo.Server.Persistence/Marriage
  - Server/src/Dfo.Server.Protocol/Game/SendChat
  - Server/src/Dfo.Server.Protocol/Game/OneToOneChat
  - Server/src/Dfo.Server.Protocol/Game/SaveQuickChat
  - Server/src/Dfo.Server.Protocol/Game/ServerBroadcast
  - Server/src/Dfo.Server.Protocol/Game/UnitedFriend
  - Server/src/Dfo.Server.Protocol/Game/Blacklist
  - Server/src/Dfo.Server.Protocol/Game/GuildCreation
  - Server/src/Dfo.Server.Protocol/Game/GuildInfo
  - Server/src/Dfo.Server.Protocol/Game/GuildManagement
  - Server/src/Dfo.Server.Protocol/Game/GuildRoster
  - Server/src/Dfo.Server.Protocol/Game/GuildApplications
  - Server/src/Dfo.Server.Protocol/Game/GuildInvitations
  - Server/src/Dfo.Server.Protocol/Game/GuildAttendance
  - Server/src/Dfo.Server.Protocol/Game/GuildDonation
  - Server/src/Dfo.Server.Protocol/Game/GuildContents
  - Server/src/Dfo.Server.Protocol/Game/GuildWarehouse
  - Server/src/Dfo.Server.Protocol/Game/GuildDungeon
  - Server/src/Dfo.Server.Protocol/Game/GuildAlliances
  - Server/src/Dfo.Server.Protocol/Game/GuildGifts
  - Server/src/Dfo.Server.Protocol/Game/GuildRedPackets
  - Server/src/Dfo.Server.Protocol/Game/GuildVolunteers
evidence:
  - E:/Project/DNF/Document/WorkspaceArchive-20261020-next-round/untracked/Document/Opus-WeddingInvestigation-Report-20261016.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会系统设计方案-20261124.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会系统设计评审与重构方案-20261128.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会领域服务设计-20261124.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/全区广播接入方案-20261114.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/聊天通信与服务器广播-A21方案-20261111.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/好友系统可行性方案-20261112.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/组队与社交功能盘点-20261107.md
  - eacd6d279731:Document/tasks/guild-refactor/result.md
  - eacd6d279731:Document/tasks/guild-service-boundaries/result.md
  - eacd6d279731:Document/tasks/guild-system/multi-spec-map.md
  - eacd6d279731:Document/tasks/server-broadcast/implementation.md
  - Document/tasks/pvp-duel/PK系统总览.md
  - protocol/patterns/flow-marriage-proposal.md
updated: 2026-12-19
---

# 公会、结婚婚房与社交

本域是 86JP 服务端社交系统的常青总览，统一收口**公会系统**、**聊天与全区广播**、**好友 / 黑名单 / 最近伙伴关系**以及**结婚与婚房**四大子域的业务规则、事务不变量与协议映射。

---

## 1. 边界与职责

- **负责**：
  - **公会（`Guilds`）**：角色级会籍与治理、职级与权限解析、签到/捐献/日与月度贡献、GM 资金账户、公会商品与权益、公会基地与仓库托管、公会地下城进度、盟会、同盟礼物、公会红包、志愿兵及勋章合成。
  - **聊天与广播（`Chat` / `ServerBroadcast`）**：全频道聊天路由（区域/队伍/私聊/公会/喇叭/物品链接）、1:1 独立会话窗口、快捷聊天持久化、GM 全服/频道公告以及系统事件全区自动播报。
  - **角色关系（`Relations`）**：单向好友、黑名单屏蔽查询、副本通关自动记录的最近组队伙伴，以及跨频道在线查询。
  - **婚姻与婚房（`Marriage`）**：求婚、婚前任务、婚礼预约与结算、离婚、婚房私有实例、个人心意点、共享婚戒、爱情树、爱情成长胶囊、爱之摩伽陀准入及配偶传送（完整规格见专题 [marriage-and-housing.md](marriage-and-housing.md)）。
- **不负责（相邻域边界）**：
  - **组队与 P2P 协调**：队伍生命周期、自动匹配与进图 P2P 房主协调归 [party-p2p](../party-p2p/README.md)；本域仅提供公会会友组队传送、黑名单拦截查询与夫妻副本准入检查。
  - **PVP / 决斗场**：决斗频道（环境 8/13/24）、自由房间、综合匹配、斗兽场、总力战、决斗任务与城镇 PK（`StreetAssault`）拥有独立的状态机、匹配与战绩表（`Server/src/Dfo.Server.Application/Pvp/`、`Persistence/Pvp/`、`Protocol/Game/Pvp*`、`StreetAssault`）。本域与 PVP 的交界仅限：**① 黑名单拦截决斗/城镇 PK 邀请**；**② 决斗场屏蔽婚房装饰与婚戒属性加成（返回零加成）**；**③ 城镇 PK（`StreetAssault`）走独立交互流程且不计入决斗场战绩**。
  - **邮件与通用背包**：婚礼奖励/退款、爱情树奖励、公会月度贡献/礼物发放均委托 [mail](../mail/README.md) 与 [inventory](../inventory/README.md) 通用能力落账。

---

## 2. 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| [marriage-and-housing.md](marriage-and-housing.md) | `active` | 结婚、婚礼预约、离婚、婚房私有实例、心意点、婚戒、爱情树、成长胶囊、爱之摩伽陀与配偶传送完整规格 |

---

## 3. 公会系统

公会系统已按 `guild-refactor` 与 `guild-service-boundaries` 完成领域重构并合入主线（schema 延伸至 v48），按业务所有者拆分为独立领域服务：

### 3.1 会籍、治理与核心不变量

- **唯一会籍与不可复用会籍 ID**：以 `guild_members` 的角色级关系为唯一事实源（每角色至多所属一个公会；每会由条件唯一索引与创建/转让/解散入口共同保证恰有一名会长）。自 schema v40 起，每次入会分配**不可复用的会籍标识**，保证退会再入原会时，个人贡献榜、月度累计、领奖资格与普通/公会副本收益归属不会与历史会籍串账；全会历史流水则保留。
- **名称操作会话互斥**：`GuildNameOperationSessionDomainService` 保证同一选角会话中「建会草稿」与「已核准改名」互斥；换角、取消、重新验名失败或迟到回调自动失效。
- **创建与软删保护**：创建费取自 PVF `etc/(r)guild.etc [guild create cost]`（300,000 金币），扣金、写 `guilds` 与会长 `guild_members`、清待处理申请在同一 SQLite 事务内原子提交。角色软删前必须先退会（唯一会长需先转让或解散）；非成员待处理申请随删角清理。
- **职级与权限单一口径**：`GuildRankRuleService` 统一解析职级默认值与自定义覆盖值（`guild_rank_settings`），供治理写校验与界面能力掩码共用。资料变更（改名、会标、公告、宣传）经 `GuildProfileProjection` 同步刷新本会与盟会面板及可见角色外观。

### 3.2 成长、GM 账户、设施与扩展玩法

- **统一 GM 账户（`SqliteGuildPointAccount`）**：公会入账上限、可用 GM 余额与历史已花费统一由单一账户维护。金币捐赠（`0x015A`）在同一事务内扣个人随身金币、入账公会 GM 并记录个人贡献流水（`guild_gold_donations`）。
- **签到与日/月度贡献**：`GuildAttendanceEntryParticipant` 用同一时刻依次记录签到名单与月度签到贡献，分别按[公会账期](#公会账期)判定是否已记。`GuildContributionEntryParticipant` 另行结算日常贡献币（普通奖励失败仅回滚该笔奖励）。普通疲劳副本在通关成立时冻结参与者会籍，月度与会友组队收益在个人结算时复核。
- **公会商品与权益（`GuildContentPurchaseDomainService` / `GuildBenefitDomainService`）**：先校验商品与职权，再验证可激活或扩容，成功后同事务扣 GM 并落库；权益到期清理、组队传送次数（`0x01B3`）与角色属性加成统一收口至权益服务。
- **基地实例与仓库显式托管**：`GuildHallAccessDomainService` 对城镇基地、仓库、商店、合成核验同一基地实例。公会仓库通过显式托管端口 `IGuildWarehouseCustodySession` 绑定原物品事务（`SqliteGuildWarehouseStore`），保证存入（`0x00F7`）、提取（`0x00F8`）、移位（`0x00F9`）与操作审计（`guild_warehouse_history`）原子一致。
- **公会地下城**：选图离城前记录各队员的精确会话、门区实例与会籍，正式进图复核（取消、重选、换角、退会再入均不可复用旧凭证）。支持净化率与解锁进度（`guild_dungeon_progress`）、反复通关礼盒（`guild_dungeon_repeat_bonus`）、地下城延长券（`guild_dungeon_extensions`）、莱茵勋章商店轮换与 2/3/4 人组队 Buff。
- **社交扩展**：支持公会联盟（`0x02F1`–`0x02F7`）、同盟礼物互赠与领取（`0x02FA`–`0x02FD`，沿用同一权益生效规则且接收方不扣费）、公会红包购买/发放/领取（`0x04EC`–`0x04F0`、`NOTI-0x04BC`）、志愿兵登记/租借（`0x02FE`–`0x0303`）、公会公告板（`0x0154`–`0x0156`）与勋章合成（`0x0358`）。
- **明确未开放**：公会基地战（已搁置，见 `a21-guild-hideout-war.md`）与旧版公会基地升档（已退出本期范围）。

---

### 公会账期

下列账本按各自的规则换日，不读取 [`Game:DailyResetTime`](../../architecture/runtime-and-clock.md#四统一时间每日重置与调度原则)。服务器本地时区取自 `TimeProvider.LocalTimeZone`，可能与北京时间不同。

| 账本 | 换日时刻 | 规则入口 |
|---|---|---|
| 签到名单、同盟礼物每日赠送限制 | 服务器本地 00:00 | `GuildAttendanceRuleService.AttendanceDay`、`GuildProductRuleService.GiftDay` |
| 红包每日购买与领取限额、日常贡献及通关贡献的每日计数 | 服务器本地 06:00 | `GuildRedPacketRuleService.RewardDay`、`GuildContributionDomainService` |
| 月度贡献中的签到计分 | 北京时间 06:00，每月 1 日 06:00 开始新一期 | `GuildMonthlyContributionRuleService.AttendanceDay`、`MonthStartAt` |

例如，服务器使用北京时间时，凌晨 03:00 进城已按新日期记录签到名单，月度签到计分仍归上一奖励日。两项分别去重，不能用签到名单推断当天贡献是否已记。

## 4. 聊天通信与全区系统广播

### 4.1 聊天路由、1:1 对话与快捷聊天

本服务端所有 Game 频道同进程运行，`IChatScopeDomainService` 直接按 `OnlineStateRegistry` 提供 `Server`（全服）、`ChannelOf`（本频道）、`AreaOf`（同区域）、`PartyOf`（同队）、`GuildOf`（同公会）等在世界内受众集合，无需跨进程 Monitor 中转。

- **统一发言入口**：客户端所有聊天与喇叭均走 `CMD 0x0011`（物品链接走 `0x01A9`），按 `mode` 分流：
  - 区域/普通（mode 3/45/46）、队伍（mode 2/9）：推 `NOTI-0x000C`（物品链接推 `NOTI-0x0173`）。
  - [私聊](../../../protocol/game/client-to-server/0x0011.md)（mode 1/7）仅在目标在线、非本人且未拉黑发送者时向发送者回显一次。接收端按发送者角色名显示，支持跨频道。带装备的私聊双方共用同一份[物品预览](../../../protocol/game/client-to-server/0x01A9.md)。
  - 公会（mode 6）推 `NOTI-0x0041`，物品链接推 `NOTI-0x0174`。
  - 服务器/频道/GM/特殊喇叭（mode 11/12/13/14/15/34/50/56/57）：校验并扣除对应背包槽位喇叭道具，推 `NOTI-0x0076`（物品链接推 `NOTI-0x0175`）。
- **1:1 独立会话（`OneToOneChat`）**：由 `ChatConversationDomainService` 管理开窗（`0x01A3` → `NOTI-0x016A`）、离窗（`0x01A5` → `NOTI-0x016E`）、状态上报（`0x01A6`）与消息（`0x0011` mode 43/48 → `NOTI-0x016F`），断线与切角由 `ConversationDepartureParticipant` 清理，开窗与发言均受黑名单拦截。
- **快捷聊天（`SaveQuickChat`）**：`0x0170` 持久化账号级快捷短语至 `account_settings`（`quickchat_bank0`/`quickchat_bank1`）。
- **文本编码约束**：A21 客户端经 `0020` 插件切换为 UTF-8（代码页 65001），`dstr` 必须满足 `0 < len < max`（例如 `0x000C` 严格小于 256 字节，恰好 256 字节会被客户端显示为空）。

### 4.2 GM 公告与全区系统事件广播

- **GM 主动公告**：支持 `NOTI-0x01F7` mode 2（聊天框系统行，默认）、mode 3（屏幕浮动提示）与 mode 0（弹窗），UTF-8 长度 `1..1023` 字节，超长拒绝不截断。
- **系统事件全区广播（`ServerBroadcast`）**：
  - **实机裁定（ClientVerified）**：`NOTI-0x0056` 中仅带 `u16 uid` 的子类型只在接收方本频道会话中见过当事人时才显示，**不能用于全区广播**；同时子类 6 客户端写死 Lv85 而本服满级为 86。因此本服采用双载体策略：
    - **原生 `NOTI-0x0056`**：仅用于包内自带角色名的子类 **`0x12`**（魔盒/礼包/抽奖罐）与 **`0x14`**（二次觉醒）。
    - **`NOTI-0x01F7 mode 2` 系统行**：用于满级（Lv86）、强化/增幅（≥ PVF `[notice]` 12，强化成败均播，券仅播成功）、黑钻售货机公告奖、锻造（默认 ≥ 6 阶段，成败均播）、镇魂→释魂设计图制作成功、绝望之塔每 10 层通关（10..100）、远古地下城高稀有度拾取（默认稀有度 ≥ 4）。文案照抄客户端简中原文（`ServerBroadcastTexts`）。
  - **管线**：各玩法领域服务在提交事务内按内容/规则登记事实（`ServerBroadcastFacts`）；`ServerBroadcastSubscriber` 以 `LiveOnly` 订阅（提交后仅投当前全服在线在世界内角色，错过不补播，不做防刷屏），开关与阈值统一由 `appsettings.json` 的 `ServerBroadcast` 节与 `ServerBroadcastRuleService` 控制。

---

## 5. 好友、黑名单与最近伙伴

关系子域由单一被动领域服务 `CharacterRelationDomainService` 统一管理（受 `RelationPassivityArchitectureTests` 约束，不直接发通知），底层共用一张表 `character_relations(owner_id, kind, target_id, created_at, dungeon_id)`，**严格以 `CharacterId` 为键**（角色名仅在请求解码时解析）：

| 关系类型 (`CharacterRelationKind`) | 方向 | 容量上限 | 触发与协议 |
|---|---|---:|---|
| **好友 (`Friend`)** | 单向，无需对方确认，可加离线角色 | 64 | 增 `0x0122`、删 `0x0123`；全量/删除推送 `NOTI-0x0111`，上下线推送 `NOTI-0x0112`，频道查询 `0x0323`（废弃旧协议 `0x003C`/`0x003D`/`0x0034`/`0x0038` 不实现） |
| **黑名单 (`Blacklist`)** | 单向（角色拉黑角色） | 64 | 增 `0x0076`、删 `0x0077`、列 `0x0078`；屏蔽私聊/聊天、1:1 开窗（拒绝码 77）、组队/决斗邀请与邮件 |
| **最近伙伴 (`RecentPartner`)** | 副本通关自动双向记录，按时间裁剪 | 15 | 列表 `0x02A3`、上下线 `NOTI-0x025F`；禁止手动 `AddAsync`，仅由副本通关写入 `RecordRecentPartnersAsync` |

- **推送时序硬约束**：A21 客户端收到全量 `NOTI-0x0111`（subcmd 0）会清空本地黑名单节点，因此每次推全量好友列表后必须补发黑名单状态恢复；角色删除（`PurgeAsync`）与选角/回选人/断线三处出口均同步通知观察者。

---

## 6. 核心协议索引

> 线级字段偏移与实机样本保留在 `protocol/game/`，此处仅列本域主协议分组；婚姻与婚房协议详见 [marriage-and-housing.md](marriage-and-housing.md#7-关联协议速查)。

| 模块 | 代表协议（C2S / S2C） | 协议资料入口 |
|---|---|---|
| 聊天 / 喇叭 / 1:1 / 快捷短语 | `0x0011`、`0x01A9`、`0x01A3`/`0x01A5`/`0x01A6`、`0x0170` · `NOTI-0x000C`、`0x0041`、`0x0076`、`0x016A`/`0x016E`/`0x016F`、`0x0173`–`0x0175` | [0x0011](../../../protocol/game/client-to-server/0x0011.md) · [NOTI-0x000C](../../../protocol/game/server-to-client/NOTI-0x000C.md) · [NOTI-0x0076](../../../protocol/game/server-to-client/NOTI-0x0076.md) · [0x01A3](../../../protocol/game/client-to-server/0x01A3.md) |
| 系统广播 / GM 公告 | `NOTI-0x0056`（子类 `0x12`/`0x14`）、`NOTI-0x01F7`（mode 0/2/3） | [NOTI-0x0056](../../../protocol/game/server-to-client/NOTI-0x0056.md) · [NOTI-0x01F7](../../../protocol/game/server-to-client/NOTI-0x01F7.md) |
| 好友 / 黑名单 / 最近伙伴 | `0x0122`/`0x0123`、`0x0076`–`0x0078`、`0x0323`、`0x02A3` · `NOTI-0x0111`、`0x0112`、`0x025F` | [0x0122](../../../protocol/game/client-to-server/0x0122.md) · [NOTI-0x0111](../../../protocol/game/server-to-client/NOTI-0x0111.md) · [0x0076](../../../protocol/game/client-to-server/0x0076.md) · [0x0323](../../../protocol/game/client-to-server/0x0323.md) · [0x02A3](../../../protocol/game/client-to-server/0x02A3.md) |
| 公会创建 / 信息 / 名单 / 查找 | `0x009C`、`0x02E2`、`0x02E4`、`0x0044`、`0x0153`、`0x0043`/`0x008C`、`0x02E7`/`0x02E8`/`0x02F9` · `NOTI-0x0046`、`0x0047`、`0x007F`、`0x0040`、`0x02AE` | [0x0044](../../../protocol/game/client-to-server/0x0044.md) · [0x0043](../../../protocol/game/client-to-server/0x0043.md) · [NOTI-0x0046](../../../protocol/game/server-to-client/NOTI-0x0046.md) · [NOTI-0x007F](../../../protocol/game/server-to-client/NOTI-0x007F.md) |
| 公会申请 / 邀请 / 治理 / 退出 | `0x015C`–`0x0160`、`0x016D`、`0x0097`/`0x0098`、`0x007E`、`0x0099`–`0x009B`、`0x00B3`、`0x00E0`、`0x012F`、`0x02E3`、`0x02EB`/`0x02EC`、`0x0312`、`0x0329`、`0x033B`、`0x033D` · `NOTI-0x003D`、`0x008C`/`0x008D`、`0x0093`–`0x0095`、`0x0097`、`0x00DA`、`0x0134` | [0x015C](../../../protocol/game/client-to-server/0x015C.md) · [0x0099](../../../protocol/game/client-to-server/0x0099.md) · [0x009B](../../../protocol/game/client-to-server/0x009B.md) · [0x00B3](../../../protocol/game/client-to-server/0x00B3.md) |
| 公会成长 / 设施 / 仓库 / 地下城 / 扩展 | `0x015A`、`0x02E9`/`0x02EA`、`0x0328`、`0x02F8`、`0x01B3`、`0x00F7`–`0x00F9`、`0x0105`/`0x0106`、`0x0154`–`0x0156`、`0x0358`、`0x02F1`–`0x02F7`、`0x02FA`–`0x0303`、`0x04EC`–`0x04F0` · `NOTI-0x00BF`、`0x00ED`、`0x02C3`–`0x02C5`、`0x02E5`/`0x02E6`、`0x04BC` | [0x015A](../../../protocol/game/client-to-server/0x015A.md) · [0x02F8](../../../protocol/game/client-to-server/0x02F8.md) · [0x00F7](../../../protocol/game/client-to-server/0x00F7.md) · [0x04EF](../../../protocol/game/client-to-server/0x04EF.md) |

---

## 7. 代码落点与持久化表归属

| 子域 | 代码落点 | 独占数据库表 |
|---|---|---|
| **公会** | `Abstractions/Guilds`、`Application/Guilds`、`Persistence/Guilds`、`Protocol/Game/Guild*`（23 个协议切片） | `guilds`、`guild_members`、`guild_applications`、`guild_rank_settings`、`guild_attendance`、`guild_gold_donations`、`guild_daily_contributions`、`guild_clear_contributions`、`guild_monthly_contribution_events`、`guild_monthly_contribution_rewards`、`guild_contents`、`guild_board_posts`、`guild_representatives`、`guild_warehouse`、`guild_warehouse_items`、`guild_warehouse_history`、`guild_dungeon_progress`、`guild_dungeon_clears`、`guild_dungeon_repeat_bonus`、`guild_dungeon_extensions`、`guild_alliances`、`guild_alliance_applications`、`guild_gifts`、`guild_red_packets`、`guild_red_packet_purchases`、`guild_red_packet_claims`、`guild_volunteers`、`guild_volunteer_rentals` |
| **聊天与广播** | `Abstractions/Chat`、`Abstractions/ServerBroadcast`、`Application/Chat`、`Application/ServerBroadcast`、`Protocol/Game/{SendChat,OneToOneChat,SaveQuickChat,ServerBroadcast}` | 快捷聊天复用 `account_settings`；聊天与广播无独立持久表（GM 广播留结构化日志） |
| **好友与黑名单** | `Abstractions/Relations`、`Application/Relations`、`Persistence/Relations`、`Protocol/Game/{UnitedFriend,Blacklist}` | `character_relations` |
| **婚姻与婚房** | `Abstractions/Marriage`、`Application/Marriage`、`Persistence/Marriage`、`Protocol/Game/{MarriageProposal,MarriageHousing,MarriageTravel}` | `marriage_*` 共 24 张表（详见 [marriage-and-housing.md](marriage-and-housing.md#6-持久化表归属)） |

---

## 8. 已知边界与历史证据回链

- **待实机补充项**：公会基地战已搁置，旧基地升档已退出本期；公会中文名称长度（#390）与改名按钮状态（#391）作为客户端问题跟踪；公会地下城随机深渊、周六翻倍与永恒殿堂周期奖励待取证；红包 24 小时自然结算退款留待线上观察。
- **历史证据回链**：
  - 公会设计与重构：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会系统设计方案-20261124.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会系统设计评审与重构方案-20261128.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-公会领域服务设计-20261124.md`、`eacd6d279731:Document/tasks/guild-refactor/result.md`、`eacd6d279731:Document/tasks/guild-service-boundaries/result.md`、`eacd6d279731:Document/tasks/guild-system/multi-spec-map.md`
  - 聊天与全区广播：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/聊天通信与服务器广播-A21方案-20261111.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/全区广播接入方案-20261114.md`、`eacd6d279731:Document/tasks/server-broadcast/implementation.md`
  - 好友与社交盘点：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/好友系统可行性方案-20261112.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/组队与社交功能盘点-20261107.md`
  - PVP 边界参照：`eacd6d279731:Document/PvpDuel.md`、`Document/tasks/pvp-duel/PK系统总览.md`
  - 婚姻与婚房：见 [marriage-and-housing.md](marriage-and-housing.md) 与 [flow-marriage-proposal.md](../../../protocol/patterns/flow-marriage-proposal.md)
