---
id: arch.runtime-and-clock
title: 宿主运行时、执行器、时钟与周期规范
layer: architecture
domain: architecture
status: active
protocols:
  - 0x0001
  - 0x0003
  - 0x0004
code_roots:
  - Server/src/Dfo.Server.Host
  - Server/src/Dfo.Server.GameServer
  - Server/src/Dfo.Server.Application/Execution
  - Server/src/Dfo.Server.Application/Commands
  - Server/src/Dfo.Server.Application/Transactions
  - Server/src/Dfo.Server.Application/DomainEvents
  - Server/src/Dfo.Server.Application/Notifications
  - Server/src/Dfo.Server.Application/Scheduling
  - Server/src/Dfo.Server.Application/Initialization
  - Server/src/Dfo.Server.Application/Authentication
  - Server/src/Dfo.Server.Application/Channel
  - Server/src/Dfo.Server.Application/Dispatching
  - Server/src/Dfo.Server.Application/HttpOperations
  - Server/src/Dfo.Server.Application/Activities
  - Server/src/Dfo.Server.Application/Configuration
  - Server/src/Dfo.Server.Application/UsageQuotas
  - Server/src/Dfo.Server.Application/Benefits
  - Server/src/Dfo.Server.Application/GameplayParameters
  - Server/src/Dfo.Server.Application/Notices
  - Server/src/Dfo.Server.Application/Settlement
  - Server/src/Dfo.Server.Networking/Outbound
  - Server/src/Dfo.Server.Persistence/Database
evidence:
  - Docs/HostStartup.md
  - eacd6d279731:Docs/ClockService.md
  - Document/host-component-composition.md
  - Document/ChannelCatalog-20261010.md
  - eacd6d279731:Document/GameplayExecution.md
  - eacd6d279731:Document/EventsAndNotifications.md
  - Document/每日重置时间与周期计数.md
  - eacd6d279731:Document/DailyRefillSettings.md
  - eacd6d279731:Document/InitializationSettings.md
  - Document/login-session-lifecycle.md
updated: 2026-12-15
---

# 宿主运行时、执行器、时钟与周期规范

规范 `Dfo.Server.Host` 的单进程组件装配、启动与频道目录、`GameplayExecutor` 的作业调度与显式工作单元、领域事件与通知投影、统一时间与 06:00 游戏日切、每日补给/初始化配置及登录会话生命周期。

## 一、单进程组件组合与启动生命周期

`Dfo.Server.Host` 是唯一可执行程序与组合根，一次构建 Generic Host（无第二个 `IServiceProvider`、无内部 RPC），共享同一套 `Application` + `Infrastructure` + `Persistence` 服务图：

```text
Dfo.Server.Host（Content Root = 可执行程序目录，与 shell 工作目录无关）
├── Dfo.Server.HttpApi     （Kestrel、gate 路由 /api/gate/v1/*，由 LauncherAuth:Enabled 控制）
├── Dfo.Server.GmWeb       （GM 与玩家自助路由 /api/gm/v1/*、/api/player/v1/*，由 GmWeb:Enabled 控制）
└── Dfo.Server.GameServer  （游戏装配、PVF 预热、Networking + Protocol，由 Networking:Enabled 控制）
```

- **配置加载覆盖顺序**：`appsettings.json` → `appsettings.{Environment}.json` → 环境变量（双下划线 `__`）→ 命令行 → `experience.json`（平衡配置最后覆盖）。监听开关与地址仅在启动时读取，修改需重启。
- **开关组合**：`LauncherAuth:Enabled` 与 `GmWeb:Enabled` 任一开启才启动共同 Kestrel，二者监听独立端口、路由不跨端口。`Networking:UdpDiscoveryEnabled` 仅在游戏网络开启时生效；HTTP 开而游戏关时，gate 注册可用，status/login 返回 `503 service_unavailable`。
- **启动顺序**：
  1. 构建容器并校验配置（`ValidateOnBuild` / `ValidateScopes`）；
  2. `GameServer` 在 `IHostedLifecycleService.StartingAsync` 记录非敏感启动摘要并预热 PVF 内容（PVF 缺失允许启动、具体内容请求失败；存在但损坏或预热失败则直接中止启动）；
  3. 强校验必需频道脚本 `Channel:ScriptPath`（默认 `Resources/Channel/channel_info.etc`，路径不存在/非文件/为空均拒绝启动），读入只读内存快照；
  4. 启动 TCP/UDP、HTTP 监听；`ApplicationStarted` 后分别标记 HTTP 与 `IGameServerReadiness` 就绪；
  5. **有序停机**：`ApplicationStopping` 立即撤销就绪 → 停止接受新连接与 HTTP、停后台服务 → `GameplayExecutorLifetime` 排空生产者（拆除仍在线的连接并落库）→ 排空并停止执行器。

### 频道脚本目录与频道经验加成

- **全频道脚本目录**（`Channel:UseScriptCatalog=true`、`Channel:IncludePvpChannels=true`）：从 `channel_info.etc` 的 server 组 1 生成 28 个有效频道（普通/特殊 16 个：CH1/6/10–21/100/200；决斗 12 个：CH50–54 环境 24、CH60–64 环境 8、CH68/70 环境 13；跳过不被原生客户端接受的 raid type 32 CH201），端口按 `10000 + ID` 自动覆盖 `Networking:GamePorts`。关闭 `UseScriptCatalog` 可回退显式数组配置。
- **专属城镇**：决斗 town 10、CH200 town 19、CH100 town 17，不覆盖持久化旅店位置。
- **频道经验加成**：由 `channel_info.etc` 的 `[server]` 与 `[dungeon]` 段定义（如 CH10 `[granfloris]` 5%、CH11 `[sky_catle]` 5%），仅当前副本属于所连频道声明的副本组时发放，不写在 `experience.json`。

