---
id: domain.character.experience-and-leveling
title: 经验结算、加成槽位与升级券
layer: domain
domain: character
status: active
protocols:
  - 0x01A2
  - 0x01E4
  - NOTI-0x0023
  - NOTI-0x0025
  - NOTI-0x0289
code_roots:
  - Server/src/Dfo.Server.Data/Characters
  - Server/src/Dfo.Server.Application/Characters
  - Server/src/Dfo.Server.Application/World
  - Server/src/Dfo.Server.Application/Accounts
  - Server/src/Dfo.Server.Persistence/Characters
  - Server/src/Dfo.Server.Protocol/Game/LevelUpTicket
  - Server/src/Dfo.Server.Protocol/Game/TutorialLevelUp
  - Server/src/Dfo.Server.Protocol/Game/GrowthCapsule
  - Server/src/Dfo.Server.Protocol/Game/HonorLevel
  - Server/src/Dfo.Server.Protocol/Game/MonsterDeath
  - Server/src/Dfo.Server.Protocol/Game/DungeonClear
evidence:
  - Docs/ExperienceNoticeSlots.md
  - Document/CharacterExperience.md
  - eacd6d279731:Document/经验明细与统一计算入口-20260928.md
  - Document/A21经验加成字段映射-20260928.md
  - eacd6d279731:Document/普通地下城70风格经验与分类结算-20260928.md
  - Document/成长契约与精灵秘药经验.md
  - Document/experience-premium-closeout-20260928.md
  - Document/level-up-ticket-20261007.md
updated: 2026-12-13
---

# 经验结算、加成槽位与升级券

本专题说明角色经验与等级的权威模型、86 级封顶与胶囊/荣誉溢出规则、统一经验计算与 70 风格分类结算、成长契约与精灵秘药加成、`NOTI-0x0025` / `NOTI-0x0023` 加成槽位的 A21 映射，以及升级券（`CMD-0x01A2`）的事务结算规范。

## 触发入口与前置条件

- **触发方式**：
  - 副本击杀（`MonsterDeath`）、普通/特殊副本通关（`DungeonClear`）、任务完成奖励（`QuestCompletion`）、死亡/绝望/领主塔奖励与旧副本 outbox 恢复：均经 `ICharacterExperienceAwardDomainService.AwardAsync` 定价后调用 `ICharacter.AddExpAsync`。
  - 升级券使用：`CMD-0x01A2`（PVF `[action type] [level up ticket]` 消耗品），经 `SetExpAsync` 直接推进到目标等级经验起点。
  - 新手教程升级：`CMD-0x01E4`，在当前事务内复核最新等级，避免把已升级角色回退到 2 级。
  - GM / 运维调级：`ICharacter.SetLevelAsync` / `SetExpAsync`。
- **前置校验**：
  - 经验写入必须纳入调用方 SQLite 事务；目标角色不存在、会话失效或 `NotificationTotal` 超出 `u32` 可表达范围时，在任何写入前拒绝整次奖励。
  - 升级券额外校验：物品真实存在且具备 `[level up ticket]` 声明、角色未达服务端满级（86）、当前等级落入券 `[minimum level, maximum level]`、非极限模式禁止冲突、未过期且未在冷却内。

---

## 核心规则与状态流转

### 1. 权威真源、86 级上限与通知累计值分离

