---
id: domain.drops.overview
title: 掉落、翻牌与开罐总览
layer: domain
domain: drops
status: active
protocols:
  - 0x0015
  - 0x001B
  - 0x0027
  - 0x002B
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
  - NOTI-0x001D
  - NOTI-0x0023
  - NOTI-0x0026
  - NOTI-0x0227
  - NOTI-0x023F
  - NOTI-0x033F
  - NOTI-0x0353
  - NOTI-0x042B
code_roots:
  - Server/src/Dfo.Server.Abstractions/Content/DropRateContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/ClearRewardContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/PackageOpeningContent.cs
  - Server/src/Dfo.Server.Abstractions/World/IMonsterDropDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDropRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDropMaterializationRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/ICardRewardDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/ILotteryOpeningDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/IPackageOpeningDomainServices.cs
  - Server/src/Dfo.Server.Application/World/MonsterDropDomainService.cs
  - Server/src/Dfo.Server.Application/World/DropRuleService.cs
  - Server/src/Dfo.Server.Application/World/DropMaterializationRuleService.cs
  - Server/src/Dfo.Server.Application/World/CardRewardDomainService.cs
  - Server/src/Dfo.Server.Application/World/ClearRewardRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/LotteryOpeningDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/PackageOpeningDomainServices.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfDropRateTableSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfClearRewardRateSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPackageOpeningDefinitionSource.cs
  - Server/src/Dfo.Server.Protocol/Game/GroundPickup
  - Server/src/Dfo.Server.Protocol/Game/CardReward
  - Server/src/Dfo.Server.Protocol/Game/LotteryOpening
  - Server/src/Dfo.Server.Protocol/Game/PackageOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxSingleOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxBatchOpening
evidence:
  - eacd6d279731:Docs/DropRates.md
  - eacd6d279731:Document/掉落生成边界.md
  - eacd6d279731:Document/掉落来源实施方案.md
  - eacd6d279731:Document/掉落内部切分与证据清单.md
  - eacd6d279731:Document/掉落抽取倍率.md
  - eacd6d279731:Document/Extra掉落机制.md
  - eacd6d279731:Document/怪物声明掉落规则.md
  - eacd6d279731:Document/独立掉落规则.md
  - eacd6d279731:Document/世界掉落规则.md
  - eacd6d279731:Document/场景物件掉落规则.md
  - eacd6d279731:Document/任务敌人掉落规则.md
  - eacd6d279731:Document/任务助手掉落加成.md
  - Document/DimensionDungeonDropPolicy-20261010.md
  - eacd6d279731:Document/掉落重构与任务助手后续计划/README.md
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

# 掉落、翻牌与开罐总览

本域负责服务端所有随机与声明型战利品产出的裁决，涵盖地下城怪物/APC/场景物件掉落生成与拾取、全局抽取倍率与容量截断、通关翻牌结算，以及袖珍罐、魔盒（封印之锁）与特色宝箱的开启投递。

## 边界与职责

- **负责**：
  - 地下城各类掉落来源的解析、启动缓存、随机流分流、抽取规则与地面物实例化截断（普通、Extra、怪物声明、指定怪物独立、世界、场景物件、任务敌人、融合异界、深渊等）。
  - 地面物拾取事务（`CMD 0x002B`）与场景物件破坏后的个人任务队列领取。
  - 通关翻牌（免费牌、黄金付费牌、免费金牌、黑钻额外奖励与组队共同展示）的结算冻结与领取事务。
  - 袖珍罐（`CMD 0x001B`）、礼包（`CMD 0x00A0`）与魔盒（`CMD 0x00D0` / `CMD 0x0450`）的内容解析、缓存、容量预检、费用扣除与原子发奖。
  - 封印的藏宝地（DGN 3557）中央宝箱与新·金角银角（DGN 4123）袖珍罐兑换/开启的奖励边界。
