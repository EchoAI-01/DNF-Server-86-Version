---
id: domain.auction.overview
title: 拍卖行与金币寄售总览
layer: domain
domain: auction
status: active
protocols:
  - 0x00B6
  - 0x00B7
  - 0x00B8
  - 0x00B9
  - 0x00BA
  - 0x00BB
  - 0x00BC
  - 0x00BD
  - 0x014E
  - 0x03DC
  - NOTI-0x00A9
  - NOTI-0x00B7
code_roots:
  - Server/src/Dfo.Server.Abstractions/Auction
  - Server/src/Dfo.Server.Application/Auction
  - Server/src/Dfo.Server.Infrastructure/Content/PvfAuctionItemDefinitionSource.cs
  - Server/src/Dfo.Server.Persistence/Auction
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.Auction.cs
  - Server/src/Dfo.Server.Protocol/Game/Auction
  - Server/src/Dfo.Server.Protocol/Game/AuctionService
evidence:
  - eacd6d279731:Document/tasks/auction-house/用户测试流程.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/拍卖行实现方案-20261113.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/金币寄售实现方案-20261113.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/拍卖行官方补货与物品估值方案-20261113.md
  - E:/Project/DNF/Document/拍卖行调研-20261113/70官方拍卖行为参照.md
  - E:/Project/DNF/Document/拍卖行调研-20261113/70点券拍卖（金币寄售）结算.md
  - E:/Project/DNF/Document/拍卖行调研-20261113/上游与第三方拍卖实现整理.md
  - E:/Project/DNF/Document/拍卖行官方补货-20261113/86版本历史物价调研.md
updated: 2026-12-22
---

# 拍卖行与金币寄售总览

本域负责游戏内**物品拍卖**（`AuctionMarket.Items = 0`）与**金币寄售**（`AuctionMarket.GoldConsignment = 1`）的挂单生命周期、标的与资金托管、搜索与参考价查询、到期结算及邮件交付；两个市场共享单一写服务 `AuctionHouseDomainService`、同一组协议 opcode（按请求首字节 `PAY_TYPE` 分流）及同一套挂单/成交表。

## 边界与职责

- **负责**：
  - 挂单状态机（`Active → Sold / Cancelled / Expired`）与终态幂等迁移（`WHERE state = 0`）。
  - 物品拍卖的上架、撤单、竞价、一口价买断、堆叠按件购买、条件/按 ID 搜索、我的上架/我的竞拍、7 日均价与最低 6 档报价查询。
  - 金币寄售的 17 档金币上架、撤单、点券一口价购买、按档位搜索、我的挂单与 7 日参考均价。
  - 标的托管（装备/堆叠物 `IAuctionItemCustodySession`、寄售金币数额）、押金与出价款托管、到期自动结算（`AuctionExpiryTask`）。
  - 拍卖权益与定价规则（`AuctionRuleService`：普通账号与拍卖行优惠券权益、手续费、加价下限、PVF 资格与分类大类映射）。
- **不负责**：
  - 邮件的持久化存储、收件人未读提醒及领取时的金币携带上限校验（交由 [邮箱系统](../mail/README.md) 负责）。
  - 物品实例的背包容器布局与基础交易属性判定（交由 [背包与物品域](../inventory/README.md) 及 `IMailItemRuleService` 负责）。
  - 城镇个人商店/摆摊、NPC 商店与 CERA 商城直购（归属 [商城系统](../shop/README.md)）。
  - 角色删除主流程与账号点券钱包本身（由 [角色域](../character/README.md) 在删角前回调 `IAuctionQueryDomainService.HasOpenObligationsAsync` 守卫）。

## 核心状态机与业务流程

### 1. 挂单状态机与单事务不变量

```text
             上架（扣押金、取走标的进入托管）
                         │
                         ▼
         ┌──────────── Active ────────────┐
         │       │ 竞价（扣新出价款，      │
         │       │ 旧出价者全额邮件退回）   │
      撤单    买断 / 按件买完        到期（有出价）    到期（无出价）
         │       │                      │                 │
         ▼       ▼                      ▼                 ▼
     Cancelled  Sold ◄──────────────────┘              Expired
```

