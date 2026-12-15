---
id: domain.party-p2p.overview
title: 组队、匹配与 P2P
layer: domain
domain: party-p2p
status: active
protocols:
  - 0x0002
  - 0x000A
  - 0x000B
  - 0x000C
  - 0x000D
  - 0x000E
  - 0x0079
  - 0x00A6
  - 0x014F
  - 0x01B3
  - 0x01B4
  - 0x01BC
  - 0x01BD
  - 0x01BE
  - 0x02B4
  - 0x02C2
  - 0x02C3
  - 0x02E0
  - 0x02E1
  - NOTI-0x0001
  - NOTI-0x0002
  - NOTI-0x0007
  - NOTI-0x0008
  - NOTI-0x0009
  - NOTI-0x000B
  - NOTI-0x001A
  - NOTI-0x001B
  - NOTI-0x0099
  - NOTI-0x00CF
  - NOTI-0x017A
  - NOTI-0x017F
  - NOTI-0x0180
  - NOTI-0x0181
  - NOTI-0x023C
  - NOTI-0x0293
  - NOTI-0x0294
  - NOTI-0x02A9
  - NOTI-0x02AA
code_roots:
  - Server/src/Dfo.Server.Data/Parties/PartyModels.cs
  - Server/src/Dfo.Server.Data/Parties/PartyLease.cs
  - Server/src/Dfo.Server.Data/Networking/A21UdpDiscoveryProtocol.cs
  - Server/src/Dfo.Server.Abstractions/Parties/IPartyService.cs
  - Server/src/Dfo.Server.Abstractions/Parties/IPartyLeaseService.cs
  - Server/src/Dfo.Server.Abstractions/Parties/IAuraPartyTeleportDomainService.cs
  - Server/src/Dfo.Server.Application/Parties/PartyService.cs
  - Server/src/Dfo.Server.Application/Parties/PartyService.Leases.cs
  - Server/src/Dfo.Server.Application/Parties/PartyModeRuleService.cs
  - Server/src/Dfo.Server.Application/Parties/AuraPartyTeleportDomainService.cs
  - Server/src/Dfo.Server.Networking/Runtime/A21UdpDiscoveryService.cs
  - Server/src/Dfo.Server.Protocol/Game/Party
  - Server/src/Dfo.Server.Protocol/Game/GamePartyTransitionCommandHandler.cs
  - Server/src/Dfo.Server.Protocol/Game/GuildContents/AuraPartyTeleportSlice.cs
  - Server/src/Dfo.Server.Protocol/Game/GuildContents/GameGuildPartyTeleportCommand.cs
evidence:
  - Document/PartyStateAudit-20261016.md
  - Document/PartyCycleEntryFix-20261018.md
  - eacd6d279731:Document/PartyCardReveal-20260918.md
  - eacd6d279731:Document/PartyMode-Story-Cycle-Archive-20260918.md
  - eacd6d279731:Document/PartyKey-Dungeon-Membership-A21-Acceptance.md
  - eacd6d279731:Document/StoryPartyDungeon-20260914.md
  - eacd6d279731:Document/组队通关回城与翻牌修复-20260921.md
  - eacd6d279731:Document/Verification/2026-09-19-party-leadership-removal-deployment.md
  - eacd6d279731:Document/tasks/a21-party-followup-59/task-contract.md
  - Document/tasks/a21-party-teleport-297/TaskContract.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-组队与P2P职责审计-20261130.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-party-directory-and-quick-match-static-contract.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-party-main-directory-data-source-followup.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-party-directory-server-integration-audit.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/组队70差距修正方案-20261108.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/组队与社交功能盘点-20261107.md
updated: 2026-12-15
---

# 组队、匹配与 P2P

本域负责管理进程内在线队伍的完整生命周期（建队、设置、双向邀请/申请、离队、踢人、队长移交与队伍租约）、城镇公共队伍目录投影与快速匹配契约、光环/公会队伍传送协调，以及进图前后的 UDP 探测、P2P 端点发布与房主/志愿兵协作边界。

## 1. 边界与职责

