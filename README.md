# 86JP

DNF 86JP 版本的服务端重实现及协议知识库。客户端补丁与登录器已拆为独立私有仓库。

**要动代码，先读 [`AGENTS.md`](AGENTS.md)**——那是本仓的架构图与硬性约定。本页只说明**东西都在哪**。

## 目录

| 目录 | 是什么 |
| --- | --- |
| [`Server/`](Server/) | 服务端。`86JP.Server.slnx`，.NET 10，源码在 `src/`、判据在 `tests/` |
| [`protocol/`](protocol/README.md) | **协议资料库**。客户端协议的结论**及其证据**，四层组织，规矩见它自己的 README |
| [`knowledge/`](knowledge/INDEX.md) | **常青资料库（SSOT）**。业务领域手册（`domains/`）、架构与工程规范（`architecture/`）与协议反查表，规矩见 [`knowledge/README.md`](knowledge/README.md) |
| [`Tool/`](Tool/) | 独立工具：`PvfProbe`（探档案）、`WireSmoke`（打线）、`CrapMeter`（量变更风险，见 [PVF 索引与工具链](knowledge/architecture/pvf-and-gm-tooling.md)） |

## Server

项目引用形成多条边界，`Application` 不引用 `Infrastructure`、`Persistence` 或 `Networking`。
下图箭头表示“引用”，省略各项目对 `Data` / `Abstractions` 的共同引用：

```text
Application → Abstractions → Data
Infrastructure → Dfo.Pvf
Protocol → Application, Networking
HttpApi → Application
GmWeb → HttpApi, Application
GameServer → Protocol, Networking, Infrastructure
Host → GameServer, HttpApi, GmWeb, Application, Infrastructure, Persistence
```

| 项目 | 装什么 |
| --- | --- |
| `Dfo.Server.Data` | 纯数据形状，无行为 |
| `Dfo.Server.Abstractions` | 跨项目契约。**接口后缀就是它的类别**，对照表在 `AGENTS.md` |
| `Dfo.Server.Application` | 领域服务、领域 store、规则服务、命令处理器 |
| `Dfo.Server.Infrastructure` | 读归档（PVF）的内容源 |
| `Dfo.Server.Persistence` | SQLite 落库 |
| `Dfo.Server.Networking` | Socket 与 TouchSocket 边界 |
| `Dfo.Server.Protocol` | 按 `<Endpoint>/<Protocol>/` 切片的协议实现 |
| `Dfo.Server.HttpApi` | gate 接口（网关与单机启动器的状态、注册、登录）、token 认证与 HTTP 边界 |
| `Dfo.Server.GmWeb` | GM 管理 HTTP 功能 |
| `Dfo.Server.GameServer` | Game 服务组合与启动编排 |
| `Dfo.Server.Host` | Generic Host 组合根 |
| `Dfo.Server.Utilities` | 空项目占位 |
| `Dfo.Pvf` | 档案读取库 |

`Server/tests` 按生产项目一一对应，另有 `Integration/`。

### 构建与判据

```bash
dotnet build Server/86JP.Server.slnx
PVF_ARCHIVE_PATH=<Script.pvf 的路径> dotnet test Server/86JP.Server.slnx --nologo
```

**那两条 `A_missing_archive_*` 跳过是「档案确实加载了」的标志**，不是缺陷：它们各有一句
`Skip.If(ContentArchive.Available, …)`，只在**够不到档案**时才真跑。一跑下来它们没被跳过，
说明这次根本没读到档案，内容侧的判据全都没验到。

`TreatWarningsAsErrors` 是开的，CS9113（未读的主构造器参数）是错误：**加了接口却没接线，编译不过。**

## 资料库与历史文档归档

本仓现行文档已统一收口为两座结构化资料库：

1. **[`protocol/`](protocol/README.md)**（L0 协议层）—— 客户端字节布局、帧规约、收发流程与逆向证据。
2. **[`knowledge/`](knowledge/INDEX.md)**（L2 业务域 + L3 架构规范）—— 按 14 个业务域与 6 篇架构规范组织的常青事实源（SSOT），支持自动索引与协议反查（[`knowledge/protocol-map.md`](knowledge/protocol-map.md)）。

现行规则按[业务域](knowledge/domains/index.md)查找。[发布手册](Document/README.md)保留交付路径。追溯旧资料见[迁移说明](knowledge/migration/README.md)。

**事实该写在哪、什么值得写、过期的怎么办**，见 [`knowledge/README.md`](knowledge/README.md)。

## 独立客户端项目

- [补丁与调试研究](https://github.com/Gloria-GK-406/DNF-JP-86-ClientHack)
- [Windows登录器](https://github.com/Gloria-GK-406/DNF-JP-86-Launcher)

三个仓库本地同级放在 `E:/Project/DNF`。服务端构建不引用两个客户端仓库。拆分记录已归档至 `Backups/docs-retired-202612/server-repo/Document/repository-split-20260926.md`。

## 开源协议

本项目采用 **GNU Affero General Public License v3.0（`AGPL-3.0-only`）** 开源，完整条款见 [`LICENSE`](LICENSE)。任何对本项目的修改、二次开发或通过网络对外提供服务（包括架设服务端），均须依据 AGPL-3.0 协议向用户提供对应的完整源代码。
