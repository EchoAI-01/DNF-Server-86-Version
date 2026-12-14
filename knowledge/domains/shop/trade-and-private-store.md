---
id: domain.shop.trade-and-private-store
title: 玩家面交交易与个人商店
layer: domain
domain: shop
status: active
protocols:
  - 0x000A
  - 0x000B
  - 0x0013
  - 0x0018
  - 0x0052
  - 0x0053
  - 0x0054
  - 0x0055
  - 0x0056
  - 0x0057
  - 0x0058
  - 0x0195
  - NOTI-0x0007
  - NOTI-0x0008
  - NOTI-0x000F
  - NOTI-0x0010
  - NOTI-0x0011
  - NOTI-0x0012
  - NOTI-0x004E
  - NOTI-0x004F
  - NOTI-0x0050
  - NOTI-0x0051
  - NOTI-0x0053
  - NOTI-0x0054
  - NOTI-0x028F
code_roots:
  - Server/src/Dfo.Server.Abstractions/Trade
  - Server/src/Dfo.Server.Abstractions/PrivateStore
  - Server/src/Dfo.Server.Application/Trade
  - Server/src/Dfo.Server.Application/PrivateStore
  - Server/src/Dfo.Server.Persistence/PrivateStore
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.PrivateStore.cs
  - Server/src/Dfo.Server.Protocol/Game/Trade
  - Server/src/Dfo.Server.Protocol/Game/PrivateStore
  - Server/src/Dfo.Server.Protocol/Game/Party/PeerTradeCommands.cs
  - Server/src/Dfo.Server.Protocol/Game/MoveItemSpace/GameMoveTradeItem.cs
evidence:
  - Document/tasks/player-trade-41/a21-user-test.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/个人商店实现方案-20261113.md
updated: 2026-12-13
---

# 玩家面交交易与个人商店

本专题覆盖游戏内两类面向玩家的直接资产流通机制：**玩家面对面交易（`PlayerTrade`）** 与 **城镇个人商店摆摊（`PrivateStore`）**，说明各自的状态机、托管与原子结算边界、契约与物品资格校验以及关联协议。

---

## 一、玩家面对面交易（`PlayerTrade`）

### 1. 会话准入与生命周期

- **瞬态协商，不落库**：`PlayerTradeDomainService` 仅在进程内存中维护双方的 `PlayerTradeSession`，所有变更在游戏执行器上运行。成交前不扣减、不托管任何实物或金币，因此取消或离场无需退回资产。
- **准入与同场约束**：
  - 双方必须属于不同账号、同处于 `InWorld` 状态、位于同一频道的共享城镇区域（`ITownAreaDomainService` + `ISameChannelDomainService`），且双方均未处于黑名单关系或已有交易会话中。
  - **活动占用即时登记**：从发起邀请起即在 `CharacterActivityStore` 中持有 `CharacterActivity.TradeUnaccepted`；对方接受后切换为 `CharacterActivity.TradeAccepted`；交易关闭时立即释放。
  - **失效与自动清理**：
    - 任一方跨区或离城时，通过 `ITownAreaChangeObserver` 立即将交易标记为 `Invalidated`（回原区也不复活）。
    - 任一方返回选人或断线时，由 `PlayerTradeDepartureParticipant` 在离场阶段关闭交易并通知对方。
    - 定时任务 `player-trade.expiry`（每秒执行一次 `TradeExpiryTask`）清理超过 1 分钟未应答的邀请及已失效会话。

### 2. 四阶段状态机与锁仓规则

每个参与者独立持有 `TradeSide`（`Offers` 映射表 + `Phase` 阶段），交易栏槽位分配为：`slot 0` 专用于金币，`slot 3..11`（共 9 格）用于物品。

```
Editing (编辑报价，允许放入/撤回)
   │  CMD 0x0018 state=5 (Register)
   ▼
Registered (己方锁仓，禁止修改报价；双方均达 Registered 时广播 NOTI 0x028F)
   │  CMD 0x0018 state=1 (Ready，要求对方已 >= Registered)
   ▼
Ready (己方就绪)
   │  CMD 0x0018 state=3 (Confirm，要求对方已 >= Ready)
   ▼
Confirmed (最终确认；仅在双方均达 Confirmed 时触发原子结算 SettleAsync)
```

- **报价与撤回（`CMD 0x0013` 交易栏分支）**：
  - 仅在 `Accepted && Phase == TradePhase.Editing` 时允许编辑。
  - 放入物品/金币（`Space 0` 主背包或 `Space 36` 共享晶体栏 → `Space 4` 交易栏）先通过 `PlayerTradeAssets.QuoteAsync` 核验当前持币量、容器持久性、物品快照与 `IPlayerTradeItemRuleService.CanTradeAsync` 交易资格，只记录引用报价而不移动实物；普通物品同一来源槽位不可重复放入，金币可累加至 `slot 0`。
  - 撤回（`Space 4` → `Space 0/36`）可全额或部分减少数量；晶体仅允许退回 `SharedMaterial` 语义目标。
  - 每次变更通过 `NOTI 0x000F` 同步给交易对方。
