---
id: domain.party-p2p.p2p-and-companions
title: P2P 网络协调与托管 NPC / 志愿兵边界
layer: domain
domain: party-p2p
status: active
protocols:
  - CMD-0x0001
  - 0x0002
  - 0x000D
  - 0x0027
  - 0x002B
  - 0x0303
  - NOTI-0x0001
  - NOTI-0x000B
  - NOTI-0x001A
  - NOTI-0x001D
  - NOTI-0x0184
  - NOTI-0x019F
  - NOTI-0x02C3
code_roots:
  - Server/src/Dfo.Server.Data/Networking/A21UdpDiscoveryProtocol.cs
  - Server/src/Dfo.Server.Networking/Runtime/A21UdpDiscoveryService.cs
  - Server/src/Dfo.Server.Networking/Runtime/A21PartyRelayService.cs
  - Server/src/Dfo.Server.Protocol/Game/Party/A21PartyRelayProtocol.cs
  - Server/src/Dfo.Server.Application/Users/SessionEndpointPolicy.cs
  - Server/src/Dfo.Server.Application/Parties/PartyRelayAccess.cs
  - Server/src/Dfo.Server.Protocol/Game/Login/GameLoginCommand.cs
  - Server/src/Dfo.Server.Application/Parties/PartyMemberSessionEndpointSource.cs
  - Server/src/Dfo.Server.Protocol/Game/Party/PartyProtocolCommands.cs
  - Server/src/Dfo.Server.Protocol/Game/Party/PartyCommandSlice.cs
  - Server/src/Dfo.Server.Protocol/Game/Party/PartyNotificationStages.cs
  - Server/src/Dfo.Server.Application/Guilds/GuildVolunteerDomainService.cs
  - Server/src/Dfo.Server.Protocol/Game/GuildVolunteers
evidence:
  - Document/issue-673-p2p-static.md
  - eacd6d279731:Document/StoryPartyDungeon-20260914.md
  - Document/PartyStateAudit-20261016.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-组队与P2P职责审计-20261130.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-0x0184-room-members-p2p-static-investigation.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-pickup-action-p2p-static-investigation.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-服务端托管NPC志愿兵-联机验证.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/A21-假人单进程驱动-可行性原型.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/组队70差距修正方案-20261108.md
updated: 2026-12-13
---

# P2P 网络协调与托管 NPC / 志愿兵边界

本专题说明 A21 组队副本中 Game 服务端与客户端 UDP P2P 的职责划分、NAT 探测与端点投影规则、若干高频误读的静态逆向排雷结论，以及服务端托管 NPC、公会志愿兵与假人陪练的现行技术边界。

## 1. UDP 探测与端点投影

### 1.1 前置 NAT 探测（`A21UdpDiscoveryService`）

- 登录阶段的 `NOTI 0x0001` 向客户端通告两个 UDP 探测端口：`PortA = 12311`、`PortB = 12312`。
- `A21UdpDiscoveryService` 随 Networking 启动并绑定双端口，仅负责回答 `CNRDUdpIdentify` 的探测包（**不转发任何副本 P2P 流量**）：
  - `0x01`（BindingRequest）：从接收端口原路回复 7 字节响应（`0x02` + 4B IPv4 + 2B Port）。
  - `0x05`（ChangePortRequest）：从另一端口回复 7 字节响应。
  - `0x00`（KeepaliveRequest）：忽略。
- **字节序硬约束**：客户端 `CNRDUdpIdentify` 以小端读取 4 字节地址与 2 字节端口后再经 `htonl`/`htons` 存入映射地址。因此响应中的 IPv4 与端口必须按主机序（小端整数）写入，否则客户端会将源 IP 反转上报，甚至误判为多播地址。若服务端未监听 `12311/12312`，客户端探测重试耗尽会落入 `NatType=5`（Relay）并上报无效端口。

### 1.2 端点上报与广播投影（`0x0002` → `NOTI 0x000B`）

