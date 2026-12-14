---
id: domain.activities.featured-events
title: 重点托管活动与限时玩法专题
layer: domain
domain: activities
status: active
protocols:
  - 0x0010
  - 0x001E
  - 0x002C
  - 0x0204
  - 0x0233
  - 0x03CF
  - 0x03D0
  - 0x0408
  - 0x04E6
  - 0x04E7
  - 0x04E8
  - NOTI-0x0015
  - NOTI-0x0023
  - NOTI-0x006C
  - NOTI-0x01EB
  - NOTI-0x0227
  - NOTI-0x033F
  - NOTI-0x03C1
  - NOTI-0x0406
  - NOTI-0x04B8
  - NOTI-0x04B9
  - NOTI-0x04BA
  - NOTI-0x04BB
code_roots:
  - Server/src/Dfo.Server.Application/Events/Features/HerasEntrance
  - Server/src/Dfo.Server.Application/Events/Features/Joust
  - Server/src/Dfo.Server.Application/Events/Features/TauKingdomEntrance
  - Server/src/Dfo.Server.Application/Events/Features/SouthernDaleEntrance
  - Server/src/Dfo.Server.Application/Events/Features/LuckyCharacterSchedule
  - Server/src/Dfo.Server.Application/Rental
  - Server/src/Dfo.Server.Application/World
  - Server/src/Dfo.Server.Application/Characters
  - Server/src/Dfo.Server.Protocol/Game/HerasTrial
  - Server/src/Dfo.Server.Protocol/Game/Joust
  - Server/src/Dfo.Server.Protocol/Game/Rental
  - Server/src/Dfo.Server.Protocol/Game/TauKingdom
  - Server/src/Dfo.Server.Protocol/Game/SouthernDale
  - Server/src/Dfo.Server.Protocol/Game/SouthernDaleEntrance
  - Server/src/Dfo.Server.Protocol/Game/LuckyCharacter
  - Server/src/Dfo.Server.Protocol/Game/LuckyCharacterSchedule
  - Server/src/Dfo.Server.GmWeb/ManagedEvents/Features/Joust
evidence:
  - eacd6d279731:Document/HerasResearch-20261016.md
  - eacd6d279731:Document/Heras3x3Predesign-20261016.md
  - eacd6d279731:Document/Heras3x3Implementation-20261016.md
  - Document/LuckyStarRental.md
  - Document/JoustOdds.md
  - eacd6d279731:Document/JoustSettings.md
  - eacd6d279731:Document/JoustCoinShop.md
  - eacd6d279731:Document/TauKingdom-20261015.md
  - eacd6d279731:Document/SouthernDale-20261019.md
  - E:/Project/DNF/Document/TauKingdom-Event69-75-Investigation-20261015.md
  - E:/Project/DNF/Document/幸运角色-服务端设计.md
updated: 2026-12-13
---

# 重点托管活动与限时玩法专题

本页承接 [活动系统总览](README.md)，集中归纳六类具有独立领域规则、专用协议或复杂内容门禁的重点活动与常驻玩法：赫拉斯研究所、幸运星与武器租赁、骑士团马上比武、牛头怪王国、南部溪谷与幸运角色。

## 专题总览

