---
id: domain.inventory.synthesis-and-cards
title: 装备合成、卡片升级与衍生道具玩法
layer: domain
domain: inventory
status: active
protocols:
  - 0x0019
  - 0x010F
  - 0x0145
  - 0x0197
  - 0x019E
  - 0x01E6
  - 0x01E7
  - 0x0241
  - 0x0242
  - 0x0243
  - 0x0244
  - 0x0245
  - 0x024D
  - 0x024E
  - 0x024F
  - 0x0250
  - 0x025C
  - 0x0357
  - 0x03BA
  - NOTI-0x01E1
  - NOTI-0x01E2
  - NOTI-0x0200
  - NOTI-0x0201
  - NOTI-0x0204
  - NOTI-0x0205
  - NOTI-0x0207
  - NOTI-0x0208
  - NOTI-0x0209
  - NOTI-0x020A
  - NOTI-0x020B
  - NOTI-0x020C
  - NOTI-0x020D
  - NOTI-0x020E
  - NOTI-0x020F
  - NOTI-0x039B
code_roots:
  - Server/src/Dfo.Server.Application/Inventory/EquipmentCompoundDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentCompoundRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentSynthesizerDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentSynthesizerRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentEmancipateDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/DragonLeapEmancipatePolicy.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentGrowthDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentGrowthRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/RecipeCraftDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/MonsterCardCompoundDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/MonsterCardUpgradeDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CraneMinigameDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CraneMinigameRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/AuraSkinSlotDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/AuraSkinSlotRuleService.cs
  - Server/src/Dfo.Server.Application/Characters/CharacterGoldLimitUpgradeDomainService.cs
  - Server/src/Dfo.Server.Application/World/PublicUpgradeRooms.cs
  - Server/src/Dfo.Server.Application/World/PublicUpgradeRuleService.cs
  - Server/src/Dfo.Server.Protocol/Game/EquipmentCompound
  - Server/src/Dfo.Server.Protocol/Game/EquipmentSynthesizer
  - Server/src/Dfo.Server.Protocol/Game/UpgradeChronicle
  - Server/src/Dfo.Server.Protocol/Game/EquipmentGrowth
  - Server/src/Dfo.Server.Protocol/Game/MonsterCardCompound
  - Server/src/Dfo.Server.Protocol/Game/MonsterCardUpgrade
  - Server/src/Dfo.Server.Protocol/Game/GoldLimitUpgrade
  - Server/src/Dfo.Server.Protocol/Game/CraneStart
  - Server/src/Dfo.Server.Protocol/Game/CranePickup
  - Server/src/Dfo.Server.Protocol/Game/AuraSkinSlot
  - Server/src/Dfo.Server.Protocol/Game/PublicUpgrade
evidence:
  - eacd6d279731:Document/tasks/seria-equipment-compound/spec.md
  - Document/tasks/requiem-weapon/design.md
  - Document/tasks/recipe-crafting/Human-Test-List.md
updated: 2026-12-13
---

# 装备合成、卡片升级与衍生道具玩法

本文补充 [背包与物品总览](README.md) 中除常规容器、强化/分解与副职业以外的装备合成、开光制作、成长、卡片养成与衍生道具交互玩法。所有变更均遵守统一物品世界模型（`items` + `item_slots`）与领域事务守恒约束。

---

## 1. 装备合成器与赛丽亚装备合成

### 1.1 赛丽亚装备合成（`CMD 0x0197`）

- **入口与准入**：角色须在线并处于城镇，提交 6 字节请求（主背包装备槽 + 随机/定向模式；同号 8 字节未知形态安全拒绝）。分解产出的账号共享灵魂材料可直接参与扣费。
- **候选与权重规则（`EquipmentCompoundRuleService`）**：
  - 依据 PVF 装备分类、例外表、模式、材料、倍率与等级权重生成合成计划；普通稀有底材可抽到传承（普通传承模板沿用 `0.01` 权重缩放后与同档候选归一化），传承底材仅产传承。
  - 定向模式限定与底材一致的细分装备组，随机模式允许跨类别。
- **原子结算与投影**：同一事务内销毁底材、扣除账号与角色材料并创建新装备（新 UID，保留底材的封装与解除封装状态）；响应 `0x0197` 结果槽前先投影库存变更，同槽替换时先清旧格再填新装备。

