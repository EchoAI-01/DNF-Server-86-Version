---
id: domain.drops.jars-and-cards
title: 通关翻牌、袖珍罐与特色奖励开启
layer: domain
domain: drops
status: active
protocols:
  - 0x0015
  - 0x001B
  - 0x0045
  - 0x0046
  - 0x0047
  - 0x00A0
  - 0x00D0
  - 0x036F
  - 0x0450
  - CMD-0x001B
  - CMD-0x036F
  - NOTI-0x000E
  - NOTI-0x0023
  - NOTI-0x0227
  - NOTI-0x033F
  - NOTI-0x0353
  - NOTI-0x042B
code_roots:
  - Server/src/Dfo.Server.Abstractions/Content/ClearRewardContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/PackageOpeningContent.cs
  - Server/src/Dfo.Server.Abstractions/World/ICardRewardDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IClearRewardRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/ICardFlipDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/ICardFlipCostDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/ILotteryOpeningDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/IPackageOpeningDomainServices.cs
  - Server/src/Dfo.Server.Application/World/CardRewardDomainService.cs
  - Server/src/Dfo.Server.Application/World/ClearRewardRuleService.cs
  - Server/src/Dfo.Server.Application/World/CardFlipDomainService.cs
  - Server/src/Dfo.Server.Application/World/CardFlipCostDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonRunStore.Card.cs
  - Server/src/Dfo.Server.Application/World/SealedTreasureDomainService.cs
  - Server/src/Dfo.Server.Application/World/SealedTreasureRuleService.cs
  - Server/src/Dfo.Server.Application/World/GoldSilverHornDomainService.cs
  - Server/src/Dfo.Server.Application/World/GoldSilverHornRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/LotteryOpeningDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/PackageOpeningDomainServices.cs
  - Server/src/Dfo.Server.Application/Inventory/PackageOpeningRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/OpeningEffectPlanRuleService.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfClearRewardRateSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPackageOpeningDefinitionSource.cs
  - Server/src/Dfo.Server.Protocol/Game/CardReward
  - Server/src/Dfo.Server.Protocol/Game/LotteryOpening
  - Server/src/Dfo.Server.Protocol/Game/PackageOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxSingleOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxBatchOpening
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/LotteryCounterEntryParticipant.cs
evidence:
  - eacd6d279731:Docs/DropRates.md
  - eacd6d279731:Document/PartyCardReveal-20260918.md
  - eacd6d279731:Document/组队通关回城与翻牌修复-20260921.md
  - eacd6d279731:Document/黄金卡牌免费翻实施与验收.md
  - Document/黑钻翻牌.md
  - eacd6d279731:Document/开罐子基础功能任务-20260922.md
  - eacd6d279731:Document/罐子定义启动缓存-20260922.md
  - Document/罐子随机抽取-20260922.md
  - eacd6d279731:Document/普通袖珍罐打开与奖励投递-20260922.md
  - Document/普通开罐A21回包越界修复-20260922.md
  - eacd6d279731:Document/双倍袖珍罐实施与验收-20260922.md
  - eacd6d279731:Document/双倍开罐续购累计上限-20260923.md
  - eacd6d279731:Document/开罐计数0353临时实验-20260922.md
  - eacd6d279731:Document/0353购买提示异常-issue.md
  - eacd6d279731:Document/SaoPotOpening-20261015.md
  - Document/Verification/H16-magic-box-no-room-20261001.md
  - eacd6d279731:Document/SealedTreasure-20261019.md
  - eacd6d279731:Document/SealedTreasure-CenterExit-Fix-20261019.md
  - eacd6d279731:Document/SealedTreasure-Research-20261019/README.md
  - Document/GoldSilverHorn-20261019.md
  - eacd6d279731:Document/GoldSilverHorn-Research-20261019/rewards.md
updated: 2026-12-13
---

# 通关翻牌、袖珍罐与特色奖励开启

