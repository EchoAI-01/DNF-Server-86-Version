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
  - Server/src/Dfo.Server.Telemetry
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
updated: 2026-12-19
---

# 宿主运行时、执行器、时钟与周期规范

规范 `Dfo.Server.Host` 的单进程组件装配、启动与频道目录、`GameplayExecutor` 串行执行与显式工作单元、领域事件与通知投影、统一时间与可配置的游戏日切、每日补给/初始化配置及登录会话生命周期。

## 一、单进程组件组合与启动生命周期

`Dfo.Server.Host` 是唯一可执行程序与组合根，一次构建 Generic Host（无第二个 `IServiceProvider`、无内部 RPC），共享同一套 `Application` + `Infrastructure` + `Persistence` + `Telemetry` 服务图：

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
  2. `GameServer` 在 `IHostedLifecycleService.StartingAsync` 记录非敏感启动摘要，执行下述 PVF 初始化与预热。
  3. 强校验必需频道脚本 `Channel:ScriptPath`（默认 `Resources/Channel/channel_info.etc`，路径不存在/非文件/为空均拒绝启动），读入只读内存快照；
  4. 启动 TCP/UDP、HTTP 监听；`ApplicationStarted` 后分别标记 HTTP 与 `IGameServerReadiness` 就绪；
  5. **有序停机**：`ApplicationStopping` 立即撤销就绪 → 停止接受新连接与 HTTP、停后台服务 → `GameplayExecutorLifetime` 排空生产者（拆除仍在线的连接并落库）→ 排空并停止执行器。

### PVF 初始化与预热

找不到 PVF 时允许启动，依赖档案的内容请求会明确失败。找到档案时，`GameServerStartupService.StartingAsync` 在监听前执行装备索引、掉落表等初始化和决斗场校验。这些必需步骤抛出的异常会中止启动。关闭可选预热不会跳过必需步骤。

随后 `ContentWarmup.RunAsync` 依次调用已注册的 `IContentWarmup`。预热默认开启，显式设置 `ContentWarmup:Enabled=false` 会跳过参与者解析与调用。服务被替换时告警并跳过该项。单个 `WarmAsync` 调用失败会记录警告并继续，后续请求沿用原缓存的失败或重试行为。启动令牌触发的取消向上传递。配置错误或服务解析失败不属于单项调用失败。

新增预热项时，在生产模块注册后同步维护 Host.Tests 的 `ContentWarmupExpectations`。直接预热、间接加载和必需初始化分别标明负责的服务。扫描无法识别的缓存须显式指定字段和类型。按需加载或非内容状态的豁免须限定字段、类型并说明理由。无 PVF 的单元测试检查声明与扫描结果，使用 dev PVF 的真实宿主测试独立核对注册、实例和启动结束时的缓存状态，再验证重复预热。

### 频道脚本目录与频道经验加成

- **全频道脚本目录**（`Channel:UseScriptCatalog=true`、`Channel:IncludePvpChannels=true`）：从 `channel_info.etc` 的 server 组 1 生成 28 个有效频道（普通/特殊 16 个：CH1/6/10–21/100/200；决斗 12 个：CH50–54 环境 24、CH60–64 环境 8、CH68/70 环境 13；跳过不被原生客户端接受的 raid type 32 CH201），端口按 `10000 + ID` 自动覆盖 `Networking:GamePorts`。关闭 `UseScriptCatalog` 可回退显式数组配置。
- **专属城镇**：决斗 town 10、CH200 town 19、CH100 town 17，不覆盖持久化旅店位置。
- **频道经验加成**：由 `channel_info.etc` 的 `[server]` 与 `[dungeon]` 段定义（如 CH10 `[granfloris]` 5%、CH11 `[sky_catle]` 5%），仅当前副本属于所连频道声明的副本组时发放，不写在 `experience.json`。

## 二、单一玩法执行器、事务与出站

### 单一 FIFO 执行器（`GameplayExecutor`）

