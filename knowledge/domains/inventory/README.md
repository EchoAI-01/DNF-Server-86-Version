---
id: domain.inventory.overview
title: 背包与物品总览
layer: domain
domain: inventory
status: active
protocols:
  - 0x0012
  - 0x0013
  - 0x0014
  - 0x0017
  - 0x001A
  - 0x002C
  - 0x0050
  - 0x0051
  - 0x0063
  - 0x00C9
  - 0x00CE
  - 0x00EB
  - 0x00ED
  - 0x00F1
  - 0x00F9
  - 0x00FA
  - 0x00FB
  - 0x0131
  - 0x0132
  - 0x0133
  - 0x0134
  - 0x0197
  - 0x0198
  - 0x019C
  - 0x019D
  - 0x01AF
  - 0x01B6
  - 0x01C8
  - 0x0204
  - 0x02CA
  - 0x02CB
  - 0x0379
  - 0x037A
  - 0x03E5
  - 0x03E6
  - 0x03E7
  - 0x03E8
  - 0x0455
  - NOTI-0x0002
  - NOTI-0x000D
  - NOTI-0x000E
  - NOTI-0x00AC
  - NOTI-0x00FB
  - NOTI-0x0381
  - NOTI-0x03EB
code_roots:
  - Server/src/Dfo.Server.Data/Inventory
  - Server/src/Dfo.Server.Abstractions/Inventory
  - Server/src/Dfo.Server.Application/Inventory
  - Server/src/Dfo.Server.Application/ExpertJobs
  - Server/src/Dfo.Server.Persistence/Inventory
  - Server/src/Dfo.Server.Protocol/Game/MoveItemSpace
  - Server/src/Dfo.Server.Protocol/Game/InventorySort
  - Server/src/Dfo.Server.Protocol/Game/Warehouse
  - Server/src/Dfo.Server.Protocol/Game/GuildWarehouse
  - Server/src/Dfo.Server.Protocol/Game/DeleteItem
  - Server/src/Dfo.Server.Protocol/Game/UseStackable
  - Server/src/Dfo.Server.Protocol/Game/RepairItem
  - Server/src/Dfo.Server.Protocol/Game/DisjointItem
  - Server/src/Dfo.Server.Protocol/Game/ReinforceItem
  - Server/src/Dfo.Server.Protocol/Game/Forging
  - Server/src/Dfo.Server.Protocol/Game/ResetItemQuality
  - Server/src/Dfo.Server.Protocol/Game/ResetRandomOption
  - Server/src/Dfo.Server.Protocol/Game/MagicSeal
  - Server/src/Dfo.Server.Protocol/Game/EnchantByBead
  - Server/src/Dfo.Server.Protocol/Game/ItemSockets
  - Server/src/Dfo.Server.Protocol/Game/EmblemOperations
  - Server/src/Dfo.Server.Protocol/Game/EquipmentLocks
  - Server/src/Dfo.Server.Protocol/Game/EquipmentCompound
  - Server/src/Dfo.Server.Protocol/Game/EquipmentDurability
  - Server/src/Dfo.Server.Protocol/Game/AvatarCompound
  - Server/src/Dfo.Server.Protocol/Game/AvatarDisjoint
  - Server/src/Dfo.Server.Protocol/Game/AvatarConversion
  - Server/src/Dfo.Server.Protocol/Game/AvatarTreatment
  - Server/src/Dfo.Server.Protocol/Game/TitleBook
  - Server/src/Dfo.Server.Protocol/Game/CollectionBox
  - Server/src/Dfo.Server.Protocol/Game/PackageOpening
  - Server/src/Dfo.Server.Protocol/Game/LotteryOpening
  - Server/src/Dfo.Server.Protocol/Game/EntryInventory
  - Server/src/Dfo.Server.Protocol/Game/ExpertJobs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization
evidence:
  - eacd6d279731:Docs/ItemWorldModel.md
  - eacd6d279731:Docs/InventoryCoordinateDissonances.md
  - eacd6d279731:Docs/CharacterEntryFacesInventory.md
  - eacd6d279731:Docs/新版背包架构业务接入规范.md
  - eacd6d279731:Docs/GM工具_新背包表结构与ItemCore语义.md
  - eacd6d279731:Document/ItemContainers.md
  - eacd6d279731:Document/ItemCatalog.md
  - eacd6d279731:Document/ItemAdmissionRules.md
  - eacd6d279731:Document/inventory-slot-coordinate-boundaries.md
  - Document/AccountMaterialBag.md
  - eacd6d279731:Document/avatar-container-entry-shape.md
  - Document/Avatar-Permanent-20260909.md
  - Document/AvatarAppearance-20261009.md
  - Document/AvatarCompound-20261009.md
  - Document/CollectionBox-Design-20261019.md
  - Document/equipment-amplification-and-crystal-notifications.md
  - Document/equipment-mirrors-and-title-book.md
  - eacd6d279731:Document/equipment-upgrade-coupon-acceptance.md
  - eacd6d279731:Document/EquipmentQuality-20261009.md
  - Document/EquipmentReseal-20261013.md
  - Document/EquipmentSockets-20261011.md
  - eacd6d279731:Document/ItemExpiration-20261014.md
  - eacd6d279731:Document/OnlineExpiredItemCleanup-20261014.md
  - Document/WarehouseStorageDesign-20261002.md
  - Document/自动整理实现与70端证据-20260929.md
  - Document/自动修理实施与验收.md
  - eacd6d279731:Document/宠物装备入包分区错误-20260922.md
  - eacd6d279731:Document/cargo-stack-repair-20261113/repair_split_piles.py
  - eacd6d279731:Document/Verification/2026-09-20-portable-disjoint.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-disjoint-contextValue-client-investigation.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-消耗品CD全链路分析与重构方案-20261128.md
  - E:/Project/DNF/Document/tasks/expert-jobs/DomainDesign.md
