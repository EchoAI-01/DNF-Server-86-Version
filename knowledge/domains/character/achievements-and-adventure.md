---
id: domain.character.achievements-and-adventure
title: 成就、称号簿与角色外围成长专题
layer: domain
domain: character
status: active
protocols:
  - 0x0087
  - 0x0127
  - 0x019C
  - 0x019D
  - 0x01A1
  - 0x01A8
  - 0x01BA
  - 0x01E5
  - 0x01E8
  - 0x01FE
  - 0x0239
  - 0x032A
  - NOTI-0x0166
  - NOTI-0x0167
  - NOTI-0x0168
  - NOTI-0x019F
  - NOTI-0x01A0
  - NOTI-0x02BF
  - NOTI-0x02E7
code_roots:
  - Server/src/Dfo.Server.Application/Achievements
  - Server/src/Dfo.Server.Application/Characters/AdventureGroupServices.cs
  - Server/src/Dfo.Server.Application/Characters/AccountStrikerDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/AccountStrikerRuleService.cs
  - Server/src/Dfo.Server.Application/Characters/CharacterRenameDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/CharacterRenameRuleService.cs
  - Server/src/Dfo.Server.Application/World/NpcFavorDomainService.cs
  - Server/src/Dfo.Server.Application/World/NpcFavorRuleService.cs
  - Server/src/Dfo.Server.Application/Quests/StoryBookDomainService.cs
  - Server/src/Dfo.Server.Application/Quests/StoryBookRuleService.cs
  - Server/src/Dfo.Server.Persistence/Achievements
  - Server/src/Dfo.Server.Persistence/Characters/SqliteCharacterNpcFavorTable.cs
  - Server/src/Dfo.Server.Persistence/Characters/SqliteCharacterRenameDomainStore.cs
  - Server/src/Dfo.Server.Protocol/Game/Achievements
  - Server/src/Dfo.Server.Protocol/Game/TitleBook
  - Server/src/Dfo.Server.Protocol/Game/AdventureGroup
  - Server/src/Dfo.Server.Protocol/Game/AccountStriker
  - Server/src/Dfo.Server.Protocol/Game/NpcFavor
  - Server/src/Dfo.Server.Protocol/Game/StoryBook
  - Server/src/Dfo.Server.Protocol/Game/CharacterRename
  - Server/src/Dfo.Server.Protocol/Game/CharacterSlotChange
evidence:
  - eacd6d279731:Document/achievement-state-unlock.md
  - Document/AchievementTitleBookFlow-20261009.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/冒险团实现提案-20261112.md
updated: 2026-12-18
---

# 成就、称号簿与角色外围成长专题

本专题覆盖角色主干（创删角、经验、技能）之外的一组已落地成长与账号辅助系统：**成就状态解锁与称号簿联动**、**阿拉德冒险团**、**账号支援兵（`AccountStriker`）**、**NPC 好感度与染色（`NpcFavor`）**、**故事书（`StoryBook`）**、**角色改名（`CharacterRename`）** 与 **角色列表槽位调整（`CharacterSlotChange`）**。

---

## 一、成就状态解锁与称号簿联动

### 1. 领域分工与事件流

- **事实驱动，查询只读**：业务事实提交后进入 `IEventService`，`AchievementDomainService` 订阅 `MonsterDefeated`、`DungeonCompleted`、`QuestCompleted`、`ItemUsed`、`MaterialConsumed`、`CharacterLevelChanged`、`InventoryContentsChanged`、`AntonRaidAchievementClear` 等事件，持久化进度并发布 `AchievementProgressChanged` / `AchievementCompleted`。其中 `MonsterDefeated` 与 `InventoryContentsChanged` 是提交后跟进（不落库、失败丢弃不重试，无需消费去重记录），其余经可靠出件箱并以 `achievement_consumed_facts` 去重；见 [运行时规范 §3](../../architecture/runtime-and-clock.md)。
- **计数事实只推进点名的规则**：
  - 击杀、通关、使用物品、团本阶段这类计数事实，经规则目录索引（`IAchievementRuleService.ContributorsOf`，击杀按怪物 ID 分桶）只取可能计数的规则。没有规则匹配时不读取任何角色数据，也不写消费去重记录（重投同样不改变任何东西）。
  - 当前 PVF 目录没有一条"狩猎怪物"规则，所以击杀对成就是零读取。
  - 登录、等级变化、任务完成和成就上报核对时执行目录行准备（`PrepareAsync`）和依赖规则结算。计数事实只有在完成一条规则时才追加依赖结算，因为别的规则可能点名了它。
  - 命中的规则缺行时，按登录准备的口径补行；若该规则已由称号激活，则不补行。
