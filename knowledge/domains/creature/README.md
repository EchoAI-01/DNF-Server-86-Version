---
id: domain.creature.overview
title: 宠物系统
layer: domain
domain: creature
status: active
protocols:
  - 0x002C
  - 0x0064
  - 0x0065
  - 0x0066
  - 0x007A
  - 0x022E
  - 0x03DC
  - NOTI-0x000E
  - NOTI-0x0061
  - NOTI-0x0064
  - NOTI-0x0065
  - NOTI-0x0066
  - NOTI-0x0067
  - NOTI-0x0068
  - NOTI-0x0069
  - NOTI-0x006A
  - NOTI-0x006B
code_roots:
  - Server/src/Dfo.Server.Abstractions/Creatures
  - Server/src/Dfo.Server.Application/Creatures
  - Server/src/Dfo.Server.Persistence/Creatures
  - Server/src/Dfo.Server.Protocol/Game/Creatures
  - Server/src/Dfo.Server.Data/Inventory/InventoryCreatureDetailState.cs
  - Server/src/Dfo.Server.Data/Content/CreatureCapsuleDefinitions.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfCreatureDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfCreatureRuleSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfCreatureCapsuleDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfCreatureEquipmentLifetimeSource.cs
evidence:
  - eacd6d279731:Docs/CreatureDomainDesign.md
  - protocol/patterns/flow-creature-lifecycle.md
  - protocol/game/client-to-server/0x03DC.md
  - eacd6d279731:Document/宠物装备入包分区错误-20260922.md
  - eacd6d279731:Document/宠物装扮分区测试准备-20260929.md
  - Document/tasks/creature-system/verification/closeout-20260930.md
  - Document/tasks/creature-system/verification/instance-refactor-20260930.md
  - eacd6d279731:Document/tasks/item-container-lifecycle/creature-implementation-report.md
  - eacd6d279731:Document/tasks/unified-item-record/pet-implementation-report.md
updated: 2026-12-13
---

# 宠物系统

本域负责宠物（Creature）与宠物蛋的实例模型、孵化、出战/卸下、改名、饱食度在线时钟与喂养、清房经验成长、普通自动进化、宠物封印胶囊以及宠物装备/消耗品业务规则。

## 边界与职责

- **负责**：
  - 宠物与宠物蛋的领域实例（`IPetInstance` / `IEggInstance`）状态机及事务内一致性。
  - PVF 宠物种类、经验阈值表、进化链、宠物装备经验加成、出生有效期与封印胶囊映射表的规则解析。
  - 在线饱食度时钟推进、城镇/进场条件复活、清房经验去重与结算，以及提交后的宠物状态/场景广播投影。
  - 宠物孵化、改名、封印胶囊（`CMD 0x03DC`）的业务裁决与协议编解码。
- **不负责**：
  - 通用背包容器存储、跨槽位移动/交换/穿戴与统一物品记录持久化：归 [背包与物品总览](../inventory/README.md)。
  - 饲料通用消耗品触发入口（`CMD 0x002C`）与通用礼包开箱（开胶囊还原宠物蛋）：归 [背包与物品总览](../inventory/README.md)。
  - 商城购买宠物蛋或封印胶囊（如商城 `102237`）的限购与扣费结算：归 [商城系统](../shop/README.md)。
  - 宠物跨界石经邮件转移到同账号其他角色的投递承载：归 [邮箱系统](../mail/README.md)。
  - 地下城清房事件产生与副本生命周期：归 [地下城与副本准入](../dungeon/README.md)。

## 核心概念与数据模型

### 统一物品记录与实例身份

宠物不再使用独立的 `character_creatures` 表，而是与所有物品共享统一物品记录（`items` + `item_slots`），由单一写入者 `SqliteItemDomainStoreSession` 维护：