updated: 2026-12-13
---

# 背包与物品总览

本域是 86JP 服务端物品事实的唯一权威层，负责物品身份与世界表模型、容器与分区准入、四层槽位坐标转换、物品全生命周期（创建、移动、拆分、堆叠、修改、期限、销毁与托管）、核心养成/消耗操作及持久化事务一致性。

> 子专题导航：[旧异界入场重置券](dimension-reset-tickets.md) · [仓库、分区与自动整理](storage-and-sorting.md) · [装备养成与分解](equipment-and-disjoint.md) · [副职业、制作与跨栏位存取](expert-jobs-and-crafting.md) · [装备合成、卡片升级与衍生道具玩法](synthesis-and-cards.md)

## 边界与职责

- **负责**：
  - 物品统一数据模型（`items` 世界表 + `item_slots` 槽位引用表、`ItemSnapshot` / `ItemReference` / `ItemRecord`）与事务内生命周期守恒（`ItemLifecycleScope`）。
  - 角色与账号容器管理（主背包各分页、快捷栏、塔快捷栏、穿戴栏、装扮栏、宠物栏、个人仓库、账号金库、账号共享材料、收集箱隐藏容器、公会仓库、称号簿等）及容器扩容、自动整理与整理锁。
  - 槽位坐标四层隔离与单一真源映射（`A21InventoryLayout`、`LegacyInventoryStorageCoordinates`）。
  - 装备穿戴、镜像装备、分解、强化/增幅/锻造、品级调级与再封装、开孔/镶嵌、修理、装扮合成与期限清理。
  - 消耗品使用效果、冷却归属策略（客户端默认控制 vs 服务端持久化/会话/副本冷却）与通用物品目录用途准入（`IItemCatalogDomainService`）。
  - 为跨系统托管（邮件附件、拍卖行、个人商店）提供同一 `item session` 下的持久化收押与取出能力（`SqliteItemDomainStore.Custody`）。
- **不负责**：
  - 宠物本体喂养、技能、孵化、进化与在线活跃状态机，归属 [宠物系统](../creature/README.md)。
  - 邮件收发、投递与过期箱体管理，归属 [邮箱系统](../mail/README.md)（仅复用本域物品托管接口）。
  - 拍卖行上架检索、竞价/一口价与金币寄售结算，归属 [拍卖行](../auction/README.md)（仅复用 `auction_custody` 托管）。
  - 商城限购/点券计费与 NPC 商店商品目录，归属 [商店与商城](../shop/README.md)（物品落地经 `IItemGrantDomainService`）。
  - 账号级契约期限与每日额度管理，归属 [契约系统](../contracts/README.md)（本域仅消费自动修理/霸王契约等资格）。
  - 角色经验/等级/技能树与外观派生属性合成，归属 [角色域](../character/README.md)。

> **重要纠偏（勿与参照服混淆）**：旧文档 `eacd6d279731:Docs/新版背包架构业务接入规范.md` 与 `eacd6d279731:Docs/GM工具_新背包表结构与ItemCore语义.md` 描述的是上游参照服 `ServerS4A21` 的内存 `InventoryService` + `character_new_items` + 脏集合每分钟落库模型。**本仓不使用该模型**——本仓所有容器写入均随命令事务直接提交到 SQLite 的 `items` + `item_slots`。

---

## 核心概念与不变量

### 1. 物品世界模型与生命周期（`items` + `item_slots`）

**一件物品是一件物品；它在哪个槽是另一回事。**

- **身份与位置分离**：
  - `items`（世界表）保存物品核心（82 字节兼容 `item_core`）、时装 6 列、宠物 8 列以及镜像标记（`is_mirror` / `mirror_source_uid`）。有身份物品（装备、时装、宠物）从创建到显式销毁保持稳定 `item_uid`，移动/换槽/跨角色进出账号金库仅改 `item_slots`，不重建世界行。
  - `item_slots`（位置表）保存归属（`owner_scope` / `owner_id` / `list_type` / `slot_index`）、形态（`kind`：`instance` / `template`）、`core_uid` 与 `count`。
  - 堆叠物（消耗品/材料）因兼容 `Marker16 = -1`、`RandomOptionChangedIndex = 255` 等非默认 core 字段，仍经 `core_uid` 关联 backing 行，但其 backing 行键**不充当业务 UID**；拆分时必须保留完整 core（含期限、交易限制），合并要求除数量外核心完全一致。