- **任务与被动成就分流**：PVF `grade=achievement` 必须走任务受理、推进与正式提交；`grade=title` 才走被动累积与状态补解锁。普通成就与称号簿查询（含查看他人 `CMD 0x01A8`）保持严格只读，不触发补结算或发奖。
- **状态补解锁（`UnlockSatisfiedAchievementsAsync`）**：
  - 仅在登录准备阶段（`PrepareAsync`）、等级变化、任务完成与持久化容器变动（`InventoryContentsChanged`）触发；先读取已完成记录与称号永久解锁槽位，跳过已激活与含未知 P2/P3 条件的规则，无候选时不读取角色快照。
  - 当前 PVF 称号簿共可自动判定 **79 条**（等级 3、转职 1、觉醒 1、任务/成就依赖 63、持有物品/装扮/已孵化宠物 7、穿戴装备 4），依赖链迭代至不动点。
  - 主背包、共享材料变动只检查点名了某个变化物品的持有规则。理由是持有规则只看它点名物品的数量，等级门槛在升级时会重查。带前置条件的持有规则每次变化都查，因为前置可能已在其他时机达成。变化物品未知时检查全部持有规则。当前 PVF 的持有、穿戴规则都没有前置条件。
  - 持有检查不消费物品，普通物品统计主背包与账号共享材料（不计仓库），共享材料变动触发该账号全部未删除角色检查；装扮统计穿戴与未穿戴，宠物排除蛋/装备/消耗品；穿戴检查按部位、品级与等级并排除勇者装备。不补造历史过程次数或在线时长。
