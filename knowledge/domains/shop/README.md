---
id: domain.shop.overview
title: 商城系统总览
layer: domain
domain: shop
status: active
protocols:
  - 0x0015
  - 0x0016
  - 0x001B
  - 0x003F
  - 0x0040
  - 0x0041
  - 0x0052
  - 0x0053
  - 0x0054
  - 0x0055
  - 0x0056
  - 0x0057
  - 0x0058
  - 0x0088
  - 0x00A0
  - 0x00D0
  - 0x00D7
  - 0x0128
  - 0x0129
  - 0x0195
  - 0x0207
  - 0x0218
  - 0x02CC
  - 0x032E
  - 0x032F
  - 0x0330
  - 0x0450
  - 0x049A
  - NOTI-0x000E
  - NOTI-0x0035
  - NOTI-0x0042
  - NOTI-0x0044
  - NOTI-0x004E
  - NOTI-0x004F
  - NOTI-0x0050
  - NOTI-0x0051
  - NOTI-0x0053
  - NOTI-0x0054
  - NOTI-0x0117
  - NOTI-0x0118
  - NOTI-0x01F7
  - NOTI-0x02E8
  - NOTI-0x02E9
  - NOTI-0x0353
  - NOTI-0x0474
code_roots:
  - Server/src/Dfo.Server.Protocol/Game/CeraShopPurchase
  - Server/src/Dfo.Server.Protocol/Game/CeraShopRecipient
  - Server/src/Dfo.Server.Protocol/Game/GenCeraTicket
  - Server/src/Dfo.Server.Protocol/Game/BuyItem
  - Server/src/Dfo.Server.Protocol/Game/SellItem
  - Server/src/Dfo.Server.Protocol/Game/ShopPurchaseCount
  - Server/src/Dfo.Server.Protocol/Game/SecretShop
  - Server/src/Dfo.Server.Protocol/Game/EpicPieceShop
  - Server/src/Dfo.Server.Protocol/Game/PackageOpening
  - Server/src/Dfo.Server.Protocol/Game/AvatarPackageOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxSingleOpening
  - Server/src/Dfo.Server.Protocol/Game/MagicBoxBatchOpening
  - Server/src/Dfo.Server.Protocol/Game/LotteryOpening
  - Server/src/Dfo.Server.Protocol/Game/VendingMachine
  - Server/src/Dfo.Server.Protocol/Game/HotDeal
  - Server/src/Dfo.Server.Protocol/Game/CrystalContract
  - Server/src/Dfo.Server.Protocol/Game/PrivateStore
  - Server/src/Dfo.Server.Application/Inventory
  - Server/src/Dfo.Server.Application/World
  - Server/src/Dfo.Server.Infrastructure/Content
  - Server/src/Dfo.Server.Persistence/Inventory
  - Server/src/Dfo.Server.Persistence/Accounts
  - Server/src/Dfo.Server.GmWeb/GmCeraEndpoints.cs
evidence:
  - eacd6d279731:Document/CeraShop-PhysicalPurchase-20260909.md
  - eacd6d279731:Document/CeraShop-FeedbackFix-20260909.md
  - Document/CeraShop-AbilityCase-20260909.md
  - Document/达人与霸王商城购买闭环.md
  - Document/NameTagShop-20261020.md
  - Document/NpcShop-20260909.md
  - Document/Package-Opening-20260909.md
  - eacd6d279731:Document/0353购买提示异常-issue.md
  - eacd6d279731:Document/tasks/pvf-package-content-340/README.md
  - protocol/patterns/flow-npc-shop.md
  - protocol/patterns/flow-package-opening.md
updated: 2026-12-13
---

# 商城系统总览

本域覆盖游戏内所有面向玩家的商品交易、点券/货币结算、契约与外观直购、礼包与开箱结算，以及各类 NPC/副本/摊位商店入口。子专题：[玩家面交交易与个人商店](trade-and-private-store.md)。

## 域边界与子系统划分

