---
id: domain.character.overview
title: 角色、经验、技能与外观总览
layer: domain
domain: character
status: active
protocols:
  - 0x0003
  - 0x0004
  - 0x0005
  - 0x0006
  - 0x0007
  - 0x0008
  - 0x0012
  - 0x001D
  - 0x0022
  - 0x0023
  - 0x0024
  - 0x00C5
  - 0x00C6
  - 0x00FE
  - 0x0104
  - 0x0170
  - 0x01A2
  - 0x01BA
  - 0x01C0
  - 0x01E4
  - 0x01FD
  - 0x0278
  - 0x0286
  - 0x02B5
  - 0x034E
  - NOTI-0x0002
  - NOTI-0x0013
  - NOTI-0x0016
  - NOTI-0x0017
  - NOTI-0x0018
  - NOTI-0x0023
  - NOTI-0x0025
  - NOTI-0x00AD
  - NOTI-0x0165
  - NOTI-0x0187
  - NOTI-0x01C7
  - NOTI-0x0230
  - NOTI-0x0289
code_roots:
  - Server/src/Dfo.Server.Data/Characters
  - Server/src/Dfo.Server.Abstractions/Characters
  - Server/src/Dfo.Server.Application/Characters
  - Server/src/Dfo.Server.Application/Sessions
  - Server/src/Dfo.Server.Application/Users
  - Server/src/Dfo.Server.Application/World
  - Server/src/Dfo.Server.Application/Accounts
  - Server/src/Dfo.Server.Persistence/Characters
  - Server/src/Dfo.Server.Protocol/Game/CreateCharacter
  - Server/src/Dfo.Server.Protocol/Game/DeleteCharacter
  - Server/src/Dfo.Server.Protocol/Game/SelectCharacter
  - Server/src/Dfo.Server.Protocol/Game/ReturnToSelection
  - Server/src/Dfo.Server.Protocol/Game/CharacterName
  - Server/src/Dfo.Server.Protocol/Game/CharacterMood
  - Server/src/Dfo.Server.Protocol/Game/AccountRoster
  - Server/src/Dfo.Server.Protocol/Game/HonorLevel
  - Server/src/Dfo.Server.Protocol/Game/LearnSkill
  - Server/src/Dfo.Server.Protocol/Game/LevelUpTicket
  - Server/src/Dfo.Server.Protocol/Game/DarkKnightCombo
  - Server/src/Dfo.Server.Protocol/Game/CareerChange
  - Server/src/Dfo.Server.Protocol/Game/SaveGameOption
  - Server/src/Dfo.Server.Protocol/Game/SaveHotkeys
  - Server/src/Dfo.Server.Protocol/Game/SaveQuickChat
  - Server/src/Dfo.Server.Protocol/Game/SaveCharacterOption
  - Server/src/Dfo.Server.Protocol/Game/MainHudInfo
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization
  - Server/src/Dfo.Server.Protocol/Game/TownProjection
evidence:
  - eacd6d279731:Docs/CharacterDomainCut.md
  - Docs/ExperienceNoticeSlots.md
  - eacd6d279731:Document/CharacterBaseStatRules.md
  - eacd6d279731:Document/CurrentCharacterFacts.md
  - Document/CharacterExperience.md
  - eacd6d279731:Document/经验明细与统一计算入口-20260928.md
  - Document/A21经验加成字段映射-20260928.md
  - Document/level-up-ticket-20261007.md
  - eacd6d279731:Document/CharacterSkillRules.md
  - eacd6d279731:Document/技能配置与重置实施.md
  - eacd6d279731:Document/技能材料消费分流-20260926.md
  - Document/CharacterAppearance-20261014.md
  - Document/CareerAppearanceVisibility-20261014.md
  - eacd6d279731:Document/按最后城镇选择赛丽亚旅店-20260922.md
  - eacd6d279731:Document/角色重新登录城镇旅店错误.md
  - eacd6d279731:Document/remembered-inn-town.md
  - Document/ReturnToSelection-20260908.md
  - Document/SelectedSessionCurrentView.md
  - eacd6d279731:Document/转职任务验收.md
  - Document/BlackDragonAndSecondAwakening-20261013.md
  - protocol/patterns/character-lifecycle.md
  - protocol/patterns/game-settings.md
updated: 2026-12-13
---

# 角色、经验、技能与外观总览

本域是 86JP 服务端角色身份、成长事实、基础属性、技能体系、外观可见性与客户端设置的权威领域层，负责角色从创建、选角入场、城镇落点、经验升级、技能配置与转职觉醒，到返回选人与删除的全生命周期规则与状态投影。