- **单事务不变量**：每份托管资产（标的、押金、最高出价款）在终态迁移的**同一 SQLite 事务**内转为系统邮件（`IMailboxDomainService.SendPreparedAsync`）或退回钱包，不存在“挂单已终结但托管未交付”的中间态。
- **拒绝即整笔回滚**：领域层任何业务拒绝均抛出 `AuctionRefusedException`，由 `GameAuctionCommandHandler` 标记工作单元回滚，并映射为客户端有文案的 `AuctionReplyCode`（`0x8C..0x9E`；畸形或越权等异常返回静默码 `0x7B`）。
- **回包与投影顺序**：写操作成功后通过 `AuctionCompleted` 严格按 `CMD ACK → 变更槽位/清空槽位通知 → 携带金币通知` 顺序下发；金币寄售买断后额外推送 `AccountWalletChanged` 刷新买家点券余额。

### 2. 物品拍卖流程（`PAY_TYPE = 0`）

| 操作 | 协议 | 核心校验与执行 |
| --- | --- | --- |
| **上架** | `0x00B7` | 校验市场开关、在挂上限、槽位物品与数量一致、上架资格、价格合法性与拍卖价格上限（`IGoldLimitRuleService.AuctionListingLimitFor`）；扣 10,000 金币押金，从背包 `TakeAsync` 移入 `auction_custody`，插入 `auction_listings` 并锁定当时费率与到期时间。 |
| **撤单** | `0x00B8` | 仅卖家本人可撤；**允许在已有出价时撤单**——原最高出价者通过邮件全额退回出价款，卖家通过邮件收回标的，**押金不退**。 |
| **竞价 / 一口价** | `0x00B9` | 校验市场开关、挂单 Active 且未到期、请求卖家名与冻结卖家名一致、**按账号禁止自买**（`account == listing.SellerAccount`）。若出价等于一口价直接走买断成交；否则最高出价者不可再加价（`0x9C`，只能买断），出价须满足 `MinimumNextBid` 且不超过一口价；扣款托管，若有前任最高出价者同事务发退款邮件。出价**不延长**到期时间。 |
| **按件购买** | `0x014E` | 仅限只设一口价、无起拍、无人出价且有单价的堆叠挂单（兼容 A21 对 1 个可堆叠物如宠物胶囊也发 `0x014E` 的情况）；校验 `unitPrice * quantity == amount` 与剩余数量。部分购买扣款后从托管分拆交付买家并向卖家发该笔货款邮件（**不退押金**）；买完最后一份转入 `BuyOutAsync` 置 `Sold` 并附带押金退回卖家。 |
| **搜索** | `0x00BA` / `0x00BB` | 只读查询 Active 且 `expires_at > now` 的挂单，支持按物品 ID、大类、稀有度、强化/锻造/等级区间过滤，按 `listing_id` 升序分页，每批最多 60 条；两种请求均以 `0x00BA` 格式应答。 |
| **我的上架 / 竞拍** | `0x00BC` / `0x00BD` | `0x00BC` 返回本人 Active 挂单（最多 30 条，含已到期尚待结算项）；`0x00BD` 返回本人为最高出价者且未到期的挂单（最多 60 条）。剩余小时按 70 口径：`≤3600s` 显示 `1`，否则 `剩余秒 / 3600 + 1`。 |
| **均价参考** | `0x00B6` | 统计近 7 天 `auction_trades` 成交单价均值，并附当前在售最低 6 档单价与数量。 |

### 3. 到期自动结算与流拍 / 邮件交付

- **定时驱动**：`AuctionExpiryTask`（注册为 `auction.expiry`，每 1 分钟触发，`MissedRun = RunOnce`，重启后首拍补跑）先查询 `expires_at <= now AND state = 0` 的挂单（每批最多 64 条），再**逐单独立开启写工作单元**调用 `SettleExpiredAsync`，单条失败仅回滚该单不影响其余挂单。
- **有出价到期**：按当前最高出价成交（`Sold`），标的发给最高出价者，卖家收到 `成交价 - 手续费 + 押金` 的金币邮件，写入 `auction_trades`。
- **无出价流拍**：置为 `Expired`，标的退回卖家邮件；**押金单独发第二封金币邮件**（实机验证：客户端把物品附件与金币附件拆成两行显示，合信会导致物品行显示“0 金币”，故拆信发送）。
- **发件与通知**：所有拍卖邮件均以系统发件人「拍卖行」发送、不过期，模板参照 70 `taiwan.xml` 写明成交价、押金、手续费与实得；在线收件人由现有 `MailCreated → MailDelivered` 链路提醒。

