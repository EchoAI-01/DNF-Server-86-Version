---
id: domain.dungeon.overview
title: 地下城与副本域总览
layer: domain
domain: dungeon
status: active
protocols:
  - 0x000F
  - 0x0010
  - 0x0025
  - 0x0027
  - 0x0028
  - 0x0029
  - 0x002A
  - 0x002B
  - 0x002D
  - 0x0047
  - 0x0048
  - 0x01E4
  - NOTI-0x0005
  - NOTI-0x0017
  - NOTI-0x001A
  - NOTI-0x001B
  - NOTI-0x001C
  - NOTI-0x001D
  - NOTI-0x001E
  - NOTI-0x001F
  - NOTI-0x0020
  - NOTI-0x0021
  - NOTI-0x0023
  - NOTI-0x0024
  - NOTI-0x0025
  - NOTI-0x0026
  - NOTI-0x0027
  - NOTI-0x00FE
  - NOTI-0x019F
code_roots:
  - Server/src/Dfo.Server.Abstractions/World/DungeonRunMode.cs
  - Server/src/Dfo.Server.Abstractions/World/DungeonRunCapabilities.cs
  - Server/src/Dfo.Server.Abstractions/World/IDungeonRunDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDungeonAdmissionDomainService.cs
  - Server/src/Dfo.Server.Abstractions/World/IDungeonStructureRuleService.cs
  - Server/src/Dfo.Server.Application/World/DungeonAdmissionDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonEntryRoutingDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonEntryIntentDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonEntryMaterialsDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonDifficultyRuleService.cs
  - Server/src/Dfo.Server.Application/World/DungeonStructureRuleService.cs
  - Server/src/Dfo.Server.Application/World/DungeonVisitDomainService.cs
  - Server/src/Dfo.Server.Application/World/TransactionalDungeonVisitDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonCellFactory.cs
  - Server/src/Dfo.Server.Application/World/DungeonRunStore.cs
  - Server/src/Dfo.Server.Application/World/DungeonClearDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonClearSettlementDomainService.cs
  - Server/src/Dfo.Server.Application/World/DungeonDeadlineScheduler.cs
  - Server/src/Dfo.Server.Application/World/DungeonParticipationDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/CharacterDungeonDifficultyDomainService.cs
  - Server/src/Dfo.Server.Protocol/Game/DungeonSelection
  - Server/src/Dfo.Server.Protocol/Game/DungeonEntry
  - Server/src/Dfo.Server.Protocol/Game/FinishLoading
  - Server/src/Dfo.Server.Protocol/Game/MonsterDeath
  - Server/src/Dfo.Server.Protocol/Game/DungeonClear
  - Server/src/Dfo.Server.Protocol/Game/EplpRechallenge
  - Server/src/Dfo.Server.Protocol/Game/RoomMechanisms
  - Server/src/Dfo.Server.Persistence/Characters/DungeonEffectOutboxTable.cs
evidence:
  - eacd6d279731:Docs/DungeonEntryNotes.md
  - eacd6d279731:Document/DungeonAdmission.md
  - Document/DungeonDifficultyUnlock.md
  - eacd6d279731:Document/DungeonRunKinds.md
  - Document/DungeonStructureRules.md
  - eacd6d279731:Document/ReactiveDungeonCellRuntime.md
  - Document/普通地下城准入规则取证-101.md
  - eacd6d279731:Document/dungeon-admission-rejections-20261007.md
  - Document/dungeon-room-mechanisms-20261010.md
  - Document/OrdinaryDungeonRechallenge-20261020.md
  - eacd6d279731:Document/普通地下城70风格经验与分类结算-20260928.md
  - eacd6d279731:Document/NextRoundIntegration-20261020.md
  - eacd6d279731:Document/DungeonDiagnostics.md
  - eacd6d279731:Document/DungeonRoomTransitionDiagnosis.md
  - eacd6d279731:Document/下一个地下城按钮待实现-20260922.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/OrdinaryDungeonRechallenge-Deployment-20261020.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/NextRoundDeployment-20261020.md
updated: 2026-12-20
---

# 地下城与副本域总览

地下城域负责管理从打开选图到入场准入、疲劳与门票扣除、迷宫与房间状态推进、房间机关、击杀/清场/通关结算、再次挑战与离场回城的完整副本生命周期。