- **负责**：
  - 进程内队伍聚合真源（`PartyService`）：稳定领域标识 `PartyKey`、物理槽位分配与空槽复用、队长权限与接任、30 秒成对邀请/申请状态、深渊/远古门关注度累计以及团本小队租约（`IPartyLeaseService`）。
  - 协议侧队伍投影与防乱序机制：`PartyClientIdRegistry`（线级 `PartyId` 分配与回收）、`PartyProjectionStreamRegistry`（按代际串行化的 revision/tombstone 投递门）、`PartyTownProjectionDelivery`（同城可见观察者的主目录派生投影）。
  - 光环组队传送（`AuraPartyTeleportDomainService`）的 10 秒全员确认窗口与发起人内存冷却管理。
  - P2P 前置基础设施：`A21UdpDiscoveryService`（UDP `12311/12312` NAT 探测响应）、`0x0002` 端点采集与 `NOTI 0x000B` / `NOTI 0x001A` 端点与主机槽位发布，可选的原生 TCP 组队中继。
- **不负责（相邻域边界）**：
  - 副本准入、迷宫构建、房间 Cell 运行时、清场结算与疲劳扣除归 [地下城与副本域](../dungeon/README.md)；副本仅绑定 `PartyKey` 与入场冻结名单，运行中队伍不增员。
  - 掉落池、地面物归属与翻牌奖励发放事务归 [掉落与翻牌域](../drops/README.md)；本域只提供成员槽位与参与名册。
  - 角色在线 HP/MP 数值真源、复活币库存、疲劳余额与支援兵资格归 [角色域](../character/README.md)；邀请窗展示状态（`PartyInviteDisplayState`）由 `IPartyMemberStatusDomainService` 瞬时快照，不由队伍聚合持久化。
  - 公会成员关系、公会传送次数扣减与公会志愿兵租约表归 [公会与社交域](../guild-social/README.md)；本域仅记录联机协作与 P2P 同步边界。

---

## 2. 核心概念与不变量

### 2.1 领域身份与客户端线级编号分离

- **`PartyKey`（领域稳定身份）**：分为 `PartyKey.Real(generation)`（真实队伍）与 `PartyKey.Virtual(characterId)`（单人未组队时的瞬态虚拟队）。副本与外围域通过 `PartyKey` 识别队伍，不依赖易变的客户端 `ushort PartyId`。
- **`Generation` / `Revision` / `LeadershipVersion`**：
  - `Generation` 标识一条真实队伍的整个生命期；入队、改设置、普通成员离队均不改变 `Generation`。
  - `Revision` 在每次状态变更时单调递增，用于 `PartyProjectionStreamRegistry` 抑制乱序旧快照。
  - `LeadershipVersion` 在队长离队并由幸存者接任时递增；客户端线级 `PartyId` 由 `PartyClientIdRegistry` 按 `(PartyKey, LeadershipVersion)` 分配。
- **编号回收策略**：队伍解散或队长离队换号后，旧 `PartyId` 从活跃表退役，游标继续向前推进（避免短时间内复用旧号撞上客户端尚未清理的旧视图）。

### 2.2 队长身份与物理槽位分离

- **禁止假定队长恒在槽位 `0`**：`PartyService` 以 `LeaderCharacterId` 裁决权限，成员物理 `Slot` 在空槽复用时保持稳定（例如原槽 `0` 队长离队后，原槽 `1` 成员继任队长并留在槽 `1`，后续新成员可复用槽 `0`）。
- **所有 `NOTI 0x001A`（UDP_HOST）必须读取当前队长的真实物理槽位**（`LeaderMember.Slot`），包括选图前奏、正式进图、幻影塔与手动移交；写死 `0` 会导致客户端将错误槽位显示为“被任命为队长”。

### 2.3 队伍模式与设置规范化

- `PartySettings` 是固定 12 字节的不可变线级块：容量上限 `MaximumCapacity = 4`（`wireBytes[2]`，范围 `1..4` 且不得低于当前人数）；`PartyCategory` 位于 `wireBytes[9]`（`Story = 0`、`Cycle = 1`、`Normal = 2`）；`ModeTargetRaw` 为小端 `u16`（`wireBytes[10..11]`）。
- **规范化（`PartyModeRuleService.Normalize`）**：强制关闭回归玩家标志（`wireBytes[1] = 0`），并在 `Category == Normal` 时将残留的 `ModeTargetRaw` 归零（A21 编辑界面切回 Normal 时可能携带非零目标值）。
- **不透明字段保留**：`Story` / `Cycle` 设置块中的 `[3..7]` 等未闭合字节必须原样透传，禁止擅自清零或作为拒绝条件。

### 2.4 队伍租约（`IPartyLeaseService`）