### 4. 金币寄售流程（`PAY_TYPE = 1`）

- **17 档固定标的**：使用 PVF `stackable/cash/chn_trade_gold/` 下 17 个档位道具 ID（`2681725..2681736` 对应 100 万–3000 万，`2683069..2683073` 对应 4000 万–2 亿）映射固定金币数额；无起拍、仅支持点券一口价，押金为 0。
- **上架与资金流**：上架时直接扣除卖家角色金币并记录在 `auction_listings.gold_amount`（不进入 `auction_custody`）；买家支付账号点券（`AccountCurrency.Cera`）后通过系统邮件获得金币（领取时由邮箱域校验携带上限）；**卖家净收益以代币券凭证邮件（`AddTokenCera(net)`）发放**，领取时入账。
- **撤单与流拍**：退还托管的 `gold_amount` 至卖家金币邮件；若有罕见退款路径则直接退回买家 `Cera`。

## 手续费、押金与权益规则

### 1. 账号权益表（`AuctionRuleService.Entitlements`）

账号权益在上架瞬间按有效高级服务取最高优先级并**锁定在挂单行**（`fee_rate_bp`、`expires_at`），后续优惠到期不影响已上架挂单：

| 身份 | 优先级 | 物品挂单上限 | 物品费率 | 可选时长 | 点券物品可上架 | 寄售挂单上限 | 寄售正常档费率 |
| --- | ---: | ---: | ---: | --- | --- | ---: | ---: |
| 普通账号 | 0 | 10 | 5%（500 bp） | 24h | 否（拒 `0x95`） | 3 | 5%（500 bp） |
| 拍卖行优惠券（`PremiumServiceType.AuctionCoupon`，type 29 / 道具 193） | 10 | 30 | 3%（300 bp） | 24h / 48h | 是 | 10 | 1%（100 bp） |

- **测试缩放**：配置 `Auction:ListingMinutes`（默认 `1440`，即 24h）用于测试服缩短挂单周期，`48h` 按 2 倍 `day` 等比缩放。
- **物品拍卖押金**：固定 `10,000` 金币；成交或流拍退还，主动撤单没收。
- **加价下限**：`MinimumNextBid(current, buyout)` 为 `current + current * 5 / 100 - 1`（若 `≤ current` 则 `current + 1`），有一口价时封顶为 `buyout`（比 70 `floor(cur * 1.05)` 宽松 1 金币，避免比 A21 客户端本地单精度浮点 `0.05f` 预检更严）。
- **手续费取整**：`amount * feeRateBasisPoints / 10_000` 向下取整。

### 2. 金币寄售分档费率

相对同档位近 7 日成交均价（无成交时按 `Auction:GoldConsignment:ReferenceCeraPerMillion`，默认 `100` 点券/百万金币）：

| 挂单价 / 近 7 日均价 | 处理 / 费率 |
| --- | --- |
| `< 40%` | 禁止上架（`0x98` 价格非法） |
| `40% ~ 150%` | 正常档：普通 5% / 持拍卖券 1% |
| `(150%, 160%]` | 30%（3000 bp） |
| `(160%, 170%]` | 40%（4000 bp） |
| `(170%, 180%]` | 50%（5000 bp） |
| `> 180%` | 95%（9500 bp） |

## 道具托管边界与资格规则