## 1. 边界与职责

- **负责**：
  - 副本准入与收费编排（等级、主线/前置任务、难度解锁、门票材料、每日次数、队伍人数与禁止练习校验）。
  - 迷宫拓扑与地图选择（`IDungeonStructureRuleService`）、房间 Cell 运行时真源（`DungeonRunStore` / `DungeonCellAggregate`）、房间机关与局内截止时间调度（`DungeonDeadlineScheduler`）。
  - 战斗击杀去重、清房与 Boss 通关判据、70 风格通关经验与分类结算、翻牌调度及再次挑战/离场协调。
  - 疲劳值账本、地下城死亡/全灭倒计时、复活币消费与补给、虚弱状态与自然/金币/契约解除、回城与赛丽亚旅馆落点投影。
  - 特殊模式运行路由与专属引擎（深渊、死亡/迷妄/绝望/SAO/领主之塔、循环地下城、融合异界、安徒恩团本等）。
- **不负责（相邻域边界）**：
  - 队伍的创建、邀请、踢人与 P2P 端点同步归 [组队与 P2P 域](../party-p2p/README.md)；副本仅绑定 `PartyKey`（单人为虚拟队），运行中队伍不增员。
  - 掉落概率池、拾取归属与物品入包底层机制归 [掉落域](../drops/README.md) 与 [背包域](../inventory/README.md)；本域只持有 Cell 级 `PendingLoot` / `GroundItems` 编号与预占提交。
  - 任务接取、进度触发与奖励发放归 [任务域](../quest/README.md)；本域仅在入场冻结任务关联迷宫（`QuestLinked`）并在击杀/清场事务内提交任务目标。
  - 黑钻/成长/魔王契约等限时增值服务的期限与日配额定义归 [契约域](../contracts/README.md)；本域在疲劳上限、通关经验/翻牌与免费解除虚弱处消费其接口。
  - 限时运营活动排期与 GM 启停归 [活动域](../activities/README.md)；本域通过中立查询/投影消费活动状态（如无限疲劳、领主之塔开放 `NOTI 0x033F`）。

---

## 2. 核心概念与架构不变量

### 2.1 两个正交轴：运行引擎 vs 玩法种类

PVF 档案中不存在统一的 `[dungeon type]` 枚举（仅少数特例家族声明该标签，绝大多数副本共享 `[maze info]` 迷宫结构）。服务端以两个正交轴区分副本：

| 轴 | 类型 | 职责 |
|---|---|---|
| **运行引擎** | `DungeonParticipationMode` (`Ordinary` / `IllusionTower` / `BossTower`) | 决定持有该局的运行时：`DungeonRunStore`（普通迷宫引擎），还是迷妄/死亡之塔、领主之塔两套独立塔引擎。Protocol 层通过 `DungeonLocator` 按占用登记分派命令。 |
| **玩法种类** | `DungeonRunKind` + `DungeonRunMode` | 标识普通引擎内这一局的具体玩法及入场冻结计划（`Plain`、`AncientGate`、`HerasTrial`、`Hell`、`DespairTower`、`SaoTower` 等）。局内可变专有状态存入 `DungeonRunModeState` 单一槽位。 |

- **唯一占用真源**：判断角色是否在任何副本中一律查询 `IDungeonParticipationDomainService.Find`（并同步写入活动占位存储供 `ICharacterActivityAdmission` 校验），禁止拼接各引擎查询。
- **能力表（`DungeonRunCapabilities`）**：跨玩法共享行为（`EndsOnBossClear`、`AppliesFailureWeakness`、`DrawsClearCards`、`UnlocksDifficulty`、`AllowsOrdinaryRechallenge`、`Revival`、`PartyWipe`、`QuotaFamily`）统一收口于 `DungeonRunCapabilities.Of(kind)`；新增 `DungeonRunKind` 时编译器（CS8509）与架构测试强制穷举所有 `switch`。
- **首领房清场钩子（`IDungeonBossClearHook`）**：需要在 Boss 击杀同一事务内原子结算的玩法（如 SAO 首通、南部溪谷、暗精灵遗迹、财宝之城）通过此钩子注册，保证与击杀同提交或同回滚。

### 2.2 响应式 Cell 运行时（`DungeonRunStore`）

房间运行态只保留单一真源 `DungeonCellState`：

