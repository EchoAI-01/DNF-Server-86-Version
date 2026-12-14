---
id: domain.inventory.expert-jobs-and-crafting
title: 副职业、制作与跨栏位存取专题
layer: domain
domain: inventory
status: active
protocols:
  - 0x0012
  - 0x0013
  - 0x001A
  - 0x00EB
  - 0x00EC
  - 0x00EE
  - 0x00EF
  - 0x00F0
  - 0x0110
  - 0x01A0
  - 0x0257
  - 0x0258
  - 0x0259
  - 0x025A
  - 0x0264
  - 0x0313
  - NOTI-0x000D
  - NOTI-0x00CB
  - NOTI-0x00CD
  - NOTI-0x0216
  - NOTI-0x021B
  - NOTI-0x021C
  - NOTI-0x0221
code_roots:
  - Server/src/Dfo.Server.Application/ExpertJobs
  - Server/src/Dfo.Server.Application/Inventory/EpicCraftDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EpicBookDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/RecipeCraftDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/CargoTransferDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/ItemArrivalRuleService.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfExpertJobDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfEpicBookDefinitionSource.cs
  - Server/src/Dfo.Server.Protocol/Game/ExpertJobs
  - Server/src/Dfo.Server.Protocol/Game/EpicCraft
  - Server/src/Dfo.Server.Protocol/Game/CompoundItem
  - Server/src/Dfo.Server.Protocol/Game/MoveItemSpace
  - Server/src/Dfo.Server.Protocol/Game/EnchantByBead
evidence:
  - E:/Project/DNF/Document/副职业上游与70对照及实现方案-20261123.md
  - Document/epic-craft-request-20261009.md
  - eacd6d279731:Document/跨栏位存取合并与70端证据-20261113.md
updated: 2026-12-13
---

# 副职业、制作与跨栏位存取专题

本专题汇总与库存、制造和容器流转紧密相关的三大常青主题：四类副职业（附魔师、炼金术师、分解师、控偶师）的状态、摊位与生产/提取规则；史诗图鉴制作（`0x0313`）与普通配方制作流程；以及跨存储栏位存取时的自动合并与落位规则（#314）。

> 跨领域所有权边界见 [新版背包底座、统一资产赋予与副职业架构](../../architecture/inventory-and-asset-core.md)，全量容器坐标与整理细则见 [仓库、容器分区与自动整理](storage-and-sorting.md)。

## 触发入口与前置条件

- **副职业生命周期与摊位**：
  - 就职通过四条专属任务（`[job change quest] 20`、`[reward type] [expert job]`）完成并初始化；放弃走 `CMD 0x00EF`（空请求）。
  - 配方学习复用设计图道具使用入口；生产走 `CMD 0x00EE`；装备提取走 `CMD 0x01A0`。
  - 摊位创建 / 进入 / 关闭走 `CMD 0x0257` / `0x0258` / `0x0259`；分解机使用 / 维修 / 升级走 `CMD 0x00EB` / `0x00EC` / `0x00F0`；附魔摊位附魔 / 维修走 `CMD 0x025A` / `0x0264`。
  - NPC/便携分解继续由 `CMD 0x001A` 承接，普通宝珠上装继续由 `CMD 0x0110` 承接。
- **史诗图鉴制作**：
  - 点击图鉴装备制作发送 `CMD 0x0313`（4 字节小端 `u32 equipmentId`，不携带配方或材料数量）。
  - 必须在活动世界会话与显式写事务内执行，校验目标装备存在于 `etc/epicpieceinfo.etc` 且输出为普通装备（`PremiumType == 0`、`ItemWorldClass.Equipment`、目标空间 `CarriedEquipment`）。
- **跨栏位存取合并**：
  - 经 `CMD 0x0013` / `0x0012` 触发，由 `CargoTransferDomainService.MoveAsync` 拦截背包 ↔ 个人金库 / 账号金库、共享材料 → 金库等跨存储移动。
  - 校验角色在世界内、无城镇物品活动冲突（`ActivityAdmission.TownItemAction`）、容器归属权以及目标金库的可存放规则（`ICargoItemRuleService.CanStoreAsync`）。

---

## 核心规则与状态流转

### 1. 副职业配置与四职业生命周期（`ExpertJobs`）

配置唯一读取 JP86 当前 PVF 的 `character/expertjob.lst`、`character/expertjob.etc` 与四份 `.exj`（`PvfExpertJobDefinitionSource`）。86 与台服 70 PVF 在职业编号与技能 ID 上一致，但经验表（86 为 11 档 20..1195，70 为 9 档 224..2054）与放弃费用（86 为 1,000 / 10,000 / 100,000 / 1,000,000）不同，本服一律以 86 PVF 为准：