### 1.2 道具装备合成器（`CMD 0x0145`）

- **链路（`EquipmentSynthesizerDomainService`）**：在城镇消耗背包中的合成器触媒与两件合格背包装备底材，在同一事务内通过统一效果管线执行 `DestroyEquipmentEffect × 2` + `ConsumeFromContainerEffect` + `GrantPreparedItemEffect`（`ItemDeliveryMode.InventoryOnly`），返回结果槽与最新物品核心。

---

## 2. 镇魂武器开光与设计图制作

### 2.1 镇魂武器开光 / 装备解放（`CMD 0x010F`）

- **通用解放框架**：A21 四类窗口按 `[emancipate ticket]` 分发至同一 19 字节 `CMD 0x010F`（券槽、券 ID、目标槽、目标 ID、opaque 字节、材料槽、材料 ID）；券类型 `2` / `3`（龙跃武器，由 `DragonLeapEmancipatePolicy` 承接）与 `19`（释魂之真灵转换书 `10150749`）发送材料槽 `0xFFFF`，由服务端按目标模板 `[emancipate] [input]` 扣除（含账号共享材料）。
- **权威校验与原位换模板**：
  - 校验城镇在线、目标在背包装备栏（不在穿戴/快捷栏，否则 `0x13`）、`[emancipate type]` 匹配（`0x11`）、未加锁（`0xD6`）、满耐久（`0x07`）、无异界气息（`0xAF`）、材料充足（`0x16`）与槽物一致（`0x04`）。
  - PVF 无成功率字段，按必成结算：同一事务内扣券与材料，调用 `IEquipmentInstance.TransformAsync` **原位更换模板为 `[output]` 并保留 `item_uid`**，保留强化、增幅、锻造与附魔；回包仅下发扣减行，产物通过 `NOTI-0x000E` 同格先清后填同步。

### 2.2 设计图制作（`CMD 0x0019`，`RecipeCraftDomainService`）

- **普通设计图**：覆盖无技能/无随机声明、正模板材料（如纯净的增幅书设计图 `1287`），同一事务内校验前置、扣除设计图与材料（含账号共享材料）并入包；利用消耗腾出的空槽、满包整体回滚。
- **镇魂释魂设计图（`[recipe] 1`）**：
  - 配方源仅放行同时声明 `[success rate]`（万分比，`1000 = 10%`）、`[fail output]` 与 `[maintain ability] normal` 的装备升级形态，数量固定为 1 且要求装备栏中该模板恰好存在一件；锁定/过期/异界（`0x13`）/未满耐久（`0xD9`）/满包（`0x04`）均拒绝不扣料。
  - 无论成败均消耗设计图与辅料；成功则原位换模板（保留 UID、强化、增幅、锻造、附魔，耐久取新模板上限，按 `[sealing]` 置封装，由 `NOTI-0x000E` 先清后填），失败则保留原武器并发放 `[fail output]` 中的副产物（如浓缩的灵魂 ×1）。

---

## 3. 装备成长（龙跃武器，`NOTI-0x01E1` / `NOTI-0x01E2`）

- **状态随物品存储**：成长经验与当日维持疲劳直接存放在 `ItemCore[74]`（`GrowthExperience`）与 `ItemCore[76]`（`GrowthMaintainedFatigue`），随装备移动、邮寄与重启自然保留，无需独立数据库表；仅穿戴在主手（`WornEquipment/0`）的成长武器触发成长与衰减。
- **击杀成长与跨日衰减（`EquipmentGrowthDomainService`）**：
  - 副本击杀按怪物阶位、难度与 `DungeonRunKind` 累加成长经验；满经验且配置了自动升星下一模板时原位 `TransformAsync` 升星并清零溢出经验，经 `NOTI-0x01E2`（`type=1` 重建模板）同步；未升星的经验变化经 `NOTI-0x01E1`（8B）增量同步。
  - 跨游戏日（按 `character_daily_counters` 的 `equipment_growth_day` 键惰性结算）依据上一游戏日实际消耗疲劳决定是否衰减经验，变化经 `NOTI-0x01E2`（`type=2` 覆写成长字段）同步。

---

## 4. 怪物卡片合成与卡片升级

### 4.1 怪物卡片合成（`CMD 0x019E`）