## 二、单一玩法执行器、事务与出站

### 统一调度入口（`GameplayExecutor`）

- **默认调度**。进程内共用一个 `GameplayExecutor`，默认由单消费者按 FIFO 逐个执行作业。生产者（薄 handler、定时源、事件订阅循环、HTTP/GM 路由、启动服务）只负责组装纯数据输入、经 `CommandBus.SendAsync`（协议）或 `SendInternalAsync`（带 `InternalCommandOrigin` 的内部命令）提交并等待。
- **禁止自建玩法锁**：串行完全由执行器保证（`LockRemovalSourceTests` 守卫）。执行器外开启写单元、登记发件箱或调用玩法写入口会立即抛 `GameplayOffExecutorException`；执行器内再次入队并等待抛 `GameplaySelfWaitException`。
- **请求上下文与调用链**：`CommandExecutionContext.Request` 仅属于本次作业（封闭状态：`ProtocolNonEffect` / `ProtocolEffectRejected` / `ProtocolEffectSelected` / `TrustedInternal`），严禁经 DI/静态/AsyncLocal 取回请求权限。调用深度上限 `GameplayCallDepth.Limit = 32`，超限拒入队并记录完整调用链。
- **口令哈希隔离**：密码哈希只经 `PasswordComputationLimiter` 在执行器外计算，结果作为作业输入传入。

### 可选的频道和房间分流

`Gameplay:Partitioned` 默认为 false。开启时 `Gameplay:TownWorkers` 默认 2，`Gameplay:RoomWorkers` 默认 4，各允许 1 到 64。与 `Database:BufferedWrites` 同时开启会拒绝启动。修改数量前须正常停服。每条队列只有一个异步消费者，工作线程可以在异步等待后改变。所有队列共享原有作业边界、取消机制与事务规则。

- `GameplayWorkers` 在统一入口依次决定归属。城镇按监听端口已解析的频道号取模，映射未登记时用监听端口。战斗按整场实例 GUID 的哈希取模，身份还包含玩法种类。换图保留归属。决斗使用房间 GUID。无游戏连接的事件、定时器和管理任务默认在全局入口独占执行。有连接的独占作业仍按当前归属排队。
- 未启用固定投递实验时，`GameplayAccess` 默认独占，调度器等所有已发作业完成才开始独占业务，直至该作业退出才处理新输入。仅城镇移动、已换图的普通地下城加载完成以及地下城击杀和拾取有并行许可。默认击杀与拾取共用一个写入顺序，可以与其他队列的本地操作重叠。启用下述房间写入实验后，已换图且无配额的普通地下城可跨队列并发处理击杀，同一队列保持先入先出。拾取和其他战斗写入仍等待此前各队列的击杀完成，后续击杀也等这些写入完成。首次加载涉及公会等事务，仍独占。新增并行许可前必须核查共享容器、投影、出站、跨角色影响和失败路径。
- 选角绑定、精确离开、副本参与和决斗座位变化只在实际应用时登记到当前作业。`GameplayOwnership` 在发件箱交付前冻结旧写入权并一次接受整批，常规路径在同一调用内完成冻结与接收。转移的内容是不可变路由和代次，原有角色、物品和事务对象不跨作业复制。换房只改变普通图加载资格。提交后的投影失败仍需更新归属。并行作业意外修改归属时停止接收新作业，禁止继续使用可能过期的目录。
- 协议输入在入队时捕获代次。迟到的旧移动丢弃。同一选角会话从副本回到城镇后的离场确认交给原 EPLP 规则。其余过期输入经作业失败路径关闭来源连接，禁止在新场景重放。断线、顶替和可靠事件继续走有序独占入口，按精确会话复核。
- 停服时先排空入口，再等待分区退出。Information 日志中 `Gameplay partitions` 给出总作业数、允许并行数、同时在执行中的作业峰值、归属版本变化、过期输入、迟到回城确认及各队列累计时间。队列计数依次为全局、城镇、房间，场景计数依次为城镇、普通副本参与、幻影塔、领主塔、决斗。峰值包含异步等待，不能解读为 CPU 核心利用数。验证依据见[任务契约](../../Document/tasks/room-ownership/TaskContract.md)。

#### 固定投递实验

`Gameplay:FixedWorkers` 默认关闭，要求同时开启 `Gameplay:Partitioned` 和 `Database:RoomWrites`。正常停服后关闭本开关即可退回原分区路径。