- **不负责**：
  - 契约订阅期限存储与每日用量额度归属，由 [契约系统](../contracts/README.md)（含 [黑钻会员](../contracts/black-diamond.md)）负责，本域仅消费其资格与扣次服务。
  - 任务状态机与进度推进，由 [任务系统](../quest/README.md) 负责，本域仅按角色 ID 读取进行中任务与缺材集合。
  - 主背包分区、槽位布局与装备实例持久化，由 [背包与物品](../inventory/README.md) 负责。
  - 爆率活动排期与 GM 托管配置，由 [活动系统](../activities/README.md) 负责，本域仅经 `IDropDrawMultiplierDomainService` 读取当次倍率快照。
  - 副本通用入场、房间切换与死亡生命周期，由 [地下城系统](../dungeon/README.md) 负责。

## 核心概念与不变量

1. **多源并行而非单棵决策树**：一次怪物生成会并行运行多个互不排斥的来源（Extra/普通、怪物声明、独立表、世界表、异界等），各源独立派生随机流、结果汇入同一列表；「不掉东西」是所有来源均未命中的结果，而非单独分支。
2. **创建期冻结、只读生成**：房间 `Cell` 首次创建时分别调用一次 `GenerateGroundAsync`（每怪一次）和每名参与者各一次 `GeneratePersonalAsync`，将结果冻结到 `PendingLoot`；生成过程只读，不扣额度、不写背包、不分配地面编号。怪物死亡、重访房间或重发报文时均复用已固化列表，不重抽。
3. **归属与投递方式正交**：`OwnerCharacterId`（归属角色或共享）与投递方式（`Ground` 落地拾取 vs `DirectQuestItem` 死亡/破坏直接入包）彼此独立。PVF 的 `independent_drop` 是一种产出来源，不等同于个人拾取隔离。
4. **统一倍率与显式协议容量边界**：抽取倍率（`DropDrawMultipliers`，1..100 整数）采用「原本抽 K 次 → 独立重抽 K×N 次」的本服策略，**只覆盖地面可拾取产出**，不作用于翻牌、开罐、直发任务物或结算奖励。落地物超限时由 `DropMaterializationRuleService` 统一按协议能力截断（单次击杀 255、单房物件 255、整局地面编号 u16 上限约 65535），截断靠后轮次并记告警，不合并也不分帧。
5. **原子事务边界**：拾取、翻牌、开罐、开魔盒的扣除（源物品/金币/钥匙/契约次数）与发奖必须在同一领域事务内提交；除魔盒经 6 栏预检后允许溢出转永不过期系统邮件外，普通开罐、翻牌与普通开包任一奖励无法入包时整单回滚并释放预留。
6. **证据分层与禁抄上游编造**：权威顺序为「客户端反汇编/实机 > A21 PVF > 70 服务端静态参考 > 上游源码」。已查明上游 `ServerS4A21` 在装备池（误读 `ItemDictionary.etc`）、稀有度分母/组索引、材料硬编码与堆叠物过滤存在五处编造，本仓一律不沿用。

## 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| [loot-and-rates.md](loot-and-rates.md) | `active` | 地下城掉落分层模型、四道闸与上游禁抄项、各产出来源规则、任务助手加成、异界/深渊策略、抽取倍率与容量截断 |
| [jars-and-cards.md](jars-and-cards.md) | `active` | 通关翻牌（普通/黄金/免费金牌/黑钻/组队）、袖珍罐（启动缓存/随机/62B 修复/双倍与 30 次上限/`0x0353`）、魔盒预检与藏宝地/金银角奖励 |

## 关联协议

> 字段偏移、宽度与抓包样本以 `protocol/` 为准，此处仅列本域消费关系。另见通用物品效果流程 [flow-item-effects.md](../../../protocol/patterns/flow-item-effects.md)。