- 客户端完成探测后经 `CMD 0x0002`（`SET_UDP_IP_PORT`）上报动态 UDP 端口与地址。
- 原始报告、规范化 TCP 来源和允许发布的端点按 GameSessionIdentity 保存在同一条内存记录。未选角即可报告，退队保留，断线或顶号随在线身份移除。PartyService 只经当前在世界的会话查询发布值。决斗场和街头争霸共享同一读取边界。
- 发布策略见 `SessionEndpointPolicy`。同机回环沿用非零动态端口、NAT 0 和 MTU 1500。其他有效 IPv4 连接要求内外地址都是可用单播、端口非零、NAT 0–4 或 6、MTU 512/1024/1280/1472。通过检查即按报告原样下发两条候选，TCP 与 UDP 出口可以不同，端口变化无需配置。参数无效或 NAT 5 时撤回旧发布值，沿用缺失占位。
- 安图恩多人租约队有一项仅限回环连接的 [NOTI 000B 投影例外](../../../protocol/game/server-to-client/NOTI-0x000B.md)。当所有成员的当前 Game 会话都已取得当前监听的中继授权，采用测试网候选规避多开时的固定端口串队。端点存储不变，中继仍逐帧校验双方队伍。
- 客户端报告未经地址归属验证，队友可能向错误地址发起探测。发布值不证明 UDP 可达。中继单独校验来源、精确会话和当前队伍，转发只使用已绑定的 TCP 连接。
- **端点变更补发**：当角色已在真实队伍中且收到新的 `0x0002` 导致端点变化时，服务端向全队补发一次 `NOTI 0x000B`，避免成员在进图前仍持有占位端点（客户端 `0x000B` 处理幂等，在 `addPeer` 建立 P2P 时生效）。

### 1.3 原生 TCP 中继

- [A21 登录与中继帧](../../../protocol/game/server-to-client/CMD-0x0001.md)记录字段证据和未验证部分。直连与中继均由客户端探测，建连期间可以尝试中继，较小编号的直连可优先。高延迟自动切中继仍无证据。
- `A21PartyRelayService` 为 Game 组件内可独立配置的 TCP 服务，默认关闭。网络层管理监听、连接、读写超时与每个收件连接的串行写入。UDP 发现服务独立。
- 协议层的 `A21PartyRelayProtocol` 负责握手、帧头校验、目标解析和收发标识转换。应用层的 `PartyRelayAccess` 校验双方在线身份和同队关系。等待写入后再次验证授权，队伍或收发身份变化时丢弃该帧。中继保留直连地址和战斗载荷，退队不撤销有效的 Game 端点。
- `OnlineStateRegistry` 按登录会话和监听实例绑定临时标识，要求来源地址与 Game TCP 一致。身份撤销即不可路由，失效连接由网络层巡检回收。重启监听需要重新登录。没有数据库和历史统计。
- [配置、脱敏关联和双端验收](../../../Document/tasks/p2p-endpoints-relay-673/acceptance.md)。同机 A21 在直连候选失效时通过中继通关。直连正常时也观察到组队初期的双向中继帧，不能只凭首次转发判定战斗路径。

---

## 2. Game 服务端与客户端 P2P 职责矩阵