- **托管隔离**：`IAuctionItemCustodySession` 由 `SqliteItemDomainStoreSession` 实现，与邮件附件托管并列。装备保留原 `items` 行与 `item_uid`（加唯一索引 `ux_auction_custody_equipment` 防双托管），不占 `item_slots`；堆叠物保存 `item_core` 并在 `auction_custody` 维护权威剩余数量（`auction_listings` 查询 Active 物品剩余量直接投影自 `auction_custody`）。
- **可上架资格**（`AuctionRuleService.CheckEligibilityAsync`）：
  - 仅限随身背包容器（`IsCarriedItemSpace()`）；镜像物、装扮（`AvatarDetail` 或 `Family == Avatar`）、宠物（`CreatureDetail`）、限时/非永久物品、装备锁/整理锁物品一律拒绝（`0x91`）。
  - 复用 `IMailItemRuleService.CanSendAsync(item, sameAccount: false)` 校验跨账号可交易性（附着类型、封装、账号绑定、交易限制等）。
  - 校验 PVF `[packagable]`（缺省视为可打包，含 0 则拒）、非限时模板（无 `[usable period]` / `[expiration date]`）；PVF `[cash] != 0` 的点券物品要求权益允许 `CashItemsListable`，否则拒 `0x95`。
- **限次交易与成交扣次**（[宠物胶囊实测](../../../protocol/game/client-to-server/0x03DC.md)）：上架托管不扣次，仅在真正成交交付（`consumeTransfer: true`）且为堆叠物时，按 `IMailItemRuleService.CanSendAsync` 返回的 `TransferredAttribute` 重建记录；撤单与流拍不消耗交易属性。
- **角色删除守卫**：`GameDeleteCharacterCommand` 在删除角色事务中检查 `IAuctionQueryDomainService.HasOpenObligationsAsync`，只要角色存在任意 Active 挂单或作为任意 Active 挂单的最高出价者，即回滚删除并返回 `CharacterDeletionStatus.AuctionObligations`，确保所有托管资产始终有存活收件人。

## DNF95 风格自动补货（已实现，2026-12-19）

当前服务端提供 PVF 驱动的自动补货与 GM 控制页。目录从当前 PVF 扫描生成，规则复用拍卖资格及物品可转移判定，后台任务由服务端调度器触发。

- **补货内容**：支持装备、材料/消耗品和金币寄售档位；配置可限定启停、等级/稀有度、每行数量、挂单数量及价格区间。GM 可手动补货或下架系统补货挂单。
- **系统卖家**：使用保留卖家 ID 区间，不创建可登录的角色或账号。装备成交时根据挂牌快照创建真实物品，堆叠物使用拍卖托管记录；系统卖家不收取卖出所得。
- **分类筛选**：按 PVF 装备路径和 `[usable job]` 提供武器/职业分类，按材质与部位区分防具、首饰及特殊装备槽位。
- **装备货架分散**：补货目录收录档案中每一个可拍卖部位，但武器模板数约为手镯的二十倍，因此上架顺序不能由模板数量决定。规则先收录全部魔法封印装备（不受混合预算限制），再把普通装备的行预算 `NormalToMagicPercent` 按**最薄部位优先**分配；同一部位内按（职业组或防具材质，稀有度）轮转取用，保证每个部位、职业与稀有度都有货。候选顺序是按物品 ID 的稳定哈希，不能改为每次轮换：轮换会让多次补货把预算本应排除的模板陆续全部上架。
- **稀有度口径**：装备稀有度只由预设的 `Equipment.MaximumRarity` 把关，目录不做稀有度截断。档案中神器与传说几乎全是 `[trade]`，被拍卖可转移判定排除；可拍卖的史诗（`[sealing]`）只有把 `MaximumRarity` 提高到 6 才会上架。
- **配置存储**：schema v112 新增单行 `auction_restock_settings`，通过版本迁移从 v111 创建；已有拍卖挂牌表不变。

## 官方动态估值补货（规划方案，未落地代码）

动态估值及双环调控方案仍未实现，历史方案仅作设计参考，核心规则如下：

- **总原则**：GM 白名单制、兜底供给不与玩家抢生意——**每期上架前若存在任意玩家挂单单价低于官方本期价，官方本期停投**（停投期冻结快慢环，停投满 1 天恢复时快环价重置为指导价 `P*`）。
- **双环调控**：
  - **快环（每 6 小时一期，00/06/12/18 点）**：按本期售罄情况调价——售空按售罄时刻占比 `τ` 涨价 `+5% ~ +15%`；售罄率 `r < 0.5` 最多降 `-6%`；`r ∈ [0.5, 1)` 死区不动。期中卖空不补。
  - **慢环（每日一次）**：比较当日官方均价与指导价 `P*`（`g = 日均价 / P*`），`g > 1.15` 加投、`g < 0.87` 或日售罄率 `< 0.45` 减投，受 `[Qmin, Qmax]` 硬顶约束；连续 3 天顶格且价格偏高在 GM 页标红提示修正 `P*`。