| 玩法 | 托管身份 / 形态 | 关键内容 ID | 开放与日切策略 | 当前验收状态 |
| --- | --- | --- | --- | --- |
| **赫拉斯研究所** | `EventId 2367`（`heras-entrance`） | DGN `3900`、增次券 `490002847`、零件 `490002846` | 默认全天、GM 优先；06:00 日切基础 3 次 | 一期 3×3 核心闭环 `ClientVerified`（有限范围） |
| **幸运星与武器租赁** | 非 `ManagedEvents`，账号级常驻系统 | `etc/chnrentsystem/rentsysteminfo.etc` | 常驻；24 小时绝对租期，不绑定 06:00 | 主流程与免等级租赁 `ClientVerified` |
| **骑士团马上比武** | `EventId 2365`（`joust`） | `event/chn_event/chn_joust.evt`、币 `490002916`/`490700609` | 托管启停；每日 10:00 起 7 场固定赛程 | 自动回归完成；实机存在余额滞后/决赛动画待收口 |
| **牛头怪王国** | `EventId 2215`（`tau-kingdom-entrance`） | DGN `3700`、门票 `690001556`、兵书 `690001552..555` | 默认全天、GM 优先；06:00 每日 +1 票、兵书次日 06:00 过期 | 单人基础闭环与兵书 `0x001E` `ClientVerified`（有限范围） |
| **南部溪谷** | `EventId 2330`（`southern-dale-entrance`） | DGN `100`、任务 `20549`、票 `2680738`、钥匙 `2680739` | 默认全天、GM 优先；06:00 补足 2 票、每日任务日切 | 基础闭环与右上角提示隐藏 `ClientVerified`（有限范围） |
| **幸运角色** | `EventId 10976`（`lucky-character`） | 14 职业白名单 / 全职业配置、禁燃图 `3557` | 默认关闭，按期配置职业与有效期 | 服务端设计与经验/燃烧代码已接线，多项权益待实机对照 |

---

## 1. 赫拉斯研究所（3×3 一期与 5×5 试验边界）

### 核心机制与现行 3×3 规则
- **准入与拓扑**：入口位于格兰之森山麓，DGN `3900`（`GTimeSpiral/TimeSpiral.dgn`），最低 50 级（不因推荐上限 86 增设硬上限）、仅单人、固定难度 1、不消耗疲劳（允许零疲劳入场）、无放弃虚弱，拒绝练习/循环/镜像/深渊混用。怪物随入场时角色等级冻结适配，局内升级不重建。
- **迷宫与掉落**：现行 PVF 为 3×3 无陷阱路线（起点 `(0,0)`、Boss `(1,1)`），仅 `(2,0)` 在 MAP `27116/25644/25645` 中入场抽取并冻结。主 Boss `64923`、中 Boss `64930/64931/64932` 与精英 `110920/110921` 直接走 `etc/independent_drop.etc` 独立掉落零件 `490002846`（主 Boss 必出 2 个 + 60% 额外 1 个；中 Boss 与精英各必出 1 个 + 60% 额外 1 个），**不在通关结算重复发奖**。
- **兑换商店**：复用吟荷（NPC `20152`、商店 `1277`）赫拉斯页签兑换 15 件装备与 1 点疲劳药 `490002849`（限购字段含 PVF 拼写变体 `chraracter`，解析器做有界兼容）。

### 时间窗口、次数账本与增次券
- **调度策略**：`HerasEntranceEvent`（`EventId 2367`）默认全天开放，GM 开关/时间窗优先；活动关闭仅拒绝新入场，已开局可打完。`NOTI 0x006C` 下发 `HasDetail = false`（无已确认详情解析器），`NOTI 0x033F` 投影 DGN `3900` 调度状态（不附带隐藏 `69/75`）。
- **权威次数**：复用 `character_daily_counters` 与 `UsageQuota` CAS，按 `06:00` 游戏日记录 `heras.3900.entries:yyyy-MM-dd` 与 `heras.3900.bonus:yyyy-MM-dd` 两个非负计数，`remaining = max(0, 3 + bonusGranted - entriesUsed)`。成功创建 Run 同事务扣 1 次，放弃/断线不返还，入场失败整体回滚。客户端同步采用 `NOTI 0x0227` 绝对快照，并替换完整角色状态中旧硬编码 `(3900, 3)`。
- **华丽入场券 `490002847`**：PVF 声明 `[add enter limit dungeonincount] 1 3900`。扣券、冷却与 `bonusGranted + 1` 同事务收口，当日有效、次日归零，不人为设“每日最多用 2 张”限制；若余量超 `u8` 上限则拒绝并保留券。协议层同时支持 `0x002C` 与有界 `0x0204`（19B 校验），重放仅刷新快照。

