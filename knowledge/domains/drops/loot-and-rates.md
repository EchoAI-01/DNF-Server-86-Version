---
id: domain.drops.loot-and-rates
title: 地下城掉落模型、来源与倍率
layer: domain
domain: drops
status: active
protocols:
  - 0x0027
  - 0x002B
  - NOTI-0x000E
  - NOTI-0x001D
  - NOTI-0x0026
  - NOTI-0x023F
code_roots:
  - Server/src/Dfo.Server.Abstractions/Content/DropRateContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/DropItemPoolContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/ExtraDropContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/IndependentDropContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/MonsterDeclaredDropContent.cs
  - Server/src/Dfo.Server.Abstractions/Content/WorldDropContent.cs
  - Server/src/Dfo.Server.Abstractions/World/IMonsterDropDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDropRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDropMaterializationRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/IObjectDropRuleService.cs
  - Server/src/Dfo.Server.Abstractions/World/IQuestEnemyDropDomainService.cs
  - Server/src/Dfo.Server.Application/World/MonsterDropDomainService.cs
  - Server/src/Dfo.Server.Application/World/MonsterDropDomainService.Sources.cs
  - Server/src/Dfo.Server.Application/World/DropRuleService.cs
  - Server/src/Dfo.Server.Application/World/ExtraDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/MonsterDeclaredDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/IndependentDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/WorldDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/ObjectDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/QuestEnemyDropDomainService.cs
  - Server/src/Dfo.Server.Application/World/QuestEnemyDropRuleService.cs
  - Server/src/Dfo.Server.Application/World/DimensionDungeonRuleService.cs
  - Server/src/Dfo.Server.Application/World/DropMaterializationRuleService.cs
  - Server/src/Dfo.Server.Application/World/DropBenefitSources.cs
  - Server/src/Dfo.Server.Application/Events/Features/DropRate/DropRateEvent.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfDropRateTableSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfDropItemPoolSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfExtraDropContentSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfMonsterDeclaredDropTableSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfIndependentDropTableSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfWorldDropTableSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfDungeonRoomDropSource.cs
  - Server/src/Dfo.Server.Protocol/Game/DropMaterialization/DropMaterializationProtocolCapabilities.cs
  - Server/src/Dfo.Server.Protocol/Game/GroundPickup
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
updated: 2026-12-13
---

# 地下城掉落模型、来源与倍率

本专题说明地下城内怪物、APC 与场景物件的掉落生成边界、PVF 费率与物品池结构、各产出来源的具体规则、任务助手加成，以及全局抽取倍率与协议容量截断约束。

## 1. 触发入口、生成边界与冻结生命周期

- **对外入口**：`IMonsterDropDomainService` 提供两个边界清晰的异步接口：
  - `GenerateGroundAsync(monsterId, context, ct)`：每只怪物在房间创建时调用一次，编排共享地面来源。
  - `GeneratePersonalAsync(monsterId, characterId, context, ct)`：未携带入场计划时，为每名角色查询个人任务来源。普通地下城在建房时直接使用[入场任务掉落计划](../quest/README.md)，怪物、APC 和场景物件共用相同的角色额度。
- **上下文约束**：`MonsterDropContext` 只携带不可变身份与场景值（`RunId`、地下城 ID、随机种子、地图/房间坐标、难度、怪物序号/实际等级/类型、发起角色及冻结的参与者账号/角色数组、当前倍率快照 `DrawMultipliers`）；**绝不**传背包快照、任务快照、在线连接或领域服务对象。空参与者、重复角色或发起者不在集合中时在查询前拒绝。
- **冻结与消费**：
  - 房间 `Cell` 首次创建时将地面与个人产出合并固化到 actor 的 `PendingLoot`；场景物件的地面奖励与个人任务 `PendingLoot` 也在进房建 Cell 时冻结。
  - 生成过程严格只读（不写背包、不扣额度、不分配地面编号）。
  - 怪物死亡或重访房间时直接消费已固化的 `PendingLoot` / `GroundItems`，不重新调用掉落规则；死亡事务仍复核任务有效性与持有上限，防止多个预生成怪物并发超发。