## 边界与职责

- **负责**：
  - 角色身份与花名册生命周期：查重起名、创角初始化、删角校验、选角入场准备、返回选人清理与退场同步。
  - 在线身份与运行期当前视图边界：`OnlineStateRegistry` 精确会话代次判定、`ISelectedCharacterCurrentViewDomainService` 现查重建、活动占用准入（`ActivityAdmissionTable`）与同频道判定。
  - 当前城镇与赛丽亚旅店落点分离（`town_id` vs `last_inn_town_id`）、城镇区域迁移持久化与临时频道策略。
  - 职业与 1–86 级基础属性静态规则（`CharacterCareer`、`ICharacterStatRuleService`）。
  - 经验、等级、账号成长胶囊、账号荣誉、加成槽位映射与升级券（详见 [experience-and-leveling.md](experience-and-leveling.md)）。
  - 技能树静态规则、SP/TP 账本、多套技能配置、遗忘河之水洗点、转职/一觉/二觉流转与技能材料消费分流（详见 [skills-and-progression.md](skills-and-progression.md)）。
  - 角色外貌统一计算与显隐可见性（`ICharacterAppearanceRuleService`、`ClientAppearanceOptions`）、角色心情与客户端设置上传/回放。
- **不负责**：
  - 物品世界表、容器坐标、穿戴/修理/强化/装扮合成与透明装扮继承持久化，归属 [背包与物品域](../inventory/README.md)（本域仅消费当前穿戴快照用于外观与入场投影）。
  - 地下城准入、房间推进、疲劳扣减时机（`DungeonVisitDomainService`）、虚弱与复活币消耗，归属 [地下城域](../dungeon/README.md)（本域提供 `ICharacterFatigueDomainService` 账本与当前角色等级/位置事实）。
  - 任务接取、进度推进、提交编排与任务奖励发放流程，归属 [任务域](../quest/README.md)（本域承接任务结算触发的经验授予、转职/觉醒阶段写入与升级券旧主线清理）。
  - 账号级契约购买、续期与过期判定（成长契约、达人契约、黑钻等），归属 [契约域](../contracts/README.md)（本域消费契约提供的经验加成比例、技能越级资格与疲劳上限加值）。
  - 宠物本体孵化、喂养与活跃状态机，归属 [宠物域](../creature/README.md)。
  - 组队/公会/好友/婚姻社交关系，归属 [组队与 P2P 域](../party-p2p/README.md) 与 [公会与社交域](../guild-social/README.md)（本域仅在跨区/入场时协同婚房返回位置与同区可见性广播）。

---

## 核心概念与不变量

### 1. 角色聚合边界与无缓存实体（`ICharacter`）

- **持久层已按概念重切**：根据表归属裁定，数据库已从协议分段表重切为按概念组织的表集合（如 `characters`、`character_stats`、`character_condition`、`character_skills`、`character_skill_builds` 等）；`CharacterEntryAssembly` 与三个入场状态 record（`CharacterPublicEntryState` / `CharacterProgressionEntryState` / `CharacterFeaturesEntryState`）仅为协议组包投影层，不是领域真源。
- **无缓存现查**：身份、等级、经验、基础属性、已学技能与 SP/TP 账本均通过 `ICharacterDomainService.Get(id)` 获取无缓存 `ICharacter` 实例按 ID 现查，不要求角色在线。实例在命令事务内复用当前 SQLite 事务读取未提交事实，提交或回滚后重新查询即反映最新事实。
- **严格分层方向**：角色实体位于世界层与效果层之下，只依赖角色存储、规则服务、胶囊与事件。花名册与创删角（`ICharacterRosterDomainService`）、物品可否使用（`ICharacterItemUseDomainService`）、按场合经验定价（`ICharacterExperienceAwardDomainService`）均位于实体之上经实体读取角色，避免经初始化/外观/效果形成循环依赖。

### 2. 在线身份、精确会话与运行期当前视图

- **单一在线身份真相**：`OnlineStateRegistry` 为每个账号维护至多一条选中会话记录（`Selected` → `InWorld`，可带隔离标记）及进程级单调代次。即使底层连接 ID 复用，旧会话身份也不会等于新实例。
- **具名判定铁律**：判断在线/选中状态禁止手写 `Find…` 比较或拼装 `CharacterActive`，只允许调用：
  - `IsSelected(session)`：当前选中且连接仍归属它（仅选角工作流使用）。
  - `IsInWorld(session)`：有效且已从自身连接进入世界（常规玩法、投影、投递统一使用）。
  - `TryGetInWorld(角色 / 线上号 / 连接)`：由键查找在世界中的精确会话。