### 代码入口与已知边界
- **代码入口**：`Application/Events/Features/HerasEntrance/`（`HerasEntranceEvent.cs`）、`Application/World/HerasRuleService.cs`、`HerasDungeonDomainService.cs`、`HerasTrialRuleService.cs`、`DungeonRunStore.Heras.cs`、`Infrastructure/Content/PvfHerasContentSource.cs`、`Protocol/Game/HerasTrial/HerasTrapSlice.cs`。
- **5×5 试验模式与边界**：
  - 旧 `global_timespiral.etc` 5×5 陷阱资源未接入默认 3×3 选图池；服务端已预留可选试验开关 `HerasTrialRuleService`（`MazeIndex = 1`、5×5 25 格、3 处陷阱门 `27103/27107/27117` 与对象 `12577`、中 Boss `(4,0)` / 隐藏 Boss `(4,4)` 及 `0x0408` 应答 `success:u8 + X:u8 + Y:u8 + result:u8`），默认关闭且强依赖配套试验 PVF。
  - 商店内 MLA 升级券 `490002848`（`[equipment item period change]`）效果延期，使用入口明确拒绝并保留券；旧能量残骸 `10092630` 过期链不纳入。
  - 2026-10-16 实机已验证入场、扣次、通关与零件掉落；49/50 级边界、次数耗尽拒绝、点击 `490002847` 真实帧序及在线跨 06:00 仍待补验。

---

## 2. 幸运星与武器租赁

### 核心机制与规则
- **定位与内容源**：非 `ManagedEvents` 托管活动，而是账号级常驻系统。核心配置为 `etc/chnrentsystem/rentsysteminfo.etc`（14 职业、8 档位，基础价 `3/5/10/15/20/25/30/40` 星）。
- **幸运星获取与上限**：账号共享余额存 `accounts.lucky_star`，新增上限 `400`（已有超额余额不截断可消费）。金币购星 `100,000 金币/星`；适正地下城通关（在经验升级前按推荐等级区间判定，遵守排除名单）奖 `1` 星，经 `lucky_star_clear_rewards` 按 `(run, character)` 幂等记录（达上限封顶为 0 亦记已处理，不事后补领）。购星与幸运星道具不能完整入账时整单拒绝。
- **租赁与续租**：单件租期固定 **24 小时**（写入物品绝对 `ExpireTime`），同角色有效租赁上限 **10 件**。同模板已有有效实例时按当前报价**续租原 UID** 并重设到期为 `now + 24h`（不累加剩余时间）；新租走 `InventoryOnly` 真实物品创建，满包拒绝并回滚、不转邮件。
- **等级与穿戴解耦**：2026-10-20 实测调整为**服务端租赁/续租不按角色等级拦截**（配合霸王契约界面展示高档位），允许先租后用；穿戴仍严格受装备最低等级与有效霸王契约约束，无契约不可穿戴且租期照常计时。

### 协议、持久化与代码入口
- **协议**：`0x03CF`（租赁，22B body 忽略前 14B 冗余，应答 `01 + u32 result`：`0` 成功 / `1` 超 10 件 / `2` 满包）、`0x03D0`（购星，22B body，应答 `01 + u32 mode + u32 resultOrQuantity + u32 total`；普通获得通知 `mode=2, second=0`，避免误发 `second=1` 触发历史 999 上限提示）、`NOTI 0x03C1`（余额 + 有效模板/到期秒列表）。**购星 ACK 必须先于 `NOTI 0x03C1`**，防止客户端按已更新余额错算增量。
- **持久化与事务**：金币、星币、背包物品与 `equipment_rental_instances`（绑定真实 UID，不维护第二套库存）同入一个 `DomainTransaction`；保留历史表 `character_rentals` 供登录兼容读取。
- **代码入口**：`Abstractions/Rental/LuckyStarRental.cs`、`Application/Rental/`（`AccountLuckyStarDomainService.cs`、`EquipmentRentalDomainService.cs`、`LuckyStarRules.cs`）、`Infrastructure/Content/PvfLuckyStarRentalContentSource.cs`、`Persistence/Inventory/SqliteLuckyStarRentalStores.cs`、`Protocol/Game/Rental/`（`RentalSlice.cs`、`RentalRegistration.cs`）。