本专题涵盖非地面怪物掉落类奖励发放机制：地下城通关翻牌（含组队、免费金牌与黑钻奖励）、袖珍罐随机抽取与双倍契约、魔盒（封印之锁）与普通礼包开启，以及封印的藏宝地、新·金角银角等活动副本的宝箱/罐子奖励语义。

## 1. 通关翻牌

### 1.1 费率表与副本覆盖规则
- 费率文件 `etc/itemdropinfo_clearreward.etc` 与怪物表**不同构**（16 个段中 9 个独有，且 `[drop prob]` 为具名 profile × 等级段 × 单一率），由 `IClearRewardRateSource` 独立解析；仅复用 `RarityLadder` / `ItemGradeBand` 与物品桶加权抽取原语。
- 关键参数：
  - `[drop item type prob]`：`0 9500 0 500`（装备 95% / 时装 5%）。
  - 稀有度单组 6 档：白 50.00% / 蓝 29.99% / **紫 20.00%**（打怪的 8 倍）/ 粉 0.01% / 史诗 0.0001% / 远古 0.0001%（基数 `1000003`，无传说档）。
  - `[reward item rate per map max count]`：按迷宫**房间总数**（非探索度）取基础值；A21 只声明 1–5 房，超过 5 房时本服取声明的最大一行。
  - `[gold card cost table]`：黄金付费牌按等级收费（如 86 级 10,300 金币）。
  - 按副本覆盖：仅实现 `.dgn [gold card use] 0`（`DungeonDefinition.OffersPaidCard`，A21 共 5 个副本关闭付费牌）；`.dgn [result card]` 属于大会玩法（协议 `0x01CA`/`0x01CB`、4 个副本均不可达），本仓不实现。

### 1.2 单人与组队翻牌、自动回城流程
1. **结算冻结（`NOTI-0x0023`）**：通关结算时按 `(本局种子, 角色 ID)` 幂等冻结每名参与者的免费牌、黄金牌与可选黑钻奖励，存入运行聚合。`NOTI-0x0023` 免费奖励行按**同一队伍槽位**携带全部成员的金币与装备（避免队友端显示 0 金币/无装备），但经验与背包投影仍只发本人。
2. **版式与个人确认（`0x0046` / `0x0047`）**：`0x0046` 仅标出当前参与者的队伍槽位，不携带奖励。免费牌上行 `0x0047` 视为个人确认，协议入口将所报 index 归一为 `0`（不互相抢占），每人每种牌仅能领取一次，奖励与金币在同一事务提交。
3. **组队共同展示**：全部有效参与者完成免费确认（手动或自动翻牌）后，按队伍槽位生成互不冲突的显示列并向全队广播一次完整下行 `0x0047` 快照；在此之前仅向领取者发送个人背包/金币变化。付费牌为可选行为，不阻塞免费牌共同展示。
4. **组队 60 秒自动回城**：双人及以上通关实例在翻牌版式投递后记录 60 秒截止时间，到期核对 `runId` 与会话代际后自动结束实例并投递城镇状态（客户端普通模式不一定会发 `0x0048` 回城）；手动离图清理计时。双人翻牌一致与自动回城已实机验收。

### 1.3 黄金卡牌免费翻与黑钻翻牌
- **黄金卡牌免费翻（魔王契约 slot 0 / 580）**：
  - `ICardFlipCostDomainService` 在写事务内判定资格与剩余次数（上限取 A21 PVF `[plus_goldcard]` = 10 次，计数键 `premium_free_gold_card_used` 存于 `character_daily_counters`），有效时返回费用 0 并与发奖同事务提交；任一异常整单回滚。普通免费牌不扣次。
  - 翻牌投影末尾统一追加 `CMD 0x036F` 完整八槽快照（仅发本人，无订阅也发空快照）。第 10 次免费、耗尽后恢复金币收费已实机验收。