| 类型 | 职业 | dev PVF 就职任务 | 授予技能 | 专属设备与提取器 |
|---:|---|---:|---|---|
| 1 | 附魔师 | `2702` | `191` Lv1 | 初始附魔设备耐久 300；后续任务 `11007` 授予提取器 `2600482` |
| 2 | 炼金术师 | `2708` | `193` Lv1 | 后续任务 `11013` 授予提取器 `2600463` |
| 3 | 分解师 | `2710` | `194` Lv1 | 分解机初始耐久 300（作为职业状态持久化） |
| 4 | 控偶师 | `2712` | `192` Lv1 | 后续任务 `11016` 授予提取器 `2600474` |

- **就职与任务联动**：四条就职任务要求角色等级 `20–99`、NPC 索引 `144`、提交 `3037 × 100`，并以 `[collision quest]` 互斥。任务完成事务校验当前无副职业与互斥条件，原子初始化职业类型、经验、设备、初始配方与技能。
- **放弃（`CMD 0x00EF`）**：按 `[giveup cost]` 与当前放弃次数计费（末档封顶），依据 `[connect quest list]` 校验当前职业成立，清理 `[clear quests]`、职业关联 `[skill]`（保留普通技能）、`[giveup delete item]`、已学配方与设备状态；**保留放弃计数**以便后续重新就职累进计费。
- **状态零值与耐久区分**：`type = 0` 时线上经验恒为 `0`；设备 `0` 耐久与“无设备”明确区分，修复或数据迁移不得将合法耗尽态重置为满耐久。

### 2. 副职业生产、提取与摊位结算

- **配方学习与生产（`CMD 0x00EE`，`ExpertJobProductionOperations`）**：
  - 炼金、控偶与附魔师宝珠制作共享生产骨架，附魔宝珠保留卡片槽位分支（A21 请求 8 字节：配方 ID、数量、卡片槽）。
  - 持久化表 `character_expert_job_recipes` 仅保存已学配方 ID；配方材料、成功率、职业经验与跨级自动解锁均由 `ExpertJobProductionRuleService` 从 PVF 规则派生。
- **装备提取（`CMD 0x01A0`）**：
  - 附魔、炼金、控偶共用提取入口；A21 请求 6 字节（职业、提取器槽、目标栏类型、目标槽），按职业、提取器、装备稀有度/状态决定基础、追加与大成功产出。
- **玩家摊位（`CMD 0x0257` / `0x0258` / `0x0259`，`ExpertStoreSlice`）**：
  - 摊位为城镇运行态，按店主精确会话与区域归属；摊位 `kind` 区分 `0`（分解）与 `3`（附魔），与职业类型编号独立。
  - 访客绑定具体摊位实例与代次；进店与交易前重新校验双方会话、区域、店主身份与代次。顾客离开仅解除访客绑定；店主离开、掉线、换图或设备耐久归零时关闭摊位并清理全部访客，切入区域时通过 `ExpertStoreArrival` 补发当前可见摊位。
- **双人结算与设备维护（`DisjointerOperations` / `EnchanterStoreOperations` / `ExpertMachineRepair`）**：
  - 分解机使用（`0x00EB`，5 字节含栏类型）与附魔摊位使用（`0x025A`，13 字节）在单一命令工作单元中同时声明顾客与摊主双参与者（自用合并为同一参与者），原子提交物品变更、双方金币转移（自用免金币转移）、设备耐久扣减、职业经验与自动学习配方。
  - 分解机维修（`0x00EC`）、升级（`0x00F0`）与附魔设备维修（`0x0264`）分别按设备状态、职业/角色等级、经验与金币校验，耐久耗尽后触发关店并按收件人投影 `NOTI-0x021C`。

### 3. 史诗图鉴制作（`CMD 0x0313`，`EpicCraftDomainService`）