- 入口按固定映射选队列。无冲突的指令直接投递，有前置依赖的指令登记投递顺序后继续读入。业务只在单消费者队列运行。作业开始前复核会话代次。全局独占仍须等所有先前作业完成，后续指令不可越过。监测排队须覆盖从入队到业务开始的完整时段，含依赖尚未满足的时间。
- 固定投递下，房间机关通知按副本实例 ID 进入对应队列，等待先前回城交接发布，再复核副本、房间版本、机关状态和接收会话。机关扫描仍全局独占。仅在有关机关的就绪、清场、换房及移除时唤醒，空投影直接沿用扫描得到的下次期限。
- 已换过房的普通无配额副本允许再次换房时与其他队列的普通击杀、换房重叠。换房沿用同一个 RunId 并保留成员、房间版本和疲劳扣除校验。首次换房、塔及未核准的命令保留原保护。拾取仍与各队列击杀、换房和普通回城有写入顺序。
- 具备上述资格的 EPLP 离场预留来源和目标队列。归属目录每次只有一个发布者。结束副本后冻结受影响成员，目标城镇队列接续原命令、登记城镇投影并在交付发件箱前一次发布归属。源队列可以执行其他副本的指令。原队员的迟到输入在发布后复核。跨队列延续保留同一命令作用域，不携带未提交事务。停服先排空交接再关闭队列，`townHandoffs` 统计已投递的交接次数。

#### 按副本保序的执行分区实验

未配置 `Gameplay:OwnerWorkers` 时沿用原调度。试验时要求开启 `Gameplay:Partitioned`、`Gameplay:FixedWorkers` 和 `Database:RoomWrites`，关闭 `Database:BufferedWrites`。两个 worker 数配置均可省略，指定时只能是 2。停服排空后移除 `Gameplay:OwnerWorkers` 可回退至旧固定队列。

- `B` 由一个玩法分区执行全部命令，回城在本分区完成。`C` 的两个城镇分区由频道号选定，两个副本分区由整场 RunId 选定。分区是逻辑执行权，异步恢复时线程可以变化。日志 B 只用 0 号，C 使用 1、2 和 3、4 号，无来源独占作业也复用 1 号。
- 同场成员、房间投影及离场共享同一个前序作业。独占作业收齐所有未完成的副本和城镇作业。普通回城保留来源副本及目标城镇直到发布，C 仍由目标城镇接续。拾取仍等待先前的击杀、换房及回城。未核准的业务继续独占。
- 只有允许局部执行的副本作业可在等待首次 SQLite 写许可时让出执行权。同场后续作业仍被挂起。取消或异常也先取回执行权再走清理。许可到达时分区仍忙则先归还许可，重新进入分区再申请。业务中的一般异步等待不会自动放行。
- 当前仍在作业内提交，选角及可靠事件仍有共享屏障。峰值包括等待中的作业，详见[阶段契约](../../Document/tasks/owner-workers/TaskContract.md)。

### 显式工作单元与领域事务

- **无自动事务**：每段事务必须通过具名 `CommandWorkUnitDeclaration`（`WriteAsync` / `ReadOnlyAsync`）显式划分，并声明真实保护参与者（精确会话/物理连接）。禁止嵌套 dispatch。
- **单可失败提交者**：事务参与者按 identity 去重，执行 `全部 Prepare → 唯一 CommitCanFail Commit → 其余 Commit`；一次事务只允许注册一个 `CommitCanFail` 参与者。
- **SQLite 一库一参与者**：identity 为连接字符串，物品、角色、任务、暗骑页是同一 SQLite 参与者的四个 `ISqliteStoreFacet`，同一事务内可互读未提交写。
- **结果语义**：`Committed`、`ConfirmedRollback`、`Uncertain` 三态分明，不得由 `IsSettled` 推断成功。提交后编码失败、scope 释放失败、未请求取消或结果不明时，默认保护已声明参与者并关闭精确来源连接，不追加失败 ACK。

### 会话生命周期协调

- **选角进入（`SessionEntryCoordinator`）**：准入与预检完成后再处理顶替（先在独立单元完成旧会话离开）；选中后以一笔发布前写事务运行快照前参与者（含普通每日补货）、读取快照、运行快照后参与者并组帧，提交后按 `SessionEntrySlots.Ordered` 登记帧并发布进入世界；发布后由槽位声明后继独立写事务（如在线补票）。事务栅栏禁止参与者私开事务。
- **选角快照与城镇可见性**。加载技能明细之前先检查账号是否持有已失效且无有效替代的提前学习权益。需要修正时仍按原事务核对归属、技能上限和免费技能，再读取选角快照。选角本人收到完整城镇名册，原地观察者只收到新到角色及其外观。显式重建名册继续按接收者计算。
- **会话离开（`SessionDepartureCoordinator`）**：断线、回选、顶替、幽灵清理统一调用 `ICommandSessionDeparture`。先采样全体参与者与受影响会话，再按槽位执行（运行态槽不开事务，持久槽各自提交），固定尾步清理活动占用、运行态与选中身份。持久结算结果不明时经 `SelectedSessionSafety` 隔离并关闭物理连接。

### 发件箱、发送端与幽灵清理

