# 仓库与项目地图

[返回 Code Wiki 首页](README.md)

## 仓库顶层

| 路径 | 用途 | 阅读入口 |
|---|---|---|
| `Server/` | .NET 10 解决方案、生产服务端项目和测试 | [`Server/86JP.Server.slnx`](../Server/86JP.Server.slnx) |
| `Server/src/` | PVF 引擎、领域应用、协议、网络、存储、宿主与 HTTP/GM 组件 | 下方项目图及 [请求路径](runtime-flows.md) |
| `Server/tests/` | 按生产项目切分的单元、集成、架构和内容测试 | [测试导航](code-navigation.md#构建与测试入口) |
| `Web/gm-admin/` | React/TypeScript GM 与玩家自助后台 | [`package.json`](../Web/gm-admin/package.json)、`src/` |
| `Tool/` | 数据库迁移、PVF 探针/补丁、发布、负载与诊断工具 | [工具分类](#工具目录) |
| `protocol/` | 客户端协议事实、证据与反查目录 | [`protocol/README.md`](../protocol/README.md) |
| `knowledge/` | 业务 SSOT 和架构规范 | [`knowledge/INDEX.md`](../knowledge/INDEX.md) |
| `Document/` | 面向部署、使用和交付的手册 | [`Document/README.md`](../Document/README.md) |

`runtime/`、本机数据库、PVF、备份和发布产物属于运行/工作区数据，不是服务端源代码分层的一部分。

## 服务端项目图

生产项目清单以 [`86JP.Server.slnx`](../Server/86JP.Server.slnx) 为准。先区分两种关系：Host 在运行时组合多个模块；项目引用则是编译时依赖。下列引用方向与当前生产 `.csproj` 一致（`A → B` 表示 A 引用 B）：

```text
Host → Application, Infrastructure, Persistence, Telemetry, GameServer, HttpApi, GmWeb, Abstractions
GameServer → Abstractions, Infrastructure, Networking, Protocol
GmWeb → HttpApi, Abstractions, Application, Data
HttpApi → Abstractions, Application, Data
Protocol → Abstractions, Application, Data, Networking
Networking → Abstractions, Data
Application → Abstractions, Data
Infrastructure → Dfo.Pvf, Abstractions, Data
Persistence → Abstractions, Data
Abstractions → Data
Infrastructure / Persistence ── implement seams consumed through Abstractions
Dfo.Pvf, Data ── no production project references
```

依赖图是代码导航，不代表运行时调用次序。具体项目引用白名单见 [`Tool/ProjectReferences/check.py`](../Tool/ProjectReferences/check.py) 和各 `.csproj`；CI/本地架构守护会校验生产依赖。核心约束：Application 不引用协议、网络、基础设施或持久化实现；Infrastructure 与 Persistence 不互相引用；Networking 不认识具体协议切片。

## 生产项目速查

| 项目 | 代码位置 | 责任边界 |
|---|---|---|
| `Dfo.Pvf` | `Server/src/Dfo.Pvf/` | PVF 容器、索引、压缩/加密、token 与脚本读取；不承载游戏领域规则。 |
| `Dfo.Server.Data` | `Server/src/Dfo.Server.Data/` | 跨层共享的领域值、请求/响应数据与协议身份；保持轻量。 |
| `Dfo.Server.Abstractions` | `Server/src/Dfo.Server.Abstractions/` | 服务、存储、内容源、事务、传输等契约。 |
| `Dfo.Server.Application` | `Server/src/Dfo.Server.Application/` | 规则、领域服务、执行器、命令/事务、事件与用例编排。按领域分目录，另有运行时支撑目录。 |
| `Dfo.Server.Infrastructure` | `Server/src/Dfo.Server.Infrastructure/` | PVF 内容源与部署配置等外部内容适配实现。 |
| `Dfo.Server.Persistence` | `Server/src/Dfo.Server.Persistence/` | SQLite 表/领域存储、事务参与者与唯一 Schema 声明。 |
| `Dfo.Server.Networking` | `Server/src/Dfo.Server.Networking/` | TCP 传输、帧适配、连接生命周期和出站发送；不解析单个玩法协议。 |
| `Dfo.Server.Protocol` | `Server/src/Dfo.Server.Protocol/` | Channel/Game 协议切片：消息模型、编解码、handler、CMD 与注册。 |
| `Dfo.Server.GameServer` | `Server/src/Dfo.Server.GameServer/` | 装配游戏组件、监听前初始化/预热和游戏就绪状态。 |
| `Dfo.Server.HttpApi` | `Server/src/Dfo.Server.HttpApi/` | Gate API 的 HTTP 宿主扩展、中间件、认证与路由。 |
| `Dfo.Server.GmWeb` | `Server/src/Dfo.Server.GmWeb/` | GM 与玩家自助后台的路由和静态资源服务。 |
| `Dfo.Server.Telemetry` | `Server/src/Dfo.Server.Telemetry/` | 游戏遥测接入、解析、处理与存储。 |
| `Dfo.Server.Host` | `Server/src/Dfo.Server.Host/` | 唯一可执行程序，组合共享 DI 容器和 Generic Host。 |
| `Dfo.Server.Utilities` | `Server/src/Dfo.Server.Utilities/` | 当前解决方案中的占位/工具项目；以项目源码为准。 |

精确引用约束及违规判据见 [分层架构、领域建模与新功能接入规范](../knowledge/architecture/layering-and-feature-guide.md)。

## 关键组合根

- [`ServerComposition`](../Server/src/Dfo.Server.Host/ServerComposition.cs)：Host 建立并校验生产服务图，组合 Infrastructure、Persistence、Application、Telemetry、GameServer 与 HTTP feature。
- [`GameServerHostingExtensions`](../Server/src/Dfo.Server.GameServer/GameServerHostingExtensions.cs)：在现有 Host 中加入游戏启动准备以及 Networking/Protocol 模块。
- [`ApplicationModule`](../Server/src/Dfo.Server.Application/ApplicationModule.cs)：汇总 Application 级通用设施与领域注册。
- [`InfrastructureModule`](../Server/src/Dfo.Server.Infrastructure/InfrastructureModule.cs)：将 PVF 内容源、频道脚本及配置契约连接到实现。
- [`PersistenceModule`](../Server/src/Dfo.Server.Persistence/PersistenceModule.cs)：将抽象持久化契约映射到 SQLite 实现。
- [`ProtocolModule`](../Server/src/Dfo.Server.Protocol/ProtocolModule.cs)：注册协议纵向切片及内部协议命令/投影处理。

## 工具目录

`Tool/` 是多个独立工具的集合，不是运行时服务端层：

- `Tool/DbMigrate/`：离线数据库版本迁移；新增 Schema 迁移时与 Persistence 的 Schema 声明及测试同步。
- `Tool/ProjectReferences/`：生产项目依赖边界检查。
- `Tool/PvfProbe/`、`Tool/PvfArchiveTooling/` 与 `Tool/Pvf*Patch/`：PVF 调查、转换和特定脚本补丁工具；各工具按任务独立使用，不等同于服务端启动时修改 PVF。
- `Tool/Release/`：发布包生成及包内容验证。
- `Tool/GameplayLoad/`、`Tool/ThroughputLab/`、`Tool/CrapMeter/`、`Tool/ItemLifetimeAudit/`、`Tool/WireSmoke/`：负载、性能、复杂度、物品生命周期和线级冒烟等诊断/验证工具。

## 测试项目

测试按被测生产边界组织在 `Server/tests/`；常见分工如下：

| 测试项目 | 覆盖方向 |
|---|---|
| `Dfo.Pvf.Tests` | PVF 归档、索引与解码底层。 |
| `Dfo.Server.Application.Tests` | 规则、领域用例、执行器及架构守护；部分集成夹具会引用真实基础设施。 |
| `Dfo.Server.Infrastructure.Tests` | PVF 内容源与真实内容解析。 |
| `Dfo.Server.Persistence.Tests` | SQLite schema、存储和事务结算。 |
| `Dfo.Server.Protocol.Tests` | 协议编解码、注册、命令与投影。 |
| `Dfo.Server.Networking.Tests` | 帧、传输与网络集成路径。 |
| `Dfo.Server.Host.Tests` | 生产组合图、启动/内容预热与 HTTP/GM 集成。 |
| `Dfo.Server.HttpApi.Tests` | Gate/HTTP API 行为。 |
| `Dfo.Server.Telemetry.Tests` | 遥测解析与处理。 |

解决方案还包含 `Tool/DbMigrate.Tests`；GM 前端使用 Vitest，位于 `Web/gm-admin/`。