- **唯一队列**：进程内只有一个单消费者 FIFO `GameplayExecutor`，按序逐个执行作业。生产者（薄 handler、定时源、事件订阅循环、HTTP/GM 路由、启动服务）只负责组装纯数据输入、经 `CommandBus.SendAsync`（协议）或 `SendInternalAsync`（带 `InternalCommandOrigin` 的内部命令）提交并等待。
- **禁止自建玩法锁**：串行完全由执行器保证（`LockRemovalSourceTests` 守卫）。执行器外开启写单元、登记发件箱或调用玩法写入口会立即抛 `GameplayOffExecutorException`；执行器内再次入队并等待抛 `GameplaySelfWaitException`。
- **请求上下文与调用链**：`CommandExecutionContext.Request` 仅属于本次作业（封闭状态：`ProtocolNonEffect` / `ProtocolEffectRejected` / `ProtocolEffectSelected` / `TrustedInternal`），严禁经 DI/静态/AsyncLocal 取回请求权限。调用深度上限 `GameplayCallDepth.Limit = 32`，超限拒入队并记录完整调用链。
- **口令哈希隔离**：密码哈希只经 `PasswordComputationLimiter` 在执行器外计算，结果作为作业输入传入。

### 执行器外车道

协议 handler 可注入继承 `IOffExecutorLane` 的具名车道，在接收回调里、执行器之外先处理消息，车道不接手时再发 CMD。车道是单执行器的例外，只开给高频、只动自有内存状态、不需要事务的消息。当前只有一条：

- **城镇区内移动车道**（`ITownStepLane` / `TownStepLane`，`0x0023`）：
  - **触碰范围**：读会话注册表、连接栅栏与登录顶替、运行态的“首次位置已确认”；在位置服务自己的锁内移动角色；编码后把回显（`Required`）与旁观帧（`BestEffort`）直接交给 `IOutboundSender`。不开事务、不写库、不登记作业发件箱。位置服务的 `StepFromLane` 是写入口表里这条车道唯一的豁免写入口（豁免行“城镇区内移动车道”）。
  - **交回执行器**：会话的首次位置上报（要确认入场并可能读库发成长胶囊）、移动者自己的入区作业尚未结束、未接网络或非 Game 端点。连接已被栅栏隔离、已被顶替或角色不在城镇时静默忽略，与 CMD 的结果相同。
  - **顺序保证**：
    - 同一连接：接收回调逐条等待，车道步进与该连接的 CMD 保持上报顺序；跨区 `0x0024` 的作业交付完毕后才处理下一条位置。
    - 离开区域：提交在位置锁内完成，成员变化只能排在已提交的步进之后，离开者先收到此前的步进，再收到自己作业发出的离开帧。
    - 进入区域：成员被某个作业放进区域后，要等该作业结束（其发件箱已交给发送端）才进入车道受众。在此之前它收不到车道步进，自己的步进也走执行器，排在入区作业之后。
  - **已知局限**：入区作业运行期间别人走出的一步不会发给入区者，入区者按名册里较早的坐标显示此人，直到此人再走一步。回显与旁观帧之间不保证先后；客户端不消费本人回显的坐标（[NOTI-0x0016](../../protocol/game/server-to-client/NOTI-0x0016.md)）。
  - **编码共享**：同端点的接收者共享一次编码；编码器开启逐帧 Debug 日志（`LogsEachFrame`）时改为逐个编码，保证每个连接的出站帧都有日志。
  - **不逐个复核接收者会话**：区域成员资格加“入区作业已结束”已经足够。正在关闭的连接可能多收到一帧位置，发送队列会丢弃它或在关闭前送达，均无害。

### 显式工作单元与领域事务

- **无自动事务**：每段事务必须通过具名 `CommandWorkUnitDeclaration`（`WriteAsync` / `ReadOnlyAsync`）显式划分，并声明真实保护参与者（精确会话/物理连接）。禁止嵌套 dispatch。
- **单可失败提交者**：事务参与者按 identity 去重，执行 `全部 Prepare → 唯一 CommitCanFail Commit → 其余 Commit`；一次事务只允许注册一个 `CommitCanFail` 参与者。
- **SQLite 一库一参与者**：identity 为连接字符串，物品、角色、任务、暗骑页是同一 SQLite 参与者的四个 `ISqliteStoreFacet`，同一事务内可互读未提交写。执行器上的写用例是账本批事务里的保存点，按批提交；落盘时机、`RequireDurable()` 屏障与读缓存见[执行器数据库路径规范](executor-persistence.md)。
- **结果语义**：`Committed`、`ConfirmedRollback`、`Uncertain` 三态分明，不得由 `IsSettled` 推断成功。提交后编码失败、scope 释放失败、未请求取消或结果不明时，默认保护已声明参与者并关闭精确来源连接，不追加失败 ACK。

