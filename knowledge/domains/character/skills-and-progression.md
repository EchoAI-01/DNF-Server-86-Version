---
id: domain.character.skills-and-progression
title: 技能树、SP/TP 账本、洗点与转职觉醒
layer: domain
domain: character
status: active
protocols:
  - 0x0012
  - 0x001D
  - 0x0022
  - 0x0104
  - 0x01FD
  - NOTI-0x0002
  - NOTI-0x0013
code_roots:
  - Server/src/Dfo.Server.Data/Characters
  - Server/src/Dfo.Server.Abstractions/Characters
  - Server/src/Dfo.Server.Application/Characters
  - Server/src/Dfo.Server.Persistence/Characters
  - Server/src/Dfo.Server.Protocol/Game/LearnSkill
  - Server/src/Dfo.Server.Protocol/Game/CustomizeSkillCommands
  - Server/src/Dfo.Server.Protocol/Game/ResetSkillCommands
  - Server/src/Dfo.Server.Protocol/Game/DarkKnightCombo
  - Server/src/Dfo.Server.Protocol/Game/CareerChange
  - Server/src/Dfo.Server.Protocol/Game/DeleteItem
  - Server/src/Dfo.Server.Protocol/Game/ChangeKnightShieldDeck
  - Server/src/Dfo.Server.Protocol/Game/OneDayLethe
  - Server/src/Dfo.Server.Protocol/Game/QuestCompletion
evidence:
  - eacd6d279731:Document/CharacterSkillRules.md
  - eacd6d279731:Document/技能配置与重置实施.md
  - eacd6d279731:Document/技能材料消费分流-20260926.md
  - eacd6d279731:Document/转职任务验收.md
  - Document/BlackDragonAndSecondAwakening-20261013.md
  - eacd6d279731:Document/CurrentCharacterFacts.md
updated: 2026-12-13
---

# 技能树、SP/TP 账本、洗点与转职觉醒

本专题说明角色技能静态规则、SP/TP 账本算术、多套技能配置与双页切换、遗忘河之水退点洗点、转职/一觉/二觉流转、技能材料消费分流，以及暗黑武士连招等特殊职业扩展规则。

## 触发入口与前置条件

- **触发方式**：
  - 技能加点 / 退点保存：`CMD-0x001D`（`LearnSkill`）。
  - 切换当前技能配置页：`CMD-0x0104`（仅限城镇、当前页一致且目标页已解锁）。
  - 转职 / 一次觉醒 / 二次觉醒：通过任务提交 `CMD-0x0022`（`FINISH_QUEST`）在任务结算事务内触发。
  - 技能材料消费（如无色小晶块/晶体技能消耗）：`CMD-0x0012` 且 `operation = 2`。
  - 暗黑武士 PVE 连招编辑：`CMD-0x01FD`。
  - 达人契约到期 / 升级免费技能同步：由契约到期事件、等级变更或入场校准触发。
- **前置校验**：
  - 职业组合必须由 PVF 明确声明；未声明组合一律拒绝查询与学习。
  - 学习/退点批次提交前统一校验目标等级上限、前置技能等级、免费等级下限与 SP/TP 最终余额。

---

## 核心规则与状态流转

### 1. 技能静态规则与 SP/TP 账本

- **共享只读规则（`ICharacterSkillRuleService`）**：按职业缓存不可变静态技能目录，不查询角色存储也不缓存角色状态。`Get(job, skillId)`、`GetAll(job)`、`GetTotalPoints(job, level)` 直接回答前置、上限、学习资格、累计费用与免费等级。
- **上限解析规则（PVF 声明）**：
  - `[maximum level]` 单值适用全方向，多值按转职索引取值；`0` 保持不可学。
  - 觉醒上限按 `growType * 2 + awakening - 1` 取正值，缺失或非正值回落至转职上限。
  - `[skill fitness growtype]` 仅保留为技能分组元数据，不作为职业白名单或费用折扣。