- **会话期角色归属信任**：角色所属账号建角即定不可改写，删角在账号存在任何未释放选中会话时一律拒绝（`CharacterDeletionStatus.CharacterSelected`）。因此通过 `IsInWorld` 或精确会话守卫的在线路径可直接信任会话中的账号与角色归属，无需反复查库。
- **一次性入场快照 vs 现查当前视图**：
  - `SelectCharacterResult` 仅在选角组包期间存在，不得存入会话运行目录。
  - 仅当[选角只读准备实验](../../architecture/runtime-and-clock.md)开启时，先提交快照前修正并读取角色和账号容器。旧穿戴数据可能需要修正，容器还会访问运行态，不能在离开分区后再读。随后只读加载角色、账号等快照并预校验称号、成就、任务等帧。回到分区后核验选中会话、连接实例、账号与代次，重新读取城镇和大厅等现场数据，完成出生点和补给等写入。帧在最后提交和复核后才登记。读取、编码或最后写入失败时，先前已提交的修正保留，未登记的帧丢弃。默认仍在同一发布前事务中完成。
  - 运行期需要完整角色投影时，调用 `ISelectedCharacterCurrentViewDomainService.TryLoadAsync`：在读取前后双重校验精确会话，经 `ICharacterCurrentStateQueryDomainService.ReadAsync` 从角色、物品、账号、任务、世界规则与在线位置各自的主人实时组装（不触发登录恢复、技能调整、过期清理或出生点计算）。
  - 在线短期运行态（当前位置、队伍血蓝百分比、灵药加成等）归 `IOnlineCharacterRuntimeDomainService` 按会话代次隔离保存；副本中完整刷新通过 `CharacterStateProjection.CompleteRuntimeIdentityProjection` 将公开身份 `UserState` 投影为 `1`（不修改持久化资料）。
  - 城镇移动只替换当前成员的位置。区域按角色 ID 维护有序成员数组，成员变化时才重建共享会话名单。广播仍逐人检查会话代次和可见性。
  - 旁观者通过 `TryLoadTownAsync` 读取公开展示。普通频道只读取穿戴栏和角色展示相关数据，特殊技能组沿用完整投影。公开展示只用于组包，不能参与玩法决策或代替本人的私有视图。
  - 精确会话在位置记录上按需缓存三块只读展示数据（公开资料与技能、穿戴、宠物）。旁观者与本人回城共用这套缓存。派生外观仅在公开资料和穿戴仍为同一有效版本时复用。宠物单独变化无需重算外观。普通频道回城通过 `TryLoadReturnAsync` 组合展示、当前坐标、频道和技能刷新信息，不组装私有背包和世界内容。翻牌通过 `TryReadCardTimeAsync` 核对在线位置并取通知时间，计价和发奖走原事务。
  - 展示块跨区域和进出副本保留，换角或下线脱离旧槽。区域维护成员和位置，读取前后校验会话、区域和到访编号，按当次位置组装展示，不缓存整份城镇视图。写单元通过 `DisplayChanges` 声明影响范围，发起者、声明参与者和资产目标在提交后递增相关版本，未分类写入默认全部失效。事务内绕过缓存。旧版本加载不能覆盖新版本。为覆盖带外变化，各块最多复用 5 秒，源块到期重载时同步重算依赖它的外观。限时称号标签、摆摊许可按截止时间提前失效，变身和装备倒计时在组装时重算。
- **活动占用与同频道**：`ICharacterActivityQuery` / `ICharacterActivityAdmission` 按 `ActivityAdmissionTable` 顺序校验运行态占用（副本、塔、决斗、交易、摆摊、专家商店、攻坚等），由各 owner 唯一写入并在离开尾步按精确会话失效；`ISameChannelDomainService` 经位置 owner 比较频道号（离城期间仍保留频道）。

### 3. 角色生命周期：创角、删角、选角与返回选人

- **两字节结果信封**：角色列表屏 CMD（`0x02B5` 查名、`0x0005` 创角、`0x0006` 删角、`0x0004` 选角、`0x0007` 返回选人）共用客户端接收层前置信封：`u8 ok`（非 0 成功）+ 失败时的 `u8 reason` + 成功时的协议专属载荷。
  - `0x0006` 删角成功载荷为 `01` + `u8` 标志 + `u16` **请求列表下标回显**（不是角色 ID，否则客户端会删错界面条目）。