### 已知边界
- 到期回收不单设即时扫描任务，依赖重登/换频道及每日 `06:00` 通用过期物品清理；丢失或过期实例不在面板展示，也不按关系表重建。
- PVF 中部分守护者商品（如 `401020032`）与装备自身可用职业声明冲突，服务端以装备自身限制为准拒绝，未改写 PVF；PVF 折扣值与活动映射未闭合，现行使用目录基础价。

---

## 3. 骑士团马上比武（Joust）

### 核心机制与概率/赔率模型
- **活动身份与基础规则**：`JoustEvent` 注册 `EventId 2365`（`joust`，`SupportsNewSeason: true`），`NOTI 0x006C` 的 `LinkKey` 须为两段斜杠 `joust event/0/0`。内容源 `event/chn_event/chn_joust.evt` 决定最低 17 级、单人每轮限投 `1000`、每场 7 名普通骑士 + 1 名特殊骑士走 8 人 7 场淘汰树。支持骑士币 `490002916` 与简易骑士币 `490700609` 任选一种（单笔仅扣一种币）；参与奖 `490002925` 按下注总量发放，中奖奖 `490002916` 按 `floor(汇总投注量 × 封盘赔率)` 经邮件派发（冠军计 3 胜）。
- **概率与动态赔率（ServerPolicy，非官方逆向）**：
  - 攻击类型循环克制 `0 → 1 → 27 → 28 → 0`（默认优势 `1.25`、劣势 `0.8`、其余 `1.0`）；每期抽取状态 `condition 0/1/2`（强势 `1.15` / 常态 `1.0` / 弱势 `0.85`）。单场胜率 `P(A胜) = (强度A × 克制AB) / (强度A × 克制AB + 强度B)`，逐层枚举淘汰树得本期夺冠率 `P`。
  - 历史平滑强度 `(胜场 + 10) / (败场 + 10)` 得历史基准 `H`（客户端仍显示未平滑的 `胜/(胜+败)`）；定价概率 `q = H + k × (P - 0.125)`（默认 `k = 0.4`，越界时统一缩放 `k`）。
  - 初始赔率 `D₀` 采用分段曲线（`q ≤ 0.125` 为 `2 + 14 × (1 - q/0.125)^a`，`a = ln(6/14)/ln(0.6)`；`q > 0.125` 为 `1.1 + 0.9 × (1 - q)/0.875`，使 `0%/5%/12.5%/100%` 对应 `16.0/8.0/2.0/1.1`）。
  - 动态赔率 `D = 1.1 + (D₀ - 1.1) × 1000 / (1000 + B)`（`B` 为该骑士本期全体投注量，其他骑士加注不抬高本骑士赔率），保留 1 位小数并钳制在 `[1.1, 16.0]`。封盘后冻结赔率并持久化轮次 JSON，即使时钟回拨也不再接受投注。

### 时间窗口、GM 管理与骑士币商店
- **每日固定赛程**：与客户端固定素材一致，每日 7 场，**10:00 起每 120 分钟一场**；单场 `90 分钟投注 + 10 分钟封盘 + 3 轮战斗各 200 秒`，不可在 GM 端改写每日时间。启动同步恢复未完成轮次与结算，停机漏过的历史轮次不补造。
- **GM 参数与内定冠军**：
  - `GET/POST /api/gm/v1/events/joust/settings`：可配三档状态倍率（`0.1 ≤ 弱 ≤ 常 ≤ 强 ≤ 3`）、克制倍率（`1..3`）、历史先验（`1..1000`）、修正权重（`0..1`）、投注衰减基数（`1..1,000,000`），仅对后续新场次生效。
  - `GET/POST /api/gm/v1/events/joust/current-round` 与 `/champion`：仅在 `Betting` 或 `Locked`（投注开始至首轮开战前）允许指定或取消本场冠军，改写冠军所在三条晋级路径并保留 `NaturalWinners` 供恢复；**不改变概率快照与冻结赔率**，需携带 `roundId` 与 `expectedRevision` 防并发冲突，与审计日志同事务提交。