- **配方来源**：由 `PvfEpicBookDefinitionSource` 读取 `etc/epicpieceinfo.etc`（如输出 `450004` 普拉塔尼的黄金石需碎片 `10300000 × 1000` 及六种品级灵魂）。
- **材料搜集范围**：依次扫描 `QuickSlot`、`Consumable`、`Material`、`ExpertMaterial`、`SharedMaterial` 五个业务空间计算材料消耗计划（`IOpeningEffectPlanRuleService.MaterialCosts`）。
- **事务扣减与发放**：在同一领域事务内先经 `IEpicBookDomainService.TrySpendPiecesAsync` 扣减账号级史诗碎片，再经 `IOpeningInventoryDomainService.ApplyAsync` 原子扣除角色材料并生成目标装备到 `CarriedEquipment`；提交后由 `EpicCraftCompletedHandler` 投影碎片余额与背包变更。
- **验收状态**：`0x0313` 正常路径已实现并经用户实机确认（“成功了，东西也都被消耗了”）；失败、重放、重登与响应逐字段实帧仍见 [0x0313.md](../../../protocol/game/client-to-server/0x0313.md)。

### 4. 跨栏位存取自动合并规则（#314，`CargoTransferDomainService`）

在背包 ↔ 个人金库 / 账号金库、共享材料 → 金库等跨存储移动中，客户端即便目标栏已有同种堆也会提名空格（或已占格），因此服务端**不再直接照单使用提名格**，改由 `PlaceAsync` + `IItemArrivalRuleService.ForTransfer` 规划落位：

1. **优先填满已有同种堆**：对可堆叠且单堆上限 `> 1` 的物品，在目标容器已开放槽位中从低格号向高格号扫描 `Snapshot.CanStackWith` 成立（除数量外 `item_core` 完整一致）且有余量的堆，依次填满。
2. **余量落空格**：填满已有堆后仍有余量时，提名格为空则落提名格，否则落第一个开放空格；若余量超过单堆上限（`MergeExceedsStackLimit`）或无可用空格（`ContainerFull`），整笔移动拒绝，源与目标容器均不变。
3. **不再与被占格交换**：提名格被其他物品占用时禁止交换，避免把仓库已有物品反向顶回背包。
4. **上限为 1 的物品**：不参与合堆，直接落提名空格或第一个开放空格。
5. **直接路径例外**：目标为 `SharedMaterial`（每种共享材料固定专属格）或涉及镜像物品（`IsMirror`）时，保持原有直接移动路径；同栏位内拖动与自动整理不受影响。
6. **回执与同步**：回执目的格填第一个实际落点，随后按既有规则推送双边容器 `NOTI-0x000D` 完整快照。

- **与 70 端静态逆向的已知差异（按 #314 裁定）**：
  - 70 端（`CUser::exchange_interspace` `@0x0865f7b0`）合并超上限时整笔拒绝，不拆余量进新格；本服填满已有堆并将余量落空格。
  - 70 端上限为 1 的物品在金库已有同 ID 时会被强制指向原格并拒绝；本服直接落空格。
  - 70 端仅按物品 ID 找堆；本服按 `CanStackWith` 校验完整核心属性，避免误合不同期限/交易限制物品。

---

## 数据模型与持久化

- `character_expert_job`：保存角色副职业类型、经验、放弃次数与设备等级/耐久。
- `character_expert_job_recipes`：保存 `(character_id, recipe_id)` 联合主键，仅记录已学配方 ID。
- 史诗图鉴碎片余额由账号级图鉴表托管（经 `IEpicBookDomainService` 扣减），产物装备落 `items + item_slots`。
- 跨栏位存取全程经 `ItemLifecycleScope` 与 `IItemMovementDomainService.MoveBetweenContainersAsync` 在同一 SQLite 事务内执行，保证物品身份 `item_uid` 与堆叠数量同步一致。

---

## 协议交互说明

- **副职业**：
  - 状态与通知：[NOTI-0x00CD.md](../../../protocol/game/server-to-client/NOTI-0x00CD.md)（mode 0/1/2/3/4；选角 `USERINFO subtype0` 与 `0x00CD` 共享同一读模型）、[NOTI-0x00CB.md](../../../protocol/game/server-to-client/NOTI-0x00CB.md)、[NOTI-0x0216.md](../../../protocol/game/server-to-client/NOTI-0x0216.md)、[NOTI-0x021B.md](../../../protocol/game/server-to-client/NOTI-0x021B.md)、[NOTI-0x021C.md](../../../protocol/game/server-to-client/NOTI-0x021C.md)、[NOTI-0x0221.md](../../../protocol/game/server-to-client/NOTI-0x0221.md)。
  - 命令入口：[0x00EF.md](../../../protocol/game/client-to-server/0x00EF.md)（放弃）、[0x00EE.md](../../../protocol/game/client-to-server/0x00EE.md)（生产）、[0x01A0.md](../../../protocol/game/client-to-server/0x01A0.md)（提取）、[0x0257.md](../../../protocol/game/client-to-server/0x0257.md) / [0x0258.md](../../../protocol/game/client-to-server/0x0258.md) / [0x0259.md](../../../protocol/game/client-to-server/0x0259.md)（开关进摊位）、[0x00EB.md](../../../protocol/game/client-to-server/0x00EB.md) / [0x00EC.md](../../../protocol/game/client-to-server/0x00EC.md) / [0x00F0.md](../../../protocol/game/client-to-server/0x00F0.md)（分解机使用/维修/升级）、[0x025A.md](../../../protocol/game/client-to-server/0x025A.md) / [0x0264.md](../../../protocol/game/client-to-server/0x0264.md)（附魔摊位/维修）。
  - 既有相关入口：[0x001A.md](../../../protocol/game/client-to-server/0x001A.md)（NPC/便携分解）、[0x0110.md](../../../protocol/game/client-to-server/0x0110.md)（普通宝珠上装）。