- **客户端判定的条件通关**（[CMD 0x01A1](../../../protocol/game/client-to-server/0x01A1.md#条件通关称号6)）。仅 6548、6557 且 PVF 为四参数 `condition under clear` 子类型 13 时，采用 A21 对地图、难度和消耗品的判定。服务端保留角色资格检查，不另存单局用药记录，`DungeonCompleted` 只处理子类型 6。
  - 新鲜帧 `(1,0,0)` 每次扣减 P1 一次。初始值取 `[check count]`，缺省为 1。剩余量归零后沿用 `AchievementCompleted` 和永久解锁流程。已完成、存在 P2/P3、过期帧、其他增量或其他称号只核对已有进度。

### 2. 称号簿原件、装备镜像与 TBM1 边界

- **幂等解锁**：`TitleBookDomainService` 独立订阅 `AchievementCompleted` 并在登录准备时补发漏发称号；永久解锁记录在 `title_book_unlocked` 保留，即使称号原件被取出也不重复发奖。
- **原件与镜像分离**：
  - 称号簿 5 个分类容器保留原件；通过 `CMD 0x019D` 佩戴时复制为装备栏槽位 `13` 的镜像，并以 `MirrorSourceUid` 精确关联分类与书槽（支持同 `itemId` 多原件区分），佩戴中的书原件禁止取出。
  - `CMD 0x019C` 卸下删除匹配镜像而不动原件；`0x019C` / `0x019D` 面向 `Main` 真实槽时执行实物存入/取出，改变所有权。
  - `CMD 0x0239` 设置 `AppearanceItemId`（须已持有于称号簿或主背包），仅改变显示外观、不改变实际穿戴属性。
- **投影顺序与 TBM1 兼容**：
  - 提交后严格按 `CMD ACK → NOTI 0x0002 (subtype 1 装备 / subtype 0 外观) → 必要时 Main 完整快照 → 静默 NOTI 0x0166` 投递；仅首次解锁才发 `NOTI 0x0168`，进度变动发 `NOTI 0x0167`。
  - **TBM1 v1 扩展**：仅自身 `InfoType=0`、`owner=0` 的 `NOTI 0x0166` 尾部追加 24B（`magic=0x314D4254`、`version=1`、`sourceCategory`、`sourceIndex`、`sourceItemId`、`length=24`），配合客户端补丁 `0200_TitleBookMirror` 实现镜像语义及主背包真实称号一键替换镜像（`space=TBM1 magic`）。

---

## 二、阿拉德冒险团（`AdventureGroup`）

- **无状态派生真源**：`AdventureGroupDomainService` 不持久化冒险团等级与点数，每次按账号未删除角色的权威经验推导等级（`ICharacter.ProgressAsync`，不采信 `characters.level` 兼容列），交由 `AdventureGroupRuleService` 按 PVF `etc/linksystem/charactermanage.etc` 计算。
- **点数与等级规则**：
  - 单角色点数累加所有 `≤ L` 的 `[point bonus]` 分段贡献（Lv40 起计，Lv86 贡献 `10,785`）；账号总点数封顶于第 `MaxLevel`（A21 为 10）级阈值（`175,350`）。
  - 线上触点覆盖：`NOTI 0x0002` subtype 1（`USERINFO1` 尾部）与 subtype 3（查看他人）、`CMD 0x01BA`（佣兵/冒险团信息应答及入场推送）。四维加成由客户端按等级自行计算，服务端不在基础属性块重复叠加。
- **通关经验加成**：`ClearExperienceRateAsync` 在冒险团等级 `> 0` 且当前角色等级**严格小于**账号最高角色等级（同级也算最高，不享加成）时返回 PVF `[exp bonus]` 比率（A21 恒为 10%），接入通关经验管线并投影至 `NOTI 0x0023` 槽 7。
- **实时升级通知（`NOTI 0x01A0`）**：`AdventureGroupLevelChangedSubscriber` 以 live-only 方式订阅 `CharacterLevelChanged`，比较角色升级前后的冒险团等级差；由于 A21 客户端收到每帧空体 `NOTI 0x01A0` 执行等级 `+1`，跨 `N` 级时连续下发 `N` 帧空体通知，离线漏收由下次入场的绝对值覆盖纠正。

---

## 三、账号支援兵、NPC 好感度、故事书、改名与槽位调整

### 1. 账号支援兵（`AccountStriker`）

- **技能查询（`CMD 0x01E5`）**：`AccountStrikerDomainService.ReadAsync` 按完整账号花名册下标（`RosterPosition`，不可选自身）读取目标角色当前活跃技能页并返回 `AccountStrikerSkillInfoResponse`。
- **选择与清除（`CMD 0x01E8`）**：
  - 受 `ActivityAdmission.AccountStrikerSelection` 占用校验保护。
  - 传入自身下标且 `skillId == 0` 清除支援兵绑定；否则由 `AccountStrikerRuleService.Resolve` 校验目标角色资格与已学技能（`Level > 0`），持久化到 `ICharacterMercenarySupportTable`（`slot = 0`）并同事务验证可编码性后下发 `NOTI 0x019F`（`SupportCharacterStateMessage`）。
  - 选角入场时由 `CompleteEntryAsync` 按当前花名册重建支援兵投影。

### 2. NPC 好感度与染色（`NpcFavor`）

- **统一操作入口（`CMD 0x032A`）**：
  - **赠礼（`op = 0`）**：仅接受共享材料栏 6 种晶体（`Space 0x24`，原生槽位 `354..359`），校验角色在同区域、物品未锁未过期、未达每日赠礼上限（按 `IDailyResetRuleService` 日界重置，超限返回错误码 `0x66`）且未达好感上限；单事务扣材料并随机增加好感度，回包 `CMD 0x032A` + 背包变更通知。
  - **NPC 染色（`op = 1`）**：校验角色所在区域、等级、好感度门槛及部件颜色表（`NpcFavorRuleService.CanDyeAsync`），保存至 `SqliteCharacterNpcFavorTable` 并返回 `CMD 0x032A`。
- **入场同步（`NOTI 0x02E7`）**：`NpcFavorEntryParticipant` 在城镇就绪后（`BatchAfterTownReady`）下发当前角色非空好感度与染色快照（客户端单帧全量覆盖，上限 255 条）。

### 3. 故事书（`StoryBook`）

- **账号级章节聚合**：`StoryBookDomainService.ReadAsync` 遍历账号全部角色的已接/已清任务日志，聚合所有 PVF 标记为 `IsStoryBookChapter` 的章节状态（含完成标记、职业与角色名），通过 `NOTI 0x02BF`（`StoryBookInfoMessage`，每条 48B，UTF-8 安全截断至 31B）同步给客户端。
- **两步开启流程**：仅允许在城镇内开启且账号尚未开启该章节；第一步 `PrepareAsync` + `Arm` 在 `ConditionalWeakTable<SelectedSessionIdentity, StoryBookOpening>` 中挂起待确认开启（不扣物品、会话结束自动失效）；第二步 `AcceptAsync` 校验源物品 `ItemUid` 未移动后，在同一事务内接取对应任务并消耗故事书道具。

### 4. 角色改名（`CharacterRename`）与列表槽位调整（`CharacterSlotChange`）

- **角色改名两阶段**：
  - **激活普通改名卡（`CMD 0x01FE`）**：角色需在城镇内且无进行中婚姻阻断；校验普通改名卡道具与冷却后，写入待改名标记（`SqliteCharacterRenameDomainStore`）并消耗道具，随后触发返回选人流程（由 `GameReturnToSelectionCommandHandler` 承接）。
  - **选人界面执行改名（`CMD 0x0087`）**：账号须无选中在线角色，校验旧名匹配、新名长度/字符合法性、无重名与保留期冲突（`IsNameReservedAsync`）以及改名资格来源（已激活改名卡或持有商城改名卡），完成后落库新名。错误码映射：重名 `0x18`、长度非法 `0x01`、非法字符 `0x9F`、不在城镇激活 `0x13`。
- **角色列表槽位调整（`CMD 0x0127`）**：仅允许已认证且无选中角色会话的账号在选人界面调用，请求体为 8B（两个 `u32` 下标），经 `ICharacterRosterDomainService.SwapRosterPositionsAsync` 在写事务内交换两槽位顺序，返回标准 `GameCmdEnvelope`（失败码 `0x13`）。

---

## 关联协议表

| 协议号 | 方向 | 所属子系统 | 业务用途 | 协议页 |
| --- | --- | --- | --- | --- |
| `0x019C` / `0x019D` | C2S | 称号簿 | 取消佩戴/取出称号、佩戴/存入称号（含 TBM1 替换扩展） | [0x019C](../../../protocol/game/client-to-server/0x019C.md) · [0x019D](../../../protocol/game/client-to-server/0x019D.md) |
| `0x01A1` / `0x01A8` / `0x0239` | C2S | 成就 / 称号簿 | 成就上报与进度核对、查询他人称号簿（只读）、设置称号显示外观 | [0x01A1](../../../protocol/game/client-to-server/0x01A1.md) · [0x01A8](../../../protocol/game/client-to-server/0x01A8.md) · [0x0239](../../../protocol/game/client-to-server/0x0239.md) |
| `NOTI 0x0166` / `0x0167` / `0x0168` | S2C | 成就 / 称号簿 | 称号簿投影（自身带 TBM1 24B 尾）、被动成就进度、称号首次解锁提示 | [NOTI-0x0166](../../../protocol/game/server-to-client/NOTI-0x0166.md) · [NOTI-0x0167](../../../protocol/game/server-to-client/NOTI-0x0167.md) · [NOTI-0x0168](../../../protocol/game/server-to-client/NOTI-0x0168.md) |
| `0x01BA` / `NOTI 0x01A0` | C2S / S2C | 冒险团 | 冒险团/佣兵信息查询应答、冒险团升级空体通知（每帧 `+1` 级） | [0x01BA](../../../protocol/game/client-to-server/0x01BA.md) · [NOTI-0x01A0](../../../protocol/game/server-to-client/NOTI-0x01A0.md) |
| `0x01E5` / `0x01E8` / `NOTI 0x019F` | C2S / S2C | 账号支援兵 | 查询支援兵技能页、绑定/清除支援兵、同步支援兵状态 | [0x01E5](../../../protocol/game/client-to-server/0x01E5.md) · [0x01E8](../../../protocol/game/client-to-server/0x01E8.md) · [NOTI-0x019F](../../../protocol/game/server-to-client/NOTI-0x019F.md) |
| `0x032A` / `NOTI 0x02E7` | C2S / S2C | NPC 好感度 | 晶体赠礼与 NPC 染色操作、入场好感度与染色全量快照 | [0x032A](../../../protocol/game/client-to-server/0x032A.md) · [NOTI-0x02E7](../../../protocol/game/server-to-client/NOTI-0x02E7.md) |
| `NOTI 0x02BF` | S2C | 故事书 | 账号级故事书章节完成与进行中状态同步 | [NOTI-0x02BF](../../../protocol/game/server-to-client/NOTI-0x02BF.md) |
| `0x01FE` / `0x0087` | C2S | 角色改名 | 城镇内激活改名卡（随后退回选人）、选人界面提交改名 | [0x01FE](../../../protocol/game/client-to-server/0x01FE.md) · [0x0087](../../../protocol/game/client-to-server/0x0087.md) |
| `0x0127` | C2S | 槽位调整 | 选人界面交换两个角色花名册槽位顺序 | [0x0127](../../../protocol/game/client-to-server/0x0127.md) |

---

## 已知边界与待决事项

1. **成就未自动解锁项**：决斗段位相关 9 条、克隆稀有装扮 1 条因字段映射未最终确认，不参与自动状态补解锁；特殊过程类条件不从当前快照反推。
2. **称号簿 TBM1 依赖客户端补丁**：`0200_TitleBookMirror`（TBM1 v1）已通过主链路实机验收，但未补丁原生客户端不具备镜像语义，且冷启动/长时轮换/重复模板 ID 全边界与缺少 revision/角色 ID 的风险仍保留跟进。
3. **冒险团外延边界**：A21 冒险团无团名/仓库/称号；`AdventurerMaker`（`0x0352`–`0x0356`）属独立小游戏活动而非冒险团；`NOTI 0x01A0` 空体布局沿用 70 参照（A21 处理器位于加壳混淆区）。

---

## 历史证据回链

- 成就状态补解锁（备份历史文档）：`eacd6d279731:Document/achievement-state-unlock.md`
- 成就与称号簿协议流程与 TBM1 边界（备份历史文档）：`Document/AchievementTitleBookFlow-20261009.md`
- 冒险团调研与设计提案（工作区根资料）：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/冒险团实现提案-20261112.md`