- **角色名编码与权威列**：`0x02B5` / `0x0005` / `0x0006` 的名字字段为 LE `i32` 字节数 + 原始字节。`0x02B5` 上限 30 字节，`0x0005` 上限 18 字节（按字节而非字符计）。服务端使用减法检查边界防整数溢出（`CharacterNameField`）。数据库以 `name_bytes` blob 为唯一比较真源，`name` 文本列仅作人工查库辨认。
- **登录期设置门闩**：`NOTI-0x00AD`（游戏选项）与 `NOTI-0x01C7`（账号级热键）必须在登录响应后立即下发，否则 A21 客户端在角色列表屏无法打开创建角色界面；选角成功后再次随角色状态批次下发对应角色配置。
- **返回选人（`0x0007`）**：保持账号认证与 TCP 连接，释放当前角色会话。分两步执行：
  1. 准备命令（`Transactional`）：在账号独占事务中保存脏状态并现查最新穿戴角色名单。
  2. 完成命令（`Workflow`）：复核连接代次与精确角色会话，结束地下城运行，逐项清理位置、场景存在、摆摊、库存会话与活动角色（用 Workflow 防止清理汇总异常回滚已落盘位置）。
  3. 成功后下发 `CMD-0x0007 / 01` →（守护者先发五槽空盾牌栏）→ 最新 `NOTI-0x0002` subtype 2 角色名单 → `NOTI-0x0289` 荣誉信息。

### 4. 当前城镇与赛丽亚旅店分离

- **双位置字段**：
  - `characters.(town_id, area_id, pos_x, pos_y, direction)`：记录角色当前实际位置，跨区（`CMD-0x0024`）与下线时更新。
  - `characters.last_inn_town_id`：记录最近到达的、具备有效赛丽亚旅店出生点的普通城镇。
- **落地与持久化规则**：
  - 跨区迁移（`0x0024`）在会话锁内先落库再更新内存区域与可见性广播；写库失败时不迁移内存也不推成功帧。
  - 进入无旅店区域（例如从虚祖 `11` 进入时空之门 `12`）仅更新实际位置，不覆盖 `last_inn_town_id`；是否可记为旅店由 `EntryPlacementRuleService.CanRememberInnAsync` 结合 PVF `[gate]`、协议坐标范围与频道规则裁决。
  - 普通频道登录优先按 `last_inn_town_id` 解析赛丽亚旅店到达门（保持旅店私有可见性，不恢复原下线坐标）；无效或为 `0` 时尝试旧 `town_id` 或回退初始城镇。
  - 临时/受限频道（如 CH100 圣者之鸣）使用频道指定临时落点，不写库也不覆盖普通旅店记录。
  - 婚房进入前由 `IEntryPlacementRuleService` / `ITownTransitDomainService` 记住返回位置，离开时关闭婚房会话且不污染旅店记录。

### 5. 职业与基础属性规则

- **职业表示（`CharacterCareer`）**：保存 `Job`（0–255，创角现行允许 0–12，属性表支持 PVF 声明的 0–13）、`GrowType`（0–15）与 `Awakening`（0–15）。`PackedGrowType` 低 4 位为转职、高 4 位为觉醒。PVF 的 `[growtype N]` 对应 `GrowType = N - 1`；可编码不代表支持，规则服务仅接受 PVF 明确声明的职业组合（当前基准 PVF 共 174 组）。
- **三段线性成长公式**（来源：`CharacterBaseStatRules.md`，基于 PVF 数据与上游 `CharacterStatComputer` 核对）：
  $$\text{RawStat}(L) = \text{Base} + \min(L - 1, 14) \times G_{\text{base}} + \operatorname{clamp}(L - 15, 0, 35) \times G_{\text{grow}} + \max(L - 50, 0) \times G_{\text{awake}}$$
  - `Awakening = 0` 时第三段沿用所选转职成长；`Awakening = 1 / 2` 分别使用对应觉醒段声明，不叠加两段觉醒。
  - 原始 Int32/Single 在内容源中以 `double` 保留不提前截断；投影至 `CharacterBaseStats` 时统一乘以 `10`、`AwayFromZero` 四舍五入并检查溢出。
- **预计算与缓存边界**：`ICharacterStatRuleService.InitializeAsync` 在 Host 开放网络前预计算全部 174 组 × 1–86 级只读共享表（14,964 行），运行期纯内存零分配查询。
- **现行真源边界**：选角与副本选择界面的基础属性均由 `ICharacterStatRuleService` 实时投影；历史表 `character_stats` 的基础列不再作为当前基础属性真源（装备与 Buff 战斗属性合成尚未在服务端建模）。

### 6. 角色外观统一计算与客户端设置