- **唯一身份**：宠物的实例键直接取自 `ItemSnapshot.ItemUid`（要求 `LegacyKind == 5` 且 `CreatureDetail` 非空）；列表投影按 `held.item_uid` 稳定排序。槽位仅表示当前库存位置，不作为宠物身份。
- **实例句柄与事务边界**：调用方通过 `ICreatureDomainService.Of(characterId)` 按 `ItemUid` 或当前出战槽获取 `IPetInstance` / `IEggInstance`。实例持有本次事务的 `ItemReference` 并绑定事务生命周期：物品被移走、替换、或事务进入 `Prepare` / `Commit` / `Rollback` 后句柄立即失效，下一用例必须重新查找。
- **场景 ID 与宠物 UID 隔离**：改名、死亡、复活、进化等场景通知使用玩家场景 `WireUserId`；饱食度通知（`NOTI 0x0067`）与宠物列表详情（`NOTI 0x0069`）使用宠物 `ItemUid`，两者不可混用。

### 三层结构

| 层级 | 职责 | 关键类型 |
|---|---|---|
| **规则层** | 只读消费 PVF 档案：种类定义（`creature/creature.lst`、`[creature species]` 映射）、经验曲线（`creature/exptable.tbl`）、进化链（`[output index]`）、宠物装备经验加成、出生有效期、封印胶囊分表 | `ICreatureRuleService`、`CreatureRuleService`、`CreatureRules`、`ICreatureSealRuleService`、`CreatureSealRuleService` |
| **实例层** | 封装单只宠物/蛋的状态转换与不变量校验；读取始终叠加本事务最新写入，不直接提交事务或发包 | `PetInstance`、`EggInstance`、`CreatureInstanceContext` |
| **运行时与投影层** | 维护在线会话的饱食度小数余额、战斗/城镇状态切换、1 秒周期调度（`CreatureClockService`）、清房经验去重队列，以及事务提交后的 `NOTI` 推送与可见受众解析 | `CreatureRuntimeDomainService`、`AdvanceCreatureTickCommandHandler`、`CreatureVisibleRecipients` |

### 实例状态字段语义

`CreatureState` 与 `InventoryCreatureDetailState` 承载单只宠物的核心状态：

| 领域字段 | 存储 / 线级对应字段 | 业务语义 |
|---|---|---|
| `ItemUid` | `items.item_uid` / `PetKey` | 宠物实例唯一 UID |
| `ItemTemplateId` | `items.item_id` | 当前宠物或宠物蛋装备模板 ID |
| `Stomach` / `ExactStomach` | `creature_field04` / `Field04` | 饱食度（`0..100`）；`> 0` 视为存活，归零触发饥饿死亡；运行态可保留小数余额 |
| `Experience` | `ProgressValue` | 当前累计经验值 |
| `Level` | `FieldAfterValue` | 当前等级 |
| `NameBytes` | `CreatureText` | 宠物自定义名字原始字节（改名校验上限 12 字节） |
| `ModeFlag` | `ModeFlag` | 模式判别位（普通成长仅在 `ModeFlag == 0` 生效；`== 1` 时线级附带额外两字节） |
| `Mode1Field0A` / `Mode1Field0B` | `Mode1Field0A` / `Mode1Field0B` | `ModeFlag == 1` 透传扩展字段 |
| `TailFlag` | `TailFlag` | 名字字段后的尾部标志字节（默认 `0`） |

## 宠物生命周期

### 1. 孵化（Egg → Pet）

- **触发**：`CMD 0x0066`（严格 3 字节：`list=7` + `i16 slot`，要求位于 `CreatureInventory` 槽位 `0..139`）。
- **状态转换**：`EggInstance.BirthAsync` 校验物品未过期、模板为宠物蛋（`IsEgg == true`）且 `HatchOutputTemplateId` 指向同 `CreatureId` 的非蛋宠物模板。
- **结果**：保留原 `ItemUid` 与原槽位，将模板切换为孵化目标宠物，初始化 `Stomach = 100`、`Experience = 0`、`Level = 1`、`NameBytes = []`、`ModeFlag = 0`，按 `BirthExpirationAsync` 写入出生有效期，并重置在线时钟余额（作废旧蛋余额；同一蛋重复孵化返回拒绝）。
- **回包顺序**：`CMD 0x0066` 成功 `01` → `NOTI 0x000E`（宠物栏原槽刷新）→ `NOTI 0x0069`（新宠物详情）；不发送场景进化通知。失败统一回 `CMD 0x0066` 拒绝码 `02`。

### 2. 出战、入场复活与离线结算

