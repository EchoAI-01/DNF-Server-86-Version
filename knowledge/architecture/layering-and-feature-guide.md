---
id: arch.layering-and-feature-guide
title: 分层架构、领域建模与新功能接入规范
layer: architecture
domain: architecture
status: active
protocols: []
code_roots:
  - Server/src/Dfo.Pvf
  - Server/src/Dfo.Server.Data
  - Server/src/Dfo.Server.Abstractions
  - Server/src/Dfo.Server.Application
  - Server/src/Dfo.Server.Infrastructure
  - Server/src/Dfo.Server.Persistence
  - Server/src/Dfo.Server.Protocol
  - Server/src/Dfo.Server.Telemetry
  - Server/src/Dfo.Server.Host
  - Server/src/Dfo.Server.Persistence/Schema
  - Tool/ProjectReferences
  - Tool/DbMigrate
evidence:
  - eacd6d279731:Document/Architecture.md
  - eacd6d279731:Document/ArchitectureReview.md
  - Document/FeatureDevelopment.md
  - eacd6d279731:Document/RefactorPreferences.md
  - Document/DatabaseSchemaMigration.md
  - eacd6d279731:Docs/新功能接入规范.md
  - eacd6d279731:Docs/领域结构重构设计.md
  - eacd6d279731:Docs/Refactor/DomainInstanceDesign.md
  - eacd6d279731:Docs/Refactor/TableOwnershipRuling.md
  - eacd6d279731:Docs/Agent/ArchitecturePhilosophy.md
  - eacd6d279731:Docs/Agent/RefactorPreferences.md
updated: 2026-12-19
---

# 分层架构、领域建模与新功能接入规范

规范 `DNF-JP-86-Server` 的项目分层、四层业务调用链、接口分类、领域实例与数据库表归属裁定、Schema 迁移、新功能开发流程与 PR 架构漂移审核标准。

## 一、解决方案与项目依赖图

解决方案 `Server/86JP.Server.slnx` 统一配置（`Server/Directory.Build.props`）：`net10.0`、`Nullable`、**`TreatWarningsAsErrors`**、`Deterministic`；中央包管理（`Server/Directory.Packages.props`，含 TouchSocket.Hosting 4.3.1、Microsoft.Data.Sqlite、xunit）。