- **费用与免费等级**：
  - `GetSP(level)` / `GetTP(level)` 返回从 `0` 到目标等级的累计费用，费用表用完后重复末项。
  - 实际投入 = `max(累计已学费用 - 累计免费费用, 0)`。免费等级取初始、转职、觉醒赠送及自动成长中的最高值。
  - `[fixed level skill]` 即使无直接整数也视为自动成长声明，由子块提供间隔与增量，缺失 base 为 `0`（代码推导自参照服 `SkillStaticData.GetFixedLevel`）。
  - TP 总预算自 **50 级起每级 1 点**（沿用参照服 `SkillPointLedger`）。
- **SP/TP 账本（`SkillPointLedgerRules`）**：
  - `SkillPointLedgerAsync` 返回各页完整 `long` 余额（总预算 + 角色共享额外 `bonus_sp`/`bonus_tp` - 当前页投入），不持久化“退款余额”。
  - `ToProtocolMirror()` 仅在协议编码时将余额夹取到 `ushort`；选角、余额查询与新账本共用同一算术实现。
  - `RemainingSkillPointsAsync` 在事务内按角色、等级、职业、转职、额外点数、当前配置及技能版本复用双页协议余额。技能和配置行写入通过触发器更新 `character_skill_revisions`。完整计算成功且写事务提交后才发布，未命中时重算。学习和重置仍使用完整账本。
  - 普通组与决斗组使用同一套预算与扣点规则；找不到费用定义的未知已学技能保留原事实、按零投入兼容处理，并在结果 `MissingSkillIds` / `IsComplete` 标记不完整与记警告。

### 2. 多套技能配置与双页切换

- **N 套领域模型 vs A21 双页边界**：
  - 领域层使用非负整数 `SkillBuildId`（已验证支持 256 套独立学习、账本、重置与持久化），`character_skill_builds` 记录每套配置及解锁状态，`characters.active_skill_build` 记录当前激活配置。
  - 未修改过配置的角色无配置行，读取时按「当前 0、第二套锁定」投影，首次修改时物化配置记录。已退役列 `skill_tree_index` 已由迁移为旧角色物化配置。
  - 各配置独立享有角色完整 SP/TP 预算，互不扣减。
  - A21 客户端 UI 仅支持两套（`0` / `1`），`NOTI-0x0013` 与点数报文仍投影前两套；`CMD-0x0104` 校验会话、归属、城镇、当前页一致且目标已解锁后事务性切换并返回 `01 + 目标页`（失败兼容返回 `00 03`）。
- **重置策略**：
  - `ResetAsync` 重置指定已解锁配置；`ResetAllAsync` 覆盖全部已分配配置（含锁定备用配置，避免后续解锁恢复旧加点）。
  - 重置删除自主学习状态，按当前职业/转职/觉醒/等级重建赠送与固定等级技能，并重排技能行 `slot`，**不修改**额外 SP/TP、等级、经验、任务及角色级通用热键设置。
  - 达人契约到期裁剪遍历所有已存储配置。

### 3. 洗点与遗忘河之水（`CMD-0x001D`）

- **退点路径**：PVF 物品 `3`（遗忘河之水）类型为 `etc`，无独立双击协议；退点在技能面板保存批次 `CMD-0x001D` 中执行。
- **原子结算**：
  - 同一批次允许混合加点与退点，服务端按**最终技能表**校验前置、免费等级下限与 SP/TP 预算。
  - 存在任意实际降级/退点时，校验并消费 **1 瓶**有效物品 `3`（无水直接拒绝，不擅自并入同名水滴或限时无限洗点权益）。
  - 扣水与技能表写入同事务提交，任一步失败整体回滚。
  - 成功 ACK 沿用 `0x001D` 布局（零级条目表达移除），随后下发库存绝对投影保持水数量一致。
  - 首次转职与运维重置调用 `ResetAllAsync`，**不扣遗忘河之水**。