- **赛丽亚骑士币商店**：通过离线补丁工具 `Tool/PvfJoustShopPatch` 在赛丽亚 NPC `2` 商店 `15`“活动”页添加 `490002916` 与 `490700609`（买入 `10,000` / 卖出 `9,000` 金币，移除 `2016-11-17` 过期声明）；服务端出售规则放行仅声明 `[impossible contents] gift` 的物品。

### 协议、代码入口与已知边界
- **协议**：`0x04E6`（查询状态，成功回 `ACK → NOTI 0x04BA → NOTI 0x04B9`）、`0x04E7`（下注，连接级帧序号去重）、`0x04E8`（历史记录）；`NOTI 0x04B8`（阶段公告触发自动查询）、`NOTI 0x04B9`（90B 骑士与赔率表）、`NOTI 0x04BA`（3B 轮次与阶段态）、`NOTI 0x04BB`（比赛场景切换）。所有查询接口严格只读，不推进阶段或冻结赔率。
- **代码入口**：`Application/Events/Features/Joust/`（`JoustEvent.cs`、`JoustDomainService.cs`、`JoustRuleService.cs`、`JoustContestRules.cs`、`JoustMaintenanceService.cs`、`GmJoustDomainService.cs` 等）、`Persistence/Events/Features/Joust/SqliteJoustPersistence.cs`、`Protocol/Game/Joust/`、`GmWeb/ManagedEvents/Features/Joust/GmJoustEndpoints.cs`。
- **已知边界**：旧版无概率快照轮次保留版本 0 兼容不重算；1123 预验遗留项包括投注页余额显示滞后（需重开窗口刷新）与决赛阶段未下发赛果动画；`0x04B9` 中 `condition + 3` 对应三张状态图业务语义待实机核对。

---

## 4. 牛头怪王国（牛头怪乐园）

### 核心机制与规则
- **准入与战斗**：DGN `3700`（`tau_kingdom/tau_kingdom.dgn`），最低 27 级、单人、普通难度（拒绝练习/循环/镜像/深渊），每次入场扣 `690001556` 通行证 1 张、不耗疲劳，入场失败回滚不扣票。沿用 PVF 原路线 `MAP 26000（50 士兵）→ 26001（50 士兵）→ 26009（Boss 62040）`，怪物等级入场冻结为角色等级，保留 DGN 经验权重 `7` 不二次加倍。
- **兵书掉落与使用**：Boss `62040` 经独立掉落表产 3 本特级兵书 `690001555`（仅 1..85 级掉落，86 级不掉）。四种兵书 `690001552..555` 使用等级 `20..84`，走 `0x001E` 入口，分别提供固定 `1,000 / 10,000 / 100,000` 或当前升级所需经验 `1%` 向下取整；扣书、经验与技能点同事务，新兵书到期时间为下一个 `06:00`。

### 时间窗口、补票与 69/75 入口门禁链
- **调度与补票**：`TauKingdomEntranceEvent`（`EventId 2215`）默认全天开放、GM 优先；`06:00` 游戏日每角色新增 1 张门票（登录、在线回调与发布补检共用持久领取记录，离线不补多日，满包转邮件，门票自身不过期）。
- **三道客户端门禁（A21 逆向确认）**：
  1. **通用前置过滤（活动 `69` / `75`）**：选图函数 `VA 0x02736B90` 对 `raw+0x1BC != 0`（已加载样本中命中 DGN `3700` 与南部溪谷 DGN `100`）的地下城检查活动 ID `69` 或 `75`（OR 关系）；均缺失则置拒绝标记，且后续 `2215` 检查**不会清除**该拒绝标记。因此服务端通过 `SharedEntranceEventInfo.Marker` 随 `2215` 激活同步附带无详情 `EventId 69`（关闭时移除）。
  2. **专用活动检查（`2215`）**：`NOTI 0x006C` 下发 `LinkKey = "taukingdom/0/0"` 满足原生解析格式（不发送另一个 TauLevel 玩法的 `NOTI 0x0482`）。
  3. **受调度内容门（`NOTI 0x033F`）**：开放投影四 `u32` `{0, 1, 3700, 0}`，关闭/禁用投影 `{0, 0, 3700, 0}`。