- **史诗图鉴制作**：[0x0313.md](../../../protocol/game/client-to-server/0x0313.md)，请求 4B `equipmentId`，响应成功 `01`、失败 `00 + error`，提交后刷新图鉴余额与背包。
- **跨栏位存取**：[0x0013.md](../../../protocol/game/client-to-server/0x0013.md)、[0x0012.md](../../../protocol/game/client-to-server/0x0012.md) 与 [NOTI-0x000D.md](../../../protocol/game/server-to-client/NOTI-0x000D.md)。

---

## 错误处理、幂等与并发约束

- **双人摊位原子性**：顾客与店主同处单一 `GameplayExecutor` 作业与单一 SQLite 事务内；提交前任何失败整笔回滚、不发布通知；提交后投影失败走会话安全保护/状态重同步，禁止重复扣费。
- **多步跨栏位落位防半完成**：`CargoTransferDomainService.PlaceAsync` 在执行移动循环前已完整预检开放格、堆叠上限与槽位准入（`MayOccupySlotAsync`），若多步落位中途意外拒绝，由事务回滚保证不会留下半完成状态。
- **史诗制作边界**：账号碎片扣减与角色背包材料消耗、装备发放绑定同一事务与 `IEffectFootprintRecorder`，无会话、配方不存在、碎片不足或背包不足均整笔拒绝。

---

## 代码与测试映射

- **副职业**：
  - 领域与规则：`Server/src/Dfo.Server.Application/ExpertJobs/`（`ExpertJobDomainService.cs`、`ExpertJobQueryDomainService.cs`、`DisjointerOperations.cs`、`EnchanterStoreOperations.cs`、`ExpertJobProductionOperations.cs`、`ExpertMachineRepair.cs` 及对应 `*RuleService.cs`）
  - PVF 内容源：`Server/src/Dfo.Server.Infrastructure/Content/PvfExpertJobDefinitionSource.cs`（含 `.Enchanter.cs` / `.Production.cs`）
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/ExpertJobs/`（`ExpertJobGiveUpSlice.cs`、`ExpertJobProductionSlice.cs`、`ExpertStoreSlice.cs`、`ExpertStoreProjection.cs`、`DisjointMachineSlice.cs`、`EnchanterStoreSlice.cs`）
- **史诗制作与普通配方**：
  - `Server/src/Dfo.Server.Application/Inventory/EpicCraftDomainService.cs`、`EpicBookDomainService.cs`、`RecipeCraftDomainService.cs`
  - `Server/src/Dfo.Server.Protocol/Game/EpicCraft/`、`Server/src/Dfo.Server.Protocol/Game/CompoundItem/`
- **跨栏位存取合并**：
  - `Server/src/Dfo.Server.Application/Inventory/CargoTransferDomainService.cs`、`ItemArrivalRuleService.cs`
  - `Server/src/Dfo.Server.Protocol/Game/MoveItemSpace/`

---

## 证据与参考

- 副职业上游（`ServerS4A21`）、70 端（`df_game_r`）与 86 PVF 对照方案：`E:/Project/DNF/Document/副职业上游与70对照及实现方案-20261123.md`
- 史诗图鉴制作首次抓包采样与材料核对：`Document/epic-craft-request-20261009.md`
- 跨栏位存取合并实现与 70 端静态逆向证据（#314）：`eacd6d279731:Document/跨栏位存取合并与70端证据-20261113.md`
- 关联专题：[仓库、容器分区与自动整理](storage-and-sorting.md)、[装备系统与分解](equipment-and-disjoint.md)
