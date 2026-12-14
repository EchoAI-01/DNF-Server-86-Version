---
id: domain.inventory.storage-and-sorting
title: 仓库、容器分区与自动整理
layer: domain
domain: inventory
status: active
protocols:
  - 0x0012
  - 0x0013
  - 0x0014
  - 0x0131
  - 0x0132
  - 0x0133
  - 0x0134
  - 0x0198
  - 0x01AF
  - 0x02CA
  - 0x02CB
  - NOTI-0x000D
  - NOTI-0x000E
  - NOTI-0x00FB
code_roots:
  - Server/src/Dfo.Server.Data/Inventory/A21InventoryLayout.cs
  - Server/src/Dfo.Server.Data/Inventory/AccountMaterialCatalog.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/LegacyInventoryStorageCoordinates.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/IBusinessInventorySlotDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/ICargoTransferDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/AccountMaterialRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/BusinessInventorySlotDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CargoTransferDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CharacterBusinessInventoryDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CharacterContainerDomainService.cs
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.cs
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.GuildWarehouse.cs
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteInventoryExpansionStateTable.cs
  - Server/src/Dfo.Server.Protocol/Game/MoveItemSpace
  - Server/src/Dfo.Server.Protocol/Game/InventorySort
  - Server/src/Dfo.Server.Protocol/Game/Warehouse
  - Server/src/Dfo.Server.Protocol/Game/GuildWarehouse
  - Server/src/Dfo.Server.Protocol/Game/EntryInventory
evidence:
  - eacd6d279731:Document/inventory-slot-coordinate-boundaries.md
  - Document/WarehouseStorageDesign-20261002.md
  - Document/AccountMaterialBag.md
  - eacd6d279731:Document/avatar-container-entry-shape.md
  - Document/自动整理实现与70端证据-20260929.md
  - eacd6d279731:Document/宠物装备入包分区错误-20260922.md
  - eacd6d279731:Document/cargo-stack-repair-20261113/repair_split_piles.py
  - eacd6d279731:Docs/InventoryCoordinateDissonances.md
updated: 2026-12-13
---

# 仓库、容器分区与自动整理

本专题覆盖服务端全量容器分区映射、个人仓库与账号金库的存取/扩容、账号共享材料容器、装扮栏线级条目形状、背包自动整理与整理锁，以及货舱拆堆一致性规则。

## 触发入口与前置条件

- **触发方式**：
  - 物品移动、拆分、合并、跨栏位存取：`CMD 0x0013`（同/跨容器移动）与 `CMD 0x0012`（个人/账号仓库存取等）。
  - 账号金库管理：`CMD 0x0131`（创建）、`CMD 0x0132`（升级）、`CMD 0x0133`（存金币）、`CMD 0x0134`（取金币）。
  - 个人仓库与主背包升级票：`CMD 0x0198`（个人仓库升级票）、`CMD 0x01AF`（主背包扩容票）；装扮栏与商城直购扩容走 `CMD 0x0040`。
  - 自动整理与整理锁：`CMD 0x0014`（分区整理）、`CMD 0x02CA`（整理锁切换）、`CMD 0x02CB`（显式解锁）。
- **前置校验**：
  - 精确在线会话校验、单账号独占执行门、拒绝陈旧连接/非所属角色及副本中不允许的仓库操作。
  - 账号金库创建要求角色等级 `>= 60`；入库必须校验物品可转移性、未锁定、未过期与允许空间，不能沿用个人仓库许可。

---

## 核心规则与状态流转

### 1. 全量容器与分区坐标（`A21InventoryLayout`）

所有协议坐标与业务槽的唯一静态转换表在 `Server/src/Dfo.Server.Data/Inventory/A21InventoryLayout.cs`：