- 由 `MonsterCardCompoundDomainService` / `MonsterCardCompoundRuleService` 承载，要求角色处于城镇，消耗消耗品/快捷栏中的指定卡片合成器（PVF 两卡家族：`2600479–2600481` / `2682573–2682575`）以及材料/副职业材料栏中的两张**同稀有度**（`0..3`）卡片（支持同槽数量 ≥2）。
- 依据合成器绑定类型与万分比升品率（`RateScale = 10,000`）判定是否升入下一稀有度池（稀有度 3 不再升品），按权重抽取产物并约束落入卡片对应分区。

### 4.2 怪物卡片升级（`CMD 0x025C`）

- 由 `MonsterCardUpgradeDomainService` / `MonsterCardUpgradeRuleService` 承载，校验目标卡存在下一升级阶（`EnchantUpgradeCount + 1`）且材料卡合法（支持同槽数量 ≥2）。
- **成功率公式（`RateScale = 100,000`）**：
  - 同模板卡或材料卡稀有度高于目标卡：**100% 必成**；
  - 否则按 `baseRate = (80 - 10 * targetRarity) * 1000`，随稀有度差 `gap = targetRarity - materialRarity` 右移并乘以配置倍率 `RateMultiplier / 10`（上限封顶 100%）。
- 无论成败均扣除升级金币与 1 张材料卡；成功时目标堆叠数 >1 会先拆分 1 张并落入可用槽位（无空位提前拒绝 `InventoryFull`），将新卡的 `EnchantUpgradeCount` 加 1。

---

## 5. 金币上限提升、抓娃娃机、光环皮肤槽与公开强化房

### 5.1 角色携带金币上限提升（`CMD 0x03BA` / `NOTI-0x039B`）

- 客户端发送 15 字节 `CMD 0x03BA`（`body[14]` 为目标档位），由 `CharacterGoldLimitUpgradeDomainService` 与 `GoldLimitRuleService` 校验档位合法性与费用并在事务内升级角色金币上限档位；成功后回复 `0x03BA` ACK 并推送 1 字节 `NOTI-0x039B` 同步当前档位。

### 5.2 抓娃娃机（`CMD 0x01E6` / `0x01E7`）

- 由 `CraneMinigameDomainService` / `CraneMinigameRuleService` 管理，限定位于娃娃机所在城镇区域且满足等级要求；`CMD 0x01E6` 消耗硬币并生成本轮奖品盘（冻结每个奖品槽位的中奖判定与轮次有效期，放弃旧轮的槽号在原有效期内记入 `Retired` 防误判）。
- `CMD 0x01E7` 校验奖品序号与模板 ID 命中当前有效轮次后，通过统一邮件派发接口以幂等键 `crane:{roundId}` 发放至邮箱（`NotifyOnline = true`）。

### 5.3 光环皮肤槽解锁（`CMD 0x0357`）

- 客户端发送 `CMD 0x0357`（`i32` 主背包券槽），由 `AuraSkinSlotDomainService` 校验角色 `AuraSkinSlot` 状态与开槽券（支持普通开槽券与动作券两路径）；若已解锁则幂等返回成功且不重复扣券，未解锁则在事务内扣券并开启角色光环皮肤槽。
- 解锁后，`[aurora avatar]` 光环可从装扮栏移动到角色装扮第 11 槽（幻化位）；未解锁时该槽拒绝。普通光环仍占用第 9 槽，外观投影按 0..13 槽读取并包含幻化位。

### 5.4 公开强化房间（Public Upgrade，`0x0241–0x0250`）

- 城镇内多人围观/赞助强化的瞬态社交房间，由 `PublicUpgradeRooms`（执行器内内存态，断线/离开由 `PublicUpgradeDepartureParticipant` 清理）与 `PublicUpgradeRuleService` 驱动：
  - **C2S 指令**：开房 `0x0241`、关房 `0x0242`、加入围观 `0x0243`、离开 `0x0244`、赞助/打赏材料 `0x0245`、选定强化目标 `0x024D`、开始公开强化 `0x024E`、取消 `0x024F`、改房名 `0x0250`。
  - **S2C 广播**：房间列表 `NOTI-0x020A`、建房/关房 `0x020D`/`0x020E`、成员进出 `0x020B`/`0x020C`、改名 `0x020F`、房内详情 `0x0200`、打赏与累计 `0x0204`/`0x0205`、选定/开始/取消/结果 `0x0207`/`0x0208`/`0x0209`/`0x0201`。