- **单一外观计算入口（`ICharacterAppearanceRuleService.Resolve`）**：
  - `ICharacter.GetAvatarCandidatesAsync` 基于持久化身份返回 Default / Career / Awakening 候选（以 `CharacterCareer` 表示，不伪造装备模板 ID，不改写协议真实 Job/GrowType）。
  - 部件过滤、排序、透明装扮显示、称号外观与显隐开关统一收敛在 `Resolve`，`ICharacterAppearanceDomainService` 负责读取候选、账号设置 blob 与旧兼容位并调用该纯规则。
  - 全链路归一：选人页/登录后角色名单（`AccountCharacterRosterPayloadCodec.EncodeRosterState`，最后 36 字节 `offset 24`）、世界公开状态（`NOTI-0x0002` subtype 0 `tail + 47`）、即时显隐通知（`NOTI-0x0165`）、换装、称号、转职/觉醒刷新、支援角色与 PvP 身份全部消费同一 `VisibilityBits`，彻底消除旧 Roster 尾部写 `0` 导致觉醒特效/装扮被覆盖的缺陷。
- **三个显隐选项的唯一真源（`CMD-0x00C5` 150B 主设置 blob）**：
  - `ClientAppearanceOptions` 只读解析 150B 主 blob 的三个 `u16` 槽（非零即开启），`VisibilityBits` 仅作临时协议投影，不回写 `character_settings.user_state_bits`（后者仅作缺失 blob 时的回退与未知位保留）：

| 界面选项 | 主 blob 槽号 | blob 字节偏移 | `0x00C5` body 偏移 | `VisibilityBits` 位语义（A21 ClientStatic） |
|---|---:|---:|---:|---|
| 转职／觉醒特效 | 1 | 2 | 6 | `bit1`：`1` = 显示 |
| 查看全身时装 | 55 | 110 | 114 | `bit3`：`1` = 隐藏（与勾选反向） |
| 觉醒装扮 | 74 | 148 | 152 | `bit4`：`1` = 隐藏（与勾选反向） |

  - `IClientSettingsDomainService.SaveMainAsync` 在有效选中角色的上述三项显隐语义发生变化时，同事务入队 `ClientAppearanceSettingsChanged`；事件消费者读取最新快照并向本人及同区/同副本/同塔可见成员推送 `NOTI-0x0165`。
- **客户端设置全族（A21 现行裁定）**：
  - `0x00C5`（150B 主游戏选项）与 `0x0170`（两个 300B 快捷聊天 bank）按账号持久化，由 `NOTI-0x00AD` 回放。
  - `0x00C6`（变长热键文本）按 `account + profile` 存入 `account_hotkey_options`（登录用普通 profile，选角职业 10 缔造者用 profile 1，其余用 0），由 `NOTI-0x01C7` 回放。
  - `0x01C0`（含 4B 长度前缀的 516B 角色设置）按角色由 `ICharacterOptionsDomainService` 原样持久化，由 `NOTI-0x0187` 回放。
  - `0x034E`（HUD 主菜单显隐）按账号保存并在登录成功批次末尾回放。
  - 角色心情（`0x00FE`）由 `ICharacterMoodDomainService` 读写 `character_condition.mood_value`。

---

## 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| [experience-and-leveling.md](experience-and-leveling.md) | `active` | 经验权威真源、86 级封顶与胶囊/荣誉溢出、70 风格分类结算、成长契约与精灵秘药、`NOTI-0x0025`/`NOTI-0x0023` 加成槽位映射、升级券（`0x01A2`） |
| [skills-and-progression.md](skills-and-progression.md) | `active` | 技能静态规则与 SP/TP 账本、多套技能配置与双页切换（`0x0104`）、遗忘河之水洗点（`0x001D`）、转职/一觉/二觉流转（`0x0022`）、技能材料消费分流（`0x0012`）、暗骑连招（`0x01FD`） |
| [成就、称号簿与角色外围成长专题](achievements-and-adventure.md) | `active` | 成就状态补解锁与称号簿 TBM1 镜像（`0x019C`/`0x019D`/`0x01A1`/`0x01A8`/`0x0239`）、冒险团派生与升级通知（`0x01BA`/`NOTI-0x01A0`）、账号支援兵（`0x01E5`/`0x01E8`）、NPC 好感度（`0x032A`/`NOTI-0x02E7`）、故事书（`NOTI-0x02BF`）、角色改名（`0x01FE`/`0x0087`）与槽位调整（`0x0127`） |

---

## 关联协议

> 线级字段偏移、字节宽度与实机样本保留在 `protocol/`，此处仅说明业务归属与编排入口。