- **指导价 `P*`**：仅取近 14 天玩家对玩家白板成交的加权中位数 `P_mkt`（半衰期 3 天、过滤同账号/同冒险团与离群值）与初始基线 `P_base`（优先级：GM 手填 > NPC 商店价 > 历史物价表 × 换算系数 `k` > 材料获取成本 > 装备降价发现）做几何混合（可信度常数 5），下限 `ceil(NPC 回收价 × 1.3)` 防刷金，上限取商店价或 `5 × P_base`，单日变动限制 `±10%`。
- **落库与零托管规划**：官方挂单复用 `auction_listings`（`seller_character_id = 0`、`seller_account_id = 0`、仅一口价），无真实库存托管，玩家购买时现场生成白板物品走现有买家邮件，货款直接回收销毁；规划新增 4 张 schema v8 表（`auction_official_catalog`、`auction_reference_prices`、`auction_official_state`、`auction_official_cycles`）及 `AuctionOfficialPricingRules` / `AuctionValuationService`。

## 关联协议表

> 线级字节布局与抓包/反汇编证据保留在 `protocol/`，本表仅登记业务角色与入口。

| 协议号 | 方向 | 用途与说明 | 协议页 |
| --- | --- | --- | --- |
| `0x00B6` | C2S / ACK | 均价与最低 6 档报价查询（`PAY_TYPE` 0/1） | [0x00B6](../../../protocol/game/client-to-server/0x00B6.md) |
| `0x00B7` | C2S / ACK | 挂单上架（物品 37B / 金币寄售 28B） | [0x00B7](../../../protocol/game/client-to-server/0x00B7.md) |
| `0x00B8` | C2S / ACK | 撤销挂单（双市场均 9B，靠 `body[0]` 分流） | [0x00B8](../../../protocol/game/client-to-server/0x00B8.md) |
| `0x00B9` | C2S / ACK | 竞价 / 一口价买断（物品 26B / 寄售 17B） | [0x00B9](../../../protocol/game/client-to-server/0x00B9.md) |
| `0x00BA` | C2S / ACK | 按物品 ID 搜索（物品 `18+4n`B / 寄售 14B）；也是 `0x00BB` 的统一应答类型 | [0x00BA](../../../protocol/game/client-to-server/0x00BA.md) |
| `0x00BB` | C2S | 按条件搜索（仅物品市场，20B，回包类型 `0x00BA`） | [0x00BB](../../../protocol/game/client-to-server/0x00BB.md) |
| `0x00BC` | C2S / ACK | 我的上架列表（`PAY_TYPE` 1B，最多 30 条） | [0x00BC](../../../protocol/game/client-to-server/0x00BC.md) |
| `0x00BD` | C2S / ACK | 我的竞拍列表（仅物品市场，1B，最多 60 条） | [0x00BD](../../../protocol/game/client-to-server/0x00BD.md) |
| `0x014E` | C2S / ACK | 堆叠物按件购买（无 `PAY_TYPE`，33B，仅物品市场） | [0x014E](../../../protocol/game/client-to-server/0x014E.md) |
| `NOTI 0x00B7` | S2C | 拍卖/寄售服务开关状态通知（登录推送 `serviceType` 0 与 1） | [NOTI-0x00B7](../../../protocol/game/server-to-client/NOTI-0x00B7.md) |
| `NOTI 0x00A9` | S2C | 拍卖到账/竞拍提醒通知（`AUCTION_ALARM`，当前未启用） | [NOTI-0x00A9](../../../protocol/game/server-to-client/NOTI-0x00A9.md) |

## 代码落点与持久化表归属