---

## 6. 关联协议与历史证据回链

### 6.1 关联协议表

| 协议号 | 方向 | 业务用途 | 协议资料 |
|---|---|---|---|
| `0x0019` | C2S / S2C | 设计图制作（普通配方与 `[recipe] 1` 镇魂释魂设计图） | [0x0019.md](../../../protocol/game/client-to-server/0x0019.md) |
| `0x010F` | C2S / S2C | 装备解放/开光（镇魂武器开光、龙跃武器升级） | [0x010F.md](../../../protocol/game/client-to-server/0x010F.md) |
| `0x0145` / `0x0197` | C2S / S2C | 道具装备合成器（`0x0145`）与赛丽亚装备合成（`0x0197`） | [0x0145.md](../../../protocol/game/client-to-server/0x0145.md) · [0x0197.md](../../../protocol/game/client-to-server/0x0197.md) |
| `NOTI-0x01E1` / `NOTI-0x01E2` | S2C | 成长武器经验增量更新与升星/重置状态同步 | [NOTI-0x01E1.md](../../../protocol/game/server-to-client/NOTI-0x01E1.md) · [NOTI-0x01E2.md](../../../protocol/game/server-to-client/NOTI-0x01E2.md) |
| `0x019E` / `0x025C` | C2S / S2C | 怪物卡片合成（`0x019E`）与怪物卡片升级（`0x025C`） | [0x019E.md](../../../protocol/game/client-to-server/0x019E.md) · [0x025C.md](../../../protocol/game/client-to-server/0x025C.md) |
| `0x03BA` / `NOTI-0x039B` | C2S / S2C | 角色金币上限升级与档位状态同步 | [0x03BA.md](../../../protocol/game/client-to-server/0x03BA.md) · [NOTI-0x039B.md](../../../protocol/game/server-to-client/NOTI-0x039B.md) |
| `0x01E6` / `0x01E7` | C2S / S2C | 抓娃娃机投币开局与抓取领奖 | [0x01E6.md](../../../protocol/game/client-to-server/0x01E6.md) · [0x01E7.md](../../../protocol/game/client-to-server/0x01E7.md) |
| `0x0357` | C2S / S2C | 解锁角色光环皮肤槽 | [0x0357.md](../../../protocol/game/client-to-server/0x0357.md) |
| `0x0241`–`0x0250` / `NOTI-0x0200`–`0x020F` | C2S / S2C | 公开强化房间全生命周期与围观广播 | [0x0241.md](../../../protocol/game/client-to-server/0x0241.md) · [0x024E.md](../../../protocol/game/client-to-server/0x024E.md) · [NOTI-0x0201.md](../../../protocol/game/server-to-client/NOTI-0x0201.md) · [NOTI-0x020A.md](../../../protocol/game/server-to-client/NOTI-0x020A.md) |

### 6.2 历史证据回链

- 赛丽亚装备合成：`eacd6d279731:Document/tasks/seria-equipment-compound/spec.md`、`Document/tasks/seria-equipment-compound/evidence.md`
- 镇魂武器开光与释魂设计图：`Document/tasks/requiem-weapon/design.md`、`Document/tasks/requiem-weapon/client-re-emancipate.md`、`Document/tasks/requiem-weapon/client-re.md`
- 普通设计图制作：`Document/tasks/recipe-crafting/Human-Test-List.md`

### 5.5 限制型变更箱（`CMD 0x0152`）

- `[upgrade limit cube]` / `[limited cube]` 变更券（宝珠、称号等）由 `ILimitedCubeDefinitionSource` 读取 PVF 的 `[upgrade limit cube info]`：A 表限定可变更目标，B 表是消耗材料，result 表按权重给出替换模板。
- `LimitedCubeDomainService` 校验目标、变更券与材料后原子扣除，按权重替换目标并返回绝对槽刷新；客户端回包为同号 `0x0152`（8 字节成功体：`01 + resultItemId i32 + resultValue i16 + isEquipment u8`），并在回包前发送主背包全量 `NOTI 0x000D` 刷新共享材料。