| 子系统 | 职责边界 | 核心结算资产 |
| --- | --- | --- |
| **CERA 点券商城 (`CeraShop`)** | 商城目录商品购买、装扮期限与属性选择、名称装饰卡直购、契约续期（达人/霸王/魔王/晶之契约）、赠礼收件人校验、网页票据（黑钻）应答、账号限购组同步 | 三类点券（欢乐代币券/代币券/点券）、金币、账号契约/限购组、背包/装扮/宠物容器 |
| **NPC 商店与限购 (`NpcShop`)** | 城镇/活动 NPC 买卖、职业页/材料/混合支付、账号/角色限购计数、按玩法扩展的准入/计数域/替代货币（`INpcShopParticipant` / `INpcShopCounterScope` / `INpcShopPriceContribution`） | 金币、材料堆叠、背包与装备容器、`npc_shop_purchase_counts` |
| **地下城秘密商店 (`SecretShop` / `EpicPieceShop`)** | 普通副本通关后的德利拉/加百利出场抽签、按角色绑定的运行时货单与购买事务；史诗碎片交易加百利的选品、换料与成交 | 副本实例运行时货单、金币、支付道具、史诗碎片 |
| **礼包与开箱 (`PackageOpening` / `MagicBox` / `Lottery`)** | `[cera package]` 商城直展，以及背包内魔盒（单开/批量）、普通/自选礼包、装扮礼包、抽奖罐开启 | 来源礼包/钥匙、背包/装备/装扮/宠物实例、赛丽亚幸运值（`seria_luck_value`） |
| **衍生商店与玩家摊位** | 活动限时特卖（`HotDeal`）、自动贩卖机（`VendingMachine`）、城镇个人商店/摆摊（`PrivateStore`）、GM 点券发放（`GmCera`） | 点券/代币、摊位与区域广播、GM 审计记录 |

**域外边界**：拍卖行（`Auction` / `AuctionService`）与面对面玩家交易（`Trade`）归入独立交易域；活动商店的开放窗口由活动域 `IContentGate` 与托管活动声明控制。

## 现行核心机制与数据流

### 1. CERA 点券商城购买与同步
- **权威报价**：所有商品价格、物品定义、期限档位与选项均由 `PvfCeraShopDefinitionSource` 从当前挂载 PVF（`etc/cerashop.etc` 及关联装备/技能表）读取，不采信客户端自报价格。
- **扣款优先级与事务**：普通支付按 `欢乐代币券 → 代币券 → 点券` 顺序扣减，声明仅点券或券类时按商品限制校验，金币价一并检查；扣款、限购组记录、契约续期与全部发货在单一 SQLite 事务内提交，任一条目非法或空间不足整笔回滚。
- **装扮与名称装饰卡**：装扮同时支持装备内联 `[avatar select ability]` 与公共表 `skill/abilitydatas.dat`（`[ability case index]`），按声明 ID 原样校验；名称装饰卡（`[equipment type] [name tag]`）直接激活并写入 `characters.name_tag_item_id` / `name_tag_expire_time`（同款续期、换款覆盖），经 `CharacterUserStateProjection` 发送完整 `USERINFO`（`NOTI 0x0002`）刷新本人与周围可见玩家。
- **契约直购**：霸王（type 22）、达人（type 27）从 `premiumlist_new.etc` 关联项与时长，魔王契约与晶之契约（`0x0218`）走对应契约领域服务；均从 `max(当前时刻, 原到期时刻)` 续期，直接登记账号权益而不入包，提交后按序回包 `CMD 0x0040`、余额 `NOTI 0x0035`、契约通知 `NOTI 0x0042` 与受影响容器 `NOTI 0x000E`。
- **黑钻票据（`CMD 0x0041`）**：当前返回失败信封并附 `NOTI 0x01F7` 提示“黑钻网页服务暂未开放”。因 A21 客户端 `0x0041` 失败路径不清理商城等待标记（`+0x20C20`），需配套客户端兼容插件 `0150_CeraTicketFailureFix.dll`。

### 2. NPC 商店买卖与扩展点
- **命令流**：`BuyItemHandler → GameBuyItemCommand → INpcShopDomainService → NpcShopPurchaseCompleted`；`NpcShopRuleService` 先预演整笔扣材料与入包（允许利用已有同类堆叠剩余容量，但部分可容纳仍整笔拒绝），确认无误后在单事务内更新金币、材料、商品与 `npc_shop_purchase_counts`。
- **限购与重置**：限购按 PVF 账号/角色范围计数，账号限购由账户排他命令串行化；仅在存在独立 `[reset daily purchase item]` 声明时按日界重置。
- **玩法接入**：活动或专项玩法通过 `INpcShopParticipant`（准入）、`INpcShopCounterScope`（按期次隔离计数）和 `INpcShopPriceContribution`（替代货币）介入，不修改商店主干逻辑。
- **按职业分页**：`[use category]` 声明商店如何划分商品页，`basic job` 与决斗场的 `pvp job` 都按职业 ID 分页（如决斗场商人爱莎的 `itemshop/chobung.shp`），`expert job` 按副职业与等级分页；`OfferedItems` 只向玩家开放其职业相符的页。未知的分类标签或售卖条件一律拒绝解析，避免退化成不受限的商品列表。