- 团本等玩法可通过 `Rent(owner, count)` 租借最多 10 个预置小队，通过 `Replace(lease, squads)` 原子替换全部小队名册，并在清空后 `Return(lease)`。
- 被租约管理的队伍（`IsLeased == true`）**不进入城镇公共目录**，且拒绝普通建队、邀请、改设置与光环传送操作（返回 `RaidRecruiting`）。

### 2.5 纯在线状态与精确会话约束

- 队伍、邀请队列、光环传送待确认态与冷却均为**进程内纯内存状态**，无数据库持久化表，服务端重启即清空。
- 所有成员通知与城镇观察者投递一律使用精确会话身份（`SelectedSessionIdentity` / `NotificationAudience.TheseSessions`），防止断线清理或旧连接补发误伤同一角色的重连新会话。

---

## 3. 队伍生命周期与操作规则

### 3.1 建队、改设置与双向邀请/申请

- **建队/改设置（`0x000C`）**：无队时创建单人真实队；在队时仅队长可修改设置与队名，先经 `Normalize` 再做 `Validate`。
- **双向邀请与申请（`0x000A` / `0x000B`）**：
  - 同一套原生请求支持两个方向：**队员邀请无队玩家**，以及**无队玩家向现有队伍任意成员发起入队申请**（非队长队员也可发起邀请或批准申请，与 70 `DisPatcher_ReqPeer`/`DisPatcher_ResPeer` 对齐，且不会合并两个已有队伍）。
  - 待处理请求按 `(Recipient, Sender)` 成对保存，有效期 **30 秒**，避免后发请求静默覆盖先发请求。
  - 请求校验要求双方处于同一频道、同一城镇公共区（`StandingInTown`）且均未处于团本租约；批准时复检队伍代次、容量、双方在线与区域一致性。
  - **拒绝回包**：`0x000A` / `0x000B` 的失败体为 **3 字节**（`00 <reason> <reqType>`，缺第 3 字节会导致客户端越界读取）；`0x000C` / `0x000D` / `0x000E` / `0x0079` 失败体为 2 字节（`00 <reason>`）。成功路径维持无 CMD ACK。

### 3.2 离队、踢人与队长移交

- **主动离队（`0x000D`）**：
  - 城镇内离队直接退队；**副本内同样允许 `0x000D`**（A21 客户端在 P2P 打洞超时约 12 秒后会自动发送空 body 的 `0x000D`），服务端将其移出队伍并结束其副本参与，剩余成员保留原副本实例与已生成房间。
  - 普通成员离开时：若其仍站在同城公共区，必须先收到旧队的 `NOTI 0x0009 type-3 clear`，再以城镇观察者身份收到幸存队的 `type-0 refresh`。
  - 队长离开时：若仍有幸存成员，原客户端 `PartyId` 先 clear 退役，继任队长在递增 `LeadershipVersion` 下获得新 `PartyId` 并保留原物理槽位与设置；若无人幸存则整队解散。
- **踢出队员（`0x000E`）与手动移交队长（`0x0079`）**：
  - 仅队长可执行；手动移交保持成员物理槽位不变，先发 `NOTI 0x001A`（新队长槽位）再发 `NOTI 0x0009 type-2`。
  - 完整交互顺序见 [flow-party-leadership-removal.md](../../../protocol/patterns/flow-party-leadership-removal.md)。

### 3.3 组队传送（`0x01B3` / `0x01B4` / `NOTI 0x017A`）

- **来源 1（光环组队传送）**：队长穿戴 PVF 声明 `[aura ability] [party teleport]` 的光环且未在冷却中时发起，进入 **10 秒全员确认窗口**（`NOTI 0x017A` 固定 8 槽状态）。全员接受后复检穿戴、队伍与站位，在同一城镇事务中批量迁移并按 PVF 启动队长内存冷却（现行 PVF 为 600 秒）；任一成员拒绝、队长取消、超时或队伍/会话变动即撤销。
- **来源 2（公会组队传送）**：检查队长、同公共区与可达性后直接迁移全队并扣减公会传送次数（已实机验证）。

### 3.4 组队副本协同规则