- **黑钻翻牌（`BlackDiamond = 56`）**：
  - 结算时按成员账号资格冻结，有资格者依次使用 `pcroom default`、`pcroom event`、`pcroom bonus` 三档 profile（详见 [black-diamond.md](../contracts/black-diamond.md)）；额外奖励复用装备池且**不额外给金币**，允许空牌。
  - `NOTI-0x0023` 第三组按队伍座位输出（无资格 `count=0`，有资格保留 `(0,0)` 金币位，有物品再写第二项）。
  - 领取普通免费牌的**同一事务**附赠黑钻奖励，黄金牌不重复附赠；任一物品无法入包则整单回滚并释放领取预留。内部 `BlackDiamond` 枚举禁止作为 `0x0047` 请求类型。单人与组队黑钻翻牌已实机验收。

## 2. 袖珍罐（`CMD 0x001B USE_LOTTERY_ITEM`）

### 2.1 启动缓存与随机抽取
- Host 启动时（监听前）调用 `ILotteryDefinitionCache.InitializeAsync`，扫描 `stackable.lst` 全量解析 1,569 种 `[upgradable legacy]` 定义，为无诊断错误且单池单抽的定义预计算 `long` 累计权重边界并发布 `FrozenDictionary` 只读快照（A21 启动耗时约 163–171ms）。
- `Roll(potItemId)` 严格调用缓存 `GetRequired`（不回读 PVF），在 `[0, totalWeight)` 内生成随机整数并二分查找首个大于票据的上界；**采用实际池总权重归一化**（如 `7110=98002`、`7120=98224`、`7150=98000`，不补齐十万，不推测空奖），保留重复条目权重。
- 开启事务原子完成：校验来源槽位与定义 → 抽取 1 次 → 校验奖励与空间 → 扣除源罐与 `[lottery use cost]` 金币 → 奖励入包。遇到不支持的结果（如时装/宠物/多件/带 `[lottery use need item]`）明确失败且不消耗、不静默重抽。同一选择会话记录最近成功序号防重复请求。

### 2.2 A21 线格式与 62B 回包越界修复
- **请求固定 4B**：`u16 mode + i16 sourceSlot`（`mode=0` 普通，`mode=1` 双倍契约；没有“两阶段确认”或 `0x00D9` 确认流程）。
- **响应固定 62B**（含结果码，有效载荷 61B）：A21 `0x001B` handler 在成功路径无条件读取来源槽、奖励槽、完整装备属性、嵌套 `u16`、`u8` 列表 `count`（当前为空）及尾部两个长度块（4B 与 8B）。此前缺少这 3 字节导致客户端长度前缀读取器越界读出 2097B 引发栈崩溃；补齐至 62B 后真机断点确认 61/61 余量 0，随后再下发 `NOTI-0x000E` 绝对库存与金币投影。

### 2.3 双倍袖珍罐与续购累计上限（魔王契约 slot 1 / 581）
- `mode = 1` 校验有效双倍订阅、PVF 适用罐列表、本轮额度与当日累计额度：
  - **单次抽取、双份独立实例**：一次抽取产生 2 件同名独立装备实例落入两个槽位，仅扣 1 个源罐、1 次金币与 1 次额度，整单原子提交或回滚。
  - **62B ACK**：`count = 2` 引用第一奖励槽，随后下发两件绝对投影、清源槽、金币投影，最后由 `OpeningCompleted` 追加 `CMD 0x036F` 全量快照。
  - **8 / 30 额度与续购重算（本服规则，已实机验收）**：本轮上限 8 次（`lottery_double_reward_used`）、当日累计上限 30 次（`lottery_double_reward_total_used`）。商城续购该项时仅对当前购买角色重算本轮已用为 `8 - Clamp(30 - totalUsed, 0, 8)`（累计达 30 后再续购不恢复可用次数）；非商城授予不触发重算。
  - **错误码**：无资格/额度用尽回 `0x73`，背包不足两格回 `0x7E`，均不自动降级为普通开罐。

### 2.4 `NOTI-0x0353` 开罐计数提示边界
- 客户端 `NOTI-0x0353` 携带 2B 计数与阈值，仅控制 UI 购买按钮是否先弹固定文案 `70985`（“8次/30次”提示框），且普通与双倍成功 ACK 都会递增客户端计数，与双倍额度口径不一致。
- 当前生产固定在登录完成角色发布后下发 `0/0` 兼容投影，**严禁**将其作为服务端开罐准入或每日上限依据（独立跟踪 `#122`）。