### 3. 地下城秘密商店与史诗碎片交易
- **加百利秘密商店**：普通副本通关结算在 `NOTI 0x001F` 后发 `NOTI 0x0117`（指定 NPC，1000 德利拉 / 1002–1004 加百利），命中加百利时追加 `NOTI 0x0118` 商品列表（每条 22 字节）。客户端开闭窗上报 `CMD 0x0129`（仅遥测），购买走 `CMD 0x0128`（8 字节：`itemId + count`），服务端按副本实例与角色绑定的运行时货单校验库存与货币并在单写单元内结算。
- **史诗碎片交易加百利**：由 `EpicPieceShop` 切片处理 `NOTI 0x02E8`/`0x02E9` 出现与材料推送，以及 `CMD 0x032E`/`0x032F`/`0x0330` 选品、变更与成交。

### 4. 礼包与开箱边界
- **商城购买直接展开**：非 Service 的 `[cera booster]` 在报价时按 `[booster info]` 权重抽取奖励，原包不入背包。物品顶层 `[impossible contents] gift` 禁止赠礼。商品 5308–5312 的展开、禁赠和装扮栏不足由真 PVF 测试覆盖，5308、5309 已在 A21 实机确认每包直接交付 8 件装扮和 1 件装备。见 [0x0040 购买记录](../../../protocol/game/client-to-server/0x0040.md)。
- **三条独立领域服务**：魔盒（`IMagicBoxOpeningDomainService`，`0x0450`/`0x00D0`）、普通/自选礼包（`IPackageOpeningDomainService`，`0x00A0`）、装扮礼包（`IAvatarPackageOpeningDomainService`，`0x0207`），另配抽奖罐入口（`0x001B`）。详见 [礼包开启流程](../../../protocol/patterns/flow-package-opening.md)。
- **事务与回包顺序**：来源消耗、奖励实体/宠物/契约、赛丽亚幸运值在同一事务提交；成功严格按 `CMD ACK → 背包绝对更新 → 期限/宠物通知` 顺序投递，避免客户端魔盒扣减副作用失步。
- **PVF 修订状态**：`#340` 已在 `content:0.3.3-dev.1`（PVF SHA-256 `a97132dd...`）中借助 `Tool/PvfPackageContentRepair` 清理缺失奖励、补齐宠物种类、移除过期时间并删除 103 个空包；`#328` 针对 13,269 个礼包的 2,834 个开启缺陷已完成全量归类与架构收拢方案（详见下方边界）。

## 关联协议表