| A21 容器 (`InventoryContainerType`) | A21 槽位闭区间 | 业务空间 (`BusinessInventorySpace`) | 局部索引范围 | 说明 |
|---|---:|---|---:|---|
| `Main` (0) | `0..2` | 虚拟资源 | — | 金币(0)、复活币(1)、胜点(2)，非普通物品槽 |
| `Main` (0) | `3..8` | `QuickSlot` | `0..5` | 道具快捷栏（与主背包同空间，非独立表） |
| `Main` (0) | `9..64` | `CarriedEquipment` | `0..55` | 装备分页（初始开放 32 格，最高 56 格） |
| `Main` (0) | `65..120` | `Consumable` | `0..55` | 消耗品分页 |
| `Main` (0) | `121..176` | `Material` | `0..55` | 材料分页 |
| `Main` (0) | `177..232` | `Quest` | `0..55` | 任务材料分页 |
| `Main` (0) | `233..288` | `ExpertMaterial` | `0..55` | 副职业材料分页 |
| `Main` (0) | `289..351` | `AvatarEmblem` | `0..62` | 徽章分页（`352..353` 为保留槽） |
| `Main` (0) | `354..364` | `SharedMaterial` | `0..10` | 账号共享材料投影（内部容器 `240`） |
| `Avatar` (1) | `0..209` | `Avatar` | `0..209` | 装扮栏（初始 105 格，15 档×7 格，最高 210 格） |
| `PersonalCargo` (2) | `0..199` | `PersonalCargo` | `0..199` | 个人仓库（初始 8 格，最高 200 格） |
| `Equipment` (3) | `0..11` | `WornAvatar` | `0..11` | 穿戴装扮（0..10 有 PVF 键；11 无声明键） |
| `Equipment` (3) | `12..24` | `WornEquipment` | `0..12` | 穿戴装备（12=武器，13=称号，14..18=防具，19..21=首饰，22=辅助，23=魔法石，24=副武器） |
| `Equipment` (3) | `25` | `WornCreature` | `0` | 穿戴宠物（偏移待 A21 实机最终裁决） |
| `Equipment` (3) | `26..28` | `WornCreatureEquipment` | `0..2` | 宠物装备/神器（偏移待 A21 实机最终裁决） |
| `Equipment` (3) | `29..31` | `WornEquipmentExtension` | `0..2` | 扩展穿戴位（31=公会勋章 `WornGuildMedal`） |
| `Pet` (7) | `0..139` | `CreatureInventory` | `0..139` | 宠物本体栏 |
| `Pet` (7) | `140..188` | `CreatureEquipment` | `0..48` | 宠物装备栏 |
| `Pet` (7) | `189..239` | `CreatureConsumable` | `0..50` | 宠物消耗品栏 |
| `AccountCargo` (12) | `0..119` | `AccountCargo` | `0..119` | 账号金库（未创建 0 格，最高 120 格） |
| `GuildMedal` | `0..48` / `49..97` | `GuildMedal` / `GuardianGem` | `0..48` | 勋章栏 / 守护珠栏 |
| `QuickSlot` (29) | `3..8` | `TowerQuickSlot` | `0..5` | 死亡塔易失快捷栏（内存容器，退塔/断线清空） |

> 历史错放 `Main` 的宠物装备（如 2026-09-22 实测拾取/翻牌落入 `Main`）**不自动归位**；旧 `Equipment/24` 仅在入场事务中按模板与 kind 安全归位并先检查全量碰撞。

### 2. 四类容器扩容模型（禁止统一公式）

| 容器 | 归属 | 阶段与容量 | 协议参数 (`list_param16` / `selection_key`) | 升级规则要点 |
|---|---|---|---|---|
| **个人仓库** | 角色 | `8, 24, 40, 56, 72, 88, 104, 120, 136, 152, 168, 184, 200` | **已开放格数** | 实体票（`0x0198`）允许有效更高档跨档升级；商城仅允许下一档，重复或跳档拒绝。 |
| **账号金库** | 账号 | `0`（未建）, `1, 8, 16, 24, 32, 40, 48, 56, 64, 72, 80, 88, 96, 104, 112, 120` | **已开放格数**（另含 `value32` 金币余额） | 读取 A21 `etc/accountcargo.etc` 六列：60 级 10 万金币建 1 格；1→8 为 200 万金币；24/32 格各需物品 `3299 × 250`；其余档走商城商品。金币上限 1000 万→1 亿→1.5 亿→…→4 亿（56 格起）。 |
| **装扮栏** | 角色 | `105` 起，15 档×7 格，最大 `210` | **新增格数**（`0, 7, …, 105`） | A21 客户端将参数 `+ 105` 得容量、`/ 7` 得阶段（上限 15）。仅支持商城逐档扩展。 |
| **随身背包** | 角色 | 各分页 `32 → 40 → 48 → 56` | **新增格数**（`0, 8, 16, 24`） | A21 客户端右移 3 位得阶段（`32 + 8 × 阶段`）。快捷栏不扩展；支持商城三阶段商品（`101098` / `102046` / `102531`）及 `0x01AF` 升级票。 |