- **契约层**：`Server/src/Dfo.Server.Abstractions/Auction/AuctionContracts.cs`（市场/状态/拒绝枚举、`IAuctionHouseDomainService`、`IAuctionQueryDomainService`、`IAuctionRuleService`、`IAuctionDomainStore`、`IAuctionItemCustodySession`）。
- **应用层**：`Server/src/Dfo.Server.Application/Auction/`
  - `AuctionHouseDomainService.cs`（唯一挂单 owner，兼实现写/读双面）
  - `AuctionRuleService.cs`（权益表、寄售 17 档与分档费率、资格/价格/加价/分类大类规则）
  - `AuctionHoldings.cs`（`AuctionLotHandling` 标的托管与交付、`AuctionPurse` 金币/点券/代币券结算）
  - `AuctionLetters.cs`（中文邮件正文模板）
  - `AuctionRegistration.cs`（DI 注册与每分钟 `AuctionExpiryTask`）
- **内容源**：`Server/src/Dfo.Server.Infrastructure/Content/PvfAuctionItemDefinitionSource.cs`（预热并缓存 PVF `equipment.lst` / `stackable.lst` 的 `[packagable]`、`[cash]`、稀有度、等级、限时标记与大类）。
- **协议切片**：
  - `Server/src/Dfo.Server.Protocol/Game/Auction/`（`Messages.cs`、`AuctionPayloadCodec.cs`、`GameAuctionCommand.cs`、`AuctionRegistration.cs`）
  - `Server/src/Dfo.Server.Protocol/Game/AuctionService/`（`NOTI 0x00B7` 编码与注册）
- **持久化表**（schema v7，`SqliteAuctionDomainStore` 与 `SqliteItemDomainStore.Auction` 独占写入）：
  - `auction_listings`：挂单主表（含冻结卖家名、计价字段、当前最高出价、锁定押金与 `fee_rate_bp`、`display_core`、`quantity_at_close` 及状态/到期/卖家/出价者/物品索引）。
  - `auction_custody`：物品拍卖托管表（主键 `listing_id`，装备 `item_uid` 唯一索引防双托管，堆叠物维护权威 `item_count` 与 `item_core`）。
  - `auction_trades`：成交历史表（记录物品拍卖与金币寄售成交价、数量与手续费，供 `0x00B6` 7 日均价统计）。

## 已知边界与待决事项

- **客户端抓包证据待补全**：`0x00B6`–`0x00BD`、`0x014E` 的请求/应答及 117B 物品显示结构目前主要依据参照服务端在同一份 A21 exe 上的静态结论与实机测试验证，尚未逐条补齐本仓 `WireCaptured` 样本写入 `protocol/` 人工区。
- **暂不支持的上架品类**：时装、宠物、限时物品当前在 `CheckEligibilityAsync` 中一律拒绝；搜索随机属性过滤亦未启用。已实现的装备分类树按 PVF 路径区分武器职业/种类、防具材质/部位、首饰和特殊装备槽位；未知 stackable 叶节点仍按大类筛选。
- **登录服务通知尚未联动配置**：`GameLoginCommand` 登录时仍固定推送 `NOTI 0x00B7`（`serviceType 0/1` 均 `Open: true`），未动态读取 `Auction:Items:Enabled` / `Auction:GoldConsignment:Enabled`（关闭配置目前仅在写命令中拦截并返回 `0x8C`）。
- **未实现扩展**：`NOTI 0x00A9` 拍卖实时提醒未发送（待确认与现有邮件提醒是否重复累加未读数）；`0x00BE`（我的历史）因 A21 客户端无发包点不实现；动态估值补货仍未实现，与上文已实现的静态规则补货不同。

## 历史证据回链

- **仓库内文档**：
  - 用户测试与验收流程：`eacd6d279731:Document/tasks/auction-house/用户测试流程.md`
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/拍卖行实现方案-20261113.md`
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/金币寄售实现方案-20261113.md`
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/拍卖行官方补货与物品估值方案-20261113.md`
  - `E:/Project/DNF/Document/拍卖行调研-20261113/70官方拍卖行为参照.md`
  - `E:/Project/DNF/Document/拍卖行调研-20261113/70点券拍卖（金币寄售）结算.md`
  - `E:/Project/DNF/Document/拍卖行调研-20261113/上游与第三方拍卖实现整理.md`
  - `E:/Project/DNF/Document/拍卖行官方补货-20261113/86版本历史物价调研.md`