- **入场冻结**：队长发起选图（`NOTI 0x001B` 携带全队 `WireUserId`）与正式入场时冻结 `PartySnapshot` 与成员会话；任一成员不可附着或未通过准入即整队拒绝。
- **循环地下城补接**：队长已接取目标循环任务时，正式入场事务会为缺失该任务但满足前置/难度条件的队员自动补接并经 `NOTI 0x023F` 同步；若任一队员校验失败或持有其他冲突循环任务，则整队拒绝并回滚本次补接（不丢弃原有进度；声明接取赠物的循环任务暂不支持自动补接）。
- **组队翻牌与自动回城**：`0x0046` 仅标明有资格的队伍槽位；`0x0047` 免费牌上行视为个人确认（服务端归一为 `0`），全员确认后按队伍槽位广播完整共同结果快照（`0x0023` 结算行同步按队伍槽位填充全部成员免费奖励，避免显示 0 金币/无装备）；双人及以上通关实例在翻牌版式投递后启动 **60 秒自动回城截止时间**。

---

## 4. 组队目录与快速匹配契约

A21 的组队目录、候补窗和快速组队各有入口，部分界面共用队伍信息。

| 界面系统 | 客户端类 / 窗口 ID | 真实数据源与协议 | 当前实现状态 |
|---|---|---|---|
| **城镇“查找队伍”主目录** | [I 键目录](../../../protocol/game/server-to-client/NOTI-0x0009.md)（窗口 `0x10`） | **派生视图**：枚举 `CNUserManager`（`NOTI 0x0002`）中可见的队长角色，再沿其 `CParty*` 读取 `NOTI 0x0009`；已定位的刷新路径不读 `NOTI 0x023C` | **已实现**：通过 `PartyTownProjectionDelivery` 随 `0x0002` 可见域（`VisibleTownArea`）投递 `0x0009`，与成员投影共用 `PartyProjectionStreamRegistry` 顺序门 |
| **候补窗 / 整合目录** | `IntegratePartyListWindow` 候补簇（窗口 `0x14`） | `NOTI 0x023C EXPECT_PARTY_LIST`（mode `0` 全量 / `1` 追加不去重 / `2` 删除）联表 `0x0009`；需满足客户端 matching-info 门 | **按产品范围撤出**（#403），不实现 `0x023C` codec 与 `C2S 0x0183` |
| **地下城入口“快速组队”** | `CNRDQuickPartyManager`（窗口 `0x2DB`） | `CMD 0x01BC/0x01BD/0x01BE` + `NOTI 0x017F/0x0180/0x0181`，成功后衔接 `CNEntryDungeonPartyManager`（`0x02C2/0x02C3` + `NOTI 0x0293/0x0294`）与断线重进（`0x02E0/0x02E1` + `NOTI 0x02A9/0x02AA`）；仅在队列离队处复用 `CMD 0x000D` | **未合入主线**：快速组队由 #402 跟踪（待成团至首房 A21 实帧）；普通图重入 #404 已撤出 |

公共目录由普通队伍的队长决定。城镇位置服务按频道、城镇、区域和实例索引共享区域内的队长；离城时移出区域索引，回城时根据仍有效的队长身份重新加入。组队服务在建队、移交、继任和解散时维护队长身份，租约队伍不参与。目录查询仍按队伍键排序并套用类别和目标过滤。

选角入城和普通跨区只向新到者同步可见目录。跨区者还会收到原共享区域内其他队伍的删除通知，自己的队伍保留。原地观察者只在队长可见域变化时接收相应队伍的增删，普通成员换区仍同步队内名册。建队、解散、成员及设置变化按原有队伍通知路径投递，显式名册修复仍可重建目录。

副本回城时，本人保留完整区域名册，先看到同区角色再同步队伍。原地玩家只接收回城角色的资料、就绪、可见性、位置及必要的外观刷新。队长可见域变化仍通过 `RefreshMovedPartyAsync` 更新对应队伍。同批角色先全部登记，再处理队伍，避免名册先于成员到达。登录、换区、街头争霸和决斗场保留各自的名册规则。陌生单人回城时的多队显示仍待 A21 实机验证。

> **常见命名空间撞号排雷**：
> 1. `C2S 0x023C` 是 `PVPSelectModeWindow` 的 PVP 模式人数上报（且 `NOTI 0x0009` 会级联触发它），与队伍目录无关。
> 2. 窗口 ID `0x183` 是仓库/公会系窗口，与 `CMD 0x0183` 无关。
> 3. 快速组队客户端收到 `NOTI 0x0180` 会自动重发 `0x01BC` 最多 5 次，未来实现时服务端必须配套防风暴终止策略。

---