- **出战位置**：佩戴宠物位于装备栏 `list_type = 3, slot_index = 25`（`BusinessInventorySpace.WornCreature`）。
- **入场条件复活**：角色进场时，`PetRevivalEntryParticipant` 调用 `ICreatureStore.ReviveIfEmptyAsync` 对饱食度 `<= 0` 的佩戴宠物执行条件复活（写 `Field04 = 1`，持久化 `FlushAsync` 时校验角色有效且当前仍 `Field04 <= 0`），并在尾帧阶段同步 `NOTI 0x0067` / `NOTI 0x006B`。
- **离场结算**：会话退出时，`CreatureDepartureParticipant` 触发 `CreatureRuntimeDomainService.LeaveAsync`，在离开前结算已流逝的在线饱食度并清理运行态登记；**离线期间不累计饱食度变化**。

### 3. 改名

- **触发**：`CMD 0x0064`（`i16 slot` + `u8 list=7` + `dstring name`），消耗品来源必须位于 `CreatureConsumable`（索引 `0..50`），通常为宠物改名卡（模板 `25`）。
- **校验**：当前必须佩戴有效未过期宠物；`NameBytes` 长度 `<= 12` 且不含 `0x00`、`< 0x20` 或 `0x7F` 控制字符。
- **事务与广播**：经统一效果结算同事务扣减改名卡并更新 `NameBytes`；提交后先向主人及当前可见场景成员广播 `NOTI 0x0065`，再向主人回 `CMD 0x0064` 成功与改名卡槽位 `NOTI 0x000E`。

### 4. 在线饱食度推进与喂养

- **在线时钟口径**（`CreatureRules.AdvanceStomach`）：
  - `HungerEnabled == false` 时饱食度恒为 `100`。
  - **战斗中佩戴**：每 `60` 秒消耗 `1` 点饱食度，下限 `0`。
  - **城镇/非战斗或未佩戴**：每 `360` 秒恢复 `1` 点饱食度，上限 `100`。
  - 从战斗切回城镇时，若当前佩戴宠物饱食度 `<= 0`，触发城镇复活将其置为 `1`。
  - 运行态按每 UID 记录 `(Value, Baseline, At)`：外部直接修改整数 `Field04` 时丢弃旧小数余额并重锚时间；仅改名或经验变化时保留小数余额。
- **饲料喂养**：通过通用消耗品入口 `CMD 0x002C` 使用宠物饲料（模板 `24`），同事务扣料并调用 `PetInstance.AddStomachAsync`（上限 `100`）。
- **通知**：饱食度变化向主人发 `NOTI 0x0067`；佩戴宠物饱食度跨零时，正数→零向可见成员广播 `NOTI 0x0064`（死亡），零→正数广播 `NOTI 0x006B`（复活）。

### 5. 清房经验成长与普通自动进化

- **清房经验**：副本房间清理奖励经 `QueueRoomExperience` / `GainRoomExperienceAsync` 按 `(DungeonRunId, MazeCell)` 去重，保留事件入队时佩戴的宠物 UID。
- **经验计算**：仅 `Stomach > 0`、`ModeFlag == 0`、`HungerEnabled != false` 的普通宠物可获得经验。若 `WornCreatureEquipment`（最多 3 件）中佩戴了满足宠物等级门槛（`[creature minimum level]`）的宠物装备，按 `[creature experience amount rate]` 百分比累加加成后截断取整（`CreatureRules.CalculateExperienceGain`），再对照 `creature/exptable.tbl` 推进等级至 `MaxLevel`。
- **普通自动进化**：升级且仍佩戴在 `WornCreature` 时，`PetInstance.EvolveAsync` 检查是否满足单目标、无任务前置（`RequiredQuestId` 为空）、达到 `RequiredLevel` 且 `OutputTemplateId` 映射合法；满足则同 `ItemUid` 切换为进化后模板并保留名字、饱食度与经验。
- **通知**：提交后向主人发送 `NOTI 0x0069`、`NOTI 0x0067`，若仍佩戴该 UID 则发送 `NOTI 0x0066`；发生进化且宠物未移位时，向主人刷新出战槽 `NOTI 0x000E` 并向可见成员广播 `NOTI 0x006A`。