| 协议号 | 方向 | 名称 / 用途 | 协议页 |
| --- | --- | --- | --- |
| `0x003F` | C2S | CERA 点券余额查询 | [0x003F](../../../protocol/game/client-to-server/0x003F.md) |
| `0x0040` | C2S | CERA 商城购买（实体/装扮/契约/名称装饰卡/礼包直展） | [0x0040](../../../protocol/game/client-to-server/0x0040.md) |
| `0x0041` | C2S | CERA 网页票据（黑钻入口，当前返回不可用提示） | [0x0041](../../../protocol/game/client-to-server/0x0041.md) |
| `0x0088` | C2S | 商城赠礼收件人校验 | [0x0088](../../../protocol/game/client-to-server/0x0088.md) |
| `0x0218` | C2S | 晶之契约操作 | [0x0218](../../../protocol/game/client-to-server/0x0218.md) |
| `NOTI 0x0035` | S2C | 账号点券余额同步 | [NOTI-0x0035](../../../protocol/game/server-to-client/NOTI-0x0035.md) |
| `NOTI 0x0042` | S2C | 账号契约期限与状态同步（达人/霸王/魔王） | [NOTI-0x0042](../../../protocol/game/server-to-client/NOTI-0x0042.md) |
| `NOTI 0x0044` | S2C | 账号一次性 CERA 限购组同步 | [NOTI-0x0044](../../../protocol/game/server-to-client/NOTI-0x0044.md) |
| `NOTI 0x000E` | S2C | 背包/容器变更同步 | [NOTI-0x000E](../../../protocol/game/server-to-client/NOTI-0x000E.md) |
| `NOTI 0x01F7` | S2C | 服务端提示弹窗（黑钻不可用/入场拒绝共用） | [NOTI-0x01F7](../../../protocol/game/server-to-client/NOTI-0x01F7.md) |
| `0x0015` / `0x0016` | C2S | NPC 商店购买 / 出售 | [0x0015](../../../protocol/game/client-to-server/0x0015.md) · [0x0016](../../../protocol/game/client-to-server/0x0016.md) |
| `0x02CC` | C2S | NPC 商店限购计数查询 | [0x02CC](../../../protocol/game/client-to-server/0x02CC.md) |
| `NOTI 0x0117` / `0x0118` | S2C | 副本通关秘密商店 NPC 通知 / 加百利货单推送 | [NOTI-0x0117](../../../protocol/game/server-to-client/NOTI-0x0117.md) · [NOTI-0x0118](../../../protocol/game/server-to-client/NOTI-0x0118.md) |
| `0x0128` / `0x0129` | C2S | 加百利秘密商店购买 / 窗口开闭上报 | [0x0128](../../../protocol/game/client-to-server/0x0128.md) · [0x0129](../../../protocol/game/client-to-server/0x0129.md) |
| `0x032E`–`0x0330` | C2S | 史诗碎片商店选品 / 变更 / 完成 | [0x032E](../../../protocol/game/client-to-server/0x032E.md) · [0x032F](../../../protocol/game/client-to-server/0x032F.md) · [0x0330](../../../protocol/game/client-to-server/0x0330.md) |
| `NOTI 0x02E8` / `0x02E9` | S2C | 史诗碎片商店出现 / 材料列表 | [NOTI-0x02E8](../../../protocol/game/server-to-client/NOTI-0x02E8.md) · [NOTI-0x02E9](../../../protocol/game/server-to-client/NOTI-0x02E9.md) |
| `0x00A0` / `0x0207` | C2S | 普通与自选礼包开启 / 装扮礼包开启 | [0x00A0](../../../protocol/game/client-to-server/0x00A0.md) · [0x0207](../../../protocol/game/client-to-server/0x0207.md) |
| `0x00D0` / `0x0450` | C2S | 魔盒单个开启 / 魔盒批量开启 | [0x00D0](../../../protocol/game/client-to-server/0x00D0.md) · [0x0450](../../../protocol/game/client-to-server/0x0450.md) |
| `0x001B` / `NOTI 0x0353` | C2S / S2C | 抽奖罐开启 / 开罐购买提示计数（当前登录发 0/0） | [0x001B](../../../protocol/game/client-to-server/0x001B.md) · [NOTI-0x0353](../../../protocol/game/server-to-client/NOTI-0x0353.md) |
| `0x00D7` | C2S | 自动贩卖机抽取 | [0x00D7](../../../protocol/game/client-to-server/0x00D7.md) |
| `0x049A` / `NOTI 0x0474` | C2S / S2C | 活动限时特卖购买 / 特卖公告浮动条 | [0x049A](../../../protocol/game/client-to-server/0x049A.md) · [NOTI-0x0474](../../../protocol/game/server-to-client/NOTI-0x0474.md) |
| `0x0052`–`0x0058`, `0x0195` | C2S | 玩家个人商店（建摊、上架、进出、校验、购买） | [0x0052](../../../protocol/game/client-to-server/0x0052.md) · [0x0055](../../../protocol/game/client-to-server/0x0055.md) · [0x0057](../../../protocol/game/client-to-server/0x0057.md) · [0x0195](../../../protocol/game/client-to-server/0x0195.md) |
| `NOTI 0x004E`–`0x0051`, `0x0053`–`0x0054` | S2C | 个人商店开闭、改名、余量与区域列表广播 | [NOTI-0x004E](../../../protocol/game/server-to-client/NOTI-0x004E.md) · [NOTI-0x0053](../../../protocol/game/server-to-client/NOTI-0x0053.md) · [NOTI-0x0054](../../../protocol/game/server-to-client/NOTI-0x0054.md) |

## 服务端代码入口

- **协议切片**：
  - 点券商城：`Server/src/Dfo.Server.Protocol/Game/CeraShopPurchase/`、`CeraShopRecipient/`、`GenCeraTicket/`、`CrystalContract/`
  - NPC 与秘密商店：`Server/src/Dfo.Server.Protocol/Game/BuyItem/`、`SellItem/`、`ShopPurchaseCount/`、`SecretShop/`、`EpicPieceShop/`
  - 礼包与开箱：`Server/src/Dfo.Server.Protocol/Game/PackageOpening/`、`AvatarPackageOpening/`、`MagicBoxSingleOpening/`、`MagicBoxBatchOpening/`、`LotteryOpening/`
  - 衍生商店与摆摊：`Server/src/Dfo.Server.Protocol/Game/HotDeal/`、`VendingMachine/`、`PrivateStore/`