### 代码入口与已知边界
- **代码入口**：`Application/Events/Features/TauKingdomEntrance/`（`TauKingdomEntranceEvent.cs`）、`Application/World/TauKingdomDomainService.cs`、`TauKingdomRuleService.cs`、`Infrastructure/Content/PvfTauKingdomContentSource.cs`、`Protocol/Game/TauKingdom/`。
- **已知边界**：活动 `69/75` 官方名称与 `raw+0x1BC` 完整置位链仍为 `Unknown`；由于 `69` 同时影响 DGN `100`，与南部溪谷在 `EventManagement` 层按 ID 去重共享。2026-10-16 已获有限范围 `ClientVerified`（单人闭环与 `0x001E` 兵书使用），跨 06:00、满包、断线与 86 级边界仍以自动化回归为主。

---

## 5. 南部溪谷

### 核心机制与规则
- **准入与副本**：DGN `100`（`southerndale/grimseeker.dgn`），最低 27 级、1..4 人、每人消耗神秘邀请函 `2680738 ×1`，不耗疲劳、禁练习、禁黄金卡、退出无虚弱。7 格 16 候选 MAP（起点 `(4,1)`、Boss `(0,2)`），领主 `61424 / 61007 / 61153`。
- **权威通关结算**：不信任客户端自报完成，由 `MonsterDeath` 在 Boss 房最后阻塞怪物死亡清空事务内调用南部结算，为当前全部合格成员发放封印钥匙 `2680739 ×1`（满包走 `InventoryThenMail`）。SQLite `southern_dale_clear_rewards(run_id, character_id)` 唯一键防重发，任一成员失败整队回滚。
- **每日任务与开箱**：任务 `20549`（`[special daily] [schedule]`，最低 25 级）交 `2680739 ×2` 得金币罐 `7615 ×1`，由 `southern_dale_daily_quest(character_id, period)` 保障每游戏日一次；开启金币罐 `7615` 另需消耗 `2680739 ×2`（不豁免配方，遵守钱包上限）。魔罐 `2681819` 配圣水 `2681820` 沿用既有 `MagicBox` 路径。

### 时间窗口、补票与联动投影
- **调度与补票**：`SouthernDaleEntranceEvent`（`EventId 2330`）默认全天、GM 优先；活动关闭仅阻止新接任务，已接任务可完成。`06:00` 补足邀请函至 `2` 张（待领邮件中的邀请函计入补足目标，离线不累计）。
- **门禁与任务刷新**：与牛头 `2215` 共同声明无详情 `EventId 69`（按 ID 唯一化，任一开启即保留，均关闭时移除）。`NOTI 0x033F` 同时投影类别 `0` / DGN `100` 与类别 `1` / 任务 `20549`（关闭显式发 `0`）。活动配置变更与 `06:00` 补票后均向精确在线会话重发 `NOTI 0x0015` 刷新可接任务列表。

### 代码入口与已知边界
- **代码入口**：`Application/Events/Features/SouthernDaleEntrance/`（`SouthernDaleEntranceEvent.cs`）、`Application/World/SouthernDaleDomainService.cs`、`SouthernDaleQuestDomainService.cs`、`SouthernDaleRuleService.cs`、`Infrastructure/Content/PvfSouthernDaleContentSource.cs`、`Persistence/Characters/SqliteSouthernDaleDomainStore.cs`、`Protocol/Game/SouthernDale/`、`Protocol/Game/SouthernDaleEntrance/`。
- **已知边界**：2026-10-19 基础闭环与右上角常驻提示隐藏已 `ClientVerified`；`NOTI 0x033F` 类别 `1` 的任务消费者关联为 `ClientStatic / High`，四人联机、满包补票与跨 06:00 仍以自动化测试覆盖为主。