### 6. 宠物封印胶囊（#657）

- **触发**：`CMD 0x03DC`（22 字节载荷，解析 `i16 petSlot @ 14`、`i32 creatureId @ 16`、`i16 toolSlot @ 20`；注意与同号爱情树 `NOTI 0x03DC` 属于不同命令族）。
- **准入与资格校验**（`CreatureSealDomainService` / `CreatureSealRuleService`）：
  - 必须处于城镇可操作状态（`ActivityAdmission.TownItemAction`）。
  - 工具须位于主背包 `Consumable` 或 `QuickSlot`，未锁定、未过期且可堆叠数量 `> 0`。
  - 目标宠物/蛋须位于 `CreatureInventory`（严禁封印已出战的 `WornCreature`），满足 `LegacyKind == 5`、`ItemTraits.Creature`、未锁定、未过期。
  - **PVF 胶囊分表映射**（`PvfCreatureCapsuleDefinitionSource`）：
    - 神圣封印工具 `2683804` 查 `etc/chn_creaturecapsuleforpackage.etc`（礼包宠表，124 对）。
    - 普通封印工具 `2683241` / `2683240`（商城 `102237` 对应 `2683241`，账号限购 1 次，限购组 `70052`）查 `etc/chn_creaturecapsule.etc`（普通表，64 对）。
  - 目标胶囊模板须可放入主背包 `Consumable` 空间；当消耗的是最后一个位于 `Consumable` 的封印工具时，允许复用该工具释放的原槽位。
- **原子提交与回包**：同事务删除 1 个工具、删除目标宠物实例、创建并放入胶囊（初始可交易属性经 `IMailItemRuleService.InitialTradeLimitAttributeAsync` 派生，遵循 PVF `[trade limit max] 1`），并使在线时钟缓存失效。提交后向主人回 14 字节业务体 `CMD 0x03DC` + 主背包与宠物栏 `NOTI 0x000E` + 最新 `NOTI 0x0069`。拒绝时回业务结果码 `0x13`（无效目标/已装备/过期/不支持）、`0x3E8`（背包满）或 `0x3E9`（已锁定）。
- **开箱还原**：产物胶囊右键走通用礼包开箱路径还原宠物蛋。

### 7. 跨界转移（#413）

宠物跨界石（`CMD 0x022E`）可将未装备宠物经邮件附件（`NOTI 0x0061`）转交同账号另一角色，完整保留原 `ItemUid` 与 `CreatureDetail`。

## 宠物装备与容器分区

依据 `Server/src/Dfo.Server.Data/Inventory/A21InventoryLayout.cs`，宠物相关的线级坐标与业务空间映射如下（历史设计稿中 24/25 槽位歧义已正式裁定为 **25 槽归宠物、26–28 槽归宠物装备**，24 槽归普通装备耳环/辅助槽）：

| 线级容器（`InventoryContainerType`） | 线级槽位区间 | 业务空间（`BusinessInventorySpace`） | 业务索引范围 | 用途说明 |
|---|---|---|---|---|
| `Equipment`（`list_type = 3`） | `25` | `WornCreature` | `0`（1 格） | 当前出战/佩戴的宠物 |
| `Equipment`（`list_type = 3`） | `26..28` | `WornCreatureEquipment` | `0..2`（3 格） | 当前佩戴的 3 格宠物装备/艺术品（红/蓝/绿） |
| `Pet`（`list_type = 7`） | `0..139` | `CreatureInventory` | `0..139`（140 格） | 宠物本体与宠物蛋背包分区 |
| `Pet`（`list_type = 7`） | `140..188` | `CreatureEquipment` | `0..48`（49 格） | 宠物装备/艺术品背包分区 |
| `Pet`（`list_type = 7`） | `189..239` | `CreatureConsumable` | `0..50`（51 格） | 宠物消耗品分区（饲料、改名卡等） |

> 运维与实现约束：
> - 宠物装备在地面拾取、翻牌、商城等所有获得入口均应落入 `CreatureEquipment`（`list = 7, 140..188`），不可误入普通装备栏。
> - 宠物装备与宠物消耗品分区支持自动整理；宠物本体分区（`CreatureInventory`）未接入自动整理。