- **取消分支**：任意非 `5/1/3` 的状态值或会话失效均走 `TradeAction.Cancel`，关闭会话并向双方发送 `NOTI 0x0010` 及完整主背包快照（`InventoryFullSnapshotMessage` + 装备锁列表 `InventoryLocksMessage`）。

### 3. 金币与道具原子互换（`PlayerTradeAssets.ExchangeAsync`）

- 双方均进入 `Confirmed` 后，在 `units.WriteAsync("player-trade-settlement")` 单一可写 SQLite 事务内执行：
  1. **结算前复核（`PrepareAsync`）**：重读双方携带金币与上限（`ICharacterCarriedGoldTable` / `ICarriedGoldRuleService`），校验出账后不超限、且至少一方存在非空资产；逐项复核所有报价槽位仍指向原持久容器、快照未变、数量足够且仍满足 `CanTradeAsync`。
  2. **先取后放**：先从双方容器取出全部拟交出物品（`TakeAsync`），再执行入包（`PlaceAsync`），使双方能够复用刚刚腾出的背包格。
  3. **限次堆叠扣次**：若 `CanTradeAsync` 返回 `TransferredAttribute`，仅对实际转移出的那一份重建带扣次后属性的实例，原槽位剩余堆叠不受影响。
  4. **无邮件溢出硬约束**：`PlaceAsync` 调用 `GrantToInventoryAsync(..., mailOverflow: false, options: ItemDeliveryOptions.FullInventory)`；目标栏空间不足时抛出 `ContainerAdditionException(NoRoom)`，由 handler 调用 `unit.RequireRollback` 整笔回滚，确保双方资产与金币零变更。
  5. **回包同步**：提交成功后关闭交易，向仍在世界中的双方发送 `NOTI 0x0012`（成交）与主背包完整快照及装备锁状态。

---

## 二、个人商店（`PrivateStore`）

### 1. 摊位准入、契约许可与人偶模式

`PrivateStoreDomainService` 是所有在线摊位与托管货品的唯一 owner（同时暴露写面 `IPrivateStoreDomainService` 与只读面 `IPrivateStoreQueryDomainService`）：

- **准入与占用**：开店时检查 `IsInWorld`、活动占用冲突（`ActivityAdmission.PrivateStoreOpening`）以及角色当前所在城镇区域与请求 `(townId, areaId)` 一致；开店后立即在 `CharacterActivityStore` 中持有 `CharacterActivity.PrivateStall`。
- **两种开店资格（`PrivateStoreRuleService`）**：
  - **契约许可摆摊**：账号需持有未过期的 **阿拉德商贸许可证（`PremiumServiceType.PrivateStoreLicense`，高级服务 8）** 或 **拍卖行优惠券（`PremiumServiceType.AuctionCoupon`，高级服务 29）**；最多陈列 **14 格**（`displaySlot 0..13`），成交款即时入卖家携带金币。
  - **人偶道具摆摊**：开店时指定人偶槽位（物品 `2600471` / `2600472` / `2600473` 分别对应 **1 / 2 / 3 格**），在上架确认（`DisplayAsync`）时于同一事务内消耗人偶；人偶店成交所得与关店剩余物品统一走系统邮件（主题 `"个人商店"`）。
- **手续费**：按 A21 PVF 许可证说明收取 **1%**（`amount / 100` 整数截断；当前服务端未区分交易场免税频道）。

### 2. 物品托管与事务一致性（`private_store_custody`）

