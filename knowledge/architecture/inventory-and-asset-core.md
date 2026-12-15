---
id: arch.inventory-and-asset-core
title: 新版背包底座、统一资产赋予与副职业架构
layer: architecture
domain: architecture
status: active
protocols:
  - 0x0017
  - NOTI-0x000D
  - NOTI-0x000E
  - NOTI-0x00CD
  - NOTI-0x021C
code_roots:
  - Server/src/Dfo.Server.Application/Inventory
  - Server/src/Dfo.Server.Application/ExpertJobs
  - Server/src/Dfo.Server.Application/Sessions
  - Server/src/Dfo.Server.Persistence/Inventory
  - Server/src/Dfo.Server.Data
evidence:
  - eacd6d279731:Docs/ItemWorldModel.md
  - eacd6d279731:Docs/新版背包架构业务接入规范.md
  - eacd6d279731:Docs/GM工具_新背包表结构与ItemCore语义.md
  - eacd6d279731:Docs/副职业架构业务接入规范.md
  - eacd6d279731:Docs/CharacterEntryFacesInventory.md
  - eacd6d279731:Document/ItemContainers.md
  - eacd6d279731:Document/AssetGrantServices.md
updated: 2026-12-15
---

# 新版背包底座、统一资产赋予与副职业架构

规范本仓跨业务域共用的物品世界模型与容器生命周期底座、统一资产赋予入口（`AssetGrantServices`）、副职业接入边界，以及本仓实现与 `ServerS4A21` 参照文档的明确分界。具体背包/物品业务细则见 [背包与物品域](../domains/inventory/README.md)。

## 一、物品世界模型与容器底座（`items` + `item_slots`）

本仓采用**“物品身份”与“所在位置”分离**的双表模型（见 `eacd6d279731:Docs/ItemWorldModel.md` 推导与 `eacd6d279731:Document/ItemContainers.md` 现行定式）：

- **双表归属**：`items` 保存 82 字节兼容 `item_core`、时装 6 项扩展列与宠物 8 项扩展列（拥有跨位置不变的稳定 `item_uid`）；`item_slots` 保存容器归属、槽位、数量与引用 `core_uid`。
- **业务属性唯一载体**：业务层只读写 **`ItemSnapshot`**（含模板号、数量、`ItemTraits Type`、`IsPile`、独立物品 `ItemUid` 及 Avatar/Creature 细节）。`InventoryItemCoreState` 与 `InventoryItemState` 仅限持久化、报文与入场投影边界使用。
- **独立装备 `Count` 与 `InstanceValue`**：独立装备 `ItemSnapshot.Count` 恒为 1；旧 `core.Value` 作为 `InstanceValue`（品级/实例值）保留，**绝不等同于 `ItemUid`**，也不参与数量判定。

### 容器动词与 `ItemLifecycleScope`

所有物品写入必须在同一显式领域事务内完成，严禁绕过生命周期接口直接操作表行：

| 动词 | 语义与不变量 |
|---|---|
| `Get` / `GetAll` | 返回 `ItemReference`（绑定事务、真实槽位与占用代次）；**不可直接 `Put`** |
| `Take(reference, count?)` | 返回 detached `ItemRecord`（携带完整属性、无容器位置）；整件取出只删位置行、保留 `items` 行，部分取出减少原堆 |
| `Put(slot, record)` | 消费一次 `ItemRecord` 落位（保留原 `ItemUid`），兼容材料可合堆；新物品经 `IItemLifecycleDomainService.Create` 创建 |
| `Update(reference, change)` | 原位修改当前占用属性，不移位、不换 `ItemUid`；同一占用的其他引用不失效，但整件 `Take` 后旧引用立即失效 |
| `DeleteItem(record)` | 销毁必须先 `Take` 再 `IItemLifecycleDomainService.DeleteItem(record)`；`Take` 本身不销毁，显式 Delete 才删除 `items` 行 |