- **随机流隔离**：各来源基于 `(seed, map, cell, actorSeq, sourceTag, round)` 独立派生随机种子；新增来源或调整某一入口倍率不会扰动其他来源的确定性序列。

## 2. 通用掉落四道闸与上游禁抄清单

### 2.1 PVF 档案同构关系

| 档案 | 用途 | 读取器与结构说明 |
|---|---|---|
| `etc/itemdropinfo_monseter.etc` | 怪物普通费率表 | 与下两张同构，共走 `PvfDropRateTableSource` |
| `etc/itemdropinfo_monseter_extra.etc` | 怪物 Extra 费率表 | 同构，7 个等级段、4 条稀有度梯 |
| `etc/itemdropinfo_object.etc` | 场景物件费率表 | 同构，缺少 `[party member drop bonusrate]`（不借用怪物表） |
| `etc/itemdropinfo_common.etc` | 全局金币基数 | 仅 `[gold drop ref table]`（每级金币基数与浮动百分比） |
| `etc/itemdropinfo_monster_hell.etc` | 深渊费率表 | **不同构**：以 `[dungeon difficulty drop prob]` 取代 `[drop prob]` |
| `etc/itemdropinfo_clearreward.etc` | 通关翻牌费率表 | **不同构**：16 段中 9 段独有，由 `IClearRewardRateSource` 独立解析 |

### 2.2 四道闸计算口径

1. **闸 1（掉不掉）**：`[drop prob]` 每等级段 5 个各自独立的率（金币 / 类型 1 / 类型 2 / 类型 3 / 类型 4），分别乘以 5 组倍率表：`[monster type drop bonusrate]`（4 档怪：`[normal]=0 / [champion]=1 / [super champion]=2 / [boss]=3`，装备槽普通 ×0.2 到 Boss ×16.8 差 84 倍）× `[dungeon difficulty drop bonusrate]`（5 难度）× `[party member drop bonusrate]`（4 人数），截顶至分母。分母由配置 `DropRates:RateBasis` 控制，默认 `10000`（服务端政策）。
2. **闸 2（哪一类）**：5 个槽独立掷点，因此单次击杀可同时产出金币与多件装备；槽 1/3 映射堆叠物、槽 2 映射装备、槽 4 映射时装。
3. **闸 3（什么品质）**：`[basis of rarity dicision]` 共 4 组（对应 4 个物品类型槽），每组 7 个数 = **6 档累积门槛（白/蓝/紫/粉/史诗/远古）+ 爆率基数 X（`X = 末门槛 + 1`）**。摇 `1..X-1`，门槛与前位相等即概率为 0；传说（第 7 档）不在通用阶梯内。
4. **闸 4（哪一件）**：从各表各自的 `[item drop ref table]` 查品级带 `[等级 - 向下, 等级 + 向上]`（86 级起 `等级 - 向下` 恒为 79），在 `(grade, rarity)` 桶内按物品自身的 `[creation rate]` 加权抽取。
   - **入池唯一闸**：`equipment.lst`（118,479 件中 6,062 件 `[creation rate] > 0`）与 `stackable.lst`（42,272 件中 774 件 `> 0`，其中 760 件为 `[recipe]`、14 件为 `[throw]`）均以自身声明 `[creation rate]` 为准；未声明者不入通用池（普通材料因此不走通用怪池，靠物件或独立/世界掉落）。

### 2.3 上游 `ServerS4A21` 五处编造（严禁沿用）

- `LoadEquipmentPool` 误读图鉴 UI 索引 `ItemDictionary.etc`（列语义与 `.equ` 不同），而非 `.equ` 自身 `[creation rate]`。
- `RollRarity` 写死分母 `1000000`（截断至 1000000 导致史诗与远古永远摇不到）。
- `RollRarity` 恒取第 0 组门槛（导致装备紫率由 10% 扭曲为 2.51%、粉率由 0.05% 扭曲为 1%）。
- `AreaMaterialDropProvider` 手写副本→材料 25% 硬编码映射，绕过 `independent_drop.etc`。
- `LoadStackablePool` 按目录名硬排除 `recipe/` 等路径，既脱离 `[creation rate]` 也排错了根目录设计图。

## 3. 各产出来源核心规则