- **容量真源与超容保护**：容器开放范围在事务内实时读取持久化参数（不缓存登录时 `ContainerShape`）。历史已落在未开放格的物品保留可读/可取出，不删除也不赠送扩容，但禁止向未开放格新增或整理覆盖。

### 3. 账号共享材料容器（`SharedMaterial = 240`）

六种晶体与五种品级灵魂作为账号拥有的普通物品容器持久化在 `items + item_slots`（内部 `list_type = 240`，不发送给客户端），入场与刷新统一投影为 `Main/354..364`：

- **晶体（局部槽 `0..5` → `Main/354..359`）**：黑 `3033`、白 `3034`、红 `3035`、蓝 `3036`、无色 `3037`、金 `3262`。
- **品级灵魂（局部槽 `6..10` → `Main/360..364`）**：普通 `10100115`、高级 `10100116`、稀有 `10099773`、神器 `10099774`、传说 `10099775`。
- **边界**：宇宙灵魂（`3257..3260`）仍是角色普通材料栏物品。共享槽每槽仅收指定材料，数量上限 `int.MaxValue`；满槽整笔拒绝，不向快捷栏溢出。技能/强化等扣料不自动从个人或账号金库扣材料。非零余额校正经 `AccountMaterialNotifications` 过滤 0 余额，防止客户端弹出“获得 ×0”。

### 4. 装扮栏线级条目形状（实机硬约束）

- **结论（已实机判定）**：`NOTI 0x000D` / `0x000E` 中装扮栏（`listType = 1`）的每条条目必须是 **101 字节记录 + 42 字节长度前缀扩展块**；主背包（`listType = 0`）中无论是否装有时装，均**不得**追加该尾块。
- **判定条件必须按容器（`listType == 1`），严禁按 `ItemKind == 8`**：按物品种类判断会导致主背包时装触发栈溢出（`0xC0000409`），装扮栏漏发尾块会导致客户端将填充字节 `0x30303030` 当长度引发野指针崩溃（`0xC0000005`）。

### 5. 自动整理与整理锁

- **整理范围（`IInventorySortDomainService`）**：支持主背包装备、消耗品、材料、任务材料、副职业材料、徽章；装扮栏；宠物装备与宠物消耗品；个人仓库与账号金库。已穿装备、快捷栏、宠物本体不参与整理。
- **不变量**：
  - `SortLockFlag == 1` 的格子固定不动，其他物品跳过锁定格。
  - `ReorderAsync` 仅在同一业务空间的开放槽位间置换位置，**不合并堆叠、不改变数量、不换 UID**，因此安全保留历史超限整堆。
  - 排序条件（`0..4`）：默认 `kind → itemId → 原格序`（装扮默认按品质）；支持品质（史诗 > 传说 > 神器 > 异界 > 稀有 > 高级 > 普通）、等级递减、类型序、期限（先近后远、永久最后）。非法分类或超出 `0..4` 拒绝。
- **整理锁（`SortLockFlag`）**：独立于防交易安全锁（`EquipmentLockId`），直接复用 `ItemCore.SortLockFlag`，无需新表或新列。`0x02CA` 执行 Toggle（锁定回 `0x02CA`，解锁回 `0x02CB`），`0x02CB` 显式清除。快捷栏、已穿装备、宠物本体、徽章不支持整理锁。

### 6. 拆分、合并与货舱拆堆一致性（#314 修复语义）

- 拆分堆叠物必须保留源堆完整 `ItemCore`（含期限、交易限制等字段），合并要求两堆除数量外核心完全一致。
- 同一 `owner_scope / owner_id / list_type` 下若因历史缺陷产生多个除 4 字节 count（`item_core[5..9]`）外完全一致的 `template` 槽位（#314），离线修复必须同时更新 `item_slots.count` 与 `items.item_core[5..9]`，且必须在停服备份后核对 PVF 堆叠上限再执行（历史修复脚本见 `eacd6d279731:Document/cargo-stack-repair-20261113/repair_split_piles.py`）。

---

## 数据模型与持久化

- `items` + `item_slots`：角色容器使用 `owner_scope='character'`，账号金库（`list_type=12`）与账号共享材料（`list_type=240`）使用 `owner_scope='account'`，唯一键包含 `(owner_scope, owner_id, list_type, slot_index)`，账号金库查询严格限定 `list_type=12`，不会吸入 `240`。
- `character_container_state`：持久化角色个人仓库、装扮栏、主背包 `list_param16`。
- `account_cargo_state`：持久化账号金库 `selection_key` 与 `value32`（金币），带条件比较写入防并发覆盖。
- `guild_warehouse` / `guild_warehouse_items` / `guild_warehouse_history`：公会仓库独立托管表与操作流水。