- **托管不变量（`ItemLifecycleScope`）**：每条 detached `ItemRecord` 在事务内**必须且只能**被接收（落槽/入托管）或删除一次，存在未安置记录时禁止提交；回滚完整恢复物品、数量、状态与位置。
- **持久托管共用 `SqliteItemDomainStore.Custody`**：邮件附件、拍卖挂单（`auction_custody`）、个人商店（`private_store_custody`）均经同一 item session 接收/取出 `ItemRecord`，保证位置互斥与身份保留；活跃物品拍卖当前数量唯一取自 `auction_custody.item_count`。
- **容器绑定与准入**：
  - `IsDefault` 标记默认绑定容器（每种类型至多一个、不可移除），`IsPersistent` 独立表示存储持久性；`ICharacterContainerDomainService` 仅管理容器绑定，不承担批量发放。
  - 容器 flag 准入统一经 `ItemAdmissionRule`（`Allowed`/`All`/`Any`）校验；`ReorderAsync` 只在同业务空间开放槽间置换、不合堆、不改数量。
  - 副武器槽（wire Equipment 24，业务 `WornEquipment[12]`）支持 `[support weapon]`/`[earring]` 及转职 `[support weapon sub type]` 允许的武器（如流浪武士光剑），容器校验“可放武器”，穿戴职业校验在 `IItemMovementDomainService.MayWearAtAsync` 执行。

## 二、统一资产赋予与唯一修改入口（`AssetGrantServices`）

宠物装备（物品种类 6）的发奖耐久由放置定义按 PVF 的耐久字段读取，可缺省为 0。此类模板可缺少玩家装备的最低等级。普通装备仍须通过完整装备定义校验。

初始化、GM、商店、任务、活动、掉落与邮箱等所有业务**必须复用以下唯一领域修改入口**，严禁直接写资产表（由 `AssetMutationOwnershipTests` 扫描 `Application`、`Protocol`、`GmWeb` 强制守卫）：

| 资产 / 状态 | 唯一修改入口 | 关键不变量 |
|---|---|---|
| 三种点券（Cera / TokenCera 等） | `IAccountWalletDomainService`（规则：`IAccountWalletRuleService`） | 增减为正整数，拒绝负值/`int.MaxValue` 溢出/余额不足，采用预期余额防并发覆盖 |
| 契约到期时间 | `IAccountPremiumServices` | 过期从当前时刻起算，未过期顺延；正天数；黑钻由全服配置控制 |
| 角色等级与累计经验 | `ICharacter.SetLevelAsync` / `SetExpAsync` / `AddExpAsync` | `SetLevelAsync` 协调免费技能与超支重整、不生胶囊；`AddExpAsync` 满级溢出进账号经验胶囊 |
| 随身金币 | `ICharacter.AddGoldAsync` / `TrySpendGoldAsync` | 落库 `character_stats.carried_gold` 并受携带上限约束；与账号金库金币是两笔独立账 |
| 仓库 / 背包 / 时装栏容量 | `IInventoryLevelDomainService` | 传游戏持久化容量参数（个人仓 8/24/40…200；账号仓按 PVF 档位，0=未开通）；降档不得隐藏已有物品或超存金上限 |
| 角色物品发放（含溢出转邮件） | `IItemDeliveryDomainService` | 开包、每日补货、任务、塔奖励、活动、系统奖励邮件统一入口 |
| 底层容器赋予 | `IItemGrantDomainService` | `GrantAllAsync`/`GrantAllPersistentAsync` 全量或回滚（后者支持离线）；`ApplyPlannedAsync`/`PutNewAsync` 执行预规划写入 |

- **事务与幂等**：以上入口不自行发协议帧；组合调用置于同一命令工作单元，任一失败整笔回滚。累加接口本身不防重复，由调用方（如 GM UUID、初始化创建事务）保障幂等。
- **离线批量结算遇已删除角色**：定时派奖或生命周期退款遇到已删除角色时，通过 `ICharacterTable.FindOwnerAsync` 识别并跳过记录日志，不补发、不转账号、不拖垮整批事务；GM 手动操作仍直接拒绝。

