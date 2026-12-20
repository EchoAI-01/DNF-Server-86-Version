---
id: domain.inventory.equipment-and-disjoint
title: 装备穿戴、分解与养成操作
layer: domain
domain: inventory
status: active
protocols:
  - 0x0013
  - 0x0017
  - 0x001A
  - 0x0050
  - 0x0051
  - 0x0063
  - 0x00C9
  - 0x00CC
  - 0x00CE
  - 0x00EB
  - 0x00F1
  - 0x00F9
  - 0x00FA
  - 0x00FB
  - 0x0197
  - 0x019C
  - 0x019D
  - 0x01B6
  - 0x01C8
  - 0x0379
  - 0x037A
  - 0x0455
  - CMD-0x0050
  - CMD-0x0051
  - CMD-0x0063
  - CMD-0x01C8
  - NOTI-0x0002
  - NOTI-0x000E
  - NOTI-0x00CD
  - NOTI-0x00FB
code_roots:
  - Server/src/Dfo.Server.Abstractions/Inventory/EquipmentInstances.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/AvatarInstances.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentDisjointDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentDisjointRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentDurabilityDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentEnchantDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EquipmentCompoundDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/AvatarCompoundDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/AvatarDisjointDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/EmblemOperationDomainService.cs
  - Server/src/Dfo.Server.Application/ExpertJobs
  - Server/src/Dfo.Server.Protocol/Game/DisjointItem
  - Server/src/Dfo.Server.Protocol/Game/Outworld
  - Server/src/Dfo.Server.Application/Inventory/EquipmentUpgradeRuleService.Outworld.cs
  - Server/src/Dfo.Server.Protocol/Game/ReinforceItem
  - Server/src/Dfo.Server.Protocol/Game/Forging
  - Server/src/Dfo.Server.Protocol/Game/ResetItemQuality
  - Server/src/Dfo.Server.Protocol/Game/ResetRandomOption
  - Server/src/Dfo.Server.Protocol/Game/MagicSeal
  - Server/src/Dfo.Server.Protocol/Game/EnchantByBead
  - Server/src/Dfo.Server.Protocol/Game/ItemSockets
  - Server/src/Dfo.Server.Protocol/Game/RepairItem
  - Server/src/Dfo.Server.Protocol/Game/AvatarCompound
  - Server/src/Dfo.Server.Protocol/Game/TitleBook
  - Server/src/Dfo.Server.Protocol/Game/ExpertJobs
evidence:
  - eacd6d279731:Document/ItemContainers.md
  - Document/equipment-mirrors-and-title-book.md
  - Document/equipment-amplification-and-crystal-notifications.md
  - eacd6d279731:Document/equipment-upgrade-coupon-acceptance.md
  - eacd6d279731:Document/EquipmentQuality-20261009.md
  - Document/EquipmentReseal-20261013.md
  - Document/EquipmentSockets-20261011.md
  - Document/AvatarCompound-20261009.md
  - Document/自动修理实施与验收.md
  - eacd6d279731:Document/Verification/2026-09-20-portable-disjoint.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-disjoint-contextValue-client-investigation.md
  - E:/Project/DNF/Document/tasks/expert-jobs/DomainDesign.md
updated: 2026-12-19
---

# 装备穿戴、分解与养成操作

本专题覆盖装备与装扮的穿戴/镜像规则、四模式分解、强化/增幅/锻造、品级调级与黄金蜜蜡再封装、钻孔与徽章镶嵌、四路径修理、装扮合成，以及与副职业（分解师/附魔师/炼金/控偶）的物品加工边界。

## 触发入口与前置条件