| 环节 | Game 服务端职责 | A21 客户端与队伍 P2P 职责 | 当前验证边界 |
|---|---|---|---|
| **建队与端点同步** | 校验会话、维护名册/槽位/队长，下发 `NOTI 0x0009`、`0x000B` 与 `0x001A`（主机槽位） | 建立队伍成员与 UI，将端点绑定到成员，按槽位管理 UDP peer 与可靠通道 | 同机双端建队、改设置、委任、离队与端点直连已实机通过 |
| **进图、切房与加载** | 冻结 `PartyKey` 与会话，校验准入与扣费，生成房间版本并**逐接收者编码 `START_MAP` 的本人 `participantSlot`**；逐成员校验加载完成 | 依据 `START_MAP` 槽位绑定本地角色对象，通过房间对象管理器与 peer 同步远端角色进房 | 双人普通图进图、切房与加载已通过；三人慢加载/断线恢复待补测 |
| **移动、施法与受击** | **不逐帧重放**同图移动与技能；仅处理影响副本进度与角色资源的业务结果 | 原生 UDP P2P 负责移动、技能（如 `USE_SKILL 0x19`）、怪物主控、受击与 `SET_HP` 传播 | 同机双端移动与空放技能已验证；玩家顶部血条与 `SET_HP` 消费链待闭环（#106） |
| **击杀、掉落与结算** | 校验副本与成员，对 `0x0027` 怪物死亡上报去重，推进清房/通关与经验/任务/掉落/拾取归属 | 客户端本地模拟战斗并上报怪物死亡（可由击杀者本人上报，也可由房主/队友代报） | 双端死亡结果同步已通；普通结算尚未将请求中的实际击杀者字段贯穿到默认掉落归属 |
| **放弃、掉线与打洞失败** | 拆除离开者会话与副本参与、处理惩罚与继任队长；接受副本内 `0x000D` 退队，保留幸存者副本实例 | P2P 打洞失败约 12 秒超时后自动发空 body `0x000D`；移除旧 peer 并重新选定怪物主控 | 房主放弃后队友留在同实例继续过图已有样本；三人活怪房房主硬断线的主控迁移待补测 |

---

## 3. 关键静态排雷结论

1. **`NOTI 0x0184` 不是房间成员/P2P 端点表（Confirmed static）**：
   - `NOTI 0x0184`（`Entrance Dungeon Info`）的两张短记录表写入与 `NOTI 0x001D START_MAP` 完全相同的房间 actor 与地面掉落容器，尾部仅有日志与窗口刷新，**无任何 P2P 建链动作**。真正的队伍 P2P 端点表是 `NOTI 0x000B`。
2. **地下城内“互相看不见”与 `START_MAP` 槽位绑定（Confirmed static）**：
   - `START_MAP` 尾部的 `participantSlot` 决定本地角色绑定（`slot != 0xFF` 绑定单槽；`0xFF` 遍历全部 8 槽）。组队进房时必须按接收者各自的冻结槽位分别编码 `START_MAP`，否则非队长端会按单人视图构造房间导致看不到队友与头像。
3. **队友拾取动作不走 P2P 同步（High static / Layer 1 Confirmed）**：
   - 拾取发送链对客户端 UDP 出站单例零引用，唯一网络输出是 TCP `CMD 0x002B`；`NOTI 0x0027` 观察者分支只做地面物归属/移除、特效与音效，不播放远端弯腰动画；角色通用状态通道 `SET_STATE(0x05)` 的全部已知提交入口均与拾取无交点。
4. **`NOTI 0x001A`（UDP 主机槽位）与队长提示耦合（Confirmed static）**：
   - 客户端按 `0x001A` 的单字节槽位查成员并触发“玩家[%s]被任命为队长”本地化提示；因此该槽位必须始终与当前 `LeaderMember.Slot` 一致，禁止发 `0xFF` 或写死 `0`。

---

## 4. 服务端托管 NPC、志愿兵与假人陪练边界

### 4.1 公会志愿兵与账号支援兵的联机实测边界

- **公会志愿兵（`CMD 0x0303` / `NOTI 0x02C3`）**：
  - 服务端可在隔离/常规角色表中登记无登录凭证、无客户端进程的托管 NPC 角色，并通过公会志愿兵租约下发给房主（房间加载时仅租约持有者收到带 NPC 资料的 `NOTI 0x02C3`）。
  - 联机实测确认：房主按原生支援键召唤后，服务端校验房间与租约、扣减出战次数并由**召唤方承担无色晶体消耗**；房主向队友 UDP 依次发送 `CONFIRM_USE_STRIKER`、`APPROVE_USE_STRIKER`、`USE_STRIKER` 三条可靠消息。
  - **已证实的可见性差异**：在活怪房中，队友端可以看到志愿兵造成的怪物受击伤害与随后的怪物死亡结果（击杀上报归房主），但**队友端未渲染出该公会志愿兵 NPC 的出场模型**（仅房主窗口可见），观察端 UDP 接收与对象创建路径仍待补证。