- **唯一业务模型**：业务属性只定义在 `ItemSnapshot`（模板号、数量、`ItemTraits`、`IsPile`、独立物品 `ItemUid`、兼容字段及 Avatar/Creature 细节）。独立装备 `Count` 恒为 1，`InstanceValue` 仅保留旧编码实例值（如品级种子），不得替代数量或 `ItemUid`。
- **容器四动词与事务守恒**：
  - `Get / GetAll` 返回绑定事务、槽位与占用代次的 `ItemReference`（不能直接 `Put`）。
  - `Take(reference, count?)` 返回无容器位置的 detached `ItemRecord`（整件取出腾空槽位；部分取出减原堆）。取出本身**不销毁**世界行。
  - `Put(slot, record)` 接收一次记录并保留原 UID（兼容堆叠物可合堆）；新物品须经 `IItemLifecycleDomainService.Create` 创建。
  - `Update(reference, change)` 原地修改属性，不移动、不换 UID，不使同一占用的其他引用失效；整件 `Take` 后即使同 UID 放回，旧引用仍失效。
  - 销毁必须先 `Take` 再显式 `IItemLifecycleDomainService.DeleteItem(record)`。`ItemLifecycleScope` 强制每个 detached `ItemRecord` 在同一领域事务内**恰好被接收或删除一次**，存在未安置记录时禁止提交；回滚恢复全部物品、数量、状态与位置。
  - 领域对象不缓存状态：强化 +1 只改世界行、不碰槽行；消耗品使用拆分为同一事务内的两段主语动作（容器 `Consume` + 目标领域动作），禁止“取凭证 → 改状态 → 写回槽”的陈旧覆写模式。

### 2. 四层槽位坐标边界

普通物品业务**只使用 `BusinessSlot`**，外部坐标严格限制在各边界适配层，任何越界/未知列表/保留槽均抛出 `InventorySlotMappingException`（普通业务拒绝不得吞掉结构映射异常）：

| 层级 | 类型 | 职责与真源 |
|---|---|---|
| 网络协议 | `GameSlot` | 原子保存 A21 `InventoryContainerType + index`；decoder 创建后立即经静态唯一表 `A21InventoryLayout` 转为 `BusinessSlot`，响应编码前反向投影。 |
| PVF 内容 | `BusinessSlotRange` | 内容源将 PVF 绝对主背包区段转换为业务空间局部闭区间；Application 不读 PVF 绝对槽号。 |
| 领域业务 | `BusinessSlot` | Command、DomainService、RuleService 与领域结果唯一使用的地址；空间与局部索引不可拆分传递。 |
| 持久化 | `LegacyInventoryStorageCoordinate` | `BusinessItemContainer` 在旧 SQLite 后端前通过 `LegacyInventoryStorageCoordinates` 做局部索引与物理 `list_type/slot_index` 转换。 |

> 结构可映射 ≠ 行为允许：出售、丢弃、修理、分解、使用、移动各自独立校验允许空间（例如 `CreatureEquipment` 可结构映射，但普通 NPC 修理拒绝它）。`Main/0..2`（金币、复活币、胜点）是状态投影虚拟资源，不作为普通物品槽目标；修理全部使用 `index = -1` 哨兵。整表遍历（如 `BusinessItemContainer.GetAllAsync`）先用 `LegacyInventoryStorageCoordinates.IsVirtual` 跳过 `Main/0..2` 与 `352..364`，不靠映射异常；每个角色都有复活币，这一步在每次发放与拾取时都会遇到。其余未知坐标仍抛 `InventorySlotMappingException`。

### 3. 容器准入与默认/易失绑定

- **Flag 准入（`ItemAdmissionRule`）**：每个业务空间通过 `ItemContainerAdmission.For(space)` 暴露只读三掩码规则——`Allowed`（物品全部标志必须落入允许集）、`All`（必须具备全部指定标志）、`Any`（至少具备其一）。物品自身为 `None` 或 `default(ItemAdmissionRule)` 一律拒绝。例如塔快捷栏 `TowerQuickSlot` 为 `Allowed = Tower | Consumable | Material`、`All = Tower`、`Any = Consumable | Material`，确保塔物品不会流入普通背包。
- **容器绑定**：`IsDefault` 标记默认绑定（每类型至多一个且不可移除），`IsPersistent` 独立描述存储生命周期。选角时显式注册空的内存类型 29 容器（`TowerQuickSlot`），进死亡塔替换为本局 6 格、退塔/断线换回空容器；`Main` 与 `SharedMaterial` 不切换。离线发放显式走 `GetPersistentStore` / `IItemGrantDomainService.GrantAllPersistentAsync`。

### 4. 物品期限与过期清理（`ItemLifetime`）