| 项目 | 职责 | 依赖硬边界 |
|---|---|---|
| `Dfo.Pvf` | 只读 PVF 档案库（cipher/zlib/索引/token），无游戏概念 | 零项目引用 |
| `Dfo.Server.Data` | 纯模型：领域记录 + 协议身份契约（`NetworkMessages.cs` 仅保留枚举、接口、帧元数据） | 零项目引用 |
| `Dfo.Server.Abstractions` | 接缝层：`IServerModule`、各领域服务/仓储/内容源/网络/配置契约 | 仅引用 `Data` |
| `Dfo.Server.Application` | **领域编排核心**：玩法执行器、发件箱、命令总线、显式工作单元、消息分发、领域与规则服务 | 仅引用 `Abstractions`、`Data`；**严禁引用 `Protocol`/`Infrastructure`/`Persistence`/`Networking`** |
| `Dfo.Server.Infrastructure` | PVF 内容源实现、频道脚本解析、启动配置快照 | 引用 `Dfo.Pvf`、`Abstractions`、`Data`；**不引用 `Persistence`** |
| `Dfo.Server.Persistence` | 角色库 SQLite 仓储/存储、`Schema/` 唯一建表归属、`Database/` 事务参与者；执行器上的账本批提交、属主读缓存与常驻行及其接入条件见[执行器数据库路径规范](executor-persistence.md) | 仅经 `Abstractions` 消费应用契约；**不引用 `Infrastructure` 与 `Dfo.Pvf`** |
| `Dfo.Server.Networking` | TouchSocket 传输、帧适配、发送队列、注册表（不含任何单协议知识） | 仅引用 `Abstractions`、`Data`；**不引用 `Application`/`Protocol`** |
| `Dfo.Server.Protocol` | 协议纵向切片（消息、codec、decoder、encoder、薄 handler、协议 CMD 及注册） | 单向引用 `Abstractions`、`Application`、`Data`、`Networking` |
| `Dfo.Server.Telemetry` | 客户端遥测采集、后台解析与小时汇总。独立 SQLite 库由 `TelemetryDatabaseSchema` 定义，入口见[遥测分流](networking-and-protocol-slices.md#game-遥测分流) | 仅引用 `Abstractions`、`Data` |
| `Dfo.Server.HttpApi` | Kestrel、中间件、gate 接口（`/api/gate/v1/*`）、token 认证与限流 | 仅引用 `Abstractions`、`Application`、`Data` |
| `Dfo.Server.GmWeb` | GM 与玩家自助 HTTP 模块（`/api/gm/v1/*`、`/api/player/v1/*`、`/gm` 静态资源） | 与 `HttpApi` 共享宿主容器 |
| `Dfo.Server.GameServer` | 游戏组件：装配网络/协议模块、启动前内容预热、游戏就绪状态 | 组合 `Networking`/`Protocol` |
| `Dfo.Server.Host` | **唯一组合根**：加载统一配置，一次构建 Generic Host 并装配上述组件 | 不直接引用 `Networking`/`Protocol` |
| `Dfo.Server.Utilities` | 空占位项目 | — |

- **校验手段**：CI 与本地均执行 `python -B Tool/ProjectReferences/check.py` 校验 `Server/src` 的直接 `ProjectReference` 白名单。
- **测试例外**：`Dfo.Server.Application.Tests` 允许引用 `Infrastructure`、`Persistence`、`Protocol` 以支撑真实 PVF/SQLite 与按功能组织的测试。

## 二、四层垂直调用链与接口分类

新功能与既有领域代码均遵循**自上而下**的四层调用链（每一层只调用下一层，严禁越级）：

```text
薄消息 Handler       解出原消息与精确 NetworkDispatchContext → CommandBus.SendAsync
  → 协议 CMD         在唯一执行器内拥有用例阶段、显式工作单元、补偿与投影顺序
    → 领域服务       (*DomainService) 读写世界状态、准备 facts、编排业务用例
      → 规则服务     (*RuleService / *Policy) 内容源 + 传入 facts + 显式种子 → 值/决定（无状态）
        → 纯规则     (*Rules 静态类) 纯函数，无 I/O，仅由规则服务调用
```

### 内容与世界边界（双向铁律）

1. **上层不得绕过规则服务读取规则输入**：PVF 内容源、游戏规则配置及归档语义常量只能由所属规则服务读取。`Application` 业务服务与 `Protocol` 类型严禁直接注入 `*DefinitionSource`/`*ContentSource`/`*Catalog`；`Protocol` 严禁直接或间接注入 `*RuleService`。
2. **规则服务不得反查世界状态**：规则服务严禁注入 `*Repository`/`*Registry`/`*Directory`/`*Store`/`*DomainService`，且签名中不得出现 `CharacterId` 或 `AccountId` 等需要寻址的身份强类型；所需世界事实必须由调用方作为值参数喂入，随机性必须经显式种子传入。
3. **部署配置例外**：`IServerConfigService`（`T GetConfig<T>(string key)`）保留供启动服务、连接观察者、每日重置/疲劳/黑钻服务与 `ChannelLoginDeploymentSource` 等部署配置使用；不可扩大为任意规则配置直读许可。

### 接口后缀分类法（`Dfo.Server.Abstractions`）

| 后缀 / 类型 | 职责与调用含义 | 关键约束 |
|---|---|---|
| `*DomainService` | 领域服务，读写世界状态，次序与并发有意义 | 可注入 CMD；不得直接读内容源 |
| `*DomainStore` | 领域状态的事务结算真源（提供按位置读/写/清的事务会话） | 仅由领域服务/允许的机制消费 |
| `*RuleService` / `*Policy` | 规则/策略服务：内容 + facts + 显式种子 → 不可变规则实例或判定 | 内容源唯一消费者；无角色状态；不注入 Protocol |
| `*Rule` / `*Rules` | 不可变静态规则实例 / 静态纯规则类 | 无 I/O，不读世界状态 |
| `*Projection` | 单向无依赖投影 `Build(存储记录) → 领域值` | 无 I/O |
| `*DefinitionSource` / `*ContentSource` / `*Catalog` | PVF 档案内容源（确定性、可缓存） | 仅注入规则服务；统一经 `Dfo.Pvf` 读取 |
| `*Repository` / `*Registry` / `*Directory` / `*Persistence` | 持久化访问器与运行时注册表 | **严禁注入命令处理器** |
| `*Query` / `*Reader` | 只读查询/投影 | 不修改世界状态 |
| `*Participant` / `*Coordinator` | 生命周期编排参与者与协调者 | 按固定槽位获得最小上下文 |
| `*Declaration` / `*Parameters` / `*ActivationCheck` / `*ConfigurationConstraint` | 托管活动声明与扩展点 | 宿主静态登记，见业务域 `activities` |
| `*Module` | `IServerModule` 组合根注册 | 只注册不执行业务 |

### DI、注册与架构守护测试

- **显式非空依赖**：容器构造的类型只有唯一公开构造器；服务参数**不可空、无默认值**；禁止用产出接口的 `Func`、`Lazy<>` 或 `IServiceProvider` 掩盖依赖环（出现环时拆读写接口、抽上层服务或以 facts 传参）。可执行程序在任何环境均开启 `ValidateOnBuild` 与 `ValidateScopes`。
- **领域自注册**：`Application` 各领域在 `<领域>/<领域>Registration.cs` 中提供 `Add<领域>()`，`ApplicationModule` 按序调用；协议切片在 `<切片>Registration.cs` 提供 `Add<切片>Slice()`，`ProtocolModule` 仅加一行调用。同一服务类型只能登记一种实现（除非消费方以 `IEnumerable<T>` 整组读取）。
- **自动化架构守护**（标记 `Category=Unit`，在 PR CI 即拦截）：
  - `ContentBoundaryArchitectureTests`：扫描生产构造器，强制内容源只进规则服务、Protocol 不注入规则服务、Abstractions 不含非 record 规则类。
  - `DependencyGraphArchitectureTests`：在生产容器组合上检查依赖环。
  - `RequiredDependencyArchitectureTests`：校验无可选/可空依赖与唯一公开构造器。
  - `RegistrationArchitectureTests`：拒绝静默覆盖的重复服务注册。
  - `CommandHandlerArchitectureTests` 检查协议和内部 CMD 的构造依赖。`SessionEntryCoordinator`、`IDungeonDepartureTrigger` 和 `DungeonRunDeliveryRegistry` 仅允许 `Restricted` 表中各自获准的处理器直接注入。调整授权时，核对实际构造参数，保留合法处理器和同一依赖被其他处理器注入的正反例。普通领域服务和时钟沿用通用规则。

## 三、领域对象定式与表归属裁定

### 领域实例设计七条规则（`DomainInstanceDesign`）

在单服百人级、本地 SQLite WAL 规模下，**架构选择以分层清晰为准，不以微优化打破分层**。领域层分为三类对象：**仓储（Repository，回答“哪一个”，产出 Snapshot 与 Instance）**、**实例（Instance，回答“我能做什么”）**、**规则服务（RuleService，回答“允不允许 / 档案怎么说”）**。

- **R-1 实例不持有状态**：只持身份与依赖，每次读直达 store，保证事务回滚天然一致、无陈旧缓存。
- **R-2 跨实例操作归仓储**：如 `bags.MoveBetween(from, to, ...)` 归容器仓储而非单个容器，避免双写半失败无主。
- **R-3 角色实例是入口而非巨型容器**：`ICharacter` 仅承载角色本体（等级、职业、位置、随身金币等），技能/任务/背包经子入口访问。
- **R-4 注册型实例在选角时建立，无注册型按需构造**：有“当前绑定哪一个”事实时（如背包/快捷栏容器）在选角建立并在离场释放；无绑定选择的（如 `ICharacter`）由仓储按需构造。
- **R-5 快照只读不决策，且按领域概念切分**：选角/列表读取领域快照，业务一律通过实例决策；协议宽度收窄（narrowing）归 Protocol 编码器而非领域层。
- **R-6 规则服务不解析身份、不读库**：签名不含 `CharacterId`/`AccountId`。
- **R-7 动词在返回前使写入对同用例可见**：确保同事务内后续表读或快照能看到刚决定的变更，且不破坏事务隔离与回滚。
- **补充**：客户端错误码映射留在 Protocol；不为 `doX` 平行维护 `canX` 副本。

### 数据库表归属与 Schema 迁移规范

表结构按**领域概念**而非协议分段切分。合并两张表必须同时满足三项检验（且键检验必须为实证观测）：
1. **同一键（Same Key）**；
2. **同一生命周期（Same Lifetime）**；
3. **同一写入用例（Same Writer）**——修改一行中的某列时，同行其他列应是相关上下文而非无关邻居（例如 `accounts` 与 `account_settings` 因写入者不同而分离；`items` 与 `mailbox_attachments`、`character_rentals`、`character_collectbox_slots`、`character_item_locks` 因键/生命周期不同而分离）。

这三项是合表的必要条件。生命周期或写入者若来自推断，须注明对应的领域概念和能推翻推断的条件，不能单凭推断决定合表或否决合表。

- **严禁判别列复用语义**：禁止用单个类型列决定同一载荷列代表两种不同业务含义（如历史 `character_item_values` 已拆为 `character_item_cooldowns` 与 `character_item_effects`）。
- **角色库建表与离线迁移（`DatabaseSchemaMigration`）**
  - [`CharacterDatabaseSchema`](../../Server/src/Dfo.Server.Persistence/Schema/CharacterDatabaseSchema.cs) 统一声明角色库表结构，`Version` 是目标版本，写入 SQLite `PRAGMA user_version`。[`Migrator.Steps`](../../Tool/DbMigrate/Migrator.cs) 按**升级前**的版本号查找步骤，执行成功后将版本号加一。
  - 服务端启动只接受空库（全量建表）或等于当前 `Version` 的库；**旧库一律拒绝启动**，服务端不执行运行时自动补列或迁移。
  - 修改 `CharacterDatabaseSchema` 必须在**同一改动**中完成三件事：① `Version` +1；② 在 `Tool/DbMigrate` 新增迁移步骤并登记到 `Migrator.Steps`；③ 补齐 `Tool/DbMigrate.Tests`（`SchemaVersionTests` 强制校验“从旧库迁移的结果”与“服务端新建库”结构完全一致）。
  - 运维升级顺序：停服 → 运行 `DbMigrate <db路径>`（自动 `VACUUM INTO` 备份后升级）→ 启动新版服务端。
- **库里没有规划器统计，多表联查要固定联表顺序**：库不建 `sqlite_stat1`，也不运行 `ANALYZE` 或 `PRAGMA optimize`，SQLite 只能按启发式选联表顺序。外层应是单个账号或角色的小集合、或应走某个部分索引时，用 `CROSS JOIN` 固定左表为外层，或把关联改写成 `IN` 子查询，并用 `EXPLAIN QUERY PLAN` 或[语句级统计](performance-measurement.md#剖析方法与坑)核对没有全表扫描、临时排序和自动索引。选错顺序的代价随全服数据量增长：按账号读各角色穿戴、按到期时间找待解锁装备都曾从全服 `item_slots` 起步，单次十余万个虚拟机步，固定顺序后降到几十到两百步。按某列排序或取 `MAX` 的高频查询要有覆盖“属主列 + 排序列”的索引。

## 四、新功能接入流程与架构漂移审核

### 新功能开发五步闭环（`FeatureDevelopment`）

1. **独立工作区**：从最新 `main` 建新 Git worktree 与功能分支；任务资料放 `Document/tasks/<功能名>/`，协议结论写入 `protocol/` 并更新 `catalog.md`。
2. **证据先行与方案定型**：收集客户端探查、70 参考、上游参考（`ServerS4A21`）与本仓现状，严格区分 `ClientStatic` / `WireCaptured` / `ClientVerified` / `70Reference` / `CurrentImplementation` / `Unknown`（遵循 [protocol/evidence.md](../../protocol/evidence.md)）；参照资料不直接证明 A21 行为。实现前明确职责归属、复用点、状态所有权、事务与通知边界。
3. **自下而上实现与自动验证**：按「内容源 → 纯规则 → 规则服务 → 业务服务 → 协议切片（含注册）→ 测试三件套（codec/单测/线级集成）」顺序编码。自动测试必须使用隔离数据库；功能分支**禁止修改 `VersionPrefix`**。
4. **使用当前主干库准备用户测试**：核实主干服务真实数据库路径并做一致备份（SQLite backup API 或停服完整快照，不可忽略 WAL），协调端口后向用户提供编号测试流程（前置 → 操作 → 预期 → 持久化 → 正常退出重登 → 回归）。用户明确反馈通过前不创建 PR、不宣称实机通过。
5. **同步主干、PR、Codex 审核闭环与清理**：`git fetch origin` 并 `git rebase origin/main` → 推送并建 PR → 完成 `chatgpt-codex-connector[bot]` 审核闭环与当前提交 CI → merge commit 合并 → 删除远端/本地分支与 worktree。

### 架构漂移审核与重构判据（`ArchitectureReview` / `RefactorPreferences`）

PR 架构审核只评估**职责、依赖、状态所有权、能力复用与架构例外**（不替代功能验收）。发现偏离先区分**实现错位**（现有架构可承接）与**架构限制**（现有架构无法表达）。

| 级别 | 阻断 / 观察形状 | 处置 |
|---|---|---|
| **阻断** | 同一事实出现第二个真源（平行快照、镜像集合、缓存或同步副本） | 不通过：实现归位 |
| **阻断** | 同一判定另写一套算法或口径；规则输入绕过规则服务直读 | 不通过：实现归位 |
| **阻断** | 协议字节/连接扇出渗入领域；消息 handler 承载业务；Networking 认识单协议 | 不通过：实现归位 |
| **阻断** | 专项业务塞进执行器/发件箱/发送端/注册表等通用机制 | 不通过：实现归位 |
| **阻断** | 用延迟解析、可空依赖、转发门面或同步补丁掩盖依赖环/所有权问题 | 不通过：实现归位 |
| **阻断** | 放宽架构守护测试白名单或新增机制例外，但缺少具名理由与拒绝反例 | 不通过：实现归位 |
| **非阻断** | 命名/DTO 欠佳、正确 owner 内部组织可改进、无语义冲突的少量辅助重复 | 通过：附建议 |
| **架构限制** | 职责位置正确、确为小范围封闭且孤立的例外（经周边同类扫描证实） | 通过：附例外说明（大范围根本冲突则不通过、交人工接手） |

## 关联文档

- [服务端架构与工程规范总览](README.md)
- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)
- [传输帧、协议切片与失谐边界规范](networking-and-protocol-slices.md)
- [构建、测试、运维与工作区发布索引](ops-and-release-pointers.md)