## 5. 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| [P2P 网络协调与托管 NPC / 志愿兵边界](p2p-and-companions.md) | `active` | UDP 探测与端点投影、Game 与 P2P 职责矩阵、静态排雷（`0x0184` / 拾取无 UDP）以及服务端托管 NPC、志愿兵与假人陪练边界 |

---

## 6. 关联协议

> 字段偏移、宽度与抓包样本保留在 `protocol/`，本表仅登记业务触发点与本域消费关系。

- 流程文档：
  - [flow-party-leadership-removal.md](../../../protocol/patterns/flow-party-leadership-removal.md)：手动委任队长、队长离队接任与踢出队员时序。
  - [flow-dungeon-entry.md](../../../protocol/patterns/flow-dungeon-entry.md)：组队选图、UDP 主机发布与进图编排。
- 客户端到服务端（C2S）：
  - [0x0002.md](../../../protocol/game/client-to-server/0x0002.md)：上报 UDP 端点与端口，触发 `NOTI 0x000B` 补发。
  - [0x000A.md](../../../protocol/game/client-to-server/0x000A.md) / [0x000B.md](../../../protocol/game/client-to-server/0x000B.md)：队伍邀请/入队申请与接受回应（拒绝体为 3 字节）。
  - [0x000C.md](../../../protocol/game/client-to-server/0x000C.md)：创建队伍或修改设置/标题。
  - [0x000D.md](../../../protocol/game/client-to-server/0x000D.md) / [0x000E.md](../../../protocol/game/client-to-server/0x000E.md) / [0x0079.md](../../../protocol/game/client-to-server/0x0079.md)：离队（含副本内 P2P 超时退队）、踢人与移交队长。
  - [0x00A6.md](../../../protocol/game/client-to-server/0x00A6.md)：请求队员实时摘要。
  - [0x01B3.md](../../../protocol/game/client-to-server/0x01B3.md) / [0x01B4.md](../../../protocol/game/client-to-server/0x01B4.md)：光环/公会组队传送发起与成员确认。
  - [0x014F.md](../../../protocol/game/client-to-server/0x014F.md) / [0x02B4.md](../../../protocol/game/client-to-server/0x02B4.md)：普通队伍换位与预约退队（仅研究归档，未实现）。
  - [0x01BC.md](../../../protocol/game/client-to-server/0x01BC.md) / [0x01BD.md](../../../protocol/game/client-to-server/0x01BD.md) / [0x01BE.md](../../../protocol/game/client-to-server/0x01BE.md)：快速组队登记、取消与直接入场（未实现）。
  - [0x02C2.md](../../../protocol/game/client-to-server/0x02C2.md) / [0x02C3.md](../../../protocol/game/client-to-server/0x02C3.md) / [0x02E0.md](../../../protocol/game/client-to-server/0x02E0.md) / [0x02E1.md](../../../protocol/game/client-to-server/0x02E1.md)：入口组队衔接与断线重进（未实现）。
- 服务端到客户端（S2C）：
  - [NOTI-0x0001.md](../../../protocol/game/server-to-client/NOTI-0x0001.md) / [NOTI-0x0002.md](../../../protocol/game/server-to-client/NOTI-0x0002.md)：登录通告 UDP 探测端口 `12311/12312` 与城镇角色可见性（主目录前提）。
  - [NOTI-0x0007.md](../../../protocol/game/server-to-client/NOTI-0x0007.md) / [NOTI-0x0008.md](../../../protocol/game/server-to-client/NOTI-0x0008.md)：邀请/申请通知与接受回执。
  - [NOTI-0x0009.md](../../../protocol/game/server-to-client/NOTI-0x0009.md)：队伍名册刷新（type 0）、设置更新（type 1）、队长变更（type 2）与视图清理（type 3）。
  - [NOTI-0x000B.md](../../../protocol/game/server-to-client/NOTI-0x000B.md) / [NOTI-0x001A.md](../../../protocol/game/server-to-client/NOTI-0x001A.md)：队员 UDP 端点表与当前 UDP 主机槽位。
  - [NOTI-0x001B.md](../../../protocol/game/server-to-client/NOTI-0x001B.md) / [NOTI-0x0099.md](../../../protocol/game/server-to-client/NOTI-0x0099.md) / [NOTI-0x00CF.md](../../../protocol/game/server-to-client/NOTI-0x00CF.md)：整队选图通知、队员实时状态摘要与深渊关注度通知。
  - [NOTI-0x017A.md](../../../protocol/game/server-to-client/NOTI-0x017A.md)：光环组队传送 8 槽确认状态。
  - [NOTI-0x017F.md](../../../protocol/game/server-to-client/NOTI-0x017F.md) / [NOTI-0x0180.md](../../../protocol/game/server-to-client/NOTI-0x0180.md) / [NOTI-0x0181.md](../../../protocol/game/server-to-client/NOTI-0x0181.md) / [NOTI-0x023C.md](../../../protocol/game/server-to-client/NOTI-0x023C.md) / [NOTI-0x0293.md](../../../protocol/game/server-to-client/NOTI-0x0293.md) / [NOTI-0x0294.md](../../../protocol/game/server-to-client/NOTI-0x0294.md) / [NOTI-0x02A9.md](../../../protocol/game/server-to-client/NOTI-0x02A9.md) / [NOTI-0x02AA.md](../../../protocol/game/server-to-client/NOTI-0x02AA.md)：快速组队、候补目录与入口重进推送（均未合入主线）。