- **触发方式**：
  - 穿戴/卸下与称号簿：`CMD 0x0013`、`CMD 0x019C`（佩戴）、`CMD 0x019D`（存入/取出）。
  - 分解：`CMD 0x001A`（NPC / 便携分解机）、`CMD 0x00F1` + `CMD 0x00EB`（玩家分解机进店与执行）、`CMD 0x0455`（勇者装备分解机）。
  - 强化与增幅：`CMD 0x0050`（`method=0` 强化、`method=1` 增幅）。
  - 调级与再封装：`CMD 0x0051`（先判蜜蜡再封装，非蜜蜡转基础品级调级）、`CMD 0x01C8`（魔法封印指定词条品级调整）、`CMD 0x01B6`（词条类型转换）。
  - 开孔与镶嵌：`CMD 0x037A`（装备开孔）、`CMD 0x0379`（装备镶嵌）、`CMD 0x00CE`（时装开孔）、`CMD 0x00C9`（时装镶嵌）。
  - 修理：`CMD 0x0017`（NPC 收费、魔王契约自动修理、修理券、装备修复剂）。
  - 装扮合成：`CMD 0x0063`（普通 `21` / 黄金 `899`）。
- **通用前置校验**：目标必须是角色当前有效容器内的真实物品（非镜像，除非明确允许镜像卸下/替换），校验未锁定、未过期、职业/等级（含霸王契约等级放宽）与材料余额。

---

## 核心规则与状态流转

### 1. 装备穿戴、副武器槽与通用镜像装备（称号簿）

- **副武器槽特例**：wire `Equipment/24`（业务 `WornEquipment[12]`）是唯一可放两类模板的穿戴槽——`[support weapon]`/`[earring]` 本身，以及角色当前转职 `[support weapon sub type]` 允许的武器子类型（修订版 PVF 为流浪武士光剑子类型 5）。容器写入仅验“槽可容纳武器”，转职子类型判定在移动时由 `IItemMovementDomainService.MayWearAtAsync` 执行（按穿戴者本职业解释 `[sub type]`）。
- **通用镜像装备（`ItemSnapshot.IsMirror` / `MirrorSourceUid`）**：
  - 称号簿原实例始终保留在称号簿容器（19–23）；从称号簿佩戴时复制生成新 UID 的可删除镜像放到穿戴栏，保留封印状态与全部属性。
  - **严格边界**：持久化与运行态均拒绝将镜像放入角色装备栏以外的位置，且禁止 `Update` 修改镜像身份。原始 `TakeAsync` 不暗中删除镜像，统一由 `IItemMirrorDomainService.RemoveAsync` 显式取出并删除。
  - 镜像换镜像直接删旧建新（无需背包空位）；镜像卸下到任意有效背包格仅删除镜像（即使目标格非空也不交换）；显式从称号簿取出真实称号时同时删除指向该 `MirrorSourceUid` 的已穿戴镜像。
  - **UI 投影隔离**：按 `MirrorSourceUid` 在 `0x000E` 中用 `ItemId = -1` 隐藏对应书槽实体并在登录/查询排除，取消佩戴后恢复原件投影；不得把 UI 隐藏当作所有权删除。

### 2. 装备分解四模式与 `DisjointProviderId`

客户端分解对话框（UI id `0x1AF`）按四种服务模式分流两条互不嵌套的协议路径：

| 模式 | 协议 | 请求上下文语义 | 服务端核心规则 |
|---|---|---|---|
| **普通城镇 NPC** | `0x001A` | `offset 3 = -1`，`offset 5 = NPC index`（如德利拉 `1000` 等 16 个带 `[disjoint item]` 的 NPC） | 走 NPC 分解 CMD，按 PVF 分解表产晶体/灵魂等材料。 |
| **便携分解机** | `0x001A` | `offset 3 = 工具主背包槽位`，`offset 5 = 0`（批量 UI 仍逐件发单件协议） | 走便携分解 CMD，服务端从工具槽读真实模板（`2600468/69/70/548`），不信客户端声明；`disjointer.exj` 给出 30/50/70/90 级上限；每件耗 1 个工具，同事务扣工具、删装备、写产物。 |
| **玩家分解机商店** | `0x00F1` + `0x00EB` | 独立商店 tick（状态 `0xF`），`0x00EB` 传 `OwnerUserId + 槽位 + space` | 由 `Application/ExpertJobs/DisjointerOperations.cs` 结算，不经 `0x001A`；扣摊主分解机耐久、收手续费、双人资产同事务提交。 |
| **勇者装备分解机** | `0x0455` | NPC `20064` + 活动 `2245` 门控分流 | 独立 `CHRONICLE_DISJOINT` 路径，费用与产物读 `chn_chronicle_disjoint.evt` 与 `disjointer.exj`。 |