- **作业发件箱**：CMD 经 `IGameCommandOutbox` / `ICommandMessageOutbox` / `ICommandProjections` 登记即同步编码（不等网络）；随单元提交保留或随回滚丢弃，作业结束后按登记顺序交给 `OutboundSender`。
- **发送端（`OutboundSender`）**：每连接独立发送队列；支持必达（`Required`）与尽力（`BestEffort`）及跨连接有序组。超限即关连接并丢弃余下条目，**无重试**：
  - `OutboundLimits.DeliveryTimeout` = **2 秒**
  - `OutboundLimits.OrderedWaitLimit` = **2 秒**
  - `OutboundLimits.QueueByteLimit` = **1 MiB**（按编码后字节计），取值依据见下文[选角出站上界](#选角出站上界)
- **城镇观察者**。一次投影中内容相同的角色增量和位置更新可复用同一份编码，按端点种类隔离，调试逐帧日志开启时禁用。仍逐人校验精确会话、登记发件箱和汇报发送结果。只有其他角色的普通位置帧可在同一物理连接内按原序合发，窗口目标 24 ms，每组最多 32 帧。本人确认、动作、其他消息、有序组和关闭请求会先冲刷该连接待发帧。停止时冲刷剩余帧。
- **幽灵会话发现与清理**：出站登记冻结精确会话与槽位代次；发件箱 `Complete` 发现代次失配或传输缺失时登记至内存信箱，`GhostSessionSweep` 在执行器外合批（首次立即，后续间隔约 3 分钟）提交 `SweepGhostSessionsCommand` 复用离开流程。
- **TouchSocket 4.3.1 兼容接缝**：无监听启动后再 `AddListen` 避免 Accept 竞态；`OnTcpClosed` 先等 transport 收发任务结束再清理回池；有序关闭通过 `UnsafeAccessor` 避免 TouchSocket 默认 `Socket.Close(0)` abortive close（Windows 用 `Shutdown(Send)` + `CancelIoEx`，Linux/macOS 用 `Shutdown(Both)`，总期限 2 秒）。升级 TouchSocket 时必须完整重验此接缝。

### 选角出站上界

`QueueByteLimit` 须不小于单个 CMD 给单个连接登记的最大出站量的两倍。最大的是 SELECT_CHARACTER 在各增长列表都取容量上界时。口径：一次选角给请求者连接登记的全部帧，每帧含 15 B 帧头，不含步骤栅栏应答 CMD `0x04DD`。

- **当前值**：70 种帧的最大 body 合计 470,522 B，最多 238 帧，470,522 ＋ 238 × 15 ＝ 474,092 B（`OutboundLimits.SelectionOutboundBound`）。两倍为 948,184 B，比 1,048,576 B 少 100,392 B。新号实测 39,302 B。
- **逐帧输入**：每种帧的新号实测值与上界由 `OutboundQueueLimitTests.Selection` 固定，测试同时校验合计和两倍关系。改动下表的容量规则或编码时同步改这张表。

主要增长项（路径相对 `Server/src/Dfo.Server.Protocol/Game/`，未写前缀的服务名在 Application／Abstractions 下）：

| 帧 | 公式 | 容量上界与出处 | 最大 body | 性质 |
|---|---|---|---:|---|
| 0x000D ×6 | Main 5＋101(14＋N)；Avatar 5＋131N；个人仓库 5＋101N；Pet 3＋101N；账号仓库 9＋101N；GuildMedal 3 | Main 349 实格＋3 货币＋11 共享材料；Avatar 210；个人仓库 200；Pet 240；账号仓库 120（`InventoryCapacityDomainService`）；编码 `GameInventorySnapshotCodec`、`GameInventoryDelivery` | 120,763 | 确定 |
| 0x00AC 1→34 | 批次帧 1 ＋ Σ块(1＋8m)，每块 ≤255 | PVF 带 `[cool time]` 的 stackable 8,334 个（`StateSynchronization/ItemUsageProjection.cs`） | 66,706 | 保守 |
| 0x01C7 | 1＋4＋文本 | 文本 ≤65,536（`ClientSettingsDomainService`） | 65,541 | 代码上界 |
| 0x0061 | 6＋Σ摘要(≤166)＋Σ正文(≤563) | 摘要数 u8 ≤255，每页 20 封（`MailboxQueryDomainService`） | 53,596 | 保守 |
| 0x000E | 3＋101n | 每日补给只进普通背包 349＋11＝360 | 36,363 | 保守 |
| 0x0164 | 4＋30,000，固定 | — | 30,004 | 确定 |
| 0x0002 ×4 | 子类型0 161＋名字＋23×外观；子类型1 321＋装备＋3×技能；子类型6 25；名册 18＋Σ(58＋名字＋23×外观) | 名字 ≤18 B、外观 ≤15 件、32 装备槽合计 3,428、每页技能 ≤204、账号 ≤32 角色（`CharacterCreationRuleService`、`DrawnAppearance`、`CharacterSkillRuleService`） | 19,012 | 技能页保守 |
| 0x0111 | 8＋64×273 | 好友 64 名，名字取 255 B | 17,480 | 保守 |
| 0x0015 ×2 | 每帧 3＋2q | quest.lst 3,441 个任务 | 13,770 | 保守 |
| 0x0166 ×5 | 5×35＋26N | 称号簿 80＋170＋50＋100＋100＝500（PVF `etc/titlebook.etc`） | 13,175 | 确定 |
| CMD 0x0078 | 2＋64×37 | 黑名单 64 名，名字 ≤30 B | 2,370 | 保守 |

- **按保守值计的项**：CMD 0x0004 premium 数（取 u8 上限 255）、0x0015 可接任务数（3,441）、0x0013 与 0x0002 子类型 1 每页技能数（204）、0x00AC 冷却条目（8,334）、0x021E 次数限制条目（362）、0x03C1 租赁件数（272）、0x0061 摘要数（255）、0x000E 补给条目（360）、0x01C7 文本长度（65,536）。第二帧 0x0015 未定位到产出点，按第一帧同上界计。
- **未计入：无生产写入方的列表**。0x015F、0x00AE、批次 0x00AC、0x00FB×2、0x0158、0x00CD、0x0286、job 9 的暗骑连招 0x01C0 取实测值，只有遗留导入或直接写库才会放大；最大的是 0x01C0（多 1 帧，2 页 × 64 KiB）与 0x0286（u32 计数，只受 1 MiB 帧长约束）。宠物名牌文本由改名（`RENAME_CREATURE` 0x0064）限 ≤12 B，同样只有导入或写库才会超过。
- **未计入：人群项**。登录落点总是城镇到达门，到达门不共享在场（`EntryPlacementRuleService`），所以选角发布时不规划城镇在场快照；PvP 频道的大厅快照可达。城镇人数没有代码上限，`MaximumUsers` 只写进频道信息回包。按每名他人的上界：

| CMD | 固定部分 | 每名他人 | 不超过半个队列（524,288 B） | 超过 1 MiB 的他人数 |
|---|---:|---:|---:|---:|
| 选角（PvP 频道） | 474,092 ＋ 18 ＋ 521 ＋ 17 ＝ 474,648 | 521（大厅快照，`SupplementalSynchronizationCodec`） | ≤95 人 | 1,102 |
| 城镇换区 `SetUserArea` | 52 | 926：0x0002 子类型 0 539 ＋ 0x0165 18 ＋ 0x0017 25 ＋ 0x0018 8 ＋ 队伍名单帧 80＋标题 ≤256 | ≤566 人 | 1,133 |

队伍标题上限 256 B 是服务端策略（`SetPartyInfoDecoder.MaximumTitleBytes`），没有客户端上限证据。超过 1 MiB 时发送端关闭该请求者连接，不拖累执行器与其他连接。

### 可选的分级持久化

**房间写入实验**。仅在 `Gameplay:Partitioned=true` 时可开启 `Database:RoomWrites`，默认关闭，与 `Database:BufferedWrites` 互斥。要求单进程独占 SQLite 写入，切换前正常停服并确认排空。普通地下城非 Boss 房、无配额且无特殊通关条件的击杀可暂存同级经验与无投递击杀事实。技能保持即时写入。异常停机可能丢失未刷新的经验和事实。

- 每组待刷批次不可变，新版本包含尚未提交的旧修改。上限与下方写缓冲一致。后台每 250 毫秒尝试写入最早的至多 32 组，数据库写入繁忙则让给前台。时间是尝试间隔，不保证最坏延迟。后台失败保留批次并记录错误，停服先停止后台服务，再排空玩法和剩余批次。
- 玩法写事务在读待刷批次和 SQLite 快照前取得同一库的写入权，提交发布或回滚善后后释放。跨房间作业可以重叠，写事务仍逐笔处理。后台只写已提交批次，与玩法共用同一写入权，写入成功后才移除对应版本。
- 可靠事件、升级及资产变化在原事务内落库。普通换房、拾取、离场等持久操作会带上角色所属的整组待刷修改。Boss 房和条件通关图直接写入。击杀、破坏物件、拾取共用的通关入口在开放结算和秘密商店前核对全部参与者，若仍有待刷批次则等待写入成功，失败不开放。

**连续击杀内存结算实验**。`Database:MemoryKills` 默认关闭，仅在 `Database:RoomWrites=true` 时可用。仍然使用玩法工作单元、死亡声明和提交前复核。命中后数据库参与者只发布待刷内存变更，无需打开 SQLite 连接或取得写入权。

- 只允许单人普通图。上一击必须经完整规则结算或从同一批次延续，有正的同级经验和一条无投递的击杀事件，无额外 SQL 变更。记录角色会话、副本、房间版本、怪物特征、经验明细和回包所需字段。只在同一 UTC 秒内沿用。携带任务、有公会、账号有增值服务记录或库中存在活动配置时保守禁用。成长武器即使满经验也不复用。
- 当前击杀须为同类普通怪，无直接任务物品、特殊增益或入口条件。重新判断升级、溢出和清房；遇到任一情况走完整结算。每次用当前怪物的预生成掉落和独立死亡声明。相同的无订阅事实使用新的事件 ID、批次 ID 和发生时间。
- 快照只属于原待刷批次。关联操作落库、离场或后台刷写会一并移除。账号服务、公会成员、任务、每日挑战或活动配置相关表发生写入时，数据库更新回调使之前的快照失效。新增击杀规则、动态增益或订阅条件时须重新核对复用范围。
- 同一房间顺序提交。取用待刷批次时暂时占用它，后台跳过占用中的批次。通关检查若发现批次仍被占用或已换版则拒绝开放。回滚释放占用，保留原经验和事件。异常停机的丢失范围沿用房间写入实验。

**共享写会话实验**。`Database:Session` 默认关闭，可与上面两个实验组合。开启后同一数据库文件的全部用例共用一条常驻连接，依次使用。用例取得会话闸门后在外层写事务里开保存点，提交时释放保存点，回滚时退回保存点。释放后的修改立即对后续用例可见。外层事务按批提交：会话空闲 5 毫秒（`Database:SessionIdleCommitMs`），或批次开始后满 500 毫秒（`Database:SessionMaxBatchMs`）。默认 `synchronous=NORMAL`，批次提交只写 WAL 不做 fsync；`Database:SessionFullSync=true` 改为每批同步。

- 写连接不做检查点，检查点由后台连接在独立任务上执行，不推迟批次提交。连续 1 秒没有提交（`Database:SessionCheckpointIdleMs`）后执行 PASSIVE 检查点，让数据库文件追平。
- 忙时只在 WAL 超过 256 MiB（`Database:SessionWalLimitMiB`）时处理，每 2 秒最多一次。上限越大，尖峰期间积压在 WAL 里、留到之后写入数据库文件的量越多。写入不停时，普通检查点只能拷贝开始时已提交的部分，永远追不完；而 SQLite 只在一次完整检查点之后才从头复用 WAL，所以尖峰持续多久 WAL 就涨多大。处理分两步：先在不停写入的情况下拷贝大部分内容，再在两个批次之间短暂拿住闸门拷完剩余部分，让下一批从 WAL 开头写起。停顿时长取决于第一步期间新提交的量。
- 尖峰期间数据库文件落后，压力过去后追平。停服时提交剩余批次，并用 TRUNCATE 检查点清空 WAL。
- 只读用例也要取闸门，因为它们共用同一条连接。语句按调用点（语句文本、委托方法或源码行）缓存，复用预编译结果。
- 单个用例的原子性不变，持久性变弱。已回报成功的用例，如果进程在批次提交前退出，修改会丢失；丢失窗口不超过一个批次间隔，掉电时还会丢失尚未同步的 WAL。进程存活时不允许丢掉已释放的修改（批次提交失败，或 SQLite 自动回滚整个事务），因为内存状态已经前进；会话此时调用 `Environment.FailFast` 停止进程。
- 延迟外键只在外层提交时检查。所以释放保存点前要检查未解决的延迟外键：有则退回保存点，按该用例提交失败处理，不连累同批其他用例。只有回滚用例的批次会立即结束外层事务，不再占用写锁。
- 结算在处理保存点之前失败的（如未准备就提交），先退回保存点再归还闸门。只读用例在没有未提交批次时开延迟读事务，各语句共享一个快照，期间以 `PRAGMA query_only=1` 拒绝写入。
- 要求单进程独占写入。外部连接只能读到已提交的批次，外部写入会等到会话写锁释放。
- 开启写会话后，分流和房间写入不再带来吞吐。1280 人对照中，B、C 和不开分流、房间写入、内存击杀的单队列都完成全部计划负载（约 2266 ops/s），单队列的 P95 为 151 ms，B、C 分别为 188 ms 和 196 ms，进程 CPU 也最少。单队列执行时间约占 78%，是下一道上限。

`Database:BufferedWrites` 默认关闭。仅限同一 SQLite 数据库由单个进程的玩法执行器独占写入。开启时，仓储读取合并事务内修改、已提交待刷批次和 SQLite。进程外直读只能看到上次落库结果。禁止并行写库，切换开关前正常停服并检查刷新是否成功。

| 变更范围 | 提交与刷新 |
|---|---|
| 默认，包括资产、任务、跨级、洗点和有投递的事件 | 原 SQLite 事务立即提交，关联角色的待刷批次一起提交 |
| 普通 PvE 技能纯加点 | 目标 5 秒内到期。保留方案、槽位和旧等级，后续操作先检查旧值并写入 |
| 同组普通击杀的同级经验和无投递的击杀事实 | 目标 60 秒内到期。累计经验合并，事实逐条保留。队员集合变化时整组刷新 |

- 协议工作单元显式声明许可。持久化层在事务内暂存修改。出现其他 SQL 行变更、可靠事件、升级或同批事实达到 128 条即直接落库。最多跟踪 4096 名角色，容量不足时走立即提交。
- 组件共用数据库参与者。SQLite 成功提交后才发布新批次或清除旧批次，回滚保留原批次。先前的待刷值与磁盘发生冲突时拒绝覆盖。已有角色显示和点数缓存仅用于派生结果，待刷技能不复用磁盘版本的点数。
- 每秒经执行器检查到期批次，按首次暂存时间计龄。到期刷新共用一个事务，失败时整批留存到下次重试。离开角色触发关联刷新，正常停服在执行器停止后排空。调度延迟或存储故障可能延长窗口。进程崩溃会丢失尚未落库的经验、技能和对应无投递事实。现阶段没有独立恢复日志。
- 实现入口为 `BufferedPersistenceRegistration`、`SqliteWriteBuffer` 和 `SqliteDatabaseParticipant`。范围与验证见[分级持久化任务契约](../../Document/tasks/tiered-persistence/TaskContract.md)。

## 三、领域事件与通知投影

领域服务经 `IEventService` 发布事实，严禁业务组件直接依赖 `INotificationBus`：

| 入口 | 语义与事务边界 | 典型用途 |
|---|---|---|
| `EnqueueAsync<TEvent>` | 在当前可写事务内落库事件与匹配订阅的 `delivery`。开启分级持久化时，仅普通击杀中无投递的 `character.monster-defeated` 可随经验延期，跨批次按发生时间判断先后；提交后唤醒，回滚不投递 | Reliable 订阅（独立事务消费、幂等完成、失败退避重试）与 LiveOnly 订阅（仅本进程新鲜事件、失败不补播） |
| `DirectAsync<TEvent>` | 不入队、继承调用方当前事务，同步等待运行时订阅者 | 同事务扣次订阅、马战阶段变化 |
| `ProjectAsync<TNotification>` | 在当前作业内即时组装协议投影并登记发件箱；**禁止在未提交可写事务内调用** | 登录、队伍、库存等即时投影 |

- **受众以角色表达**：`NotificationAudience` 隔离领域与连接，领域服务不得为扇出通知去查目标角色的 `ConnectionId`（操作主体自身离开通知除外）。通知处理器只读，仅允许注入 `*DomainService`（由 `NotificationHandlerArchitectureTests` 守护），且必须在 `ProtocolModule` 注册并加入 `AddNotificationCatalog`。
- **持久化事件的关注条件**：注册时默认接收该类型全部事件。需要按内容选择时，多个订阅共享同一个静态 `DomainEventKey<TEvent, TKey>`，在 `AddDomainSubscriber` 上用 `interest: key.In(...)` 声明值集合。启动时建立类型和字段值索引，发布时每个共享键只提取一次。同一订阅的多个值是并集，复合条件用元组或分类值表示。键只能读取事件本身的稳定事实，不查数据库或可变角色状态。无法证明可以跳过的事件保留全类型订阅，消费端仍验证业务条件。
- **发布前的目标复核**：静态键匹配后，订阅可通过 `mayDeliver` 在发布事务中只读复核。依赖规则目录的复核只在已加载且不可变的目录能排除目标时省去投递，未加载时保留订阅，避免发布方触发消费者的资源加载。物品变动检查本批全部模板 ID，缺少 ID 时保留原投递。普通任务材料按全目录取并集。每日挑战对角色主背包进一步按当天第 4 组收集物品筛选，提交后才可复用分配结果。缓存按角色和游戏日验证，冲突回读，进度归零仍关注材料减少。共享材料保留全目录判断。地图通关事实在产生时记录镜像模式，明确非镜像的跳过镜像任务投递，模式未知时保留。成就击杀复用贡献规则。每日击杀只检查事件所属游戏日已经分配的目标，不缓存角色状态。未初始化、跨日待重置、缺少任务定义或需按角色等级判定的推荐地下城保留消费端复核。托管活动通关进度按[活动有效期](../domains/activities/README.md)投递。已持久化的投递不再调用此条件。
- **投递与唤醒**：即使未命中订阅也保留事件。只为命中的订阅生成投递记录，同一事务内对订阅组取并集，提交后每组唤醒一次，回滚不唤醒。合并信号不合并可靠投递。启动恢复、到期重试和定时扫描仍覆盖每个订阅组，已有投递按落库的订阅 ID 处理，不重新套用发布时的关注条件。
- **即时通知排队**。每个订阅组只有一个生产者。次数变化通知可立即按到期顺序预排至多 32 条，其他 LiveOnly 组在首条已等待有效期的十分之一（默认 3 秒）时才使用同样的窗口。每条仍经独立独占命令、事务和发件箱处理，等待本窗口全部完成再提交下一组。可靠订阅继续逐条等待，原有效期、失败处理和去重键不变。
- **唯一通关领域事件**：`DungeonClearSettled`（`dungeon.clear-settled`）在通关发放事务内记录，每日挑战与各托管活动通过 `ManagedEventClearProgressSubscriber<TEvent>` 独立事务幂等消费。
- **离开通知段序**：`SessionDepartureNoticeSegments.Ordered` 依次为 属主必达段 → 专家商店访客 → 城镇同区 → 队伍 → 攻坚 → 对话 → 好友 → 最近队友 → 公会 → 通用段（仅属主段 `Required`，其余 `BestEffort`）。

## 四、统一时间、每日重置与调度原则

- **时间来源**：全仓严禁直接读系统墙钟做业务判断，统一注入 `TimeProvider`。
- **唯一游戏日切（`Game:DailyResetTime`）**：默认 **`06:00:00`**，业务时区固定为北京时间 **UTC+8**（唯一定义于 `IDailyResetRuleService.BusinessOffset`），范围 `[00:00:00, 24:00:00)`，启动快照读取。所有每日业务统一按此日切，**无零点换日例外**：
  - 时间戳计数（契约、权益、消耗品等）：调用 `IDailyResetRuleService.PeriodStart` / `IsCurrentPeriod`，`character_daily_counters.last_consumed_at` 存 UTC Unix 毫秒；无行、跨周期或未来时间视为 0 且读时不写库，写时带先前值/时间戳防并发覆盖。
  - 日期键账本（镜像、异界、两塔、每日补给、NPC 每日限购等）：统一用 `IDailyResetRuleService.PeriodDay(now)` 取游戏日（06:00 前仍属前一天）。
- **定时调度与“非权威时钟”铁律**：本仓后台定时任务位于 `Server/src/Dfo.Server.Application/Scheduling/`（`ScheduledTaskHostedService` 合并 hosted tick 并以 typed Internal CMD 入队；旧文档 `eacd6d279731:Docs/ClockService.md` 中的 `ClockService` 属于参照服 `ServerS4A21`，本仓无此类型）。但其核心设计原则在全仓严格生效：
  1. 定时任务只做在线提醒、巡检或短时会话推进，**绝不作为奖励、次数、货币、期限或每日重置的唯一真源**；
  2. 任何接入定时器的功能必须满足：**即使时钟一次都没响，玩家登录、进本、使用或查询时通过持久化时间戳/期号惰性结算仍完全正确**；
  3. 停机或卡顿期间错过的时间点不补触发，连续错过合并为一次；回调必须校验当前精确会话/代次并幂等。

## 五、每日补给、初始化配置与登录会话

### 每日补给（`DailyRefill*`）

- **配置链**：GM Web → `DailyRefillConfigurationDomainService`（持久化 `daily_refill_settings` + 乐观版本 + 同事务审计）→ `IDailyRefillConfigurationRuleService` → PVF（`etc/chn_server_limititemusageinfo.etc` `[refill item]`，不修改 PVF；自定义规则可覆盖同物品 PVF 规则）。
- **发放口径**：普通补给在角色每个游戏日首次成功入场（发布前 `DailyRefillEntryParticipant`）尝试一次，支持「存量补齐」与「增量发放」，放不下经统一物品派发转邮件（邮箱待领计入存量）；记录在 `character_daily_counters`（`daily_refill_attempt` 与 `pvf_daily_refill_item_<id>` 按日期先后比较）。
- **在线补票**：牛头怪乐园门票（`690001556`）等独立周期门票经 `AddOnlineTicketRefill<TRefill, TRule>` 注册，兼顾 06:00 在线定时补发与选角发布后补检（按陶之王国 → 南部溪谷 → Boss 塔顺序）。

### 初始化配置（`InitializationSettings`）

- 账号注册与创角通过 `IInitializationDomainService` 在创建事务内读取 `initialization_settings`（`kind` 仅 `account` / `character`，独立乐观版本 + 同事务审计）并调用统一资产服务赋予；任一步失败整体回滚新身份与资产，不回填历史账号/角色。

### 登录会话与 TCP 生命周期（`LoginSessionRegistry`）

- 启动器 HTTP 登录签发内存中保存摘要的 6 位数字 `mId` + 32 位十六进制 `ticket`（关联稳定 `AccountId`，不写 SQLite，进程重启即失效）。
- **首次接入有效期**：默认 **1800 秒**（`LoginSession:InitialLifetimeSeconds`）；Game `LOGIN`（`0x0001`）提交后绑定连接并解除首次截止。
- **断线重连宽限**：当前绑定连接断开后启动默认 **300 秒**宽限（`LoginSession:ReconnectGraceSeconds`），换频道可交接同一凭证并异步清理旧连接。
- **撤销**：新密码登录替换旧凭证并关闭旧连接；`EXIT`（`0x0003`）撤销当前连接凭证但仍回 ACK 以保留客户端退出 flush；`LoginSessionMaintenanceService` 每 30 秒后台清理过期条目，校验本身不依赖后台循环。

## 六、Application 层基础设施与跨领域支撑目录

除上述执行器、事务、事件、调度、初始化与认证主干外，`Server/src/Dfo.Server.Application/` 另有 10 个支撑型目录服务于全服协议派发、频道目录、活动互斥、周期配额、全局增益与跨领域结算：

| 目录 | 核心类型 | 职责摘要 |
|---|---|---|
| `Channel/` | `ChannelContentRuleService`、`ChannelDirectoryDomainService`、`ChannelEntryDomainService` | 解析 `channel_info.etc` 频道脚本、向客户端生成频道目录列表、解析监听端口对应的频道身份与专属城镇。 |
| `Dispatching/` | `MessageHandlerRegistry`、`NetworkMessageDispatcher`、`NetworkConnectionLifecycleDispatcher` | 维护入站协议到 `ProtocolCommand` / `Telemetry` 的路由注册与启动校验，并将网络帧和连接生命周期事件派发至执行器。 |
| `HttpOperations/` | `HttpOperationCommand`、`HttpRouteReply`、`FailedHttpInputCommand`、`HttpOperationWork` | HTTP/GM 路由接入 `GameplayExecutor` 的统一命令基座，保证所有 HTTP 业务操作（含入参解析失败）均以单条内部 CMD 走统一工作单元。 |
| `Activities/` | `CharacterActivityStore`、`ActivityAdmissionTable`、`CharacterActivityReading`、`PartyAdmissionDomainService` | 维护在线角色/精确会话的活动占用位（副本、塔、决斗、个人商店、副职业摊位等），提供事务暂存（`Staged`）与即时（`Immediate`）写入及组队/玩法互斥冲突裁决。 |
| `Configuration/` | `DailyResetRuleService` | 实现 `Game:DailyResetTime`（UTC+8，默认 `06:00:00`）的唯一游戏日切、周期起点与 `PeriodDay` 计算。 |
| `UsageQuotas/` | `UsageQuotaDomainService`、`UsageQuotaSnapshotDomainService` | 全服唯一配额变更权威，订阅各玩法配额事件落库角色/账号周期计数并提供统一快照读取（资格、上限与周期解释由各业务域保留）。 |
| `Benefits/` | `GameplayBenefitRegistry`、`GameplayBenefitsQuery<TContext>` | 按作用域（`GameplayBenefitScope`）与修订号管理多来源玩法增益声明，供各业务按上下文即时查询组合快照。 |
| `GameplayParameters/` | `GameplayParametersDomainService`、`GameplayParameterRuleService`、`DropDrawMultiplierDomainService` | 直读式实时玩法参数聚合层（不存派生状态），动态汇总无限疲劳豁免与全局掉率倍率。 |
| `Notices/` | `NoticeStateDomainService` | 在事务内记录并查询账号/角色按 `NoticeGroup` 分组的已读公告/提示位（`0..127`）。 |
| `Settlement/` | `QuestCompletionSettlementService`、`QuestClearCouponSettlementService` | 跨领域任务结算编排层，协调普通任务、镜像阿拉德、巨龙结晶兑换、南部溪谷、副职业及任务完成券的统一原子结算。 |

## 关联文档

- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)
- [新版背包底座、统一资产赋予与副职业架构](inventory-and-asset-core.md)
- [传输帧、协议切片与失谐边界规范](networking-and-protocol-slices.md)
- [登录握手流程](../../protocol/patterns/flow-login.md)