### 3.1 标签型 Extra 与普通随机回退
- 按地图 `[monster]` 第 7 整数 `N`（校验范围 `0..127`；`N=0` 关闭两随机通道但不影响世界/声明/独立来源）：
  1. 先执行 `N` 轮 Extra 抽取（不产金币；启动全量缓存 `itemdropinfo_monseter_extra.etc`，候选须同时具备 `[special monster drop] 1`、正 `[creation rate]`、`[difficulty for extra drop]`、`[dungeon type for extra drop]`）。
  2. 再执行 `N` 轮普通抽取：金币照常每轮抽取；**仅当本轮/整轮 Extra 无实际产出时**才抽取普通物品（Extra 过门但候选池空视为未命中）。
- 证据边界：先 Extra 后普通与共享抑制标志由 70 ELF（`CMonsterDrop::generateRandomItem`）静态证实；A21 现行 PVF 中无带三项 Extra 标签的物品，标签候选为 0，自然回退普通通道。

### 3.2 怪物声明掉落（`.mob [item]`）
- 启动全量缓存怪物脚本 `[item]` 的 `(itemId, weight)` 列表，按声明顺序构建累计区间，**分母 = `max(10000, 总权重)`**（动态分母，总权重 ≥ 10000 时必出一件，A21 有 14 只怪超过 10000）。
- 每怪仅抽 1 次、命中产出 1 件、不按队伍人数重复；不采纳参照服固定 10% 外层门。空声明忽略，非空重复声明或缺失物品引用在启动校验报错。

### 3.3 指定怪物独立掉落（`etc/independent_drop.etc`）
- 启动全量预热（A21 共 3,046 行，含 374 行 APC、4,953 个内嵌列表项、1,961 个物品 ID）：
  - `sourceType`：`Monster = 0`、`APC = 1`（命名空间隔离；APC 仅走独立表与个人任务，不走普通/Extra/世界）。
  - 5 个概率列按难度 `0..4` 选择，分母 `1,000,000`（超分母饱和为必掉）。
  - 5 个数量列：前 4 列按整队 `1..4` 人数选试验次数，第 5 列为单轮成功次数上限；整队只算一次，不按人数再乘。
  - 玩家等级闭区间（0 不限）：当前共享 Ground 使用生成角色（队长）等级。
  - `mode = 0` 直出物品；`mode = 1` 每次成功按内嵌 `[list]` 相对权重抽一项（保留重复项）；外部池模式拒绝。
- **缺失定义与未决项**：A21 全表唯一缺失物品引用为 ordinal 2801（`sourceId=65696, itemId=10150672`），按用户政策保留行与原权重并启动告警，实际抽中时告警跳过、**不重抽也不重整其余权重**。原始第 16 过滤字段保留未筛选（跟踪 `#128`）。

### 3.4 世界掉落（`etc/worlddrop.etc`）
- 启动时 `IWorldDropRuleService.Initialize` 编译 200 个等级组不可变索引（`level reserved (itemId weight)* -1`）。
- 按怪物**实际等级精确索引**（不按角色等级、不回退邻级），每怪抽 1 次，票据区间 `[0, WorldDrops:ProbabilityBasis)`（默认 `100000`），落在累计上界之外即无掉落；不套用 `creation rate` 或普通倍率。
- 调试开关 `WorldDrops:DebugClearCubeOnMiss` 默认 `false`（仅用于验收空区间命中）。已于 2026-09-23 完成正常与空区间替换两轮实机验收。

### 3.5 场景物件掉落（地面预生成 + 个人任务队列）
- **地面奖励（进房预生成）**：
  - 读取 `.dgn [special passive object item]`（A21 共 1,022 组）与 `.map [special passive object]`（5,473 段），先随机后指定，结果直接写入房间 `GroundItems` 并经 `NOTI-0x001D` 关联物件索引下发。
  - 指定抽取采用 **0..9999** 固定 10000 格累计区间（允许尾部落空，权重 10000 必出以保障教学图肩甲稳定掉落），每次命中建独立物品。
  - 随机抽取使用 `itemdropinfo_object.etc`、组等级覆盖（`-1` 取副本基准等级）、当前难度、`rank=0`、`人数=1`，金币同读 object 表。
  - **重复 DGN 表规则（`#569` / `#582`）**：同一 `.dgn` 含多段 `[special passive object item]` 时，若末段完整保留前段所有组及条目顺序且仅新增组（兼容扩充，如 DGN 101/102/103），采用末段；首段为空视作禁用，存在冲突则沿用首段；引用不存在组时中断切房。