- **成员与队伍绑定**：每局挂在 `PartyKey` 上，谁在本局由队伍当前成员与不可变入场名单交集决定。个人离开（放弃/断线/退队）必须先退队再 `EndAsync`；最后一人离开或整队回城/全灭/开新局则整局结束。
- **首次创建与原子发布**：`DungeonCellFactory` 在锁外构建完整的未发布 `DungeonCellSeed`（Actor、声明地面物、每个怪物的 `PendingLoot`），仅在满足 `RunId + RoomVersion` 版本门时发布。重访直接返回原 Cell 实例，不重选地图、不复活怪物、不重复扣疲劳。
- **死亡与拾取预占**：Actor 死亡（`DIE_MONSTER`）先预占 claim，在领域事务内完成经验、任务与直发物品持久化后提交 Cell 变更，再将地面类 `PendingLoot` 转入 `Cell.GroundItems`（与声明物共用单调不复用编号空间）。拾取（`GET_ITEM`）绑定 `RunId + RoomVersion + CellRevision`，提交失败释放 claim；领奖 claim 期间禁止切房。
- **窄接口隔离**：`DungeonRunStore` 对外暴露 9 个窄接口（`Query` / `Entry` / `Combat` / `Participant` / `GroundDrop` / `Settlement` / `Card` / `Timer` / `Departure`），调用方按需注入，聚合本身对外部不可见。

### 2.3 迷宫结构与切房规则（`IDungeonStructureRuleService`）

交互选图保留普通准入检查。非练习入场时，若队伍持有进行中的外传会面任务（`[side]`、`[meet npc]`），且当前地下城有匹配状态和难度的 `[quest connection]`，优先选择关联迷宫并冻结 `QuestLinked`。例如时空裂隙 2007 的任务 2510 进入迷宫 2，终点 35802。其他任务、已完成记录、普通重挑和关联续关不会触发这条例外。循环入口单独匹配绑定任务。副本通关条件与会面进度分别判定。此处描述服务端选路规则，A21 验收见[测试步骤](../../../Document/tasks/timebreak-112/user-test.md)。

1. DGN `[greed]` 决定占用格及门连接（`AA` 为空格）；无显式地图绑定的非空格仍必须保留并从 MAP 池解析。
2. 切房要求相邻且双方门位均连通（方向位：右 `1`、上 `2`、左 `4`、下 `8`；向右进房时目标地图必须允许左入口 `4`）。
3. MAP `[greed]` 两 token 分别表示连接模式与允许入口掩码；未绑定普通格按 `[dungeon]` 归属、模式与入口方向查池，并结合稳定排序与显式种子冻结于首访 Cell。
4. 同一 MAP 被多格复用时，Actor 序号基数混入 Cell 坐标以降低跨房号段碰撞。
5. 清房判据：`DungeonCellActorState.BlocksClear` 基于敌对属性 `IsHostile`（涵盖普通怪与敌对 APC，排除友方/中立/未触发深渊模板）。普通房需清空全部阻塞敌人；Boss 房最后一个敌对 Boss（普通 Boss 类型 3 或 APC Boss 类型 8）死亡时自动清理剩余非 Boss 敌人（不发经验与掉落）。Boss 房不可向普通相邻房退出。
6. 迷宫初生载具：`PvfDungeonDefinitionSource` 解析所有迷宫的 `[randomized object creation]`，按 `monster/monster.lst` 中模板的 `[monster object type] = [ridable object]` 识别无 `[object type]` 的中立载具组（支持同组多模板，如 164 树精繁殖地多尼尔 `69000`–`69003`、88 根特北门 AT-5T `61235`、4109 战舰甲板 `110021`）。仅当 `[select]` 等于组内对象总数时冻结进 `MazeDefinition.InitialObjectSpawns`（`Team=200, SpawnMode=0, Regenerate=false`），于该格首次进入时经 `NOTI 0x001D` 对象段下发；`[select]` 小于对象总数的随机抽取载具组（如 3032/3033）暂不下发并记 warning 日志；非载具及 `passive object` 组保持忽略（暗精灵遗迹等由专属内容源处理）。

---

## 3. 准入、难度解锁与主链路

### 3.1 统一准入与收费编排

所有普通引擎入口（普通、循环、主动深渊、镜像、融合异界等）遵循同一编排链：