- **跨协议流程**：
  - [character-lifecycle.md](../../../protocol/patterns/character-lifecycle.md)：角色列表屏协议族、两字节结果信封、名字字段与非空角色列表验证
  - [game-settings.md](../../../protocol/patterns/game-settings.md)：客户端四类上行设置与三条下行回放协议及登录期门闩裁定
  - [world-entry.md](../../../protocol/patterns/world-entry.md)：选角进入世界的完整批次编排
  - [flow-return-selection.md](../../../protocol/patterns/flow-return-selection.md)：`CMD-0x0007` 返回选人流程与实机验收
- **核心 C2S / S2C 协议**：

| 协议号 | 方向 | 业务用途 | 协议资料 |
|---|---|---|---|
| `0x02B5` / `0x0005` / `0x0006` | C2S | 角色名查重、创建角色、删除角色 | [0x02B5.md](../../../protocol/game/client-to-server/0x02B5.md) · [0x0005.md](../../../protocol/game/client-to-server/0x0005.md) · [0x0006.md](../../../protocol/game/client-to-server/0x0006.md) |
| `0x0004` / `0x0007` / `0x0003` | C2S | 选择角色入场、返回选人界面、正常退出 | [0x0004.md](../../../protocol/game/client-to-server/0x0004.md) · [0x0007.md](../../../protocol/game/client-to-server/0x0007.md) · [0x0003.md](../../../protocol/game/client-to-server/0x0003.md) |
| `0x0008` / `0x0286` / `0x01BA` | C2S | 查看角色详情、隐藏角色信息查询、佣兵远征信息查询 | [0x0008.md](../../../protocol/game/client-to-server/0x0008.md) · [0x0286.md](../../../protocol/game/client-to-server/0x0286.md) · [0x01BA.md](../../../protocol/game/client-to-server/0x01BA.md) |
| `0x0278` / `NOTI-0x0230` | C2S / S2C | 有效城镇怪物变装的移动与停步共用普通位置状态，只向同区可见的其他角色同步，不另发普通位置包 | [0x0278](../../../protocol/game/client-to-server/0x0278.md) · [NOTI-0x0230](../../../protocol/game/server-to-client/NOTI-0x0230.md) |
| `0x0023` / `0x0024` | C2S | 城镇内坐标移动与跨区域迁移（含最后城镇/旅店持久化） | [0x0023.md](../../../protocol/game/client-to-server/0x0023.md) · [0x0024.md](../../../protocol/game/client-to-server/0x0024.md) |
| `0x001D` / `0x0104` / `0x01FD` | C2S | 技能学习/退点洗点、技能页切换、暗黑武士连招编辑 | [0x001D.md](../../../protocol/game/client-to-server/0x001D.md) · [0x0104.md](../../../protocol/game/client-to-server/0x0104.md) · [0x01FD.md](../../../protocol/game/client-to-server/0x01FD.md) |
| `0x0012` / `0x0022` | C2S | 技能材料消费（`operation=2`）与任务完成触发转职/一觉/二觉 | [0x0012.md](../../../protocol/game/client-to-server/0x0012.md) · [0x0022.md](../../../protocol/game/client-to-server/0x0022.md) |
| `0x01A2` / `0x01E4` | C2S | 升级券使用、新手教程升级 | [0x01A2.md](../../../protocol/game/client-to-server/0x01A2.md) · [0x01E4.md](../../../protocol/game/client-to-server/0x01E4.md) |
| `0x00C5` / `0x00C6` / `0x0170` / `0x01C0` / `0x034E` / `0x00FE` | C2S | 主游戏选项、热键文本、快捷聊天、角色选项、HUD 菜单显隐、角色心情 | [0x00C5.md](../../../protocol/game/client-to-server/0x00C5.md) · [0x00C6.md](../../../protocol/game/client-to-server/0x00C6.md) · [0x0170.md](../../../protocol/game/client-to-server/0x0170.md) · [0x01C0.md](../../../protocol/game/client-to-server/0x01C0.md) · [0x034E.md](../../../protocol/game/client-to-server/0x034E.md) · [0x00FE.md](../../../protocol/game/client-to-server/0x00FE.md) |
| `NOTI-0x0002` / `NOTI-0x0165` | S2C | 角色身份/角色名单/世界外观同步、显隐可见性即时更新 | [NOTI-0x0002.md](../../../protocol/game/server-to-client/NOTI-0x0002.md) · [NOTI-0x0165.md](../../../protocol/game/server-to-client/NOTI-0x0165.md) |
| `NOTI-0x0013` / `NOTI-0x0025` / `NOTI-0x0023` / `NOTI-0x0289` | S2C | 技能与点数同步、即时经验与荣誉、通关经验结算、账号荣誉等级 | [NOTI-0x0013.md](../../../protocol/game/server-to-client/NOTI-0x0013.md) · [NOTI-0x0025.md](../../../protocol/game/server-to-client/NOTI-0x0025.md) · [NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md) · [NOTI-0x0289.md](../../../protocol/game/server-to-client/NOTI-0x0289.md) |
| `NOTI-0x0016` / `NOTI-0x0017` / `NOTI-0x0018` | S2C | 城镇移动广播、区域切换通知、同区域角色列表 | [NOTI-0x0016.md](../../../protocol/game/server-to-client/NOTI-0x0016.md) · [NOTI-0x0017.md](../../../protocol/game/server-to-client/NOTI-0x0017.md) · [NOTI-0x0018.md](../../../protocol/game/server-to-client/NOTI-0x0018.md) |
| `NOTI-0x00AD` / `NOTI-0x01C7` / `NOTI-0x0187` | S2C | 账号主选项/快捷聊天、热键文本、角色设置回放 | [NOTI-0x00AD.md](../../../protocol/game/server-to-client/NOTI-0x00AD.md) · [NOTI-0x01C7.md](../../../protocol/game/server-to-client/NOTI-0x01C7.md) · [NOTI-0x0187.md](../../../protocol/game/server-to-client/NOTI-0x0187.md) |