- **账号支援兵（`NOTI 0x019F`）**：
  - 普通非练习图入场时将本队有效账号支援关系聚合为 `NOTI 0x019F` 下发给每名参与者（要求候选角色满足职业 50 级且至少一觉等资格，详见角色域）。目前单人召唤已实测通过，组队双端召唤表现待补测对照。

### 4.2 假人 / 陪练单进程驱动的技术边界

- **直接调用远端角色施法不可行**：在双人基线实测中，房主侧的远端队友对象缺少私有技能管理器，直接触发施法调用返回失败且不会产生陪练名下的晶体扣费。
- **单进程驱动原型边界**：若要实现拥有普通队伍席位、但无独立 `DNF.exe` 进程的托管陪练，必须将三件事分层验证并闭环：
  1. **服务端轻量陪练会话**：沿用正常登录、选角、入队、房间加载与动作幂等结算流程，保证晶体消耗与击杀归属记在陪练角色名下，而非误扣房主库存。
  2. **房主侧执行器**：通过已验证的 A21 执行入口驱动陪练移动与原生技能，并随房间对象销毁自动失效。
  3. **跨客户端 P2P 观察一致性**：必须由独立真人观察员客户端验证起步、停步、技能动作与受击同步；仅房主本地画面变化不构成联机可行结论。
- 当前主干**不包含**生产级托管陪练或无头客户端驱动实现；上述边界仅作为后续扩展与可行性实验的约束基线。

---

## 5. 代码与证据映射

- **UDP 探测与端点投影**：
  - `Server/src/Dfo.Server.Data/Networking/A21UdpDiscoveryProtocol.cs`
  - `Server/src/Dfo.Server.Networking/Runtime/A21UdpDiscoveryService.cs`
  - `Server/src/Dfo.Server.Application/Parties/PartyMemberSessionEndpointSource.cs`
  - `Server/src/Dfo.Server.Protocol/Game/Party/PartyProtocolCommands.cs`、`PartyCommandSlice.cs`、`PartyNotificationStages.cs`
- **志愿兵实现入口**：
  - `Server/src/Dfo.Server.Application/Guilds/GuildVolunteerDomainService.cs`
  - `Server/src/Dfo.Server.Protocol/Game/GuildVolunteers/`
- **关联协议页**：
  - [0x0002.md](../../../protocol/game/client-to-server/0x0002.md)、[0x000D.md](../../../protocol/game/client-to-server/0x000D.md)、[0x0027.md](../../../protocol/game/client-to-server/0x0027.md)、[0x002B.md](../../../protocol/game/client-to-server/0x002B.md)、[0x0303.md](../../../protocol/game/client-to-server/0x0303.md)
  - [NOTI-0x0001.md](../../../protocol/game/server-to-client/NOTI-0x0001.md)、[NOTI-0x000B.md](../../../protocol/game/server-to-client/NOTI-0x000B.md)、[NOTI-0x001A.md](../../../protocol/game/server-to-client/NOTI-0x001A.md)、[NOTI-0x001D.md](../../../protocol/game/server-to-client/NOTI-0x001D.md)、[NOTI-0x0184.md](../../../protocol/game/server-to-client/NOTI-0x0184.md)、[NOTI-0x019F.md](../../../protocol/game/server-to-client/NOTI-0x019F.md)、[NOTI-0x02C3.md](../../../protocol/game/server-to-client/NOTI-0x02C3.md)