---

## 协议交互说明

- **移动与存取**：[0x0013.md](../../../protocol/game/client-to-server/0x0013.md)、[0x0012.md](../../../protocol/game/client-to-server/0x0012.md)，提交后由 `NOTI-0x000E`（或全量 `NOTI-0x000D`）同步权威槽位。
- **仓库升级与金币存取**：[0x0131.md](../../../protocol/game/client-to-server/0x0131.md)、[0x0132.md](../../../protocol/game/client-to-server/0x0132.md)、[0x0133.md](../../../protocol/game/client-to-server/0x0133.md)、[0x0134.md](../../../protocol/game/client-to-server/0x0134.md)、[0x0198.md](../../../protocol/game/client-to-server/0x0198.md)、[0x01AF.md](../../../protocol/game/client-to-server/0x01AF.md)。
  - **关键时序**：金币存取（`0x0133`/`0x0134`）成功返回 `[1] + i32 金库绝对余额`；A21 客户端成功分支会按本次缓存金额本地增减随身金币，因此服务端必须**先发 ACK，再发权威 Main / AccountCargo 快照**，避免客户端重复扣款显示。
- **自动整理**：[0x0014.md](../../../protocol/game/client-to-server/0x0014.md)、[flow-inventory-sort.md](../../../protocol/patterns/flow-inventory-sort.md)。回包固定顺序：`CMD 0x0014 → NOTI 0x000D（含原金币与账号晶体） → NOTI 0x00FB（装备锁列表）`。
- **整理锁**：[0x02CA.md](../../../protocol/game/client-to-server/0x02CA.md)、[0x02CB.md](../../../protocol/game/client-to-server/0x02CB.md)，成功回 4 字节 `01 + u8 list + i16 slot`，无额外背包 delta。

---

## 错误处理、幂等与并发约束

- 仓库创建/升级/金币存取接入 `EffectOperationLedger` / `IRequestSettlementCommand`：同网络序列与同 body 重发只读取当前快照刷新，**绝不重发会触发客户端二次加减缓存金币的旧增量 ACK**。
- 扩容、扣金币、扣材料、改参数同属单一 SQLite 领域事务；任何校验失败或写入异常整笔回滚。
- 跨角色通过同账号金库存取装备时，同一事务转移 `item_slots` 归属并保留原 `item_uid` 与完整属性，跨账号访问显式拒绝。

---

## 代码与测试映射

- **实现路径**：
  - 布局与映射：`Server/src/Dfo.Server.Data/Inventory/A21InventoryLayout.cs`、`Server/src/Dfo.Server.Abstractions/Inventory/LegacyInventoryStorageCoordinates.cs`
  - 容器与存取：`Server/src/Dfo.Server.Application/Inventory/BusinessInventorySlotDomainService.cs`、`CargoTransferDomainService.cs`、`CharacterBusinessInventoryDomainService.cs`、`CharacterContainerDomainService.cs`
  - 共享材料：`Server/src/Dfo.Server.Data/Inventory/AccountMaterialCatalog.cs`、`Server/src/Dfo.Server.Application/Inventory/AccountMaterialRuleService.cs`
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/MoveItemSpace/`、`InventorySort/`、`Warehouse/`、`GuildWarehouse/`、`EntryInventory/`
- **测试覆盖**：`Server/tests/Dfo.Server.Application.Tests/` 与 `Server/tests/Dfo.Server.Protocol.Tests/` 下仓库容量阶梯、金币上限/并发回滚、跨角色共享/跨账号隔离、共享材料 11 种存取与迁移、整理/锁定/不合堆/UID 守恒回归套件。

---

## 证据与参考

- 坐标与分区边界：`eacd6d279731:Document/inventory-slot-coordinate-boundaries.md`、`eacd6d279731:Docs/InventoryCoordinateDissonances.md`、`eacd6d279731:Document/宠物装备入包分区错误-20260922.md`
- 仓库扩容与共享材料：`Document/WarehouseStorageDesign-20261002.md`、`Document/AccountMaterialBag.md`
- 装扮栏 42B 实机判定：`eacd6d279731:Document/avatar-container-entry-shape.md`
- 自动整理与整理锁（已实机验收）：`Document/自动整理实现与70端证据-20260929.md`
- 货舱拆堆历史修复脚本：`eacd6d279731:Document/cargo-stack-repair-20261113/repair_split_piles.py`