### 4. 转职、一觉与二觉流转（`CMD-0x0022`）

- **首次转职**：
  - 在转职最终任务（如 `7840`）的原任务事务内更新职业 `GrowType`，紧接着调用 `ResetAllAsync` 清理旧自主加点并按新职业重建赠送与固定等级技能；任一步失败连同任务结算一起回滚。
  - 提交后刷新 `NOTI-0x0013`（先技能后任务 ACK）、`CMD-0x0022`、基础属性、公共身份与统一外貌投影（同区可见成员同步，私人房间不广播）。
- **一次觉醒与二次觉醒**：
  - 觉醒阶段严格顺序进阶：`0 → 1`、`1 → 2`，禁止跳级、重复、降级或与转职奖励混写（如剑圣 `PackedGrowType = 17` 经二觉任务 `4730` `[awakening type] 2` 升为剑神 `33`，保留低 4 位转职方向）。
  - 觉醒沿用独立结算路径：材料消耗、任务完成、经验/金币、觉醒阶段与新增免费技能合并于同一事务；**保留**原有技能等级、槽位、扩展数据、已分配方案与解锁状态，不触发转职全重置。
  - `CMD-0x0022` 保持 `chain = 2`、`reserved = 0` 与提交后的两页压缩技能；新阶段与特效/装扮可见性经 `CharacterStateProjectionDomainService` 走统一外貌投影同步（`NOTI-0x0002` subtype 0 `tail + 47` 携带 `VisibilityBits`）。

### 5. 技能材料消费分流（`CMD-0x0012`）

- `CMD-0x0012` 按 `operation` 明确分流，不再用“是否为账号无色晶体”猜测业务意图：
  - `operation = 1`：主动丢弃（`DiscardItemCommand` / `DiscardAccountMaterialCommand`）。
  - `operation = 2`：技能材料消费（`ConsumeSkillMaterialsCommand`），调用独立技能材料领域服务，对材料列表执行完整校验与原子扣减（失败不部分扣账）。
- 携带材料必须为未锁定堆叠物，**装备禁止作为技能材料**；事务提交后由事件核对当前精确会话，发送成功 ACK 与**最终绝对数量**（不把减量重复当增量发给客户端）。

### 6. 特殊职业与扩展状态

- **暗黑武士连招（`CMD-0x01FD`）**：城镇 PVE 连段编辑经 `DarkKnightComboEditDomainService` 写入 `IDarkKnightComboDomainStore`，选角入场从同一持久化行恢复。
- **守护者盾牌栏**：由 `KnightShieldDeckDomainService` 与 `ChangeKnightShieldDeck` 维护；返回选人（`0x0007`）时对守护者先发五槽空盾牌栏。
- **PVP 自由决斗技能**：决斗页在首次选角初始化后由领域服务独立管理，PVE 全重置不影响 PVP 技能投影。

---

## 数据模型与持久化