- **个人任务物件（破坏领取队列）**：
  - 建 Cell 时为 `[passive object]` 与 `[special passive object]` 按声明独立抽取任务奖励，按 `(Cell, 模板代码)` 排入预生成队列（空奖励也占位）。
  - 收到破坏上报 `CMD 0x0027`（A21 仅含模板代码，无实例 ID）时，组队固定由主机上报一次即预约队首，取涉及账号有序锁后在单一 SQLite 事务内按归属复核任务与上限并入包，任一人失败整笔回滚并释放预约，提交后各发本人 `NOTI-0x000E` 与 `NOTI-0x023F`。单人/组队入包已实机验收，头顶获得提示未闭环，无实例级去重能力。

### 3.6 任务敌人掉落与任务助手加成
- **任务敌人统一抽取**：`.qst` 的 `[monster reward item]`（7 字段，隐含 Monster）与 `[enemy reward item]`（8 字段：`Monster=1 / APC=2 / PassiveObject=3`）统一解析，重复声明后者覆盖前者。每个进行中任务独立筛选匹配候选 → **等概率选 1 条候选** → 按 `Count` 独立百分比抽取（全部未命中即结束本任务，不尝试他条；命中但该物品已达上限时移除该候选并重试剩余候选）。
- **任务助手（魔王契约 582 / slot 2，`#125`）两路独立规则**（本服采纳设计，读取 `etc/chn_characpremium.etc [quest_helper]` 的 `100 / 70 / 30`）：
  1. **个人任务栏奖励（概率下限）**：领取者本人有效时，前 3 次尝试有效概率 = `max(原始概率, [100%, 70%, 30%][i])`，第 4 次起恢复原始概率；不增加尝试次数，不跨队员传播。
  2. **共享地面材料（命中后追加数量）**：队伍**任意一人**有效即生效（多人不叠加）。房间基础掉落生成后、发布前，取全队已接任务尚缺材料并集（`GetOutstandingMaterialIdsAsync`，比对主背包真值，排除金币），对命中的怪物/APC/物件共享材料调用 `DrawQuestHelperBonusCount` 按 `100% / 70% / 30%` 独立抽 3 次、每次成功 +1 件（均值 +2 件）；同一来源同物品仅生效一轮，不影响个人/私属/金币/装备/玩家丢弃物。

### 3.7 融合异界与深渊边界
- **融合异界（`etc/dimensiongatedroplist.etc`）**：
  - 2026-11-29 `#438` 改为**队伍共享地面物**：组队时按当前参与者职业与转职合并普通/套装装备池（去重排序，跨两类归入套装）；单人异界怪物与所有异界翻牌继续使用全职业池。
  - 每只符合条件的怪物为全队抽 1 份：精英（类型 1/2 及专属精英）按难度 0..4 以 `20/25/30/35/40%` 掉 1 件装备 + 固定 1 个异次元碎片 `3311`；Boss（类型 3）基础 1 件装备 + 以 `15/20/25/30/35%` 追加 1 件 + 固定 2 个碎片。普通/套装类别权重随难度由 `80:20` 递变至 `40:60`。
- **深渊（`etc/itemdropinfo_monster_hell.etc`）**：45 级以下概率全零，稀有度显式关闭白装与粉装，组 1 史诗率 `0.70%`（普通怪 `0.0001%` 的 7000 倍）。深渊组奖励归独立事件结算生命周期，不能逐怪重复发放完整事件奖励。

## 4. 掉落抽取倍率与协议容量边界