### 会话生命周期协调

- **选角进入（`SessionEntryCoordinator`）**：准入与预检完成后再处理顶替（先在独立单元完成旧会话离开）；选中后以一笔发布前写事务运行快照前参与者（含普通每日补货）、读取快照、运行快照后参与者并组帧，提交后按 `SessionEntrySlots.Ordered` 登记帧并发布进入世界；发布后由槽位声明后继独立写事务（如在线补票）。事务栅栏禁止参与者私开事务。
- **会话离开（`SessionDepartureCoordinator`）**：断线、回选、顶替、幽灵清理统一调用 `ICommandSessionDeparture`。先采样全体参与者与受影响会话，再按槽位执行（运行态槽不开事务，持久槽各自提交），固定尾步清理活动占用、运行态与选中身份。持久结算结果不明时经 `SelectedSessionSafety` 隔离并关闭物理连接。

### 发件箱、发送端与幽灵清理

- **作业发件箱**：CMD 经 `IGameCommandOutbox` / `ICommandMessageOutbox` / `ICommandProjections` 登记即同步编码（不等网络）；随单元提交保留或随回滚丢弃，作业结束后按登记顺序交给 `OutboundSender`。
- **发送端（`OutboundSender`）**：每连接独立发送队列；支持必达（`Required`）与尽力（`BestEffort`）及跨连接有序组。超限即关连接并丢弃余下条目，**无重试**：
  - `OutboundLimits.DeliveryTimeout` = **2 秒**
  - `OutboundLimits.OrderedWaitLimit` = **2 秒**
  - `OutboundLimits.QueueByteLimit` = **1 MiB**（按编码后字节计），取值依据见下文[选角出站上界](#选角出站上界)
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

### 未采用的执行模型方向

以下方向有测量依据但未采用：先解决数据库，再改线程模型。执行器分区、分库与同库多执行者的数据与理由见[执行器数据库路径规范](executor-persistence.md#未采用的方向)；下列数据来自吞吐实验分支（另一台机器、Server GC 4 堆），只能横向比较，详表见 `Document/tasks/perf-memory-first/rejected-approaches.md`。

- **选角让出执行权**：选角的只读快照阶段离开执行器，集中换角期间的击杀排队 p95 降约 26%，全程没有稳定收益。它依赖“同步提交后本角色无待写数据”的检查，在账本批提交下要重新定义。
- **按动作类型加权调度**：加权只转移等待。4480 人下战斗优先使 100 ms 内完成的操作多约 22%，回城 p95 从 440 升到 770 ms，免费翻牌从 444 升到 793 ms，遇到慢操作的玩家比例也上升。保持 FIFO；持续过载靠分流新负载，不靠优先级。
- **给可靠投递保留执行机会**：路由前限制已登记依赖的在途作业数，前台与投递按 2:1 轮换。关掉窗口时关键 p95 低约 35 ms，但可靠投递 p95 从 0.4 秒升到 8.6 秒；窗口取 4、8、16、32 时可靠投递 p95 依次约 80 ms、115 ms、480 ms、15.8 s。当前高频事实已改为提交后跟进，可靠投递量小；再出现投递积压时先考虑这个做法。
- **多进程或加 GC 堆**：同机把 3840 人拆到两个进程，吞吐和延迟都没有改善，常驻内存多约 700 MiB。GC 模式与堆数属运行时开关，不算优化。

## 三、领域事件与通知投影

领域服务经 `IEventService` 发布事实，严禁业务组件直接依赖 `INotificationBus`：

| 入口 | 语义与事务边界 | 典型用途 |
|---|---|---|
| `EnqueueAsync<TEvent>` | 在当前可写事务内落库事件与匹配订阅的 `delivery`；提交后唤醒，回滚不投递 | Reliable 订阅（独立事务消费、幂等完成、失败退避重试）与 LiveOnly 订阅（仅本进程新鲜事件、失败不补播） |
| `DirectAsync<TEvent>` | 不入队、继承调用方当前事务，同步等待运行时订阅者 | 同事务扣次订阅、马战阶段变化 |
| `DomainEventFollowUps.Follow<TEvent>`（Application 内部） | 不落库；当前可写事务提交后，在同一作业内逐个运行时订阅者各开一笔事务调用；回滚则不调用；订阅者失败只回滚它自己的事务、记日志并丢弃这次进度，不重试 | 高频低价值事实：`MonsterDefeated`（成就击杀、每日挑战击杀）与 `InventoryContentsChanged`（成就收集、每日挑战收集、任务收集） |
| `ProjectAsync<TNotification>` | 在当前作业内即时组装协议投影并登记发件箱；**禁止在未提交可写事务内调用** | 登录、队伍、库存等即时投影 |

- **高频事实走跟进而非出件箱**：击杀和背包变动每人每秒多次，经出件箱时每条要写事件行、每个订阅者一行投递，再各跑一个领取、完成投递行的作业，这些记账占了执行器在这两类事实上的大部分开销；它们喂给的成就、每日挑战、任务收集进度属于可丢的低价值档。在提交后另开事务而不是在原事务里用保存点：订阅者看到的是发布用例的最终状态（与出件箱时一致），失败时用普通回滚撤回它自己的全部状态，保存点撤不回参与者的内存状态。执行器上跟进事务与原事务进同一批账本提交（原事务要求落盘时除外），崩溃时两者同存同失。背包事实按容器每事务一条，随事务内后续变动扩充物品号。跟进再产生跟进时最多嵌套 4 层。需要不丢、可重放的事实仍用 `EnqueueAsync`。

- **投递与唤醒**：同一事务内对新增投递的订阅组取并集，提交后每组只唤醒一次，回滚不唤醒。启动恢复、到期重试和定时扫描（`RecoveryInterval`）仍覆盖每个订阅组，少唤醒不会漏投。
- **等待唤醒或到点**：订阅组与定时任务服务（`ScheduledTaskHostedService`）等“唤醒或到点”时只取消定时器；被定时器抢先的通道等待留给下一轮复用，只有停机才取消它。取消挂起的通道操作会在运行时内部抛一次异常，调用方用 `SuppressThrowing` 也拦不住；每组每个扫描间隔都付一次，就成了持续的异常噪声。
- **受众以角色表达**：`NotificationAudience` 隔离领域与连接，领域服务不得为扇出通知去查目标角色的 `ConnectionId`（操作主体自身离开通知除外）。通知处理器只读，仅允许注入 `*DomainService`（由 `NotificationHandlerArchitectureTests` 守护），且必须在 `ProtocolModule` 注册并加入 `AddNotificationCatalog`。
- **唯一通关领域事件**：`DungeonClearSettled`（`dungeon.clear-settled`）在通关发放事务内记录，每日挑战与各托管活动通过 `ManagedEventClearProgressSubscriber<TEvent>` 独立事务幂等消费。
- **离开通知段序**：`SessionDepartureNoticeSegments.Ordered` 依次为 属主必达段 → 专家商店访客 → 城镇同区 → 队伍 → 攻坚 → 对话 → 好友 → 最近队友 → 公会 → 通用段（仅属主段 `Required`，其余 `BestEffort`）。

## 四、统一时间、每日重置与调度原则

- **时间来源**：全仓严禁直接读系统墙钟做业务判断，统一注入 `TimeProvider`。
- **游戏日切（`Game:DailyResetTime`）**。启动时读取配置，默认 **`06:00:00`**，范围 `[00:00:00, 24:00:00)`。按游戏日结算的业务统一使用 `IDailyResetRuleService`，时区固定为北京时间 **UTC+8**（`BusinessOffset`）。
  - 时间戳计数（契约、权益、消耗品等）：调用 `IDailyResetRuleService.PeriodStart` / `IsCurrentPeriod`，`character_daily_counters.last_consumed_at` 存 UTC Unix 毫秒；无行、跨周期或未来时间视为 0 且读时不写库，写时带先前值/时间戳防并发覆盖。
  - 日期键账本（镜像、异界、两塔、每日补给、NPC 每日限购等）：统一用 `IDailyResetRuleService.PeriodDay(now)` 取游戏日（配置的重置时刻之前仍属前一天）。
- **公会独立账期**。签到名单、同盟赠礼、红包和贡献计数有各自的结算边界，详见[公会账期](../domains/guild-social/README.md#公会账期)。修改游戏日切配置不会改变这些账期。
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
| `Configuration/` | `DailyResetRuleService` | 实现 `Game:DailyResetTime`（UTC+8，默认 `06:00:00`）的游戏日切、周期起点与 `PeriodDay` 计算。 |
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