---

## 7. 代码落点与持久化

- **领域模型与契约**：
  - `Server/src/Dfo.Server.Data/Parties/PartyModels.cs`、`PartyLease.cs`
  - `Server/src/Dfo.Server.Abstractions/Parties/IPartyService.cs`、`IPartyLeaseService.cs`、`IAuraPartyTeleportDomainService.cs`
- **应用服务**：
  - `Server/src/Dfo.Server.Application/Parties/PartyService.cs`（含 `.Leases.cs`、`.HellInterest.cs`、`.AncientGateInterest.cs`）
  - `Server/src/Dfo.Server.Application/Parties/PartyModeRuleService.cs`、`PartyMemberStatusDomainService.cs`、`AuraPartyTeleportDomainService.cs`
- **协议切片与网络运行时**：
  - `Server/src/Dfo.Server.Protocol/Game/Party/`（`PartyRegistration.cs`、`PartyClientProjectionService.cs`、`PartyCommandSlice.cs`、`PartyNotificationSlice.cs`、`PartyNotificationStages.cs`、`PartyTownProjectionDelivery.cs`、`PartyRefusals.cs`）
  - `Server/src/Dfo.Server.Protocol/Game/GamePartyTransitionCommandHandler.cs`（离队/踢人/换队长与副本/塔退出联动）
  - `Server/src/Dfo.Server.Protocol/Game/GuildContents/AuraPartyTeleportSlice.cs`、`GameGuildPartyTeleportCommand.cs`
  - `Server/src/Dfo.Server.Networking/Runtime/A21UdpDiscoveryService.cs`（UDP `12311/12312` 探测）
- **持久化归属**：本域**无独占数据库表**。所有队伍名册、邀请、租约、光环传送确认窗与冷却均驻留进程内存；光环/公会传送落点复用城镇位置事务持久化，循环任务补接复用任务域持久化。

---

## 8. 已知边界与待决事项

1. **顶部队伍血条滞后（#106）**：`NOTI 0x0099` 当前读取选角时初始化的在线 HP 值，战斗受击后未刷新；且三人队原队长退出重建新队伍 ID 时，幸存成员新槽位建立后是否需全名册补发一次 `0x0099` 待实机验证。
2. **普通图击杀归属未贯穿结算**：`0x0027` 怪物死亡请求已解析实际击杀者字段，但普通结算尚未消费该字段，共享掉落默认归属仍取上报连接角色（实测击杀者与上报者可不同）。
3. **双弱入图血条复测**：两名虚弱角色同图入场时首房已补发各自 `0x0021`，但实机正文与顶部血条表现仍需单人/组队对照复核。
4. **跨网 P2P 与中继（#298）**：同机直连和直连候选失效时的原生 TCP 中继均已通过[双端实测](../../../Document/tasks/p2p-endpoints-relay-673/acceptance.md#本地实机记录)。异网与不同 NAT 组合待验证，未提供独立 UDP 转发服务。
5. **待补齐功能与未闭合协议**：
   - 快速组队（#402）尚未合入主线，仍缺成团至首房的 A21 实帧。
   - 普通队伍换位（`0x014F`）与预约退队（`0x02B4`）仅完成静态研究归档，未进入生产实现。
   - `Story` / `Cycle` 组队模式设置的完整 A21 原生 create/edit 实帧与不透明字节 `[3..7]` 语义仍未闭合。
   - 组队翻牌中途有人离场导致剩余全员已确认时，主动触发共同结果下行投影尚未接入离场路径。