- **装备分解定义**（#90）：NPC、便携和玩家分解机共用装备根层的价格、最低等级、稀有度和品级。技能条件内的同名字段不参与计价，根层价格缺失、重复或作用域不闭合时拒绝。继续检查整份脚本的禁分解与交易删除标记。结算拒绝日志记录槽位、原因及错误码，已读取目标时附带物品 ID。
- **便携分解通知顺序（已实机验收）**：`CMD 0x001A` 成功响应 → `NOTI 0x000E` 清空源装备槽 → `NOTI 0x000E` 以绝对最终数量刷新便携工具及全部产物槽。

### 3. 强化、增幅与保护券（`0x0050`）

- **强化（`method=0`）与增幅（`method=1`）**：共用升级命令事务，增幅读取独立 `etc/amplifyupgrade.etc`；要求异次元属性已辨识、满足类型/等级/稀有度要求（无耐久首饰不要求修理）。
- **A21 增幅概率与失败惩罚**：
  - 目标等级 1–4 为 100%，5–10 为 80%/70%/60%/70%/60%/50%，11 为 40%，12 为 30%，13+ 为 20%。
  - 当前 4–6 失败减 1；当前 7–9 失败归 0；当前 10+ 失败损毁。
  - **[增幅活动](../activities/README.md#普通-npc-增幅活动)** 只适用于普通 NPC 增幅。同类秘药取最高值，另加活动配置的百分点，最终封顶 100%。失败时按同一权益快照独立判定保护，先于保护券和掉级、损毁处罚。命中返回 `Retained`，扣金币与材料，原装备保级，不扣券、无损毁产物。未命中沿用原处罚与保护券选择。强化、勋章、便携工具、固定券和幸运类器具均不享受这两项权益。
  - **保护券优先级**：超级增幅保护券 `10007841`（当前 8+ 失败退至 7）优先于普通增幅保护券 `10004511`（保毁归 0）；成功不扣券，强化保护券不参与增幅。
  - **字段与产物**：仅修改 `Attribute` 低 5 位升级等级，保留 UID、红字类型/初始基值（`AmplifyValue`）、附魔、品级与锻造；损毁时追加产物 `3244`（浓缩的纯洁之骸）。
  - **零晶体过滤**：`AccountMaterialNotifications` 统一过滤 0 余额，避免耗尽晶体时弹出“获得×0”。
- **固定等级强化/增幅券边界**：PVF `[equipment reinforcement ticket]` / `[equipment amplify reinforcement ticket]` 声明固定目标等级覆盖（非 `+1`），需独立券规则服务结算，不得套用 NPC 报价或高等级损毁规则。

#### 纯净的黄金清除卷轴（[CMD 0x00CC](../../../protocol/game/client-to-server/0x00CC.md)）

- PVF `stackable/chn_490001781.stk` 指定城镇或赛丽亚房间，目标为 Lv55 以上（含 55）的稀有及以上装备。服务端沿用异界装备类型和品质表校验，拒绝地下城内使用。
- A21 按 `etc/amplifyitem.etc` 选择净化模式。`490001781` 在 `[gold purify material]` 中，数量 1、模式 3，服务端以单独规则处理。旧活动券 `10004425` 虽声明相同动作，但客户端材料表缺项，点击无反馈，维持拒绝。
- 仅 `490001781` 在动作仍为 `[equipment purify]` 时允许清除污染（`0x80`）或已净化属性（`1..4`）。普通强化装备不可用。普通清除卷轴仍只接受未升级的污染装备。
- 成功扣一张，原实例的异次元类型、数值和增幅等级一起清零。强化与增幅共用低五位，保留再封装次数所在的高三位。失败不扣券。A21 已实测清除 +3 萨尼塔的指挥手套的红字与增幅等级，原 UID 不变，消耗一张。该券清除污染装备仅经自动回归。

### 4. 品级调级、魔封词条品级与黄金蜜蜡再封装

- **目标槽位**（[0x0051，#579](../../../protocol/game/client-to-server/0x0051.md)）：普通调级允许背包装备页，快捷栏仅允许 PVF 判定为武器的目标，成功原槽更新并在同一事务扣箱。穿戴栏、仓库、其他页拒绝。魔封词条和蜜蜡再封装仅限背包装备页。快捷栏路径为服务端现行实现，待 A21 实机复测。
- **基础品级调级（`0x0051`）**：普通创建装备使用正 31 位随机属性种子（排除客户端 5 个固定属性种子）；调级箱仅修改装备属性种子，保留 UID、强化/增幅/附魔/锻造/封装次数等全部原值，普通箱允许升档、降档或同档。黄金箱按允许部位调到最高品级。[武器箱 490001723 实测](../../../protocol/game/client-to-server/0x0051.md#黄金品级调整箱武器)确认太刀调级成功，客户端拒绝戒指。
- **魔法封印指定词条品级（`0x01C8`）**：仅重抽序号 `0/1/2` 中所选单条，两品质字节写相同百分比（采用 70 编码，已有限范围实机通过），其余词条与基础属性种子不变。
- **魔封候选四数行（`0x0191`）**：`RandomOptions_121_physical.etc` 等 121–126 每个 `[level]` 声明四个数值，末对是该级属性区间；15 件「加持的密制」戒指的 change 组 `1013` 引用选项 `121`。解析接受 2/4 个数，取末对并归一区间；无法读取的候选内容按 `UnsupportedContent` 拒绝并记 warning，不让异常逃出作业导致断线。
- **黄金蜜蜡再封装（复用 `0x0051`）**：
  - `CMD 0x0051` 编排**先交再封装领域识别材料**，仅当材料非蜜蜡时才回退至品级调级；蜜蜡拒绝不回退调级。
  - 仅支持背包真实装备且 `[attach type] = [sealing]`、当前未封装、历史再封装次数 `<= 6`（上限 7 次），普通蜜蜡 `14` 适用稀有度 `2/3/6`。
  - 费用读 A21 `etc/reseal.etc`，按 `min((Grade - 1) 整除 10, 末档下标)` 取分档值。费用为 `分档值 × 稀有度权重 + 此前次数 × 次数权重`。历史 PVF 样本有 9 个等级档，两组权重各 7 项，Grade 80 神器此前 0/1/6 次分别收 16/17/22 个（不额外扣 `[need material]`）。
  - 写 `SealFlag = 1` 且仅改 `Attribute` 高 3 位（保留低 5 位强化等级）；再次穿戴仅解除封装，**不清除历史次数**。“一口黄金蜜蜡”`490000345` 另计未接入。

### 5. 装备/时装钻孔与徽章镶嵌

- **存储语义**：装备复用 `EmblemSocketCount` / `EmblemId1` / `EmblemId2`（空孔 `-1`）；时装复用 `AvatarDetail.JewelSocket`（30B 存储，通用投影最多 3 孔/18B，孔色非 0 且徽章 0 为空孔）。原地修改保留 UID、染色、期限与透明外观；覆盖旧徽章不返还。
- **协议差异**：装备镶嵌 `0x0379` **无**列表字节，时装镶嵌 `0x00C9` **有**列表字节；开孔成功 ACK（`0x037A`/`0x00CE`）会触发客户端本地扣 1，因此服务端须**先发 ACK，再发权威库存刷新**。

### 6. 装备修理四路径（`0x0017`）

统一归口 `IEquipmentRepairDomainService`，四种模式互斥，不得混用：

1. **NPC 收费修理**：按耐久差计费，支持单件或全身（`index = -1` 哨兵）。
2. **魔王契约自动修理（slot 6 / 存储键 `586`）**：客户端发 7 字节专用形状 `00 FF FF FF FF 01 00`；有效权益且 `QuickSlot 0..5` 或 `WornEquipment 1,3..7`（武器 + 防具）中至少一件真实耐久为 0 时免费修满上述范围内全部损耗装备，每日限 6 次（`premium_auto_repair_used`，UTC+8 06:00 重置），不修背包普通装备；同事务提交后**先发 `CMD 0x0017` ACK，再发 `CMD 0x036F`**。
3. **遗忘之地修理券（`10093456`）**：沿用 `0x0017` 带材料槽，限地下城 4000 内、单件正耐久上限且未满的真实装备；扣 1 张券、不扣金币，成功后**先投影券槽余量/清槽，再发原修理 ACK**。普通消耗品入口拒绝 `[repair coupon]`。
4. **装备修复剂（`10015551`）**：沿用 `0x0017` 主背包全修形状并携带材料槽，按穿戴栏与快捷栏计价，原子扣金币与 1 瓶修复剂并同步背包装备耐久。

### 7. 装扮合成（`0x0063`）与副职业协同

- **装扮合成**：点击 `21`（普通）/ `899`（黄金）仅开本地窗，确认才发 22B `CMD 0x0063`；严格校验两件永久、未锁定、未镶嵌、同部位的合法档次装扮及合成器类别，支持指定高级目标或随机目标（`1`）并独立抽签赠送稀有装扮（三档单调概率由 `etc/compoundavatar.etc` + `[upper bind cube rate bonus] = 200` 驱动，不声称为已证原生爆率）。容量按消耗两件材料后规划；成功单产物 89B / 双产物 131B；同会话重放发 26B 零扣量恢复 ACK 后补权威快照。
- **副职业物品加工（`Application/ExpertJobs/`）**：角色经 `IExpertJobDomainService.Get(characterId)` 取得 `ICharacterExpertJob` 及四职业窄服务（`IDisjointerDomainService` / `IEnchanterDomainService` / `IAlchemistDomainService` / `IDollControllerDomainService`）。生产、装备提取、卡片转宝珠与双人摊位（分解/附魔）均校验真实物品槽与摊主精确会话，双方资产、设备耐久与副职业经验在同一 SQLite 领域事务提交。

---

## 数据模型与持久化

- `items`：保存装备 82B `item_core`（强化/增幅低 5 位 + 再封装次数高 3 位、品级种子、耐久、附魔、锻造、徽章孔位、魔封词条）、`is_mirror` / `mirror_source_uid`、时装 6 列（含 30B `jewel_socket`、染色、克隆外观、期限）。
- `character_item_locks`：装备安全锁与解锁倒计时；锁定装备拒绝分解、再封装、调级、开孔、合成与券修理。
- `character_expert_job` / `character_expert_job_recipes`：副职业类型、累计经验、设备等级/耐久与已学配方。

---

## 协议交互说明

- 穿戴与镜像称号：[0x0013.md](../../../protocol/game/client-to-server/0x0013.md)、[0x019C.md](../../../protocol/game/client-to-server/0x019C.md)、[0x019D.md](../../../protocol/game/client-to-server/0x019D.md)，ACK 完成后经 `NOTI-0x0002`（subtype 1 穿戴 / subtype 0 外观）与 `NOTI-0x000E` 同步（`0x000D list 3` 不能承担 A21 穿戴更新）。
- 分解：[0x001A.md](../../../protocol/game/client-to-server/0x001A.md)、[0x00EB.md](../../../protocol/game/client-to-server/0x00EB.md)、[0x00F1.md](../../../protocol/game/client-to-server/0x00F1.md)、[0x0455.md](../../../protocol/game/client-to-server/0x0455.md)、[flow-equipment-disjoint.md](../../../protocol/patterns/flow-equipment-disjoint.md)。
- 强化/增幅与品级/蜜蜡：[0x0050.md](../../../protocol/game/client-to-server/0x0050.md) · [CMD-0x0050.md](../../../protocol/game/server-to-client/CMD-0x0050.md)；[0x0051.md](../../../protocol/game/client-to-server/0x0051.md) · [CMD-0x0051.md](../../../protocol/game/server-to-client/CMD-0x0051.md)；[0x01C8.md](../../../protocol/game/client-to-server/0x01C8.md) · [CMD-0x01C8.md](../../../protocol/game/server-to-client/CMD-0x01C8.md)。
- 钻孔/镶嵌、修理与合成：[0x037A.md](../../../protocol/game/client-to-server/0x037A.md)、[0x0379.md](../../../protocol/game/client-to-server/0x0379.md)、[0x00CE.md](../../../protocol/game/client-to-server/0x00CE.md)、[0x00C9.md](../../../protocol/game/client-to-server/0x00C9.md)、[0x0017.md](../../../protocol/game/client-to-server/0x0017.md)、[0x0063.md](../../../protocol/game/client-to-server/0x0063.md) · [CMD-0x0063.md](../../../protocol/game/server-to-client/CMD-0x0063.md)。

---

## 错误处理、幂等与并发约束

- 强化/增幅、调级/再封装、开孔/镶嵌、修理券、装扮合成均接入命令事务与重放去重：同序列重发不重复扣料/扣券/扣金币，回滚恢复全部源物与目标属性，不缓存失败结果。
- 失败拒绝统一返回 A21 规范失败信封（`00 + reason`），释放客户端等待态窗口。
- 装备修改一律通过 `Update` 原地修改世界行，保证同槽操作与跨操作 `item_uid` 守恒。

---

## 代码与测试映射

- **实现路径**：
  - 装备与装扮实例：`Server/src/Dfo.Server.Abstractions/Inventory/EquipmentInstances.cs`、`AvatarInstances.cs`
  - 分解与修理：`Server/src/Dfo.Server.Application/Inventory/EquipmentDisjointDomainService.cs`、`EquipmentDurabilityDomainService.cs`、`AvatarDisjointDomainService.cs`
  - 强化/附魔/合成/徽章：`Server/src/Dfo.Server.Application/Inventory/EquipmentEnchantDomainService.cs`、`EquipmentCompoundDomainService.cs`、`AvatarCompoundDomainService.cs`、`EmblemOperationDomainService.cs`
  - 副职业：`Server/src/Dfo.Server.Application/ExpertJobs/`
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/{DisjointItem,ReinforceItem,Forging,ResetItemQuality,ResetRandomOption,MagicSeal,EnchantByBead,ItemSockets,RepairItem,AvatarCompound,TitleBook,ExpertJobs}/`
- **测试覆盖**：`Server/tests/Dfo.Server.Application.Tests/` 与 `Server/tests/Dfo.Server.Protocol.Tests/` 覆盖便携/NPC 分解回滚与刷新、增幅概率/保护券优先级/零晶体过滤、镜像称号簿全矩阵、蜜蜡 7 档计费与重放、开孔/镶嵌、自动修理 6 次/跨日与并发、装扮合成三档概率与恢复 ACK。

---

## 证据与参考

- 穿戴与镜像：`eacd6d279731:Document/ItemContainers.md`、`Document/equipment-mirrors-and-title-book.md`
- 分解调查与验收：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-disjoint-contextValue-client-investigation.md`、`eacd6d279731:Document/Verification/2026-09-20-portable-disjoint.md`
- 增幅、券与调级/再封装：`Document/equipment-amplification-and-crystal-notifications.md`、`eacd6d279731:Document/equipment-upgrade-coupon-acceptance.md`、`eacd6d279731:Document/EquipmentQuality-20261009.md`、`Document/EquipmentReseal-20261013.md`
- 开孔、修理与装扮合成：`Document/EquipmentSockets-20261011.md`、`Document/自动修理实施与验收.md`、`Document/AvatarCompound-20261009.md`
- 副职业设计：`E:/Project/DNF/Document/tasks/expert-jobs/DomainDesign.md`
