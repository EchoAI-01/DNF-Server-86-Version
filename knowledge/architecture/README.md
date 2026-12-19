---
id: architecture.overview
title: 服务端架构与工程规范总览
layer: architecture
domain: architecture
status: active
protocols: []
code_roots:
  - Server/src/
  - Tool/ProjectReferences
  - Tool/DbMigrate
evidence:
  - eacd6d279731:Document/Architecture.md
  - eacd6d279731:Document/ArchitectureReview.md
  - Document/FeatureDevelopment.md
  - eacd6d279731:Document/GameplayExecution.md
  - eacd6d279731:Document/ProtocolCommands.md
  - eacd6d279731:Docs/新功能接入规范.md
  - eacd6d279731:Docs/Refactor/DomainInstanceDesign.md
  - eacd6d279731:Docs/Refactor/TableOwnershipRuling.md
updated: 2026-12-19
---

# 服务端架构与工程规范总览

本目录对应五层知识模型中的 **L3（架构与工程层）**，是 `DNF-JP-86-Server` 跨业务域生效的架构原则、领域边界、运行时机制、协议切片与运维发布索引的唯一常青事实源（Living SSOT）。

总体分层与维护规则见 [知识库总览](../README.md)；线级帧格式与客户端逆向事实归属 [协议知识库](../../protocol/README.md)（不在此重复维护）。

## 子专题导航

| 规范文档 | ID | 核心覆盖范围 |
|---|---|---|
| [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md) | `arch.layering-and-feature-guide` | 项目依赖图、四层调用链、接口后缀分类、DI 与架构守护、领域实例与表归属裁定、Schema 迁移、新功能开发与架构漂移审核 |
| [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md) | `arch.runtime-and-clock` | 单进程 Host 组合、启动与频道目录、`GameplayExecutor` 与显式工作单元、领域事件与通知投影、游戏日切与独立账期、每日补给/初始化配置、登录会话生命周期 |
| [执行器数据库路径、读缓存与持久性规范](executor-persistence.md) | `arch.executor-persistence` | 账本批事务与保存点、批提交与 WAL 同步、`RequireDurable()` 落盘屏障与持久性分级、属主版本读缓存接入条件与失效、常驻行与所有权戳、常驻连接、未采用的方向 |
| [性能测量规范与上游对照](performance-measurement.md) | `arch.performance-measurement` | 性能方向与边界、1280 档测量口径、噪声与失败判断、剖析方法与坑、当前水平与 ServerS4A21 对照 |
| [新版背包底座、统一资产赋予与副职业架构](inventory-and-asset-core.md) | `arch.inventory-and-asset-core` | `items`/`item_slots` 世界模型与 `ItemLifecycleScope`、托管（邮件/拍卖/个人商店）、统一资产赋予唯一入口、副职业现行边界、与 `ServerS4A21` 参照文档的明确区分 |
| [传输帧、协议切片与失谐边界规范](networking-and-protocol-slices.md) | `arch.networking-and-protocol-slices` | Channel/Game 非对称帧编解码、`Dfo.Server.Protocol` 纵向切片六件套、副本归属路由与陈旧帧、与 `protocol/` 分界铁律、已知结构/协议失谐清单 |
| [构建、测试、运维与工作区发布索引](ops-and-release-pointers.md) | `arch.ops-and-release-pointers` | 构建与测试排障、`Category=Unit` 与 Release CI、PR/Codex 审核闭环、Gate API 与 GM Web/玩家自助后台、`ClientStore` 与工作区级发布规范指针 |
| [PVF 内容索引、定时任务与 GM/玩家工具链](pvf-and-gm-tooling.md) | `arch.pvf-and-gm-tooling` | `Dfo.Pvf` 索引视图、定时任务调度器、怪物死亡事务、CRAP 复杂度度量、GM 图标与点券工具、玩家自助后台 |
| [A21 客户端逆向、壳层与 VMP 流水线指南](client-reversing-and-vmp-guide.md) | `arch.client-reversing-and-vmp-guide` | A21 保护层定性（明文 CRT / `.-wI` / `.eI4` / `.tls` / B1 跨 boot 重定位）、`.vmp1` 16 指令集与去虚拟化边界、包装器 5B 跳桩约束、防幻觉取证纪律及 L1 跨仓索引 |

## 仓库架构铁律（速查）

修改任何代码、依赖或表结构前必须满足以下硬约束：

1. **项目依赖单向受控**：`Data` 零依赖；`Abstractions` 仅依赖 `Data`；`Application` **严禁**引用 `Protocol`、`Infrastructure`、`Persistence`、`Networking`；`Persistence` 与 `Infrastructure` 互不引用且 `Persistence` 不引用 `Dfo.Pvf`；`Networking` 不引用 `Application` 或 `Protocol`。CI 通过 `python -B Tool/ProjectReferences/check.py` 强制校验。
2. **自上而下的四层调用链**：`薄消息 Handler → 协议 CMD → 领域服务 (*DomainService) → 规则服务 (*RuleService / *Policy) → 纯规则 (*Rules)`。规则输入（PVF 内容源、游戏规则配置、归档语义常量）**只能**经规则服务进入，规则服务**严禁**查询世界状态。
3. **单一玩法执行器与显式工作单元**：进程内唯一 FIFO `GameplayExecutor` 串行执行玩法状态写入；禁止在玩法路径上新增自建锁/信号量/锁内重试；所有持久写必须在显式 `CommandWorkUnitDeclaration` 事务内完成；命令处理器严禁嵌套 dispatch。
4. **唯一事实源与唯一修改入口**：同一事实只由一个领域 owner 持有，禁止制造平行快照或同步副本；钱包、契约、等级、容量与物品发放必须走 `AssetGrantServices` 指定的唯一入口。
5. **角色库只接受当前版本**。目标版本以 [`CharacterDatabaseSchema.Version`](../../Server/src/Dfo.Server.Persistence/Schema/CharacterDatabaseSchema.cs) 为准。旧库须先按[离线迁移规范](layering-and-feature-guide.md#数据库表归属与-schema-迁移规范)升级。
6. **编译与启动期严守**：解决方案启用 `net10.0`、`Nullable`、`TreatWarningsAsErrors`、`Deterministic`；DI 启用 `ValidateOnBuild`/`ValidateScopes`，容器构造参数禁止可空依赖、`Func`/`Lazy`/`IServiceProvider` 延迟解析与重复覆盖注册。
7. **区分本仓实现与参照资料**：标注 `ServerS4A21` 的历史文档仅作上游业务语义参考，不代表本仓代码结构或表结构；客户端真实行为断言必须以 [protocol/evidence.md](../../protocol/evidence.md) 为准。

## 关联入口

- [知识库总览](../README.md)
- [业务领域注册表](../domains/index.md) · [契约插件开发](../domains/contracts/README.md#6-契约插件开发)
- [协议权威目录](../../protocol/catalog.md)
- [帧级协议事实](../../protocol/patterns/game-frame.md)