| 协议号 | 方向 / 形态 | 在本域中的用途 | 协议资料 |
|---|---|---|---|
| `NOTI-0x001D` | S2C NOTI | 房间描述（`START_MAP`），携带房间内预生成地面物与物件关联奖励（条数 u8 上限 255） | [NOTI-0x001D.md](../../../protocol/game/server-to-client/NOTI-0x001D.md) |
| `NOTI-0x0026` | S2C NOTI | 怪物/APC 死亡掉落通知（每条 48B 掉落记录，条数 u8 上限 255，金币 `itemId=0`） | [NOTI-0x0026.md](../../../protocol/game/server-to-client/NOTI-0x0026.md) |
| `0x0027` | C2S CMD | 怪物死亡与场景物件破坏上报（物件仅含模板代码无实例 ID，驱动个人任务物件队列领取） | [0x0027.md](../../../protocol/game/client-to-server/0x0027.md) |
| `0x002B` | C2S / S2C CMD | 地面物品拾取（`GET_ITEM`），含预占、入包/入金币与史诗/掷骰分支 | [0x002B.md](../../../protocol/game/client-to-server/0x002B.md) |
| `NOTI-0x0023` | S2C NOTI | 通关结算与三组翻牌预览（免费牌按队伍槽位全员写入、付费牌、黑钻第三组） | [NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md) |
| `0x0045` / `0x0046` | C2S / S2C | 通关翻牌阶段流转与参与者队伍槽位版式（不携带奖励内容） | [0x0045.md](../../../protocol/game/client-to-server/0x0045.md) · [0x0046.md](../../../protocol/game/client-to-server/0x0046.md) |
| `0x0047` | C2S / S2C CMD | 翻牌选择与发奖确认（免费牌附赠黑钻奖励、付费牌支持免费金牌扣次、组队全员确认后广播） | [0x0047.md](../../../protocol/game/client-to-server/0x0047.md) |
| `0x001B` | C2S / S2C CMD | 袖珍罐开启（`USE_LOTTERY_ITEM`：4B 请求 `mode+slot`，62B 成功响应，mode 0 普通 / mode 1 双倍） | [0x001B.md](../../../protocol/game/client-to-server/0x001B.md) · [CMD-0x001B.md](../../../protocol/game/server-to-client/CMD-0x001B.md) |
| `0x00A0` | C2S / S2C CMD | 普通礼包/宝箱开启（如白金宝箱、复活币包、封弊者罐 `10004331`） | [0x00A0.md](../../../protocol/game/client-to-server/0x00A0.md) |
| `0x00D0` / `0x0450` | C2S / S2C CMD | 魔盒（封印之锁）单开与批量开启（满包统一回 `0x02`，通过 6 栏预检后溢出转邮件） | [0x00D0.md](../../../protocol/game/client-to-server/0x00D0.md) · [0x0450.md](../../../protocol/game/client-to-server/0x0450.md) |
| `0x036F` | C2S / S2C CMD | 魔王契约八槽快照（翻免费金牌 slot 0、双倍开罐 slot 1 后随投影同步用量） | [0x036F.md](../../../protocol/game/client-to-server/0x036F.md) · [CMD-0x036F.md](../../../protocol/game/server-to-client/CMD-0x036F.md) |
| `NOTI-0x0353` | S2C NOTI | 开罐计数购买提示（生产保持 `0/0`，不作为服务端准入依据，遗留 `#122`） | [NOTI-0x0353.md](../../../protocol/game/server-to-client/NOTI-0x0353.md) |
| `NOTI-0x000E` / `NOTI-0x023F` | S2C NOTI | 拾取、翻牌、开罐与物件任务发放后的绝对库存/金币投影与任务进度通知 | [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) · [NOTI-0x023F.md](../../../protocol/game/server-to-client/NOTI-0x023F.md) |
| `0x0015` / `NOTI-0x033F` / `NOTI-0x042B` / `NOTI-0x0227` | C2S / S2C | 金银角商店兑换购买与藏宝地/金银角活动入口、每日次数同步 | [0x0015.md](../../../protocol/game/client-to-server/0x0015.md) · [NOTI-0x033F.md](../../../protocol/game/server-to-client/NOTI-0x033F.md) · [NOTI-0x042B.md](../../../protocol/game/server-to-client/NOTI-0x042B.md) · [NOTI-0x0227.md](../../../protocol/game/server-to-client/NOTI-0x0227.md) |

## 代码落点

