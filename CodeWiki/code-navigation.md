# 按代码任务导航

[返回 Code Wiki 首页](README.md) · [项目地图](project-map.md)

## 修改一个既有业务

1. 从 [`knowledge/domains/index.md`](../knowledge/domains/index.md) 找该业务域，阅读域主页和相关专题。
2. 从专题的 `code_roots`、Protocol 页或下表跳到实现。
3. 先找 `Dfo.Server.Abstractions` 契约，再找 Application owner 和对应的 Infrastructure/Persistence/Protocol adapter。
4. 查相邻测试项目的同类用例和架构守护测试。
5. 协议线级事实以 `protocol/` 为准；代码意图和业务 SSOT 不代表实机验收。

## 常见问题到代码入口

| 如果你要…… | 通常先看…… | 同步参考 |
|---|---|---|
| 确认生产服务如何装配 | `Server/src/Dfo.Server.Host/ServerComposition.cs`、`Server/src/Dfo.Server.GameServer/` | [宿主运行时规范](../knowledge/architecture/runtime-and-clock.md) |
| 加/改一个 Game 或 Channel 协议 | `Server/src/Dfo.Server.Protocol/<Channel\|Game>/<Slice>/`、`ProtocolModule.cs` | [协议切片规范](../knowledge/architecture/networking-and-protocol-slices.md)、[`protocol/README.md`](../protocol/README.md) |
| 跟一个游戏请求从字节到状态 | `Networking/Framing` → `Protocol` slice → `Application` CMD/domain service | [运行时与请求路径](runtime-flows.md) |
| 改业务规则或 PVF 解析 | Application `*RuleService`/`*Rules`；Abstractions 内容契约；Infrastructure `Content/Pvf*` | [分层规范](../knowledge/architecture/layering-and-feature-guide.md)、对应业务域 SSOT |
| 改 SQLite 行、表或索引 | `Persistence/Schema/CharacterDatabaseSchema.cs`、对应 Persistence store/table、`Tool/DbMigrate/` | [Schema 迁移规则](../knowledge/architecture/layering-and-feature-guide.md#数据库表归属与-schema-迁移规范) |
| 改 GM 页面或 API | `Web/gm-admin/src/` → `Dfo.Server.GmWeb/` → Application operation/domain service | [GM 手册](../Document/gm-web-admin.md)、[运维索引](../knowledge/architecture/ops-and-release-pointers.md) |
| 改 Gate 登录/注册 HTTP | `Dfo.Server.HttpApi/` 与 `Dfo.Server.Application/Authentication/` | [`Document/GateApi.md`](../Document/GateApi.md) |
| 改网络帧、收发或关闭行为 | `Dfo.Server.Networking/Framing/`、`Runtime/`、`Outbound/` | [网络与协议切片规范](../knowledge/architecture/networking-and-protocol-slices.md) |
| 改执行器、事务、投影或离场 | `Application/Execution/`、`Transactions/`、`Commands/`、`Sessions/`、`Notifications/` | [运行时规范](../knowledge/architecture/runtime-and-clock.md)、[持久性规范](../knowledge/architecture/executor-persistence.md) |
| 新增 PVF 内容检查/探针 | `Tool/PvfProbe/` 或 `Dfo.Pvf` 及 Infrastructure 内容源 | [PVF 与 GM 工具规范](../knowledge/architecture/pvf-and-gm-tooling.md) |
| 生成或校验发布包 | `Tool/Release/release.py` | [构建、测试与发布索引](../knowledge/architecture/ops-and-release-pointers.md) |

这是常用起点，不是文件归属的机械规则；职责归属由架构规范和周边同类实现决定。

## 协议切片跟读顺序

对于既有切片，建议按下面顺序阅读，而不是先从全局注册表开始搜索所有 handler：

1. `<slice>Registration.cs`：看消息键、decoder/encoder、handler/CMD 映射和投影注册。
2. 消息/codec/decoder：确定代码接受的数据形状；线级结论再与 `protocol/` 对照。
3. 薄 handler：看如何构造 dispatch context 并提交协议 CMD。
4. CMD 与 handler：看工作单元、业务 owner、失败回包和成功投影。
5. Application 服务/规则服务：确认规则事实、状态所有权、内容输入和副作用边界。
6. 相关单测、集成测试、注册/依赖架构测试。

协议切片完整构成与拒绝的依赖形状见[协议切片规范](../knowledge/architecture/networking-and-protocol-slices.md)。

## 修改持久化时的边界检查

- 领域表属于 Persistence；Schema 的唯一声明是 `CharacterDatabaseSchema`。
- 仅新增查询/写入不一定需要改 Schema；若新增列、表或索引，应同时检查版本、DbMigrate 步骤、旧库迁移测试和新库结构等价测试。
- 迁移是离线运维，不在服务启动时偷偷修补旧库。
- Store 通过 Abstractions 契约暴露给 Application；不要从 Application 引用具体 SQLite 类型。

精确裁定以[分层与 Schema 迁移规范](../knowledge/architecture/layering-and-feature-guide.md)及[执行器数据库持久性规范](../knowledge/architecture/executor-persistence.md)为准。

## 构建与测试入口

从仓库根目录执行；根目录 [`global.json`](../global.json) 和 Server 共享构建属性决定 SDK 与编译规则：

```bash
dotnet build Server/86JP.Server.slnx
dotnet test Server/86JP.Server.slnx --filter 'Category=Unit'
```

`Category=Unit` 是无 PVF 的 PR 单元/架构守护口径；真实 PVF、SQLite、Socket 与 Host 测试按测试条件运行，缺少 `PVF_ARCHIVE_PATH` 时部分 PVF 用例可能跳过。执行完整内容验证前应准备正确版本的 `Script.pvf` 并核对跳过和失败数。

GM 前端：

```bash
cd Web/gm-admin
npm test
npm run build
```

解决方案项目与测试分类见 [`86JP.Server.slnx`](../Server/86JP.Server.slnx)；已知构建环境问题、完整 CI、发布、版本号和 PR 流程见[构建/运维索引](../knowledge/architecture/ops-and-release-pointers.md)。

## 文档与证据

- 编辑业务规则时更新所属 `knowledge/domains/<domain>/` 专题，不要在 Wiki 复制业务规则。
- 编辑客户端/协议事实时更新相应 `protocol/` 页及索引，不要把服务端解析推断写成 A21 实机事实。
- `knowledge/architecture/` 与 `knowledge/domains/` 新增或修改后按知识库规范运行 `python knowledge/scripts/build-index.py`。
- Code Wiki 仅补充代码导航、入口和调用路线；当目录或入口移动时修复链接，并检查它仍与生产组合和项目列表一致。