- **唯一存储语义（`ItemLifetime`）**：`0` 表示永久；任何非零值均为 Unix 秒截止时刻，`<= 判定时刻`（含负值）即已到期。`int.MaxValue` 是普通截止时刻（2038-01-19），不是永久哨兵。装扮读 `AvatarDetail.ExpireDate`，其余读核心 `ExpireTime`，按 `LegacyKind` 分发只在 `ItemLifetime.Of` 出现一次。
- **线上编码（`ItemLifetimeOnTheWire.RemainingSeconds`）**：`0` → `0`（永久）；未到期 → 正剩余秒数；已到期 → `-1`（绝不可钳制为 0，否则客户端按永久显示）。
- **新物品期限生成（`ItemExpirationRuleService`）**：`[expiration date]`（固定 UTC+8 日期）、`[usable period] N`（获得时刻 + `N × 86400` 秒）、`[daily delete item] 1`（下一每日重置起点，当前 UTC+8 06:00），多声明共存取**最早**截止时间。已有 `ItemRecord` 的移动、邮件领取与拆分不重新计算续期；堆叠比较包含到期时间，不同期限不合并。
- **登录与在线清理**：登录与每日 UTC+8 06:00 定时任务（`inventory.expiration.online`）共用 `IExpiredCharacterItemCleanupDomainService.CleanupAsync`，清理角色持有的持久化过期物品（不含账号仓库、邮件与称号簿），同事务发布 `InventoryContentsChanged` 与 `OnlineExpiredItemsRemoved` 并刷新在线容器快照与外观。

**巨龙投掷物**　普通 `[throw]` 允许附带 `[exclusive dungeon]`。A21 负责使用场景和投掷表现，该标签不作为服务端拒绝扣件的依据。魔力分解炸弹和两种虚祖皇家念气罩沿用 [CMD 0x002C](../../../protocol/game/client-to-server/0x002C.md) 的扣件及重放保护，短冷却由客户端处理。