| 层级 | 核心文件 / 目录 | 职责 |
|---|---|---|
| **Abstractions** | `Server/src/Dfo.Server.Abstractions/Content/{DropRate,DropItemPool,ExtraDrop,IndependentDrop,MonsterDeclaredDrop,WorldDrop,ClearReward,PackageOpening}Content.cs`<br>`Server/src/Dfo.Server.Abstractions/World/{IMonsterDropDomainService,IDropRuleService,IDropMaterializationRuleService,IObjectDropRuleService,IQuestEnemyDropDomainService,ICardRewardDomainService,IClearRewardRuleService,ICardFlipCostDomainService}.cs`<br>`Server/src/Dfo.Server.Abstractions/Inventory/{ILotteryOpeningDomainService,IPackageOpeningDomainServices}.cs` | 掉落、翻牌、开罐/开盒内容模型与领域/规则服务契约 |
| **Application** | `Server/src/Dfo.Server.Application/World/{MonsterDropDomainService,MonsterDropDomainService.Sources,DropRuleService,ExtraDropRuleService,MonsterDeclaredDropRuleService,IndependentDropRuleService,WorldDropRuleService,ObjectDropRuleService,QuestEnemyDropDomainService,DimensionDungeonRuleService,DropMaterializationRuleService,DropBenefitSources}.cs`<br>`Server/src/Dfo.Server.Application/World/{CardRewardDomainService,ClearRewardRuleService,CardFlipDomainService,CardFlipCostDomainService,DungeonRunStore.Card,DungeonRunStore.GroundDrop}.cs`<br>`Server/src/Dfo.Server.Application/Inventory/{LotteryOpeningDomainService,PackageOpeningDomainServices,PackageOpeningRuleService,OpeningEffectPlanRuleService}.cs`<br>`Server/src/Dfo.Server.Application/World/{SealedTreasureDomainService,SealedTreasureRuleService,GoldSilverHornDomainService,GoldSilverHornRuleService}.cs` | 多源掉落编排、纯抽取规则、容量截断、翻牌/免费金牌/黑钻结算、开罐/开盒事务与活动图奖励规则 |
| **Infrastructure** | `Server/src/Dfo.Server.Infrastructure/Content/Pvf{DropRateTable,DropItemPool,ExtraDropContent,MonsterDeclaredDropTable,IndependentDropTable,WorldDropTable,DungeonRoomDrop,ClearRewardRate,DimensionDungeonContent,PackageOpeningDefinition}Source.cs` | A21 PVF 掉落表、物品池、物件声明、翻牌表、罐子/礼包定义的解析与启动只读缓存 |
| **Protocol** | `Server/src/Dfo.Server.Protocol/Game/{GroundPickup,DropMaterialization,CardReward,LotteryOpening,PackageOpening,MagicBoxSingleOpening,MagicBoxBatchOpening}/`<br>`Server/src/Dfo.Server.Protocol/Game/StateSynchronization/LotteryCounterEntryParticipant.cs` | 拾取、容量能力声明、翻牌编解码与组队广播、开罐 62B 编码、魔盒单开/批量及 `0x0353` 投影 |

## 持久化与表归属

- **运行态内存聚合（无独立掉落表）**：房间 `PendingLoot`、场景地面物 `GroundItems`、整局 u16 地面编号计数器与通关翻牌状态全部归副本运行聚合（`DungeonRunStore.GroundDrop.cs` / `DungeonRunStore.Card.cs`）持有，随副本实例生命周期创建与清理。
- **跨域表消费**：
  - 物品与金币落账写入背包/角色资产表（归属 [inventory](../inventory/README.md) 与 [character](../character/README.md)）。
  - 免费金牌（`premium_free_gold_card_used`）、双倍开罐（`lottery_double_reward_used` / `lottery_double_reward_total_used`）与金银角入场次数均复用 `character_daily_counters`（归属 [contracts](../contracts/README.md) / 额度域，本域仅经领域接口扣减）。
  - 爆率活动倍率配置存于 `event_configuration`（归属 [activities](../activities/README.md)）。

## 已知边界与待决事项