## 关联协议

> 线级字节布局、反汇编定位与实机样本统一维护在 `protocol/`，本表仅说明业务角色。完整流程见 [flow-creature-lifecycle.md](../../../protocol/patterns/flow-creature-lifecycle.md)。

| 方向 / 族 | 协议号 | 业务角色 | 协议文档 |
|---|---|---|---|
| C2S / S2C CMD | `0x0064` | 宠物改名请求与结果回执（消耗改名卡 25） | [0x0064.md](../../../protocol/game/client-to-server/0x0064.md) |
| C2S CMD | `0x0065` | 宠物回应上报（当前仅严格解码并记录日志） | [0x0065.md](../../../protocol/game/client-to-server/0x0065.md) |
| C2S / S2C CMD | `0x0066` | 宠物蛋孵化请求与结果回执 | [0x0066.md](../../../protocol/game/client-to-server/0x0066.md) |
| C2S CMD | `0x007A` | 宠物脚本消息上报（当前仅严格解码并记录日志） | [0x007A.md](../../../protocol/game/client-to-server/0x007A.md) |
| C2S / S2C CMD | `0x03DC` | 宠物封印胶囊请求与结果回执（#657，A21 实机通过） | [0x03DC.md](../../../protocol/game/client-to-server/0x03DC.md) |
| S2C NOTI | `NOTI-0x0064` | 佩戴宠物饱食归零死亡场景广播 | [NOTI-0x0064.md](../../../protocol/game/server-to-client/NOTI-0x0064.md) |
| S2C NOTI | `NOTI-0x0065` | 宠物改名场景广播 | [NOTI-0x0065.md](../../../protocol/game/server-to-client/NOTI-0x0065.md) |
| S2C NOTI | `NOTI-0x0066` | 佩戴宠物经验/等级变动通知 | [NOTI-0x0066.md](../../../protocol/game/server-to-client/NOTI-0x0066.md) |
| S2C NOTI | `NOTI-0x0067` | 宠物饱食度状态更新通知（按 `ItemUid`） | [NOTI-0x0067.md](../../../protocol/game/server-to-client/NOTI-0x0067.md) |
| S2C NOTI | `NOTI-0x0068` | 宠物回应通知（已注册编码器，暂无业务发送） | [NOTI-0x0068.md](../../../protocol/game/server-to-client/NOTI-0x0068.md) |
| S2C NOTI | `NOTI-0x0069` | 宠物列表/详情快照投影（登录、孵化、成长、进化、封印后刷新） | [NOTI-0x0069.md](../../../protocol/game/server-to-client/NOTI-0x0069.md) |
| S2C NOTI | `NOTI-0x006A` | 佩戴宠物进化场景广播 | [NOTI-0x006A.md](../../../protocol/game/server-to-client/NOTI-0x006A.md) |
| S2C NOTI | `NOTI-0x006B` | 佩戴宠物饱食恢复复活场景广播 | [NOTI-0x006B.md](../../../protocol/game/server-to-client/NOTI-0x006B.md) |
| 跨领域关联 | `0x002C` / `0x022E` / `NOTI-0x000E` | 饲料喂食消耗品入口、宠物跨界石转移、库存槽位增量刷新 | [0x002C.md](../../../protocol/game/client-to-server/0x002C.md) · [0x022E.md](../../../protocol/game/client-to-server/0x022E.md) · [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) |

## 代码落点