## 3. 魔盒（封印之锁）与礼包开启

### 3.1 魔盒预检、溢出转邮件与错误码（`0x00D0` / `0x0450`）
- **满包错误码修复（H16）**：单开 `0x00D0` 与批量 `0x0450` 的 `NoRoom` 失败码由 `0x7E`（A21 资源 `70005` 实为防沉迷提示）修正为 `0x02`（资源 `746` 物品栏空间不足）。
- **抽奖前固定 6 栏预检（`#315` / `#325`）**：为防止玩家借满包回滚零成本重抽，魔盒在抽奖前预检**装备、消耗品、材料、专业材料、宠物、时装**六栏各至少 **2 个空格**（固定 `N=2`，不随幸运值或批量次数加倍）；不满足时直接回 `0x02`、不扣盒与钥匙。通过预检后扣除魔盒与 `[sealing removal item]` 钥匙，放不下的奖励及幸运加倍额外份数统一转**永不过期系统邮件**。

### 3.2 PVF 成本字段作用域界定
为避免把商店兑换价误判为开罐/开包材料（新·金角银角 5 商品与封弊者罐 `10004331` 实践结论）：

| PVF 字段 | 权威作用域 | 消费方 |
|---|---|---|
| `[need material]` | **仅 NPC 商店购买成本** | `PvfNpcShopDefinitionSource`（`0x0015` 购买时扣除）；`PvfPackageOpeningDefinitionSource` **不再**将其投影为开启材料 |
| `[lottery use cost]` | 袖珍罐开启金币费用 | `LotteryOpeningDomainService`（与扣罐同事务扣除，如传说金银角罐 700 万金币） |
| `[sealing removal item]` | 魔盒（`[random upgradable legacy]`）开启钥匙材料 | `PvfPackageOpeningDefinitionSource` 与魔盒开启事务 |
| `[lottery use need item]` | 抽奖专用开启材料 | 当前保留显式诊断并失败关闭，未验证前不开放 |

> 历史内容修补记录：封弊者袖珍罐 `10004331`（走 `0x00A0`）原 PVF 声明了未定义材料 `[need material] 10086503 6`，已通过 `PvfSaoTowerEntrancePatch --sao-pot` 移除该条件并保留 6 项原奖池；主动开包仍严格做满包拒开、不邮寄。

## 4. 活动副本特色宝箱与奖励语义

- **封印的藏宝地（DGN 3557，活动 2331，`#154`）**：
  - 入口经 `NOTI-0x033F`（`category=0, contentId=3557`），最低 70 级单人固定难度 2，所有 `[spicies dungeon]` 地图免疲劳；门票优先扣免费活动票 `10003235`、不足回退普通票 `10003196`（只扣一种，不增独立每日 3 次限制）。
  - 四元素封印（暗/火/光/水精灵）解锁状态直接派生自运行聚合已提交击杀记录，中央 `(2,2)` 与相邻四房**双向**校验对应元素，未解封禁止通行且封印石不可销毁。
  - **中央宝箱 `15150`**：走既有声明物件掉落（DGN group 0 `10003717 / weight 3500`，名义 35% 允许空掉落），创建房间时冻结并关联物件索引，**服务端在 `15150` 销毁事务提交前拒绝拾取其地面奖励**。白金宝箱 `10003717`（可交易）与 `10003195`（免费）走 `0x00A0` 通用开包，各为 1 抽、147 项、总权重 100,000。