---

## 代码落点

- **Data**：`Server/src/Dfo.Server.Data/Characters/`（`CharacterCareer`、`CharacterBaseStats`、`ExperienceBreakdown`、`ExperienceAward`、`CharacterAppearance`、`ClientAppearanceOptions`、入场投影 record 等）。
- **Abstractions**：`Server/src/Dfo.Server.Abstractions/Characters/`（`ICharacter`、`ICharacterDomainService`、`ICharacterRosterDomainService`、`ICharacterStatRuleService`、`ICharacterSkillRuleService`、`ICharacterAppearanceRuleService`、`ICharacterExperienceAwardDomainService` 等接口）。
- **Application**：
  - `Server/src/Dfo.Server.Application/Characters/`：角色实体（`PlayingCharacter.cs` / `PlayingCharacter.Experience.cs`）、花名册与创删角（`CharacterRosterDomainService.cs`、`CharacterRosterService.cs`、`CharacterCreationRuleService.cs`）、基础属性（`CharacterStatRuleService.cs`、`CharacterBaseStatProjection.cs`）、技能全套（`CharacterSkill*.cs`、`SkillBuildExpansionRule.cs`、`DarkKnightCombo*.cs`）、转职觉醒（`CareerChange*.cs`）、外观统一计算（`CharacterAppearanceServices.cs`、`DrawnAppearance.cs`）、运行态与当前视图（`OnlineCharacterRuntimeDomainService.cs`、`CharacterCurrentStateQueryDomainService.cs`、`CharacterStateProjection*.cs`、`SelectCharacter*.cs`）、疲劳账本（`CharacterFatigueDomainService.cs`）、角色设置/心情（`CharacterOptionsDomainService.cs`、`CharacterSettingsDomainService.cs`、`CharacterMoodDomainService.cs`）。
  - `Server/src/Dfo.Server.Application/Sessions/` 与 `Users/`：`OnlineStateRegistry.cs`、`SelectedSessionDomainService.cs`、`SelectedCharacterCurrentViewDomainService.cs`、`SelectCharacterLifecycleServices.cs`。
  - `Server/src/Dfo.Server.Application/World/`：经验定价与加成（`Experience*.cs`、`MonsterExperience*.cs`、`DungeonClearExperienceRules.cs`）、城镇位置与旅店落点（`EntryPlacementRuleService.cs`、`OnlineCharacterLocationDomainService.cs`、`TownMovementDomainService.cs`、`TownTransitDomainService.cs`）。
  - `Server/src/Dfo.Server.Application/Accounts/`：`ClientSettingsDomainService.cs`、`AccountHonorDomainService.cs`。
- **Persistence**：`Server/src/Dfo.Server.Persistence/Characters/`（`SqliteCharacterDomainStore.cs`、`SqliteCharacterIdentityRepository.cs`、`CharacterBodyTables.cs`、`CharacterEntryTables.cs`、`CharacterEntryStateTables.cs`、`CharacterSkillTables.cs`、`CharacterSkillBuildTable.cs`、`SqliteDarkKnightComboDomainStore.cs` 等）。
- **Protocol**：`Server/src/Dfo.Server.Protocol/Game/` 下对应切片（`CreateCharacter`、`DeleteCharacter`、`SelectCharacter`、`ReturnToSelection`、`CharacterName`、`CharacterMood`、`AccountRoster`、`HonorLevel`、`LearnSkill`、`LevelUpTicket`、`DarkKnightCombo`、`CareerChange`、`SaveGameOption`、`SaveHotkeys`、`SaveQuickChat`、`SaveCharacterOption`、`MainHudInfo`、`StateSynchronization`、`TownProjection` 等）。