```text
玩法校验/路由 (IDungeonEntryRoutingDomainService)
  → Admission.PrepareAsync（生成不可变全队凭证数组，任一成员不满足整批拒绝）
  → Admission.ConsumeAsync（复核资源/精确会话 → 合并扣除材料与次数）
  → Visit.EnterGrantedPartyAsync（创建首房与 Run、扣除入场/首房疲劳）
  → 领域事务提交（任一环节异常或拒绝则标记 rollback-only，全量回滚）
```

- **普通地图开放与等级**：逐人校验 PVF `[minimum required level]`（`[story mode]` 剧情图保留任务控制豁免）及 DGN 关联主线任务前提。
- **难度解锁与账号共享**（`CharacterDungeonDifficultyDomainService`）：
  - 权限存表 `account_dungeon_permissions`（账号 + 地下城主键，只读兼容旧角色表取最高值）。
  - PVF 声明的最低难度初始可用；**有效通关即解锁下一档（不要求评分）**，权限提升后推 `NOTI 0x0005`（每项 `u32 dungeonId + u8 state`）。
  - 组队入场按**队长账号权限**检查所选难度；队员通关后按各自账号独立推进。
  - **剧情地下城 `Normal(0)` 覆写**：A21 剧情模式下即使 DGN 声明 `[designate dungeon difficulty] 2`（如 `AntonNormal.wdm` 的 `1006`/`1005`/`1007`/`227`/`233`），客户端仍发 `Normal(0)`；服务端按 `worldmap/*.wdm` `[in progress]` 关联的进行中任务放行 `Normal(0)`（非循环入场），并在 `NOTI 0x001C` 与局内保持 `Normal(0)`，通关不推进普通难度权限。
- **材料与深渊门票合并扣除**：支持「仅持有」与「消耗」语义；普通材料可共用账号 `SharedMaterial`，主动深渊门票仅扣随身背包。同一物品同时作为普通材料与深渊门票时在同一资源池合并分配扣除。
- **标准拒绝码映射（`CMD 0x0010`）**：

| 领域拒绝原因 | A21 错误码 | 客户端表现 |
|---|---|---|
| `DungeonNotFound` / `DifficultyNotUnlocked` | `0x15` | 地下城或难度不符 |
| `MissingRequiredItem` | `0x11` | 普通材料或费用不足 |
| `MissingHellTicket` | `0x1B` | 深渊门票不足 |
| `LevelTooLow` | `0xAC`（主动深渊 `0x6F`） | 等级不足 |
| `MissingPrerequisite` / `HellQuestNotCleared` | `0x07` | 前置条件不满足 |
| `InsufficientFatigue` | `0x16` | 疲劳不足（附阻挡成员槽位） |
| `AlreadyInDungeon` / 会话不可用 | `0x13` | 当前选择状态不可用 |
| `MemberEntryLimitReached` | `0xAD` | 成员次数/权限限制 |
| `DailyEntryLimitReached` | `0xF6` | 每日次数上限 |

### 3.2 进图到通关、再次挑战与离场主链路