- **内存摊位 + 数据库托管分离**：摊位运行态（位置、标题、访客映射）保存在内存，随卖家在线会话存在；货品实体与定价则在上架事务内从卖家背包取出并持久化到 `private_store_custody`（由 `SqliteItemDomainStore.PrivateStore.cs` 实现 `IPrivateStoreItemCustodySession`）。
- **两阶段事务协同（`StallChanges`）**：上架发布标题与关店撤销摊位均以 `ITransactionParticipant` 登记到当前可写事务，只有在数据库托管变更提交成功时才在内存生效；任一校验失败或异常回滚时，托管物品与内存摊位同步回滚。
- **上架校验（`DisplayAsync`）**：标题长度上限 40 字节；槽位不重不越界、单价与总价不溢出 `int.MaxValue`；沿用拍卖行物品资格规则 `IAuctionRuleService.CheckEligibilityAsync` 拦截不可交易/受限物品；装备数量强制为 1。
- **购买结算（`BuyAsync`）**：
  - 禁止买自己同账号摊位；将卖家精确会话一并纳入 `units.WriteAsync("private-store-buy", [buyer, seller])` 参与者列表。
  - 单事务内完成：扣买家金币 → 卖家入账（契约店即时加携带金币并校验金币上限 `SellerGoldLimit`，人偶店发系统邮件）→ 从 `private_store_custody` 取出货品（限次堆叠经 `IMailItemRuleService` 扣减转移属性）→ 写入买家背包（无空间拒绝并整笔回滚）。
  - 成交后向买家返回 `CMD 0x0052` 与背包/金币增量，向全部当前访客与卖家广播 `NOTI 0x0053`（A21 客户端以减法语义扣减格位余量），契约店另向卖家推送最新携带金币。

### 3. 关店、离场与崩溃兜底退回

- **主动关店（`0x0056` / `0x0058`）**：在事务内取出 `private_store_custody` 全部余货；契约店优先退回卖家背包、背包满则转系统邮件，人偶店全部转系统邮件；提交后向同区玩家广播 `NOTI 0x004F`，向当前访客发送 `NOTI 0x0050` 强制关窗。
- **断线/返回选人/进程重启兜底**：
  - 卖家离场时，`PrivateStoreDepartureParticipant` 仅撤销内存摊位并广播关闭通知，不直接动托管表。
  - 定时任务 `private-store.return`（每分钟执行 `PrivateStoreReturnTask`，每次最多处理 32 个卖家）扫描 `private_store_custody` 中无活跃在线摊位的 `owner_id`，将托管余货逐件以系统邮件退回，确保异常断线或服务端重启后零丢物。

---

## 关联协议表

| 协议号 | 方向 | 归属 | 业务用途 | 协议页 |
| --- | --- | --- | --- | --- |
| `0x000A` / `0x000B` | C2S | 面交交易 | 发起交易邀请 / 接受或拒绝邀请（`PeerType = 1`） | [0x000A](../../../protocol/game/client-to-server/0x000A.md) · [0x000B](../../../protocol/game/client-to-server/0x000B.md) |
| `0x0013` | C2S | 面交交易 | 放入或撤回交易物品/金币（主背包 `Space 0` / 晶体 `Space 36` ↔ 交易栏 `Space 4`） | [0x0013](../../../protocol/game/client-to-server/0x0013.md) |
| `0x0018` | C2S | 面交交易 | 推进交易状态（`5` 登记锁仓 / `1` 就绪 / `3` 最终确认 / 其余取消） | [0x0018](../../../protocol/game/client-to-server/0x0018.md) |
| `NOTI 0x0007` / `0x0008` | S2C | 面交交易 | 收到交易邀请 / 对方接受后打开交易窗口 | [NOTI-0x0007](../../../protocol/game/server-to-client/NOTI-0x0007.md) · [NOTI-0x0008](../../../protocol/game/server-to-client/NOTI-0x0008.md) |
| `NOTI 0x000F` / `0x0011` / `0x028F` | S2C | 面交交易 | 同步交易栏物品与金币变动 / 同步双方状态 / 双方均已登记通知 | [NOTI-0x000F](../../../protocol/game/server-to-client/NOTI-0x000F.md) · [NOTI-0x0011](../../../protocol/game/server-to-client/NOTI-0x0011.md) · [NOTI-0x028F](../../../protocol/game/server-to-client/NOTI-0x028F.md) |
| `NOTI 0x0010` / `0x0012` | S2C | 面交交易 | 交易取消关闭 / 交易成交关闭（随后下发主背包完整快照与装备锁） | [NOTI-0x0010](../../../protocol/game/server-to-client/NOTI-0x0010.md) · [NOTI-0x0012](../../../protocol/game/server-to-client/NOTI-0x0012.md) |
| `0x0055` / `0x0057` | C2S | 个人商店 | 开店占位（含坐标与人偶槽）/ 上架完成并设置店名与定价 | [0x0055](../../../protocol/game/client-to-server/0x0055.md) · [0x0057](../../../protocol/game/client-to-server/0x0057.md) |
| `0x0053` / `0x0054` | C2S | 个人商店 | 进入摊位浏览货单（兼容 2B/4B 摊主 wire id）/ 离开摊位 | [0x0053](../../../protocol/game/client-to-server/0x0053.md) · [0x0054](../../../protocol/game/client-to-server/0x0054.md) |
| `0x0195` / `0x0052` | C2S | 个人商店 | 购买前校验单格货品 / 确认购买指定格位与数量 | [0x0195](../../../protocol/game/client-to-server/0x0195.md) · [0x0052](../../../protocol/game/client-to-server/0x0052.md) |
| `0x0056` / `0x0058` | C2S | 个人商店 | 主动撤摊关店 / 走到门口关闭摊位 | [0x0056](../../../protocol/game/client-to-server/0x0056.md) · [0x0058](../../../protocol/game/client-to-server/0x0058.md) |
| `NOTI 0x004E` / `0x0051` / `0x0054` | S2C | 个人商店 | 区域开店广播 / 摊位标题广播 / 进入区域时的摊位列表 | [NOTI-0x004E](../../../protocol/game/server-to-client/NOTI-0x004E.md) · [NOTI-0x0051](../../../protocol/game/server-to-client/NOTI-0x0051.md) · [NOTI-0x0054](../../../protocol/game/server-to-client/NOTI-0x0054.md) |
| `NOTI 0x004F` / `0x0050` / `0x0053` | S2C | 个人商店 | 区域关店广播 / 访客强制关窗 / 格位售出数量扣减广播 | [NOTI-0x004F](../../../protocol/game/server-to-client/NOTI-0x004F.md) · [NOTI-0x0050](../../../protocol/game/server-to-client/NOTI-0x0050.md) · [NOTI-0x0053](../../../protocol/game/server-to-client/NOTI-0x0053.md) |