- **新·金角银角（DGN 4123，活动 2332，`#155`）**：
  - 最低 50 级单人免疲劳无门票，每角色每本服日切周期（北京时间 06:00）3 次，复用 `character_daily_counters`；入场扣次与运行创建同事务，变更时同步 `NOTI-0x042B`（4B：`u16 0 + u16 已用`）、`NOTI-0x0227`（绝对剩余数）并覆盖完整角色状态中的 `4123` 条目防回滚显示。
  - 怪物独立掉落碎片 `490001570` 与罐子；吟荷 `20152` 商店用碎片兑换复活币包 `490001565`（5 碎片，0 开启费）、普通银/金角罐 `490001561/562`（各 10 碎片，0 开启费）、传说银/金角罐 `490001563/564`（各 99 碎片，各 700 万金币开启费），**购买与开启为两个独立事务**，碎片归零后已购商品仍可正常开启。

## 5. 代码与测试映射

- **实现路径**：翻牌在 `Application/World/Card*` + `ClearReward*` + `Protocol/Game/CardReward/`；袖珍罐与魔盒/礼包在 `Application/Inventory/{LotteryOpeningDomainService,PackageOpeningDomainServices,PackageOpeningRuleService}` + `Infrastructure/Content/PvfPackageOpeningDefinitionSource` + `Protocol/Game/{LotteryOpening,PackageOpening,MagicBoxSingleOpening,MagicBoxBatchOpening}/`；藏宝地与金银角在 `Application/World/{SealedTreasure*,GoldSilverHorn*}`。
- **测试覆盖**：`ClearRewardArchiveTests`、`LotteryOpeningTests`、`PackageOpeningTests`、`OpeningCapacityRegressionTests`、`SealedTreasureRunTests`、`SealedTreasureTests`、`GoldSilverHorn*` 及对应协议编解码与事务回滚回归。

## 6. 证据与参考

- 翻牌与契约关联：`eacd6d279731:Docs/DropRates.md`、`eacd6d279731:Document/PartyCardReveal-20260918.md`、`eacd6d279731:Document/组队通关回城与翻牌修复-20260921.md`、`eacd6d279731:Document/黄金卡牌免费翻实施与验收.md`、`Document/黑钻翻牌.md`、[black-diamond.md](../contracts/black-diamond.md)
- 袖珍罐与魔盒：`eacd6d279731:Document/开罐子基础功能任务-20260922.md`、`eacd6d279731:Document/罐子定义启动缓存-20260922.md`、`Document/罐子随机抽取-20260922.md`、`eacd6d279731:Document/普通袖珍罐打开与奖励投递-20260922.md`、`Document/普通开罐A21回包越界修复-20260922.md`、`eacd6d279731:Document/双倍袖珍罐实施与验收-20260922.md`、`eacd6d279731:Document/双倍开罐续购累计上限-20260923.md`、`eacd6d279731:Document/开罐计数0353临时实验-20260922.md`、`eacd6d279731:Document/0353购买提示异常-issue.md`、`eacd6d279731:Document/SaoPotOpening-20261015.md`、`Document/Verification/H16-magic-box-no-room-20261001.md`
- 藏宝地与金银角：`eacd6d279731:Document/SealedTreasure-20261019.md`、`eacd6d279731:Document/SealedTreasure-CenterExit-Fix-20261019.md`、`eacd6d279731:Document/SealedTreasure-Research-20261019/README.md`、`Document/GoldSilverHorn-20261019.md`、`eacd6d279731:Document/GoldSilverHorn-Research-20261019/rewards.md`
- 协议资料：[0x001B.md](../../../protocol/game/client-to-server/0x001B.md)、[CMD-0x001B.md](../../../protocol/game/server-to-client/CMD-0x001B.md)、[0x0045.md](../../../protocol/game/client-to-server/0x0045.md)、[0x0046.md](../../../protocol/game/client-to-server/0x0046.md)、[0x0047.md](../../../protocol/game/client-to-server/0x0047.md)、[0x00A0.md](../../../protocol/game/client-to-server/0x00A0.md)、[0x00D0.md](../../../protocol/game/client-to-server/0x00D0.md)、[0x0450.md](../../../protocol/game/client-to-server/0x0450.md)、[NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md)、[NOTI-0x0353.md](../../../protocol/game/server-to-client/NOTI-0x0353.md)
