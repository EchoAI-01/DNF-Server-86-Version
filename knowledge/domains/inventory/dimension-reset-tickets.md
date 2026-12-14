---
id: domain.inventory.dimension-reset-tickets
title: 旧异界入场重置券与融合异界次数
layer: domain
domain: inventory
status: draft
protocols:
  - 0x0204
  - NOTI-0x0326
code_roots:
  - Server/src/Dfo.Server.Protocol/Game/QuestClearCoupon/
  - Server/src/Dfo.Server.Application/World/DimensionDungeonDomainService.cs
  - Server/src/Dfo.Server.Application/World/DimensionDungeonRuleService.cs
evidence:
  - protocol/game/client-to-server/0x0204.md
  - Document/tasks/consumable-rejected-use/evidence/rejected-tiers.csv
  - Document/tasks/consumable-actions-371/follow-up.md
updated: 2026-12-13
---

# 旧异界入场重置券与融合异界次数

**当前行为**　初阶和高阶重置券均会发出使用请求。服务端拒绝这两种请求，保留道具和次数。是否兼容[融合异界入口 7100](../dungeon/special-modes.md#5-融合异界与-ch100-圣者之鸣号)仍待[议题 #688](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/688)裁定。当前行为不能证明原版已废弃旧券。

## 适用范围

对照[历史清单](../../../Document/tasks/consumable-rejected-use/evidence/rejected-tiers.csv)的 B 档与 PVF CEDE9FB0，按 `[init dimension dungeon count]` 后的目标数量和副本集合分组。下表只统计该清单中的 23 项。

| 目标组 | 数量 | PVF 副本 ID | 实测模板 |
|---|---:|---|---|
| 初阶 | 11 | 62、63、64、183、184、185 | 490003134 |
| 高阶 | 11 | 65、66、67、180、181、182 | 490003133 |
| 遗忘之地 | 1 | 4000 | [10092903 可疑之息药水](../../../protocol/game/client-to-server/0x0204.md#遗忘之地入场药水与船票) |

高阶模板 490000104 将 181 放在 180 前面，目标集合相同。两组旧券均未列出 7100。遗忘之地按独立玩法处理，不能因动作标签相同而修改异界次数。

## 使用与持久化边界

- **入口已验证**。两张代表券均触发[动作 59](../../../protocol/game/client-to-server/0x0204.md#旧异界入场重置券动作-59)。其余 20 张旧券仅核对了内容声明。
- **当前实现**。角色每日普通入场消耗由 `dimension.entries` 记录，额外额度由 `dimension.bonus` 记录。两者保存在 `character_daily_counters`，由异界领域服务计算[剩余次数](../../../protocol/game/server-to-client/NOTI-0x0326.md)。重置请求未进入扣券或修改次数的流程，重复请求仍会被拒绝。
- **与追加券的区别**。追加券按声明增加额外额度。旧券列出的是副本集合，首个参数 6 表示六个目标。不能按增加六次处理，也没有证据支持把已用普通次数转换成额外额度。

## 兼容性判定

需有同版行为证据或明确的本服兼容决定，才能把两组旧目标映射到融合入口。若支持重置，应分别验证当日未使用、部分使用、耗尽和已有额外额度时的结果，并核对扣券与次数变更的原子性、失败保券、请求重放、界面刷新及重登。遗忘之地与普通追加券应独立回归。