**地下城变身胶囊**　`[ridable item]` 走 [动作 85](../../../protocol/game/client-to-server/0x0204.md#地下城变身胶囊动作-85)。客户端收到成功应答时仍需读取原槽的模型参数，所以服务端扣一件提交后，先回成功再同步库存。当前模板不保存跨图冷却。

**毁灭纪变身胶囊**　[动作 111](../../../protocol/game/client-to-server/0x0204.md#毁灭纪变身胶囊动作-111) 复用城镇 COS。PVF 缓存只存候选列表，每次成功使用只提交一个怪物模型。扣件失败时不改变外观。与 10004519 共用 [固定 Buff 1023](../../../protocol/game/client-to-server/0x0204.md#毁灭纪胶囊的独立-buff-映射)，杀怪经验按基础值增加 10%，非练习通关结算或退出角色时失效。客户端速度待实测。

**强化和增幅秘药**　使用后写入角色计时效果，选角时按剩余秒数恢复。普通 NPC 结算按升级种类筛选权益，同类秘药只取最高值。三种[增幅秘药](../../../protocol/game/client-to-server/0x002C.md#2026-12-13-增幅秘药)按 PVF 组共享跨图冷却，普通强化药剂仍按各自模板记录。

**巨龙药剂**　同样由客户端处理使用场景、效果与短冷却。带 `[exclusive dungeon]` 的 `[waste]` 仅接受已实测的神灵的庇护（10002835，`[int data]`）、火焰秘药（10002836，`[stat change]` 与 `[my status]`）及霸体药水（10002837，`[buff]`）。有效新请求扣一件，重放不重复扣除。其他药剂不能凭该标签或 `[int data]` 进入普通扣件。

**神圣抗魔秘药与 Buff 药剂**　10003789 和 10004111 的自身属性效果已在旧服拒绝使用时观察到，服务端按 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 普通扣件。神圣抗魔秘药声明 `party`，队友是否收到效果、是否通过 P2P 同步均待核实。未新增服务端属性结算、队伍广播或持久化冷却。

**附加伤害道具**　可消耗的 `[waste]` 声明 `[buff]` 时允许附带 `[buff additional value]`。当前九个模板均为 `add absolute damage`，客户端处理效果，服务端沿用 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 的等级、地图、扣件与重放校验。

**混沌王牌**　[0x002C](../../../protocol/game/client-to-server/0x002C.md) 处理永久召唤卡的 `[consume item]`，每两个整数指定一个物品 ID 和正数量。仅对 101 组、声明跨地下城冷却、使用账号共享材料的永久召唤卡开放。与商店兑换的 `[need material]` 无关。客户端召唤，服务端保留卡片，按角色共享 60 分钟冷却。材料服务先校验整份配方，缺料时不扣任何一项，记录 Warning 并照常启动冷却。存储异常仍回滚事务。

**带 `[medal]` 的食品**　可消耗的 `[waste]` 已声明 `[hp recovery]` 或 `[mp recovery]` 时，允许附带 `[medal]`。客户端执行恢复，服务端按 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 校验并扣件。`[medal]` 单独出现时不能作为使用依据。

**庇护道具**　普通可消耗的 `[waste]` 同时带 `[is protection of god]` 和 `[int data]` 时，客户端处理透明与免伤，服务端走 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 普通扣件和冷却规则。鲁夫的祝福按物品持久化 30 分钟，组 88 由客户端处理。隐身天书与亚瑟王的庇护未声明跨地下城冷却。

**随机硬币**　魔力硬币（1238）和强化的命运硬币（2600011）由客户端处理随机效果，服务端只走 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 普通扣件。两者的 `[int data]` 不作为其他消耗品的放行依据。

**蔷薇**　红、粉、白、蓝、金五种蔷薇（10008894–10008898）由客户端播放特效。可消耗的 `[waste]` 携带 `[passive object in stackable]` 且其余均为普通标签时，按 [0x002C](../../../protocol/game/client-to-server/0x002C.md) 扣一件。该规则限于这五个模板。

**放置道具**　普通可消耗的 `[set]` 必须有 `[int data]`，可带 `[string data]` 和 `[exclusive dungeon]`。与投掷道具共用标签检查，保留库存、等级、期限及重放校验。客户端负责效果和短冷却。服务端不按专属地图拦截，收到有效新请求就扣一件，即使当前地图没有产生效果。

### 5. 消耗品冷却归属策略

- **核心原则**：消耗品默认由 A21 客户端控制 CD；服务端仅为已确认需要服务端裁决频率的动作建立冷却。库存、期限、地点、每日限次与副本限制仍由服务端各自领域裁决。
- **PVF 三位语义**：`[cool time]` 重复声明时**后值优先**（A21 `ImportStackableScript` 实证，覆盖疲劳药 `10005034` 等模板）；`[cooltime maintenance]` 三位分别为 `KeepOnRevive`（复活保留）、`KeepOnDungeonReset`（回城/选图重置保留）、`PersistOnServer`（服务端持久化，以 70 服务端第三位为基线，`1 0 0` / `0 0 0` 不自动启用服务端 CD）。
- **现行与目标分层**：
  - 服务端持久化（`character_consumable_cooldowns` + `NOTI-0x00AC` 恢复）：疲劳药（`0x0204` 动作 58/107，如 `7518`/`7456` 24h 滚动 CD）及已批准的维护型道具（如 `1 1 1` 经验秘药等）。
  - 服务端会话/副本作用域：城镇瞬移（`0x00ED`）与遗忘之地瞬移胶囊（`0x0204/101`）。
  - 交回客户端控制：组 100 契约人偶（289 模板全部无维护标签）、常规回血/回蓝/投掷/变装、修复剂、任务券、不带维护的开盒与技能 CD 重置药剂。

### 6. 通用物品目录与收集箱

- **通用目录（`IItemCatalogDomainService`）**：`IItemCatalogSource` 保留全部模板元数据，各用途通过 `IItemCatalogSelectionRuleService` 在分页前统一过滤（邮件：永久普通装备/堆叠物；角色初始化：排除账号共享材料等特殊落点；每日补给：永久普通背包堆叠物）。
- **收集箱（`CollectionBox`）**：SAO、生肖之灵、三国志三套常驻有效，角色单选一套生效（`character_collectbox_state`），原实例托管于角色隐藏 `CollectionBox` 容器（不混入普通背包查询、拒绝限时/过期物、往返保留原快照）。服务端经 `NOTI-0x03EB`（`permanent=1, remaining=0`）同步进度与选中态，由 A21 原生链路应用加成，不重复叠加到服务端基础属性帧。

---

## 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| [dimension-reset-tickets.md](dimension-reset-tickets.md) | `draft` | 旧异界券的目标范围、拒绝行为及与融合异界次数的关系 |
| [storage-and-sorting.md](storage-and-sorting.md) | `active` | 容器全量分区坐标、个人/账号/装扮/背包扩容阶梯、账号共享材料（`240`）、装扮栏 42B 尾块形状、自动整理与整理锁、货舱拆堆修复 |
| [equipment-and-disjoint.md](equipment-and-disjoint.md) | `active` | 装备穿戴与镜像称号簿、四模式分解与 `DisjointProviderId`、强化/增幅/调级/蜜蜡再封装、开孔与镶嵌、四路径修理、装扮合成及副职业协同 |
| [synthesis-and-cards.md](synthesis-and-cards.md) | `active` | [装备合成、卡片升级与衍生道具玩法](synthesis-and-cards.md)：装备合成器与赛丽亚合成、镇魂武器开光与设计图制作、龙跃成长、怪物卡片合成/升级、金币上限提升、抓娃娃机、光环皮肤槽与公开强化房 |

---

## 关联协议

> 线级字段偏移、字节宽度与实机样本保留在 `protocol/`，此处仅说明业务归属与编排入口。

- **跨协议流程**：
  - [flow-item-effects.md](../../../protocol/patterns/flow-item-effects.md)：物品使用与效果结算链路
  - [flow-equipment-disjoint.md](../../../protocol/patterns/flow-equipment-disjoint.md)：装备分解完整编排
  - [flow-inventory-sort.md](../../../protocol/patterns/flow-inventory-sort.md)：背包自动整理与锁列表同步
  - [flow-package-opening.md](../../../protocol/patterns/flow-package-opening.md)：礼包/礼盒开启、品级种子与溢出转邮件
- **核心 C2S / S2C 协议**：

| 协议号 | 方向 | 业务用途 | 协议资料 |
|---|---|---|---|
| `0x0012` | C2S | 物品丢弃、跨栏位/仓库存取、晶之契约扣料 | [0x0012.md](../../../protocol/game/client-to-server/0x0012.md) |
| `0x0013` | C2S | 同容器/跨容器移动、拆分、合并、装备穿戴与卸下 | [0x0013.md](../../../protocol/game/client-to-server/0x0013.md) |
| `0x0014` | C2S | 背包/装扮/宠物/仓库分区自动整理 | [0x0014.md](../../../protocol/game/client-to-server/0x0014.md) |
| `0x0017` | C2S | 装备修理（NPC 收费、契约自动修理、修理券、修复剂） | [0x0017.md](../../../protocol/game/client-to-server/0x0017.md) |
| `0x001A` | C2S | NPC 与便携分解机分解装备 | [0x001A.md](../../../protocol/game/client-to-server/0x001A.md) |
| `0x002C` / `0x0204` | C2S | 普通消耗品使用（`0x002C`）与专用消耗品动作（`0x0204`，含疲劳药/瞬移等） | [0x002C.md](../../../protocol/game/client-to-server/0x002C.md) · [0x0204.md](../../../protocol/game/client-to-server/0x0204.md) |
| `0x0050` | C2S / S2C | 装备强化（`method=0`）与增幅（`method=1`） | [0x0050.md](../../../protocol/game/client-to-server/0x0050.md) · [CMD-0x0050.md](../../../protocol/game/server-to-client/CMD-0x0050.md) |
| `0x0051` / `0x01C8` | C2S / S2C | 黄金蜜蜡再封装 / 基础品级调级箱（`0x0051`）、魔封指定词条品级调整（`0x01C8`） | [0x0051.md](../../../protocol/game/client-to-server/0x0051.md) · [CMD-0x0051.md](../../../protocol/game/server-to-client/CMD-0x0051.md) · [0x01C8.md](../../../protocol/game/client-to-server/0x01C8.md) · [CMD-0x01C8.md](../../../protocol/game/server-to-client/CMD-0x01C8.md) |
| `0x0063` | C2S / S2C | 普通/黄金装扮合成器 | [0x0063.md](../../../protocol/game/client-to-server/0x0063.md) · [CMD-0x0063.md](../../../protocol/game/server-to-client/CMD-0x0063.md) |
| `0x00C9` / `0x00CE` / `0x0379` / `0x037A` | C2S | 时装/装备钻孔与徽章镶嵌 | [0x00CE.md](../../../protocol/game/client-to-server/0x00CE.md) · [0x00C9.md](../../../protocol/game/client-to-server/0x00C9.md) · [0x037A.md](../../../protocol/game/client-to-server/0x037A.md) · [0x0379.md](../../../protocol/game/client-to-server/0x0379.md) |
| `0x00EB` / `0x00F1` / `0x0455` | C2S | 玩家分解机进店与执行（`0x00F1`/`0x00EB`）、勇者装备分解机（`0x0455`） | [0x00F1.md](../../../protocol/game/client-to-server/0x00F1.md) · [0x00EB.md](../../../protocol/game/client-to-server/0x00EB.md) · [0x0455.md](../../../protocol/game/client-to-server/0x0455.md) |
| `0x00ED` | C2S | 城镇瞬移消耗品 | [0x00ED.md](../../../protocol/game/client-to-server/0x00ED.md) |
| `0x00F9` / `0x00FA` / `0x00FB` | C2S / S2C | 装备安全锁锁定、申请解锁与锁列表同步 | [0x00F9.md](../../../protocol/game/client-to-server/0x00F9.md) · [0x00FA.md](../../../protocol/game/client-to-server/0x00FA.md) · [NOTI-0x00FB.md](../../../protocol/game/server-to-client/NOTI-0x00FB.md) |
| `0x0131`–`0x0134` / `0x0198` / `0x01AF` | C2S | 账号金库创建/升级/金币存取、个人仓库与主背包升级票 | [0x0131.md](../../../protocol/game/client-to-server/0x0131.md) · [0x0132.md](../../../protocol/game/client-to-server/0x0132.md) · [0x0133.md](../../../protocol/game/client-to-server/0x0133.md) · [0x0134.md](../../../protocol/game/client-to-server/0x0134.md) · [0x0198.md](../../../protocol/game/client-to-server/0x0198.md) · [0x01AF.md](../../../protocol/game/client-to-server/0x01AF.md) |
| `0x0197` / `0x01B6` | C2S | 装备合成、魔法封印词条转换 | [0x0197.md](../../../protocol/game/client-to-server/0x0197.md) · [0x01B6.md](../../../protocol/game/client-to-server/0x01B6.md) |
| `0x019C` / `0x019D` | C2S | 称号簿佩戴（镜像）与存入/取出 | [0x019C.md](../../../protocol/game/client-to-server/0x019C.md) · [0x019D.md](../../../protocol/game/client-to-server/0x019D.md) |
| `0x02CA` / `0x02CB` | C2S | 背包整理锁定切换与显式解锁 | [0x02CA.md](../../../protocol/game/client-to-server/0x02CA.md) · [0x02CB.md](../../../protocol/game/client-to-server/0x02CB.md) |
| `0x03E5`–`0x03E8` / `NOTI-0x03EB` | C2S / S2C | 收集箱选择、放入、取出、延期拒绝与进度推送（`NOTI-0x0381` 为旧兼容基线） | [0x03E5.md](../../../protocol/game/client-to-server/0x03E5.md) · [0x03E6.md](../../../protocol/game/client-to-server/0x03E6.md) · [0x03E7.md](../../../protocol/game/client-to-server/0x03E7.md) · [0x03E8.md](../../../protocol/game/client-to-server/0x03E8.md) · [NOTI-0x03EB.md](../../../protocol/game/server-to-client/NOTI-0x03EB.md) · [NOTI-0x0381.md](../../../protocol/game/server-to-client/NOTI-0x0381.md) |
| `NOTI-0x000D` / `NOTI-0x000E` / `NOTI-0x0002` / `NOTI-0x00AC` | S2C | 全量库存快照、单槽增量刷新、角色穿戴/外观同步、服务端消耗品冷却恢复 | [NOTI-0x000D.md](../../../protocol/game/server-to-client/NOTI-0x000D.md) · [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) · [NOTI-0x0002.md](../../../protocol/game/server-to-client/NOTI-0x0002.md) · [NOTI-0x00AC.md](../../../protocol/game/server-to-client/NOTI-0x00AC.md) |

---

## 代码落点

- **Data**：`Server/src/Dfo.Server.Data/Inventory/`（`A21InventoryLayout.cs`、`ItemSnapshot.cs`、`ItemLifetime.cs`、`ItemAdmissionRule.cs`、`ItemTraits.cs`、`AccountMaterialCatalog.cs`、`StackableItemCore.cs`、`ItemCatalog.cs` 及各类业务模型）。
- **Abstractions**：`Server/src/Dfo.Server.Abstractions/Inventory/`（`ItemRecord.cs`、`ItemLifecycleScope.cs`、`LegacyInventoryStorageCoordinates.cs`、`IBusinessInventorySlotDomainService.cs`、`ICharacterBusinessInventoryDomainService.cs`、`ICargoTransferDomainService.cs`、`EquipmentInstances.cs`、`AvatarInstances.cs` 等接口）。
- **Application**：
  - `Server/src/Dfo.Server.Application/Inventory/`：核心容器、移动、整理、发放、过期清理、修理、分解、强化/增幅、品级/再封装、开孔/镶嵌、装扮合成、开包、消耗品使用与冷却等全部领域服务与规则服务。
  - `Server/src/Dfo.Server.Application/ExpertJobs/`：副职业（分解师/附魔师/炼金/控偶）生产、提取与摊位结算。
- **Persistence**：`Server/src/Dfo.Server.Persistence/Inventory/`（`SqliteItemDomainStore.cs` 及 `Custody`/`Mail`/`Auction`/`PrivateStore`/`GuildWarehouse` 分部、`RunItemDomainStore.cs`、`InventoryItemCore.cs`、`InventoryItemTables.cs`、`InventoryStateTables.cs`、`SqliteConsumableCooldownTable.cs`、`SqliteInventoryExpansionStateTable.cs`、`SqliteEquipmentUnlockDeadlineTable.cs`、`SqliteTimedItemEffectTable.cs`、`SqliteEpicBookDomainStore.cs`）。
- **Protocol**：`Server/src/Dfo.Server.Protocol/Game/` 下对应各业务切片（`MoveItemSpace`、`InventorySort`、`Warehouse`、`GuildWarehouse`、`DeleteItem`、`UseStackable`、`RepairItem`、`DisjointItem`、`ReinforceItem`、`Forging`、`ResetItemQuality`、`ResetRandomOption`、`MagicSeal`、`EnchantByBead`、`ItemSockets`、`EmblemOperations`、`EquipmentLocks`、`EquipmentCompound`、`EquipmentDurability`、`AvatarCompound`、`AvatarDisjoint`、`AvatarConversion`、`AvatarTreatment`、`TitleBook`、`CollectionBox`、`PackageOpening`、`LotteryOpening`、`EntryInventory`、`ExpertJobs`、`StateSynchronization`）。

---

## 持久化与表归属

| 表名 | 写入归属 | 用途说明 |
|---|---|---|
| `items` | 本域独占（`SqliteItemDomainStore`） | 世界物品表：82B `item_core`、时装 6 列、宠物 8 列、`is_mirror` / `mirror_source_uid`。 |
| `item_slots` | 本域独占（`SqliteItemDomainStore`） | 槽位位置表：`(owner_scope, owner_id, list_type, slot_index)` 唯一键，保存 `kind`、`core_uid`、`count`。 |
| `character_container_state` | 本域独占 | 角色容器容量参数（个人仓库、装扮栏、主背包扩容 `list_param16`）。 |
| `account_cargo_state` | 本域独占 | 账号金库开放格数（`selection_key`）与金库金币（`value32`）。 |
| `character_item_locks` | 本域独占 | 装备安全锁与解锁倒计时记录。 |
| `character_consumable_cooldowns` / `character_timed_item_effects` | 本域独占 | 服务端持久化消耗品冷却与限时道具效果（旧 `character_item_cooldowns` 仅保留历史读取对照）。 |
| `character_collectbox_state` | 本域独占 | 角色收集箱当前选中箱号（旧 `character_collectbox_slots` 仅作历史诊断保留，不作为新真源）。 |
| `title_book_unlocks` | 本域独占 | 称号簿解锁记录（实体原件存于 `item_slots` 称号簿容器 19–23）。 |
| `daily_refill_settings` / `account_epic_pieces` | 本域独占 | 每日补给配置与账号史诗碎片图鉴。 |
| `guild_warehouse` / `guild_warehouse_items` / `guild_warehouse_history` | 本域提供托管，公会域协调权限 | 公会仓库槽位与存取历史。 |
| `auction_custody` / `private_store_custody` | 本域 `Custody` 适配器 | 拍卖行挂单与个人商店陈列格物品托管，与 `items` 保持归属互斥。 |
| `character_expert_job` / `character_expert_job_recipes` | 副职业子域 | 副职业类型、经验、设备耐久与已学配方。 |

> `items.core_uid` 无数据库唯一约束，依赖 `ItemLifecycleScope` 与 `Custody` 守恒约束并在入场时检查重复行身份；`items.item_uid` 线上编码统一使用 `checked` 转换。

---

## 已知边界与待决事项

1. **徽章栏与晶体区分界（历史失谐）**：`A21InventoryLayout` 将徽章栏定为 `Main/289..351`、保留 `352..353`、账号共享材料定为 `354..364`；历史 `PvfEntryLifecycleContentSource.ResolveSlotRange` 曾将晶体映射到 `345..359`，重构时需保证所有放置路径均以 `A21InventoryLayout` 与 `SharedMaterial` 为唯一准绳。
2. **宠物穿戴与神器槽位偏移**：`Equipment/25`（穿戴宠物）与 `26..28`（宠物装备/神器）来自上游参考，仍待 A21 实机抓包最终裁决；历史错放 `Main` 的宠物装备不自动归位。
3. **背包扩容负重联动**：主背包三阶段扩容已闭合格数与线参数（`0/8/16/24`），商品说明宣称的每阶段 `+10kg` 负重尚待实机核对客户端是否自算。
4. **消耗品 CD 全量迁出**：无维护标签消耗品（含组 100 契约人偶等）按设计应完全退出服务端会话 CD，各入口需按重构方案逐步清理并做实机差分。
5. **固定等级强化/增幅券与特殊蜜蜡**：普通强化/增幅（`0x0050`）已验收，固定等级券变体及“一口黄金蜜蜡”（`490000345`）仍为独立待补范围；部分新协议拒绝码的原生客户端提示文案待实机核名。
6. **入场聚合演进说明**：早期调查 `eacd6d279731:Docs/CharacterEntryFacesInventory.md` 提及的 `SelectedSessionRuntimeDirectory` 已删除（#186），在线状态归 `IOnlineCharacterRuntimeDomainService`，入场库存经 `InventoryEntryAssembly` 实时读取投影，不再回写整份会话库存副本。

---

## 历史证据回链

- 模型与坐标基线：`eacd6d279731:Docs/ItemWorldModel.md`、`eacd6d279731:Docs/InventoryCoordinateDissonances.md`、`eacd6d279731:Docs/CharacterEntryFacesInventory.md`、`eacd6d279731:Document/ItemContainers.md`、`eacd6d279731:Document/ItemAdmissionRules.md`、`eacd6d279731:Document/inventory-slot-coordinate-boundaries.md`、`eacd6d279731:Document/ItemCatalog.md`
- 参照服对照（仅语义参考，非本仓实现）：`eacd6d279731:Docs/新版背包架构业务接入规范.md`、`eacd6d279731:Docs/GM工具_新背包表结构与ItemCore语义.md`
- 期限与清理：`Document/Avatar-Permanent-20260909.md`、`eacd6d279731:Document/ItemExpiration-20261014.md`、`eacd6d279731:Document/OnlineExpiredItemCleanup-20261014.md`
- 收集箱与消耗品 CD：`Document/CollectionBox-Design-20261019.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/JP86-消耗品CD全链路分析与重构方案-20261128.md`
- 仓库、整理、装备与分解专项：见 [storage-and-sorting.md](storage-and-sorting.md) 与 [equipment-and-disjoint.md](equipment-and-disjoint.md)