---

## 6. 幸运角色

### 核心机制与规则
- **分期配置**：`LuckyCharacterEvent`（`EventId 10976`，`lucky-character`）默认关闭，通过 GM 参数配置 `AllJobs` 或 14 个基础职业（`0..13`）白名单及有效期；业务资格按基础职业 `Job` 匹配并由转职/觉醒继承。
- **进图快照与经验口径**：进图成功时随 `DungeonRun` 锁定成员资格与燃烧选择，永久离队者不再为队友提供加成，重连沿用原快照，活动到期仅影响新开副本与后续交任务。现行 `LuckyCharacterBenefitRuleService` 实现：
  - 本人击杀基础经验 `+10%`、本人任务完成基础经验 `+10%`、本人通关基础经验 `+15%`；
  - 组队通关时，存在至少一名其他合格幸运队友则按自身基础通关经验 `+10%`（每场最多计一次，适用 `Ordinary / AncientGate / SeaChase` 等受支持模式）。
- **免费疲劳燃烧**：幸运资格提供免费使用权，由玩家经 `0x0233` 显式开关（正文 `1` 开 / `0` 关）；开启后按 `2×` 疲劳消耗并叠加 `FatigueBurn` 经验增益（需 `remaining >= 2`，并受 PVF 禁燃列表约束，如地下城 `3557` 封印的藏宝地禁燃）。

### 协议、代码入口与已知边界
- **协议**：`NOTI 0x0406`（下发当期职业/转职/觉醒条件名单，客户端匹配后置位幸运标志并驱动福利提示）、`NOTI 0x01EB`（选角及状态变化同步疲劳燃烧状态）、`0x0233`（客户端切换燃烧开关）、`NOTI 0x0023`（通关奖励结算中写入「幸运角色」与「幸运角色队伍奖励」两笔独立经验明细，A/B 列表为空时对应正文偏移 `127` 与 `135`）。
- **代码入口**：`Application/Events/Features/LuckyCharacterSchedule/`（`LuckyCharacterEvent.cs`、`LuckyCharacterSchedulePeriodSource.cs`、`LuckyCharacterScheduleRegistration.cs`）、`Application/Characters/LuckyCharacterBenefitRuleService.cs`、`LuckyCharacterPlayerDomainService.cs`、`Data/Characters/LuckyCharacterPeriod.cs`、`Protocol/Game/LuckyCharacter/`、`Protocol/Game/LuckyCharacterSchedule/`。
- **已知边界**：
  - `NOTI 0x0406` 载荷仅含职业条件，无法在客户端按建角时间区分同职业新旧角色，因此首期覆盖当期职业的全部已有角色。
  - A21 客户端对 86 级角色跳过燃烧界面显示；`NOTI 0x01EB` 非零状态的具体客户端语义，以及 `NOTI 0x0406` 选角/进城/空名单热刷新时机仍待实机取证。
  - 神器掉落 `+150%`（需区分队内共用地面掉落与个人归属）及技能等级 `+1`（需核实 TP/EX 与决斗场回退、避免与客户端原生叠加重复计算）按设计拆分为独立开关分阶段验收。

---

## 关联协议速查