- `Server/src/Dfo.Server.Abstractions/Creatures/`：宠物实例接口（`IPetInstance`、`IEggInstance`、`ICreatureCollection`）、状态与回执模型（`CreatureState`、`CreatureTransformationReceipt`）、领域服务与规则/仓储契约（`ICreatureDomainService`、`ICreatureRuntimeDomainService`、`ICreatureNamingDomainService`、`ICreatureSealDomainService`、`ICreatureRuleService`、`ICreatureDomainStore`）。
- `Server/src/Dfo.Server.Application/Creatures/`：领域实现（`PetInstance`、`EggInstance`、`CreatureInstanceContext`、`CreatureDomainService`、`CreatureRuntimeDomainService`、`CreatureNamingDomainService`、`CreatureSealDomainService`、`CreatureSealRuleService`、`CreatureRuleService`、`CreatureRules`、`CreatureDepartureParticipant`）。
- `Server/src/Dfo.Server.Persistence/Creatures/SqliteCreatureDomainStore.cs`：宠物仓储与事务内条件复活守卫（委托 `SqliteItemDomainStoreSession` 写统一物品记录）。
- `Server/src/Dfo.Server.Protocol/Game/Creatures/`：协议切片注册（`CreaturesRegistration.cs`）、编解码（`CreatureMessages.cs`、`CreatureReports.cs`）、命令处理器（`HatchCreatureHandler.cs`、`RenameCreatureHandler.cs`、`SealCreatureHandler.cs`、`CreatureRuntimeDelivery.cs`、`PetRevivalEntryParticipant.cs`）。
- `Server/src/Dfo.Server.Infrastructure/Content/`：PVF 内容源（`PvfCreatureDefinitionSource.cs`、`PvfCreatureRuleSource.cs`、`PvfCreatureCapsuleDefinitionSource.cs`、`PvfCreatureEquipmentLifetimeSource.cs`）。
- `Server/src/Dfo.Server.Data/`：`Inventory/InventoryCreatureDetailState.cs`、`Inventory/A21InventoryLayout.cs`、`Content/CreatureCapsuleDefinitions.cs`。

## 持久化与表归属

- **存储承载**：宠物实例数据持久化在统一物品表 `items`（`creature_field04` 等宠物详情列）与槽位表 `item_slots` 中，不再维护独立的 `character_creatures` 表。
- **写入权归属**：宠物域不直接写裸 SQL 覆盖完整物品行；全部状态变更经 `SqliteCreatureDomainStoreSession` 转发至 `SqliteItemDomainStoreSession.UpdateAsync`，保证与背包移动/穿戴/改名/封印共享同一事务写入屏障。条件复活（`ReviveIfEmpty`）在 `FlushAsync` 中二次校验角色有效且 `Field04 <= 0` 后同样走 `items.UpdateAsync`。

## 已知边界与待决事项

- **仅记录未闭合的上行**：`CMD 0x0065`（回应上报）与 `CMD 0x007A`（脚本消息上报）仅按已证载荷解码并打日志，不伪造技能、回应广播或脚本成功；`NOTI 0x0068` 仅注册编码器，未有业务发送。
- **尚未实现的宠物玩法**：任务前置进化、多分支/物品成长型进化（`[selective grow creature]` / `[using exp item]`）、主动技能与集气加速、自动喂食尚未实现。
- **待补充实机验收**：普通自动进化、零饱食死亡/复活、多人同屏场景可见性、`ModeFlag == 1`（`Mode1Field0A/0B`）与 `TailFlag` 语义尚缺完整多端/边界条件实机样本。
- **历史遗留列未迁入**：`character_condition` 中的 `creature_field1..4` 与 `creature_buffer` 语义未完全查清，暂不纳入宠物域读写。

## 参考证据与历史回链

- 早期领域分析与分叉清点：`eacd6d279731:Docs/CreatureDomainDesign.md`（其中 D-a 槽位 25、D-c 统一 `ItemUid` 与统一物品表持久化已在现行代码落地）
- A21 常规生命周期流程：[flow-creature-lifecycle.md](../../../protocol/patterns/flow-creature-lifecycle.md)
- 宠物常规收尾与实例重构记录：`Document/tasks/creature-system/verification/closeout-20260930.md` · `Document/tasks/creature-system/verification/instance-refactor-20260930.md`
- 统一物品记录与容器生命周期迁移报告：`eacd6d279731:Document/tasks/item-container-lifecycle/creature-implementation-report.md` · `eacd6d279731:Document/tasks/unified-item-record/pet-implementation-report.md`
- 宠物装备与装扮分区排查记录：`eacd6d279731:Document/宠物装备入包分区错误-20260922.md` · `eacd6d279731:Document/宠物装扮分区测试准备-20260929.md`
- 宠物封印胶囊（#657）协议与实机记录：[0x03DC.md](../../../protocol/game/client-to-server/0x03DC.md)