1. **进入选图（`CMD 0x000F`）**：记录按连接代次绑定的选图意图（`0` 为交互普通，非零为定向剧情；若刚从普通局点再次挑战退出则保留 `OrdinaryRechallenge` 分区避免误入剧情过滤）。推送 `NOTI 0x0002`（属性）、`0x0003`（`UserState=0x01`）、`0x001A`（UDP 主机槽位）。同批成员离开城镇后，仅向原共享区域的剩余观察者发送[选图离场增量](../../../protocol/game/server-to-client/NOTI-0x0017.md#选图离开共享区域)，保留实际回城位置。取消选图走普通回城投影。（1 级新角色进城会自动发 `0x000F=10000` → `0x0010=10000` 进入教程副本，走同一条通用流程。）
2. **选定入场（`CMD 0x0010`）**：A21 请求 15B（`u32 dungeonId + u8 difficulty + ...`）。路由并完成准入/扣费/建房后，依次推送 `NOTI 0x001B`（37B，含绝望塔下一层）、`NOTI 0x001C`（32B，副本/难度/迷宫/Boss 坐标）、`NOTI 0x001D`（`START_MAP`，含首房 Actor 表与可破坏物掉落表）、`NOTI 0x019F`（助战）及 `NOTI 0x0024`（疲劳更新）。进入选图与选定入场只读取各成员的入场视图，不组装完整角色视图（见[角色域当前视图窄读](../character/README.md#2-在线身份精确会话与运行期当前视图)）。
3. **装载开闸（`CMD 0x0025` → `NOTI 0x001E`）**：全员加载完成后发 `NOTI 0x001E` 开闸；若角色带有未恢复虚弱，在首房首次加载完成紧随其后补发 `NOTI 0x0021` 保持战斗惩罚。
4. **切房与房间机关（`CMD 0x002D`）**：校验门连通与当前房清场状态，首次进新房创建 Cell 并扣疲劳，重访发省略 Actor/地面物的 `NOTI 0x001D`。特殊房间机关（如疑惑之村电梯控制物件 `1113`）由 `DungeonDeadlineScheduler` 驱动阶段推进（每 15 秒一阶段，60 秒内清怪正常停梯右出、超时坠落左出）并经 `NOTI 0x00FE` 同步。
5. **清场与通关结算（`NOTI 0x001F` → `NOTI 0x0023`）**：
   - Boss 房清场后推送 `NOTI 0x001F` 开启结算；随后计算 70 风格通关经验（按怪物基础经验曲线、去重击杀数、人数/难度/副本权重与等级差计算，评级与契约加成独立分项）及分怪物等级基础经验统计，推送 `NOTI 0x0023`。
   - 翻牌走 `CMD 0x0047`（普通免费牌同事务附赠黑钻牌；魔王契约免费金牌消耗 slot 0 额度）。
   - 结算与翻牌不组装完整角色视图：奖励帧只取准备时间（见[角色域当前视图窄读](../character/README.md#2-在线身份精确会话与运行期当前视图)）；荣誉优先取本次奖励结果，没有时才读当前视图；只有升级时才读完整视图并刷新可接任务列表。
6. **再次挑战与离场（`CMD 0x0048` / `CMD 0x002A`）**：
   - 统一经 `IDungeonDepartureTrigger.DepartAsync` 与 `DungeonDepartureCoordinator` 按槽位清理投递登记、取消翻牌计时、清除副本 Buff、恢复虚弱自然回复并投影回城。
   - 普通局通关后点「再次挑战」（`0x0048` `option=0`）保留一次性 `OrdinaryRechallenge` 意图，使紧随其后的 `0x000F=dungeonId` 保持普通迷宫分区。

---

## 4. 专题文档导航

| 专题 | 状态 | 覆盖内容 |
|---|---|---|
| [special-modes.md](special-modes.md) | `active` | 深渊派对、死亡/迷妄/绝望/SAO/领主之塔、循环地下城、融合异界、安徒恩团本及特殊单人副本 |
| [extended-dungeons.md](extended-dungeons.md) | `active` | [扩展特殊地下城与专题玩法](extended-dungeons.md)：遗忘之地、暗精灵遗迹、巨龙地下城、守护者祭坛、黄/青/黑龙大会、镜像阿拉德入口、序列地下城进度与虚弱恢复计价 |
| [fatigue-weakness-revive.md](fatigue-weakness-revive.md) | `active` | 疲劳值账本与无限疲劳、地下城死亡与全灭倒计时、复活币体系、虚弱与免费解除、回城与赛丽亚旅馆落点 |

---

## 5. 关联协议表（主链路）

> 线级字节布局与实机样本以 `protocol/` 为准；特殊模式及疲劳/虚弱/复活协议分列于对应专题。

| 协议号 | 方向 / 形态 | 在地下城主链路中的用途 | 协议资料 |
|---|---|---|---|
| `0x000F` | C2S CMD | 进入选图状态（`0` 普通交互，非零定向/重挑） | [0x000F.md](../../../protocol/game/client-to-server/0x000F.md) |
| `0x0010` | C2S / S2C CMD | 选定地下城并入场；失败返回标准化拒绝码 | [0x0010.md](../../../protocol/game/client-to-server/0x0010.md) |
| `0x0025` | C2S CMD | 房间加载完成上报（`FINISH_LOADING`） | [0x0025.md](../../../protocol/game/client-to-server/0x0025.md) |
| `0x0027` | C2S CMD | 怪物/APC 死亡上报（`DIE_MONSTER`） | [0x0027.md](../../../protocol/game/client-to-server/0x0027.md) |
| `0x002A` | C2S CMD | 主动放弃副本回城（`GIVEUP_GAME`） | [0x002A.md](../../../protocol/game/client-to-server/0x002A.md) |
| `0x002B` | C2S / S2C CMD | 地面物品拾取（`GET_ITEM`） | [0x002B.md](../../../protocol/game/client-to-server/0x002B.md) |
| `0x002D` | C2S CMD | 迷宫切房 / 塔换层请求（`MOVE_MAP`） | [0x002D.md](../../../protocol/game/client-to-server/0x002D.md) |
| `0x0047` | C2S / S2C CMD | 通关翻牌选择（普通/黄金/黑钻联动） | [0x0047.md](../../../protocol/game/client-to-server/0x0047.md) |
| `0x0048` | C2S CMD | 通关后按钮操作（EPLP：再次挑战/选择其他地下城/回城） | [0x0048.md](../../../protocol/game/client-to-server/0x0048.md) |
| `0x01E4` | C2S CMD | 新手教程副本升级触发（`TUTORIAL_LEVEL_UP`） | [0x01E4.md](../../../protocol/game/client-to-server/0x01E4.md) |
| `NOTI-0x0005` | S2C NOTI | 账号共享地下城难度解锁列表同步（`u32 + u8`） | [NOTI-0x0005.md](../../../protocol/game/server-to-client/NOTI-0x0005.md) |
| `NOTI-0x001B` | S2C NOTI | 选图界面状态与绝望之塔下一层同步 | [NOTI-0x001B.md](../../../protocol/game/server-to-client/NOTI-0x001B.md) |
| `NOTI-0x001C` | S2C NOTI | 地下城布局信息（副本/难度/迷宫/Boss 与楼层牌字段） | [NOTI-0x001C.md](../../../protocol/game/server-to-client/NOTI-0x001C.md) |
| `NOTI-0x001D` | S2C NOTI | 进入房间（`START_MAP`，首访带 Actor 与物件掉落，重访为空） | [NOTI-0x001D.md](../../../protocol/game/server-to-client/NOTI-0x001D.md) |
| `NOTI-0x001E` | S2C NOTI | 房间加载完成开闸信号 | [NOTI-0x001E.md](../../../protocol/game/server-to-client/NOTI-0x001E.md) |
| `NOTI-0x001F` | S2C NOTI | Boss 房清空、开启通关结算（`ENABLE_CLEAR_DUNGEON`） | [NOTI-0x001F.md](../../../protocol/game/server-to-client/NOTI-0x001F.md) |
| `NOTI-0x0023` | S2C NOTI | 通关经验、分类击杀经验、评分与翻牌数据 | [NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md) |
| `NOTI-0x0025` | S2C NOTI | 怪物击杀经验提示 | [NOTI-0x0025.md](../../../protocol/game/server-to-client/NOTI-0x0025.md) |
| `NOTI-0x0026` | S2C NOTI | 怪物死亡与新增地面掉落广播 | [NOTI-0x0026.md](../../../protocol/game/server-to-client/NOTI-0x0026.md) |
| `NOTI-0x0027` | S2C NOTI | 地面物品被拾取广播 | [NOTI-0x0027.md](../../../protocol/game/server-to-client/NOTI-0x0027.md) |
| `NOTI-0x00FE` | S2C NOTI | 房间机关阶段/结果同步（如疑惑之村电梯） | [NOTI-0x00FE.md](../../../protocol/game/server-to-client/NOTI-0x00FE.md) |
| `NOTI-0x019F` | S2C NOTI | 入场助战标签通知 | [NOTI-0x019F.md](../../../protocol/game/server-to-client/NOTI-0x019F.md) |

关联流程文档：[flow-dungeon-entry.md](../../../protocol/patterns/flow-dungeon-entry.md) · [world-entry.md](../../../protocol/patterns/world-entry.md)。

---

## 6. 代码落点与持久化表归属

### 6.1 服务端代码入口

| 层级 | 核心路径 | 职责 |
|---|---|---|
| **Abstractions** | `Server/src/Dfo.Server.Abstractions/World/` | `DungeonRunKind`/`DungeonRunMode`、`DungeonRunCapabilities`、`DungeonCellState`、9 个 `IDungeonRun*` 窄接口、准入/结构/结算/离场契约 |
| **Application** | `Server/src/Dfo.Server.Application/World/`<br>`Server/src/Dfo.Server.Application/Characters/CharacterDungeonDifficultyDomainService.cs` | `DungeonAdmissionDomainService`、`DungeonEntryRoutingDomainService`、`DungeonStructureRuleService`、`DungeonVisitDomainService`、`DungeonCellFactory`、`DungeonRunStore.*`、`DungeonClearSettlementDomainService`、`DungeonDeadlineScheduler` |
| **Protocol** | `Server/src/Dfo.Server.Protocol/Game/DungeonSelection/`<br>`DungeonEntry/`、`FinishLoading/`、`MonsterDeath/`、`DungeonClear/`、`EplpRechallenge/`、`RoomMechanisms/` | 选图、入场、加载、死亡、通关结算、EPLP 重挑与机关协议切片及离场协调 |
| **Persistence** | `Server/src/Dfo.Server.Persistence/Characters/`<br>`Server/src/Dfo.Server.Persistence/Accounts/`<br>`Server/src/Dfo.Server.Persistence/Events/` | 难度权限、疲劳账本、绝望/SAO 进度、每日入场账本、副本副作用 Outbox |

### 6.2 持久化与表归属

- `account_dungeon_permissions`：账号级地下城难度解锁上界（只读兼容旧角色表）。
- `character_fatigue`（`SqliteCharacterFatigueTable`）：角色每日已用疲劳、累计消耗与业务日重置基准。
- `character_daily_counters`：通过 `UsageQuotaDomainService` 复用存储每日入场次数（异界、绝望塔免费次数、免费解除虚弱、每日免费复活币等）。
- `character_despair_tower`（`SqliteDespairTowerDomainStore`）：绝望之塔角色长期楼层进度。
- `sao_tower_progress` / `sao_first_clears` / `sao_first_clear_rewards`（`SqliteSaoTowerDomainStore`）：SAO 共享塔全服赛季进度与首通记录。
- `DungeonEffectOutboxTable`：跨事务副本副作用恢复表。
- 运行态（`DungeonRunStore`、`WeaknessDomainService`、两塔实例、安徒恩攻坚实例）均为进程内内存状态；断线或服务重启回城，已提交的资产/进度/计数保留。

---

## 7. 已知边界与待决事项

- **「下一个地下城」按钮（#119）**：`EplpCommandHandler` 当前按 `state=1` 走离开与普通再次挑战（`option=0`）；关联下一地下城/剧情续关按钮语义待补齐。
- **被动对象销毁与任务目标**：`[enemy reward item]` 中的 Passive Object 来源尚未进入 Cell Actor 模型，当前仅支持活动任务下的声明通道。
- **WDM 特殊显示条件与偶发卡门（#178）**：选图列表的复杂 WDM 显示条件仍由客户端自行筛选；循环阿登高地偶发清怪后卡门（#178）仍待新现场帧定位。
- **燃烧疲劳（`NOTI 0x01EB`）**：业务规则已确认（2 倍疲劳消耗与 2 倍击杀经验），但客户端界面激活开关与协议边界暂未启用。

---

## 8. 历史证据回链

- 入场与结构设计：`eacd6d279731:Docs/DungeonEntryNotes.md`、`eacd6d279731:Document/DungeonAdmission.md`、`Document/DungeonStructureRules.md`、`eacd6d279731:Document/DungeonRunKinds.md`、`eacd6d279731:Document/ReactiveDungeonCellRuntime.md`
- 准入取证与难度解锁：`Document/普通地下城准入规则取证-101.md`、`eacd6d279731:Document/dungeon-admission-rejections-20261007.md`、`Document/DungeonDifficultyUnlock.md`
- 房间机关、经验与再次挑战：`Document/dungeon-room-mechanisms-20261010.md`、`eacd6d279731:Document/普通地下城70风格经验与分类结算-20260928.md`、`Document/OrdinaryDungeonRechallenge-20261020.md`、`eacd6d279731:Document/NextRoundIntegration-20261020.md`、`eacd6d279731:Document/下一个地下城按钮待实现-20260922.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/OrdinaryDungeonRechallenge-Deployment-20261020.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/NextRoundDeployment-20261020.md`
- 诊断记录：`eacd6d279731:Document/DungeonDiagnostics.md`、`eacd6d279731:Document/DungeonRoomTransitionDiagnosis.md`