## 三、副职业架构接入边界（`ExpertJobs`）

本仓副职业业务位于 `Server/src/Dfo.Server.Application/ExpertJobs/`，涵盖分解师、附魔师、炼金师、控偶师四职业与摊位玩法，遵循以下所有权边界：

- **状态真源**：角色职业类型、经验、放弃次数、设备等级/耐久与已学配方落库于 `character_expert_job` 与 `character_expert_job_recipes`，由 `IExpertJobStateStore` 与 `ExpertJobDomainService` / `ExpertJobQueryDomainService` 统一读写解释（选角入场、任务、技能、NPC 专卖均应消费同一读口，禁止平行解释历史行）。
- **规则与内容边界**：分解、附魔、生产与提取的 PVF 定义及公式统一归属 `DisjointMachineRuleService`、`ExpertEnchantmentRuleService`、`ExpertJobProductionRuleService` 与 Inventory 装备规则服务；业务操作类（`DisjointerOperations`、`EnchanterStoreOperations`、`ExpertJobProductionOperations`）不得直接注入 PVF 内容源。
- **跨领域协作**：副职业授职/放弃通过 `Quests` 统一职业任务分类与任务日志清理，通过 `Characters` 维护技能授权变化，通过 `Inventory` 扣除材料与发放产物，禁止副职业直接操作技能行或任务表。
- **摊位运行态与双人原子性**：专家摊位实例与访客绑定由 `Sessions` 的摊位登记服务维护，实时位置读 `World`，设备耐久读 `ExpertJobs`；分解/附魔等双人交易通过协议 CMD 声明顾客与摊主双精确参与者在同一显式工作单元内原子提交；关闭通知（`NOTI-0x021C`）统一消费登记服务返回的精确 `ExpertStoreClosure`。

## 四、关于 `ServerS4A21` 参照文档的红线警示

旧 `Docs/` 中有三份文档（`eacd6d279731:Docs/新版背包架构业务接入规范.md`、`eacd6d279731:Docs/GM工具_新背包表结构与ItemCore语义.md`、`eacd6d279731:Docs/副职业架构业务接入规范.md`）**描述的是参照服务端 `ServerS4A21`，不是本仓代码**：

| 维度 | `ServerS4A21`（参照服，非本仓） | 本仓（`DNF-JP-86-Server`） |
|---|---|---|
| 物品主表与身份 | `character_new_items` 单表 + 独立 `character_avatar_detail`；`item_uid` 仅行主键 | `items`（世界实体 + 时装/宠物列）+ `item_slots`（位置引用）；`item_uid` 跨位置稳定 |
| 在线真源与持久化 | 内存 `InventoryService` + `InventoryLease` + 脏集合定时 `SaveDirty` | 无状态容器实例 + 领域事务内经 `ItemLifecycleScope` 实时落库 |
| 随身金币与虚拟槽 | 存为 `character_new_items` 虚拟 `ItemCore` | 随身金币落 `character_stats.carried_gold`（经 `ICharacter.AddGoldAsync`/`TrySpendGoldAsync`）；wire 投影仍映射到主背包虚拟槽 0 |
| 副职业服务 | `DisjointMachineService`、`ExpertJobPersistenceService`、`ExpertJobOperationCoordinator` | `Application/ExpertJobs/*` + 单一 `GameplayExecutor` 显式工作单元 |

- **允许借用的部分**：仅限上游业务语义参考（如 82 字节 `ItemCore` 偏移表、主背包 0/1/2/354–359 虚拟槽含义、称号簿 `category 0..4 → list_type 19..23` 映射、30 字节 `JewelSocket` 布局），且涉及客户端线级行为时仍须以 [protocol/](../../protocol/README.md) 实机证据为准。

## 关联文档

- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)
- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)
- [背包与物品域总览](../domains/inventory/README.md)
- [协议权威目录](../../protocol/catalog.md)