- **`#124` 掉落重构保留缺口**：`#23` 个人地面掉落可见性与拾取隔离尚未完成双客户端验证；普通表分母、`(r)itemdropinfo_control.etc` 金币控制、`[item drop rarity control]`、`[drop upgrade rarity]` 及 `[drop bonus of dungeon level increase]` 尚未接入；深渊与异界外部池（A21 `independentdrop.lst` 为空）仍为后置能力。
- **`#128` 独立掉落第 16 字段**：原始第 16 过滤字段保留未筛选；A21 缺失物品引用 `10150672` 保持告警跳过不重抽。
- **`#125` 任务助手掉落加成**：个人概率下限与共享缺材追加数量已完成代码与自动化验证，仍待部署与实机验收。
- **场景物件个人任务提示**：单人/组队入包已实机验收，但头顶获得物品提示未闭环；且 A21 破坏报文无实例 ID，模型边界无法做同模板实例级去重。
- **`#122` `NOTI-0x0353` 提示口径**：客户端固定“8次/30次”文案与实际递增口径不一致，当前固定下发 `0/0` 兼容投影。
- **开罐与魔盒未支持项**：`[lottery use need item]` 抽奖材料、多件/时装/宠物型普通袖珍罐结果仍按显式诊断失败关闭；普通袖珍罐无满包转邮件策略。
- **组队翻牌边界**：中途离场导致剩余成员全部完成免费确认时，主动下行广播尚未接入离场路径；付费牌组队精确展示节奏缺双人实包。

## 历史证据回链

- 掉落总览与档案取证：`eacd6d279731:Docs/DropRates.md`、`eacd6d279731:Document/掉落生成边界.md`、`eacd6d279731:Document/掉落来源实施方案.md`、`eacd6d279731:Document/掉落内部切分与证据清单.md`、`eacd6d279731:Document/掉落重构与任务助手后续计划/README.md`
- 各掉落来源与倍率：`eacd6d279731:Document/掉落抽取倍率.md`、`eacd6d279731:Document/Extra掉落机制.md`、`eacd6d279731:Document/怪物声明掉落规则.md`、`eacd6d279731:Document/独立掉落规则.md`、`eacd6d279731:Document/世界掉落规则.md`、`eacd6d279731:Document/场景物件掉落规则.md`、`eacd6d279731:Document/任务敌人掉落规则.md`、`eacd6d279731:Document/任务助手掉落加成.md`、`Document/DimensionDungeonDropPolicy-20261010.md`
- 翻牌与黑钻/金牌：`eacd6d279731:Document/PartyCardReveal-20260918.md`、`eacd6d279731:Document/组队通关回城与翻牌修复-20260921.md`、`eacd6d279731:Document/黄金卡牌免费翻实施与验收.md`、`Document/黑钻翻牌.md`
- 袖珍罐、魔盒与特色宝箱：`eacd6d279731:Document/开罐子基础功能任务-20260922.md`、`eacd6d279731:Document/罐子定义启动缓存-20260922.md`、`Document/罐子随机抽取-20260922.md`、`eacd6d279731:Document/普通袖珍罐打开与奖励投递-20260922.md`、`Document/普通开罐A21回包越界修复-20260922.md`、`eacd6d279731:Document/双倍袖珍罐实施与验收-20260922.md`、`eacd6d279731:Document/双倍开罐续购累计上限-20260923.md`、`eacd6d279731:Document/开罐计数0353临时实验-20260922.md`、`eacd6d279731:Document/0353购买提示异常-issue.md`、`eacd6d279731:Document/SaoPotOpening-20261015.md`、`Document/Verification/H16-magic-box-no-room-20261001.md`、`eacd6d279731:Document/SealedTreasure-20261019.md`、`eacd6d279731:Document/SealedTreasure-CenterExit-Fix-20261019.md`、`eacd6d279731:Document/SealedTreasure-Research-20261019/README.md`、`Document/GoldSilverHorn-20261019.md`、`eacd6d279731:Document/GoldSilverHorn-Research-20261019/rewards.md`