### 4.1 抽取倍率（`#277` / `#231`）
- **语义**：原抽 `K` 次 → 倍率 `N`（1..100 整数，默认 1）下独立重抽 `K×N` 次，单次概率、稀有度与权重不变。**仅覆盖地面可拾取产出**。
- **入口归属**：`monster.gold` / `monster.stackable` / `monster.equipment` / `monster.extra` / `monster.declared`、`independent.monster` / `independent.apc`、`world`、`object.random.gold` / `object.random.item` / `object.specific`、`hell.equipment` / `hell.epic_piece`、`dimension.equipment` / `dimension.material`、`lostland.regular` / `lostland.boss`。
- **读取与冻结**：业务仅经 `IDropDrawMultiplierDomainService.CurrentAsync` 取快照（聚合爆率活动编号 7 等来源），由 `DungeonCellFactory` 建房时查询一次并冻结传入上下文；塔击杀、祭坛刷怪与条件召唤在各自原生成阶段查询一次；古代之门守护者按门房冻结的 `independent.monster` 倍率重抽但每人仅扣 1 次每日资格。
- **随机流与互斥**：`DropRandom.ForRound` 第 0 轮保持原种子（1 倍零漂移），后续轮次按入口加盐；Extra 命中仅压制同一轮普通物品；独立表单轮成功上限保留，总产出不裁回单轮上限。

### 4.2 协议容量截断（`DropMaterializationRuleService`）
容量由协议边界 `DropMaterializationProtocolCapabilities` 声明为 `DropMaterializationLimits`，领域层不硬编码报文宽度：

| 路径上限 | 协议约束依据 | 超出时行为 |
|---|---|---|
| 单次击杀 255 条落地物 | `NOTI-0x0026` 条数为 u8 | 建房冻结时预警，死亡合并与过滤后截断靠后轮次并记告警 |
| 单房 255 条物件掉落 | `NOTI-0x001D` 条数为 u8 | 建房时截断并记告警 |
| 塔击杀单次 255 条独立掉落 | 保守帧上限 | 生成时先截断，再区分自动入包与地面物 |
| 整局约 65535 个地面编号 | 地面编号为 u16（整局不复用） | 耗尽后不再落地，房间整体发布或失败、死亡允许按剩余编号部分落地 |

## 5. 协议交互与代码/测试映射

- **协议流**：建房下发 `NOTI-0x001D`（含物件预生成地面物）→ 怪物/物件死亡上报 `0x0027` → 怪物掉落推送 `NOTI-0x0026`（每条 48B：`u16 槽号 + u32 物品号(0=金币) + u8 强化 + u32 数量 + 5B 零 + u32 可复现判别值 + 24B 零 + u16 归属 + 2B 零`，尾 4B `00 00 FF 00`）→ 玩家拾取 `0x002B` → 背包/任务投影 `NOTI-0x000E` / `NOTI-0x023F`。
- **测试覆盖**：`Dfo.Server.Application.Tests`（World 掉落/Extra/怪物声明/独立/世界/物件/任务敌人/任务助手/异界/抽取倍率/截断回归）、`Dfo.Server.Infrastructure.Tests`（真实 A21 PVF 全量预热与引用校验）、`Dfo.Server.Protocol.Tests`（MonsterDeath / GroundPickup / 组队物件队列事务回归）。

## 6. 证据与参考

- 档案与总览：`eacd6d279731:Docs/DropRates.md`、`eacd6d279731:Document/掉落生成边界.md`、`eacd6d279731:Document/掉落来源实施方案.md`、`eacd6d279731:Document/掉落内部切分与证据清单.md`
- 各专项规则：`eacd6d279731:Document/掉落抽取倍率.md`、`eacd6d279731:Document/Extra掉落机制.md`、`eacd6d279731:Document/怪物声明掉落规则.md`、`eacd6d279731:Document/独立掉落规则.md`、`eacd6d279731:Document/世界掉落规则.md`、`eacd6d279731:Document/场景物件掉落规则.md`、`eacd6d279731:Document/任务敌人掉落规则.md`、`eacd6d279731:Document/任务助手掉落加成.md`、`Document/DimensionDungeonDropPolicy-20261010.md`、`eacd6d279731:Document/掉落重构与任务助手后续计划/README.md`
- 协议资料：[NOTI-0x001D.md](../../../protocol/game/server-to-client/NOTI-0x001D.md)、[NOTI-0x0026.md](../../../protocol/game/server-to-client/NOTI-0x0026.md)、[0x0027.md](../../../protocol/game/client-to-server/0x0027.md)、[0x002B.md](../../../protocol/game/client-to-server/0x002B.md)
