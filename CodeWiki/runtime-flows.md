# 运行时与请求路径

[返回 Code Wiki 首页](README.md) · [项目地图](project-map.md)

## 单进程启动

`Dfo.Server.Host` 是唯一生产可执行入口。组件在同一个 Generic Host 与 DI 容器内组合，不是多个服务进程之间的 RPC 架构。HTTP API 的 `MapEndpoints` 实际运行于 ASP.NET Core endpoint pipeline；其玩法写操作再进入统一执行器。

```text
Host / ServerComposition
  ├─ InfrastructureModule ── PVF 内容源、部署配置、频道脚本
  ├─ PersistenceModule ───── SQLite 与领域存储实现
  ├─ ApplicationModule ───── 领域服务、规则服务、命令/执行器/事件设施
  ├─ TelemetryModule ─────── 遥测设施
  ├─ GameServer ──────────── 启动准备 + NetworkingModule + ProtocolModule
  └─ HTTP host ──────────── HttpApiModule + 已启用的 HTTP features（如 GmWebModule）
```

便于跟读的源码：

1. [`ServerComposition.cs`](../Server/src/Dfo.Server.Host/ServerComposition.cs) 配置容器验证并登记通用模块。
2. [`GameServerHostingExtensions.cs`](../Server/src/Dfo.Server.GameServer/GameServerHostingExtensions.cs) 在监听器启动前加入游戏启动服务，并注册网络与协议模块。
3. [`GameServerStartupService.cs`](../Server/src/Dfo.Server.GameServer/GameServerStartupService.cs) 执行游戏端准备并管理就绪状态。
4. [`HttpApiHostingExtensions.cs`](../Server/src/Dfo.Server.HttpApi/HttpApiHostingExtensions.cs) 将启用的 HTTP features 挂入 Host 的 web host。
5. [`GmWebModule.cs`](../Server/src/Dfo.Server.GmWeb/GmWebModule.cs) 提供 GM/玩家后台 feature；GM 后端 API 与前端 `Web/gm-admin/` 分开。

开关、精确启动/停机次序、配置覆盖和就绪检查见[宿主运行时规范](../knowledge/architecture/runtime-and-clock.md)及[运维索引](../knowledge/architecture/ops-and-release-pointers.md)。

## 游戏入站请求

常见玩法消息沿如下主路径运行：

```text
TCP 接收
  → Networking 帧适配与连接上下文
  → 协议 decoder / message handler
  → CommandBus
  → GameplayExecutor（单消费者 FIFO）
  → 协议 CMD
  → DomainService（世界事实与用例编排）
  → RuleService / pure Rules（内容 + facts → 决策）
  → 显式 work unit / 持久化
  → command outbox / projection
  → OutboundSender
```

Handler 负责将解码后的请求和精确连接上下文提交为命令，不应该把领域业务塞进网络插件。Protocol CMD 持有用例阶段、工作单元和投影顺序；领域服务负责访问世界状态；RuleService 读取内容输入并只根据传入 facts 作规则决策。PVF 文件由 Infrastructure 的内容源经 `Dfo.Pvf` 读取。

### 实际协议切片示例：装备魔法封印

这个切片可作为追踪一条完整 Game 请求的具体例子：

1. [`MagicSealRegistration`](../Server/src/Dfo.Server.Protocol/Game/MagicSeal/MagicSealRegistration.cs) 注册两个客户端消息、decoder、回包 encoder 和 Protocol CMD handler。
2. [`MagicSealHandler`](../Server/src/Dfo.Server.Protocol/Game/MagicSeal/MagicSealHandler.cs) 将消息包装为 [`GameMagicSealCommand`](../Server/src/Dfo.Server.Protocol/Game/MagicSeal/GameMagicSealCommand.cs) 并发送到命令总线。
3. `GameMagicSealCommandHandler` 校验会话/请求，声明写工作单元，再调用 `IEquipmentMagicSealDomainService`；成功后投影完成通知，拒绝按协议定义回包。
4. Application 的装备魔封领域服务和规则服务负责状态操作与候选内容决策；PVF 解析位于 Infrastructure 的 `PvfEquipmentMagicSealContentSource`。

本例只用来说明导航；线级字段与行为证据以 [`protocol/game/client-to-server/0x0191.md`](../protocol/game/client-to-server/0x0191.md) 为准，业务边界以[背包与物品专题](../knowledge/domains/inventory/README.md)为准。

## 命令、事务与并发

- `GameplayExecutor` 串行执行需要访问玩法状态的作业；玩法代码不应通过新增自建锁来创建第二套并发模型。
- 写入必须经显式工作单元声明参与者和提交边界。网络/HTTP 回调提交命令并等待执行结果，不绕开命令路径直接修改领域数据。
- CMD 内登记的出站消息随提交成功交给发送端；回滚或提交不确定时按运行时安全边界处理，不能把“已运行到某行代码”等同于“已持久成功”。
- 事件、投影、Reliable/LiveOnly 交付、选角/离场协调及队列约束有各自生命周期语义。

`GameplayExecutor` 可从 [`Execution/GameplayExecutor.cs`](../Server/src/Dfo.Server.Application/Execution/GameplayExecutor.cs) 开始读。事务与异常后连接处置的完整规则见[宿主运行时规范](../knowledge/architecture/runtime-and-clock.md)和[执行器持久性规范](../knowledge/architecture/executor-persistence.md)。

## HTTP / GM 请求

Gate API endpoints 由 `Dfo.Server.HttpApi` 映射；GM 管理页和玩家自助后台 endpoints 由 `Dfo.Server.GmWeb` 映射。GM 页面本身由 GM Web 从发布目录静态服务，前端源码在 `Web/gm-admin/src/`。GM 写操作的 endpoint 标记为 gameplay operation 并经 HTTP operation/内部命令进入统一执行器；健康检查和静态文件等不触及玩法状态的路由除外。业务编排通常落在 `Dfo.Server.Application/`，持久化实现位于 `Dfo.Server.Persistence/`。

跟读方法：从 `GmWebModule` 找 `MapEndpoints`，进入具体 endpoint，再查它提交的 HTTP operation/内部命令及对应领域服务；不要仅凭 URL 把功能归类到某一层。

路由、认证、CSRF、监听隔离和 readiness 要求见 [Gate API 手册](../Document/GateApi.md)、[GM 后台手册](../Document/gm-web-admin.md)及[运维索引](../knowledge/architecture/ops-and-release-pointers.md)。

## SQLite 与 Schema

SQLite 生产实现属于 Persistence。唯一角色库 Schema 声明入口为 [`CharacterDatabaseSchema.cs`](../Server/src/Dfo.Server.Persistence/Schema/CharacterDatabaseSchema.cs)；迁移为离线工具 `Tool/DbMigrate/` 的职责。

当前代码声明的 Schema 版本为 **112**（`CharacterDatabaseSchema.Version`）。版本号可能随代码变化；升级规则、迁移测试和运行时数据库路径应查看当前源码与[分层架构规范](../knowledge/architecture/layering-and-feature-guide.md)，不要将 Wiki 数字作为动态版本 API。

## 时间与后台任务

业务时间使用注入的 `TimeProvider` 和统一游戏日切规则；周期奖励/资格不以后台定时器曾成功触发作为唯一真源。任务调度负责提醒、巡检或短时推进，持久状态由用例在登录、查询或使用时按时间/期号结算。详细不变量见[运行时与时钟规范](../knowledge/architecture/runtime-and-clock.md)。