- **领域与规则服务**：
  - `Server/src/Dfo.Server.Application/Inventory/`：`CeraShopDomainService.cs`、`CeraShopRuleService.cs`、`CeraShopPurchaseGroupDomainService.cs`、`CeraShopPurchaseRestrictionDomainService.cs`、`NpcShopDomainService.cs`、`NpcShopRuleService.cs`、`NpcShopParticipation.cs`、`PackageOpeningDomainServices.cs`、`PackageOpeningRuleService.cs`、`VendingMachineDomainService.cs`
  - `Server/src/Dfo.Server.Application/World/`：`DungeonRunStore.SecretShop.cs`、`DungeonSecretShopRuleService.cs`、`DungeonRunStore.EpicPieceShop.cs`、`EpicPieceShopDomainService.cs`
  - `Server/src/Dfo.Server.Application/Administration/GmCeraDomainService.cs` 与 `Server/src/Dfo.Server.GmWeb/GmCeraEndpoints.cs`
- **PVF 内容源**：
  - `Server/src/Dfo.Server.Infrastructure/Content/`：`PvfCeraShopDefinitionSource.cs`、`PvfNpcShopDefinitionSource.cs`、`PvfDungeonSecretShopContentSource.cs`、`PvfEpicPieceShopContentSource.cs`、`PvfPackageOpeningDefinitionSource.cs`、`PvfVendingMachineDefinitionSource.cs`
- **持久化**：
  - `Server/src/Dfo.Server.Persistence/Accounts/SqliteAccountCeraPurchaseGroupTable.cs`
  - `Server/src/Dfo.Server.Persistence/Inventory/NpcShopPurchaseTable.cs`
  - `Server/src/Dfo.Server.Persistence/Administration/SqliteGmCeraPersistence.cs`
  - `Server/src/Dfo.Server.Persistence/Events/Features/HotDeal/SqliteHotDealPurchaseStore.cs`

## 已知边界与待拆分子主题清单

- **商城支付与增值服务边界**：购买券/时装券支付、限时宠物、黑钻网页权益仍拒绝或未开放；服务类道具（扩容/角色栏/技能栏/优惠券）在商城直购与礼包奖励间的统一发放（`#327` / `#328` 第 4 类）待收拢。
- **礼包全量修复待收尾**：`#328` 普查的 13 类问题中，第 1–8 类（宠物消耗品误判、字段重复、随机时装扩展、按职业分池、按类别选择、自选块修饰标签、`[cera package]` 背包展开）与第 13 类其他开箱入口（多重魔盒、限制魔方等，`#341`）需持续跟进，并将商城与开包的礼包内容源、奖励分类、特殊奖励解析收拢为单一事实源。
- **加百利秘密商店扩展**：基础出场抽签与按人货单购买已入代码；契约倍率/加槽、`[price random]` 浮价、`[event item]` 活动附加货物及多端组队实机验证待补齐。
- **客户端提示口径偏差**：`NOTI 0x0353` 客户端开罐提示文案固定为“8次/30次”且计数口径与实际 8 次额度不一致，服务端维持登录发 `0/0`、不将其作为开罐准入。
- **建议拆分的子主题页**：
  1. `cera-shop-purchase.md`（点券支付规则、契约与名称装饰卡、限购组与被拒商品清单）
  2. `npc-and-secret-shop.md`（NPC 商店扩展点、加百利秘密商店与史诗碎片交易）
  3. `package-and-box-opening.md`（三类礼包与魔盒协议/PVF 规则及 `#328`/`#340` 收拢进度）

## 历史证据回链

- **仓库内文档**：
  - CERA 商城：`eacd6d279731:Document/CeraShop-PhysicalPurchase-20260909.md`、`eacd6d279731:Document/CeraShop-FeedbackFix-20260909.md`、`Document/CeraShop-AbilityCase-20260909.md`、`Document/达人与霸王商城购买闭环.md`、`Document/晶之契约购买与期限.md`、`Document/魔王契约购买验收.md`、`Document/NameTagShop-20261020.md`、`Document/gm-cera-grants.md`
  - NPC 商店与流程：`Document/NpcShop-20260909.md`、[flow-npc-shop.md](../../../protocol/patterns/flow-npc-shop.md)
  - 礼包与开罐：`Document/Package-Opening-20260909.md`、[flow-package-opening.md](../../../protocol/patterns/flow-package-opening.md)、`eacd6d279731:Document/0353购买提示异常-issue.md`、`eacd6d279731:Document/tasks/pvf-package-content-340/README.md`
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-加百利秘密商店-初步调查.md`、`E:/Project/DNF/Document/tasks/gabriel-secret-shop/TaskContract.md`
  - `E:/Project/DNF/Document/礼包开启全量修复-20261114/README.md`（及 `refs/`、`data/`）
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/个人商店实现方案-20261113.md`