---

## 服务端代码落点

- **玩家面交交易**：
  - 抽象：`Server/src/Dfo.Server.Abstractions/Trade/`（`IPlayerTradeDomainService.cs`、`PlayerTradeDepartureNotice.cs`）、`Server/src/Dfo.Server.Abstractions/Inventory/IPlayerTradeItemRuleService.cs`
  - 领域与资产交换：`Server/src/Dfo.Server.Application/Trade/`（`PlayerTradeDomainService.cs`、`PlayerTradeAssets.cs`、`PlayerTradeDepartureParticipant.cs`、`PlayerTradeRegistration.cs`）
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/Trade/`（`GameSetTradeStateCommandHandler.cs`、`TradePackets.cs`、`TradeProjection.cs`、`TradeRegistration.cs`、`PlayerTradeDepartureNoticeProjection.cs`），以及复用的 `Server/src/Dfo.Server.Protocol/Game/Party/PeerTradeCommands.cs`（`0x000A/0x000B`）与 `Server/src/Dfo.Server.Protocol/Game/MoveItemSpace/GameMoveTradeItem.cs`（`0x0013`）
- **个人商店**：
  - 抽象：`Server/src/Dfo.Server.Abstractions/PrivateStore/`（`PrivateStoreContracts.cs`、`PrivateStoreDepartureNotice.cs`）
  - 领域、规则与托管兜底：`Server/src/Dfo.Server.Application/PrivateStore/`（`PrivateStoreDomainService.cs`、`PrivateStoreDepartureParticipant.cs`、`PrivateStoreRegistration.cs` 含 `PrivateStoreRuleService` 与 `PrivateStoreReturnTask`）
  - 持久化：`Server/src/Dfo.Server.Persistence/PrivateStore/SqlitePrivateStoreDomainStore.cs`、`Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.PrivateStore.cs`（`private_store_custody` 表）
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/PrivateStore/`（`GamePrivateStoreCommand.cs`、`PrivateStorePayloadCodec.cs`、`PrivateStoreClosureNotices.cs`、`Messages.cs`、`PrivateStoreRegistration.cs`）

---

## 已知边界与待验证项

1. **面交交易边界实机核对**：`#41` 双端验收已通过正常路径（成交、双端刷新、故障回滚自动化覆盖），但服务端对绑定/锁定/过期/交易次数耗尽的拒绝分支及具体状态字节、取消回包细粒度抓包核对仍待补齐。
2. **个人商店离线人偶与交易场差异**：
   - 当前服务端已实现人偶道具建摊、消耗及邮件结款，但摊位仍绑定在线会话，卖家离线后由 `PrivateStoreDepartureParticipant` 撤摊并经 `PrivateStoreReturnTask` 邮寄退回（不做离线持久人偶店）。
   - 手续费当前全频道统一 1%，尚未区分交易场免税频道；`NOTI 0x0052`（售出通知卖家）与 `NOTI 0x0055`（登录恢复陈列）当前未启用，改以 `NOTI 0x0053` 与携带金币更新同步卖家。
   - 每个摆摊请求都必须返回 CMD 应答（历史上 `0x0056` 未应答会导致客户端摊位窗挂死）。

---

## 历史证据回链

- 面交交易双端验收记录（备份历史文档）：`Document/tasks/player-trade-41/a21-user-test.md`
- 个人商店实现方案（工作区根资料）：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/个人商店实现方案-20261113.md`