开启[分级持久化](../../architecture/runtime-and-clock.md#可选的分级持久化)后，普通 PvE 纯加点可以延迟落库。角色入场技能与点数计算均读取最新技能覆盖值。洗点、技能重置、转职、觉醒和决斗场变更继续即时提交。

- `character_skills`：`(character_id, page_index, skill_id)` 为键，保存 `level`、`slot` 与 `extra_values`。
- `character_skill_builds`：保存各 `SkillBuildId` 的存在与解锁状态；`characters.active_skill_build` 保存当前激活配置号。
- `character_dark_knight_combos`：保存暗黑武士连招段定义。
- `characters.(job, grow_type, bonus_sp, bonus_tp)`：职业/觉醒（`PackedGrowType`）与角色共享额外 SP/TP。

---

## 协议交互说明

> 线级字段偏移与样本以 `protocol/` 为准。

- **学技能 / 退点洗点**：[0x001D.md](../../../protocol/game/client-to-server/0x001D.md)（零级条目表示移除，退点消费物品 3 后补发库存绝对投影）。
- **双页切换**：[0x0104.md](../../../protocol/game/client-to-server/0x0104.md)（候选成功 ACK `01 + 目标页`，失败 `00 03`）。
- **转职 / 觉醒任务提交**：[0x0022.md](../../../protocol/game/client-to-server/0x0022.md)（先推 `NOTI-0x0013` 后发任务 ACK，随后刷新 `NOTI-0x0002` 身份与外观）。
- **技能材料消费**：[0x0012.md](../../../protocol/game/client-to-server/0x0012.md)（`operation = 2` 走技能材料原子扣除）。
- **暗黑武士连招**：[0x01FD.md](../../../protocol/game/client-to-server/0x01FD.md)。
- **技能与点数同步**：[NOTI-0x0013.md](../../../protocol/game/server-to-client/NOTI-0x0013.md)、[NOTI-0x0002.md](../../../protocol/game/server-to-client/NOTI-0x0002.md)。

---

## 错误处理、幂等与并发约束

- **全事务原子性**：退点扣遗忘河之水、首次转职 `ResetAllAsync`、一觉/二觉任务结算与技能材料扣减均在单事务内执行，任一步失败整体回滚且不外发成功通知。
- **精确会话与陈旧页拒绝**：切换技能页校验当前页与服务端一致且目标页已解锁，防止陈旧请求误切；技能材料消费事件提交后复核精确会话再投递。
- **未知技能容错**：PVF 缺费用定义的旧技能不阻断账本查询，按零投入保留并记录诊断警告。

---

## 代码与测试映射

- **实现路径**：
  - 规则与账本：`Server/src/Dfo.Server.Application/Characters/CharacterSkillRuleService.cs`、`CharacterSkillGrantRules.cs`、`CharacterSkillPointDomainService.cs`、`CharacterSkillResetRuleService.cs`、`SkillBuildExpansionRule.cs`
  - 学习、重置与配置：`CharacterSkillDomainService.cs`、`CharacterSkillLearningDomainService.cs`、`CharacterSkillRefundService.cs`、`CharacterSkillStateDomainService.cs`、`CharacterSkillPages.cs`、`CharacterSkillFactsReader.cs`
  - 转职与特殊职业：`CareerChangeDomainService.cs`、`CareerChangeRuleService.cs`、`DarkKnightComboBook.cs`、`DarkKnightComboEditDomainService.cs`、`KnightShieldDeckDomainService.cs`
  - 持久化：`Server/src/Dfo.Server.Persistence/Characters/CharacterSkillTables.cs`、`CharacterSkillBuildTable.cs`、`SqliteDarkKnightComboDomainStore.cs`
  - 协议切片：`Server/src/Dfo.Server.Protocol/Game/LearnSkill/`、`CustomizeSkillCommands/`、`ResetSkillCommands/`、`DarkKnightCombo/`、`CareerChange/`、`DeleteItem/`、`ChangeKnightShieldDeck/`、`OneDayLethe/`、`QuestCompletion/`
- **测试覆盖**：覆盖 PVF 技能规则与免费等级、256 套独立配置与持久化、锁定/陈旧切换拒绝、首次转职重置与回滚、一觉/二觉顺序保护与加点保留、遗忘河之水无水拒绝与失败回滚、技能材料 `operation=2` 原子扣除与装备拒绝。

---

## 证据与参考

- 技能规则与账本：`eacd6d279731:Document/CharacterSkillRules.md`、`eacd6d279731:Document/CurrentCharacterFacts.md`
- 配置、重置与遗忘河之水：`eacd6d279731:Document/技能配置与重置实施.md`
- 技能材料消费分流：`eacd6d279731:Document/技能材料消费分流-20260926.md`
- 转职与二觉：`eacd6d279731:Document/转职任务验收.md`、`Document/BlackDragonAndSecondAwakening-20261013.md`