- **唯一真源**：成长以累计经验为准，持久值在 `characters.exp`。开启[分级持久化](../../architecture/runtime-and-clock.md#可选的分级持久化)时以仓储合并后的最新累计值为准，`ProgressAsync` 每次由累计经验按 `IExperienceRuleService.CharacterScale()` 推导等级。
- **86 级封顶**：`CharacterExperienceScale.ServerTopLevel = 86`，可玩累计经验上限取 PVF `character/ExpTable.tbl` 第 85 个值（索引 84，当前开发 PVF 为 **`1,046,561,640`**），即使 PVF 包含更高门槛也不突破。
- **数据库兼容投影**：`characters.level` 仅作 SQL 查询兼容投影，由启动阶段安装的 SQLite 约束与触发器随 `exp` 自动维护；直接改写 `level` 不改变真实等级，越界 `exp` 写入会被 SQLite 约束拒绝。
- 同级经验落库时比较原等级与原经验并写入 `exp`。允许延迟写的击杀使用批次首次读取的旧值做比较。跨级时同步等级、历史最高等级并登记等级事件，满级溢出沿用账号胶囊和荣誉结算。启动时将 PVF 阈值固化为 SQLite 触发器中的 JSON 数组，直接 SQL 写入同样受等级投影约束。
- **Setter 行为**：`SetLevelAsync(level)` 内部调用 `SetExpAsync` 设为该等级起点经验；`SetExpAsync` 将输入夹在 `[0, 上限]` 并协调免费技能，**均不产生胶囊或荣誉溢出**。
- **`ExperienceAward` 四个关键量**：

| 字段 | 语义与使用边界 |
|---|---|
| `Breakdown` / `Gained` | 本次完整奖励与分类加成明细（不因满级截断，不抹去加成来源） |
| `Total` | 封顶后的持久累计经验（用于会话与数据库状态） |
| `NotificationTotal` | 归一后的奖励前经验 + 本次奖励，**仅用于 `NOTI-0x0025`**，不可持久化 |
| `Overflow` | 超过人物 86 级上限的部分，同事务转交账号成长胶囊与账号荣誉 |

- **满级连续奖励示例**：满级上限 `1,046,561,640` 时，连续获得 `14` 和 `57` 经验，持久存储始终为 `1,046,561,640`，胶囊分别接收 `14` 和 `57`，`NOTI-0x0025` 依次发送 `1,046,561,654` 和 `1,046,561,697`；无新奖励的死亡报告仅投影上限，不重复携带上次增量。

### 2. 账号成长胶囊与账号荣誉

- **成长胶囊**：人物达到 86 级后的溢出经验在同一次角色更新事务内交给 `ExperienceCapsuleDomainService`，按 PVF 比例与容量上限累加。
- **账号荣誉（`accounts.honor_exp`）**：满级溢出经验同步累加至同账号共享的 `accounts.honor_exp`（64 位存储）。
  - 由 PVF `etc/honorlevel.etc` 依次扣除已达等级门槛得到当前等级、品级与 32 位本级进度。
  - 当前开发 PVF 覆盖 Lv.1–59，品级变更点为 Lv.10 / 20 / 30 / 40 / 50；Lv.59 本级上限 `589,999,999`，累计上限 `17,699,999,999`（例如累计 `450,000,001` → Lv.10、品级 2、本级经验 1）。
  - 经 `NOTI-0x0289`、`NOTI-0x0002` 与 `NOTI-0x0025` 同步。

### 3. 统一计算入口与 70 风格分类结算

- **不可变明细（`ExperienceBreakdown`）**：固定字段为 `Base`、`Channel`、`GrowthContract`、`SpiritPotion`、`FatigueBurning`、`Party`、`ClearRank`、`FatigueBuff`、`InternetCafe`、`RapidGrowthBuff`、`SeriaWelcome`、`Guild`、`Other`；`Total` 由字段求和，不另存易失配的总数字段，溢出 `u32` 直接抛异常。
- **统一计算链路**：击杀（`KillExperienceContext`）、通关（`ClearExperienceContext`）、任务（`QuestExperienceContext`）统一经 `IExperienceCalculationDomainService.CalculateAsync` 组合 `ExperienceValuationDomainService`（基础估值）与 `ExperienceBonusDomainService`（按需加成），逐来源向下取整后相加。
- **普通地下城 70 风格通关与分类统计**：
  - 队伍通关基数基于怪物基础经验曲线、本局真实击杀数（`DungeonRunState.Kills`，以 `RoomActorId` 去重，Boss 自动清场不计 `RecordKill`）、配置除数（默认 2）、PVF 人数/难度倍率、地下城权重与通关总倍率向下取整，再按角色等级差与当前人数折算，最后独立计算评价奖励（`ClearRank`）。
  - 每角色已提交的击杀**基础经验**按 `Ordinary` / `Champion` / `SuperChampion` / `Boss` 分类累计（绑定击杀提交令牌防重，加成不混入分类）；通关结算时经 `NOTI-0x0023` `offset 143 / 147 / 151` 投影 Champion / SuperChampion / Boss 累计值，**不再重复入账**。

### 4. 成长契约与远古精灵秘药

- **成长契约（`type 84`）**： `ExperienceRuleService.PremiumBenefits` 调用[成长契约插件](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/Growth/GrowthContract.cs)，检查账号期限和经验场景。实际加成取自 PVF `etc/premiumlist_new.etc` 的 `[bonus exp]`，历史样本 20 表示额外 +20%。作用于**击杀与通关基础经验**，不对评级奖励复乘，不作用于任务奖励；旧 `Experience:PremiumRates` 对 type 84 不再生效以防双算。
- **远古精灵秘药**：由物品使用规则读取 `[exp bonus rate]`（如 `7377` 为 `+1.0`）与 `[stat change duration]`（如 `7,200,000 ms`），扣药提交后写入 `IOnlineCharacterRuntimeDomainService` 当前会话记录。
  - **覆盖不累加**，查询到期自动归零，无定时器、不持久化；断线/换角/换频道随会话记录清除，旧会话迟到写入无效。
  - 仅作用于**通关基础经验**（依据 70 参考与当前用户接受范围），不对评级或任务生效。
  - 例：通关基础 `100`、评级 `20`、成长契约 `0.2`、秘药 `1.0` → `100 + 20 + 20 + 100 = 240`。

### 5. `NOTI-0x0025` 与 `NOTI-0x0023` 加成槽位映射

- **核心原则**：`ExperienceBreakdown` 是业务事实，协议槽位是客户端 UI 展示位置，两者严格解耦。**宁可走 `Unlisted` 归入基础增量，也不写入会使客户端明细算不平的槽。**
- **即时经验 `NOTI-0x0025`（14 个 `u32` 加成槽，2026-08-28 两轮实机探针 `ClientVerified`）**：
  - 客户端由累计经验差算出本次增量，再减去被减集合反算「基础」。

| 偏移 | 客户端实测名称 | 画 | 减 | 状态与业务映射 |
|---|---|---|---|---|
| `+0x05` | 队伍奖励 | ✓ | ✓ | 可用 → `Party` |
| `+0x15` | 疲劳值 Buff | ✓ | ✓ | 可用 → `FatigueBuff` |
| `+0x1A` | 赛丽亚的祝福奖励 | ✓ | ✓ | 可用 → `Channel`（本仓展示策略） |
| `+0x1E` | 成长之契约奖励 | ✓ | ✓ | 可用 → `GrowthContract` |
| `+0x26` | 疲劳值燃烧奖励 | ✓ | ✓ | 可用 → `FatigueBurning` |
| `+0x2A` | 网吧奖励 | ✓ | ✓ | 可用 → `InternetCafe` |
| `+0x43` | 极速成长 Buff 奖励 | ✓ | ✓ | 可用 → `RapidGrowthBuff` |
| `+0x4B` | 赛丽亚的欢迎 | ✓ | ✓ | 可用 → `SeriaWelcome`（上游误标 channel） |
| `+0x4F` | 公会奖励 | ✓ | ✓ | 可用 → `Guild` |
| `+0x2F` | Buff 奖励 | ✓ | ✗ | **不可用**（画而不减，导致明细多算） |
| `+0x33` | —— | ✗ | ✓ | **不可用**（减而不画，导致基础凭空少扣） |
| `+0x22` / `+0x37` / `+0x47` | —— | ✗ | ✗ | 弹字惰性（`+0x37` 有其他全局状态消费者） |

- **通关结算 `NOTI-0x0023`（23 个固定槽 `offset = 17 + 4i`，`ClientStatic`）**：
  - 客户端内部将槽位分配到新增合计数组 `S`、明细数组 `J` 与历史/统计数组 `K`（三组不得叠加发奖）。
  - 已闭合的关键映射：
    - `i1`（+21）：远古精灵的秘药（计入本次新增合计 + `J[7]`）
    - `i2`（+25）：黑钻（`S[5]`）；`i3`（+29）：QQ 网吧（`S[9]`）；`i5`（+37）：宠物奖励（`S[4]`）；`i7`（+45）：冒险团奖励（`S[8]`）；`i0`（+17）：越战越勇（`S[6]`）
    - `i9`（+53）：本次通关成长之契约（计入新增合计 `S[11]` + `J[8]`）
    - `i10`（+57）：本次通关疲劳值燃烧（计入新增合计 `S[12]` + `J[10]`）
    - `i16`（+81）：历史击杀疲劳值燃烧摘要（`K[2]`，不入新增合计、不重复入账）
    - `i18`（+89）：历史击杀成长之契约摘要（`K[6]`，不入新增合计、不重复入账）
    - `i12`/`i13`/`i14`/`i17`/`i19`/`i20`/`i21` 分别对应公会/组队/幸运角色/疲劳值 Buff/周末/装备/公会统计；`i8 + i15` 合并显示“归来的勇士”；`i4`/`i6`/`i11`/`i22` 业务名未定。

### 6. 升级券（`CMD-0x01A2`）

- **PVF 驱动**：不硬编码物品 ID（如 `10006124`），由规则服务读取 `[action type] [level up ticket]`、等级上下限、`[levelup range]`、冷却与极限模式限制。
- **等级与经验推进**：目标等级 = `min(当前等级 + levelup_range, 86)`，通过 `SetExpAsync` 设置到目标等级经验起点；**不走普通经验奖励，不产生胶囊溢出**。
- **旧主线故事清理**：同事务清理满足全部条件的未完成有效 Epic 主线——`epic_N_*.qst` 的独立 `StoryStageLevel`（`N`）严格小于目标等级、最低等级满足、符合当前职业/转职，且排除隐藏/活动/未识别阶段与已完成任务。使用独立 `StoryStageLevel` 可避免同区域共享 `minimum 17` 时在 18 级误清 19 级阶段。清理不发任务金币/物品/额外 SP·TP，不触发转职、觉醒或深渊资格。
- **静默成功回执**：成功提交后先回 **`00 00` 静默 ACK**（若走 12B 非零分支，60 级以上会误弹旧“免费转移角色”活动窗口），再依次发送绝对背包槽更新、经验/点数、任务与技能投影。

---

## 数据模型与持久化

- `characters.exp`（权威 `INTEGER`）与 `characters.level`（派生投影，触发器跟随更新）；启动时由 `CharacterExperienceInitialization` 归一历史越界值并安装 CHECK/触发器约束。
- `accounts.growth_capsule_exp` 与 `accounts.honor_exp`：与角色经验更新共享同一 SQLite 事务参与者，原子提交或回滚。
- 精灵秘药状态仅存于 `IOnlineCharacterRuntimeDomainService` 内存会话记录，不落库。

---

## 协议交互说明

> 字段偏移与实机样本以 `protocol/` 为准，本节仅列出业务语义。

- **即时经验推送**：[NOTI-0x0025.md](../../../protocol/game/server-to-client/NOTI-0x0025.md)（携带 `NotificationTotal`、9 个已验证加成槽与荣誉进度）。
- **通关结算推送**：[NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md)（携带通关基数、评级奖励、`i1`/`i9`/`i10`/`i16`/`i18` 等加成槽及 `offset 143/147/151` 怪物分类基础经验）。
- **账号荣誉通知**：[NOTI-0x0289.md](../../../protocol/game/server-to-client/NOTI-0x0289.md)（登录、返回选人及进度同步）。
- **升级券**：[0x01A2.md](../../../protocol/game/client-to-server/0x01A2.md)（成功回执 `00 00` 后紧跟库存与状态 NOTI；失败回拒绝且不扣券）。
- **教程升级**：[0x01E4.md](../../../protocol/game/client-to-server/0x01E4.md)（校验当前等级后发放教程目标等级）。

---

## 错误处理、幂等与并发约束

- **事务与回滚**：击杀、通关、任务与升级券的经验/扣券/任务清理/胶囊/荣誉全部绑定同一 SQLite 事务；任一步写入失败整体回滚，不发送成功通知。
- **防重边界**：`ICharacter.AddExpAsync` 本身不吞掉两次独立同额奖励；幂等由上游用例边界保证（怪物 `RoomActorId`、任务完成记录、塔收据、操作 UUID 与 outbox 一次性归一）。
- **溢出保护**：`ExperienceBreakdown.Total` 或 `NotificationTotal` 超出 `u32` 时在写入前抛出/拒绝，禁止静默截断。

---

## 代码与测试映射

- **实现路径**：
  - 角色经验入口：`Server/src/Dfo.Server.Application/Characters/PlayingCharacter.Experience.cs`、`CharacterExperienceAwardDomainService.cs`、`CharacterExperienceInitialization.cs`、`ExperienceCapsuleDomainService.cs`
  - 统一估值与加成：`Server/src/Dfo.Server.Application/World/ExperienceCalculationDomainService.cs`、`ExperienceValuationDomainService.cs`、`ExperienceBonusDomainService.cs`、`ExperienceRuleService.cs`、`MonsterExperienceRules.cs`、`DungeonClearExperienceRules.cs`
  - 账号荣誉：`Server/src/Dfo.Server.Application/Accounts/AccountHonorDomainService.cs`
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/LevelUpTicket/`、`TutorialLevelUp/`、`GrowthCapsule/`、`HonorLevel/`、`MonsterDeath/`、`DungeonClear/`
- **测试覆盖**：覆盖 86 级上限与 PVF 越界拦截、满级连续奖励与跨满级溢出、胶囊饱和与荣誉换算、70 风格通关分类统计幂等、成长契约与精灵秘药覆盖/到期/离会话失效、升级券扣券/故事阶段保护/静默 ACK 与事务回滚。

---

## 证据与参考

- 实机探针与槽位映射：`Docs/ExperienceNoticeSlots.md`、`Document/A21经验加成字段映射-20260928.md`
- 经验真源与统一入口：`Document/CharacterExperience.md`、`eacd6d279731:Document/经验明细与统一计算入口-20260928.md`
- 分类结算、契约与秘药：`eacd6d279731:Document/普通地下城70风格经验与分类结算-20260928.md`、`Document/成长契约与精灵秘药经验.md`、`Document/experience-premium-closeout-20260928.md`
- 升级券：`Document/level-up-ticket-20261007.md`、[0x01A2.md](../../../protocol/game/client-to-server/0x01A2.md)