---

## 持久化与表归属

| 表名 | 写入归属 | 用途说明 |
|---|---|---|
| `characters` | 本域独占 | 角色身份（`job`、`grow_type`、`name_bytes`/`name`、`slot_index`）、成长（`exp` 真源、`level` 触发器兼容投影、`bonus_sp`/`bonus_tp`）、当前位置（`town_id`/`area_id`/`pos_x`/`pos_y`/`direction`）、`last_inn_town_id`、`active_skill_build`、外观/称号兼容列。 |
| `character_stats` | 本域读写 | 历史派生统计表；基础属性现已改由 `ICharacterStatRuleService` 实时计算，本表保留 `current_hp_mp_percent`、金币上限及未建模兼容列。 |
| `character_condition` | 跨子域共享列 | 承载表现层（含 `mood_value`）、疲劳/体力、晶体契约角色位、频道、硬核、惩戒、变身、活动角色及若干含义未定残余列（按 `eacd6d279731:Docs/CharacterDomainCut.md` 归类）。 |
| `character_settings` / `character_options` | 本域独占 | 角色兼容设置（含旧 `user_state_bits` 回退位）与 `0x01C0` 516B 完整角色选项 blob。 |
| `character_skills` | 本域独占 | 按 `(character_id, page_index, skill_id)` 存储已学技能等级、快捷槽位与扩展数据。 |
| `character_skill_builds` | 本域独占 | 多套技能配置记录及解锁状态（替代已退役的 `skill_tree_index`）。 |
| `character_dark_knight_combos` | 本域独占 | 暗黑武士 PVE 连招段编辑与选角恢复。 |
| `account_hotkey_options` / `accounts`（设置与荣誉列） | 账号域与本域协同 | `0x00C6` 按 `account + profile` 存储的热键文本、主设置与快捷聊天 blob、账号 `honor_exp` 与 `growth_capsule_exp`。 |

---

## 已知边界与待决事项

1. **战斗属性装备/Buff 合成未建模**：`ICharacterStatRuleService` 已覆盖 1–86 级职业基础属性并取代 `character_stats` 冻值，但装备属性、装扮、收集箱与 Buff 在服务端的完整战斗面板合成尚未实现。
2. **`character_condition` 残余未定列**：冠军突破、次元 flag、表现层 7 列归属、`black_count`/`chaos_point`/`trailing_byte`、链接槽等仍属待逆向项（见 `eacd6d279731:Docs/CharacterDomainCut.md`），不得凭猜测写入业务语义。
3. **客户端设置内部字段语义**：`0x00C5` 仅解释槽 1/55/74 三个外观显隐开关，`0x01C0` 516B 与 `0x00C6` 文本内部全部字段尚未逐项建模，现行按原样持久化回放。
4. **待实机最终验收项**：
   - 在线转职/一觉/二觉完成后的即时特效显示与全套外观显隐（角色页、首次登录、返回角色页、在线保存 `0x00C5`、换装）。
   - 虚祖（11）→ 时空之门（12）→ 正常退出 → 普通频道重登回到虚祖赛丽亚旅店的完整实机链路。
   - 满级经验弹字策略、非零经验加成槽位逐项实机差分、遗忘河之水洗点与 `0x0104` 双页切换、`0x01A2` 升级券静默回执 `00 00` 的客户端表现。

---

## 历史证据回链

- 领域切分与当前事实：`eacd6d279731:Docs/CharacterDomainCut.md`、`eacd6d279731:Document/CurrentCharacterFacts.md`、`Document/SelectedSessionCurrentView.md`
- 生命周期、选角与旅店：`protocol/patterns/character-lifecycle.md`、`Document/ReturnToSelection-20260908.md`、`eacd6d279731:Document/按最后城镇选择赛丽亚旅店-20260922.md`、`eacd6d279731:Document/角色重新登录城镇旅店错误.md`、`eacd6d279731:Document/remembered-inn-town.md`
- 基础属性与外观设置：`eacd6d279731:Document/CharacterBaseStatRules.md`、`Document/CharacterAppearance-20261014.md`、`Document/CareerAppearanceVisibility-20261014.md`、`protocol/patterns/game-settings.md`
- 经验、技能与转职觉醒专项：见 [experience-and-leveling.md](experience-and-leveling.md) 与 [skills-and-progression.md](skills-and-progression.md)