| 协议号 | 方向 | 归属玩法 / 用途 | 协议页 |
| --- | --- | --- | --- |
| `0x0010` | C2S | 赫拉斯、牛头怪王国、南部溪谷副本入场 | [0x0010](../../../protocol/game/client-to-server/0x0010.md) |
| `0x001E` | C2S | 牛头怪王国兵书使用入口 | [0x001E](../../../protocol/game/client-to-server/0x001E.md) |
| `0x002C` / `0x0204` | C2S | 赫拉斯增次券 `490002847` 使用入口（普通 / 19B 有界动作） | [0x002C](../../../protocol/game/client-to-server/0x002C.md) · [0x0204](../../../protocol/game/client-to-server/0x0204.md) |
| `0x0233` | C2S | 幸运角色免费疲劳燃烧开关 | [0x0233](../../../protocol/game/client-to-server/0x0233.md) |
| `0x03CF` / `0x03D0` | C2S | 武器租赁 / 金币购星 | [0x03CF](../../../protocol/game/client-to-server/0x03CF.md) · [0x03D0](../../../protocol/game/client-to-server/0x03D0.md) |
| `0x0408` | C2S | 赫拉斯 5×5 试验陷阱结果（默认关闭） | [0x0408](../../../protocol/game/client-to-server/0x0408.md) |
| `0x04E6` / `0x04E7` / `0x04E8` | C2S | 骑士马战状态查询 / 下注 / 历史查询 | [0x04E6](../../../protocol/game/client-to-server/0x04E6.md) · [0x04E7](../../../protocol/game/client-to-server/0x04E7.md) · [0x04E8](../../../protocol/game/client-to-server/0x04E8.md) |
| `NOTI 0x0015` | S2C | 南部溪谷配置变更与 06:00 补票后刷新可接任务 | [NOTI-0x0015](../../../protocol/game/server-to-client/NOTI-0x0015.md) |
| `NOTI 0x0023` | S2C | 幸运角色本人与队友通关经验明细 | [NOTI-0x0023](../../../protocol/game/server-to-client/NOTI-0x0023.md) |
| `NOTI 0x006C` | S2C | 活动身份、LinkKey 与共享无详情标记 `69` | [NOTI-0x006C](../../../protocol/game/server-to-client/NOTI-0x006C.md) |
| `NOTI 0x01EB` / `NOTI 0x0406` | S2C | 幸运角色疲劳燃烧状态 / 职业条件名单 | [NOTI-0x01EB](../../../protocol/game/server-to-client/NOTI-0x01EB.md) · [NOTI-0x0406](../../../protocol/game/server-to-client/NOTI-0x0406.md) |
| `NOTI 0x0227` | S2C | 赫拉斯每日剩余次数绝对快照 | [NOTI-0x0227](../../../protocol/game/server-to-client/NOTI-0x0227.md) |
| `NOTI 0x033F` | S2C | 赫拉斯 `3900`、牛头 `3700`、南部 `100` 与任务 `20549` 调度状态 | [NOTI-0x033F](../../../protocol/game/server-to-client/NOTI-0x033F.md) |
| `NOTI 0x03C1` | S2C | 幸运星余额与有效租赁列表同步 | [NOTI-0x03C1](../../../protocol/game/server-to-client/NOTI-0x03C1.md) |
| `NOTI 0x04B8`..`0x04BB` | S2C | 骑士马战阶段公告 / 赔率表 / 轮次态 / 比赛场景切换 | [NOTI-0x04B8](../../../protocol/game/server-to-client/NOTI-0x04B8.md) · [NOTI-0x04B9](../../../protocol/game/server-to-client/NOTI-0x04B9.md) · [NOTI-0x04BA](../../../protocol/game/server-to-client/NOTI-0x04BA.md) · [NOTI-0x04BB](../../../protocol/game/server-to-client/NOTI-0x04BB.md) |

## 历史证据回链

- **仓库内文档**：
  - 赫拉斯研究所：`eacd6d279731:Document/HerasResearch-20261016.md`、`eacd6d279731:Document/Heras3x3Predesign-20261016.md`、`eacd6d279731:Document/Heras3x3Implementation-20261016.md`
  - 幸运星与武器租赁：`Document/LuckyStarRental.md`
  - 骑士团马上比武：`Document/JoustOdds.md`、`eacd6d279731:Document/JoustSettings.md`、`eacd6d279731:Document/JoustCoinShop.md`、`Document/JoustEvents.md`
  - 牛头怪王国与南部溪谷：`eacd6d279731:Document/TauKingdom-20261015.md`、`eacd6d279731:Document/SouthernDale-20261019.md`
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:\Project\DNF\Document\TauKingdom-Event69-75-Investigation-20261015.md`
  - `E:\Project\DNF\Document\幸运角色-服务端设计.md`
