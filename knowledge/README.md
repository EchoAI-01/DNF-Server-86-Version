# DNF 86JP 服务端知识库

本目录是 86JP 服务端的**常青知识库（Living SSOT）**，记录当前仍然生效的业务领域规则、架构裁定与工程规范。

## 从问题出发

- 查业务规则或代码入口，先看[业务领域注册表](domains/index.md)，按域进入总览或[专题索引](INDEX.md)。
- 已知协议号，用[协议反查表](protocol-map.md)找业务域。字段、实机证据和未决问题回到[协议目录](../protocol/catalog.md)。
- 查分层、事务、持久化或发布，读[架构导航](architecture/README.md)。安装运维看[随包手册](../Document/README.md)。
- 只有追查历史实验或旧路径时才查[迁移说明](migration/README.md)。证据中的 `提交号:路径` 可直接传给 `git show`，工作区资料使用本机路径。

## 五层知识模型

不同性质的知识各有唯一归处，避免同一事实在多处抄写并逐渐漂移：

| 层级 | 位置 | 回答什么 | 性质 |
|---|---|---|---|
| **L0 协议层** | [`protocol/`](../protocol/README.md)（本仓） | 客户端线级帧结构、opcode 字段布局、跨协议流程编排与逆向证据 | 实机 / 反汇编事实 |
| **L1 客户端调试层** | `DNF-JP-86-ClientHack/Docs/`（ClientHack 仓） | 客户端补丁宿主、地址台账、b1 重建与抓包运行手册 | 客户端工程资料 |
| **L2 业务域层** | `knowledge/domains/`（本目录） | 各服务端业务域的领域模型、状态机、结算口径、边界规则与实现映射 | 服务端领域 SSOT |
| **L3 架构与工程层** | [`knowledge/architecture/`](architecture/README.md) 及运维规范 | 跨业务域的架构原则、表归属裁定、新功能接入规范、基础能力与运行约定 | 服务端全局规范 |
| **L4 游戏设定参照** | `DNF-Game-Design`（外部参照资料） | 原版游戏数值与玩法设定语义，仅作设计参考，不自动等同于本服务端实现 | 上游参考 |

## 两态生命周期

知识库严格区分**常青事实**与**历史痕迹**，二者不混放：

- **Living SSOT（常青态）**：位于 `knowledge/` 下，状态为 `active` / `draft` / `stub`。文档随代码与实机验证同步更新；旧结论被推翻后直接原地修订或删除，不在正文中并排保留新旧两套方案。
- **退役归档 / 工作日志（Retired / Ephemeral）**：一次性调研笔记、阶段性迁移矩阵、排障流水账，以及内容已被吸收的旧 `Docs/`、`Document/` 文档。它们不属于常青知识，退役后移出主干并只读留底。

## 与 `protocol/` 的三条分界铁律

涉及协议与业务交界时，一律按以下三条裁决：

1. **线级事实归 `protocol/`，领域规则归 `knowledge/`**
   帧头、字段偏移与宽度、opcode 身份、客户端构包/解包路径与实机触发顺序属于 `protocol/`；表结构归属、数值计算口径、事务边界、幂等与并发约束属于 `knowledge/`。
2. **互相引用，不跨目录抄写**
   `knowledge/` 通过 Frontmatter 的 `protocols` 字段和正文链接指向 `protocol/` 文档，不复制协议字节表或十六进制样本；`protocol/` 也不抄写服务端建表方案与领域设计。
3. **客户端行为断言以 `protocol/evidence.md` 为准**
   凡在 `knowledge/` 中引用客户端真实行为，必须指向 [`protocol/evidence.md`](../protocol/evidence.md) 认可的协议页或已归档证据；不得把代码推导或旧设计稿当作已验证的客户端事实。

## 目录组织

```text
knowledge/
├── README.md                  本页：定位、分层、生命周期与维护规范
├── templates/                 标准文档模板
│   ├── domain-overview.md     业务域入口主页模板
│   ├── domain-topic.md        业务域专题文档模板
│   └── architecture-spec.md   架构与工程规范模板
├── architecture/              L3：跨业务域架构裁定与工程规范
│   └── README.md              架构层总览与专题入口
└── domains/                   L2：按业务域拆分的常青领域文档
    └── <domain>/
        ├── README.md          业务域总览（overview）
        └── <topic>.md         业务域专题文档
```

> 业务目录和协议反查表由同一索引脚本生成。

### 模板入口

- 新建或补全业务域主页：[domain-overview.md](templates/domain-overview.md)
- 新建业务域专题文档：[domain-topic.md](templates/domain-topic.md)
- 新建架构/工程规范：[architecture-spec.md](templates/architecture-spec.md)

## Frontmatter 必填规范

除本页（`knowledge/README.md`）、`templates/` 内的模板示例注释以及退役备份区说明外，**`architecture/` 与 `domains/` 下的每篇文档顶部必须严格包含以下 YAML Frontmatter**：

```yaml
---
id: domain.<domain>.overview
title: <中文标题>
layer: domain # domain | architecture | reference
domain: <domain>
status: stub # active | draft | stub | deprecated
protocols: []
code_roots: []
evidence: []
updated: 2026-12-13
---
```

字段约束：

- `id`：全库唯一标识符。业务域主页为 `domain.<domain>.overview`，专题页为 `domain.<domain>.<topic>`，架构规范沿用 `arch.<topic>`。
- `title`：简洁的中文标题，与正文一级标题语义一致。
- `layer`：仅允许 `domain`、`architecture`、`reference`。
- `domain`：所属域标识（如 `inventory`、`dungeon`；架构层统一填 `architecture`）。
- `status`：
  - `active`：已与当前代码或实机事实核对，可作为权威依据。
  - `draft`：正在整理或迁移中，内容尚未全部核验。
  - `stub`：占位骨架，尚未迁入正文内容。
  - `deprecated`：准备退役的过渡态，应在完成引用清理后移出主干。
- `protocols`：关联的协议号或 `protocol/` 相对路径列表；无则填 `[]`。
- `code_roots`：对应的服务端代码目录或关键文件路径列表；无则填 `[]`。
- `evidence`：支撑关键结论的证据路径列表；无则填 `[]`。
- `updated`：最近一次实质内容更新日期，格式 `YYYY-MM-DD`。

## 日常维护

直接修订所属专题，区分当前实现、历史样本和实机结论。新证据优先链接仓库内的协议页或源文件。旧目录清点和台账只用于本次迁移，日常改动无需登记。随发布包分发的手册保留原路径。

## 构建与校验索引

新增、修改或退役 `knowledge/` 下的文档后，在仓库根目录运行索引脚本以校验 Frontmatter 并刷新索引：

```powershell
python knowledge/scripts/build-index.py
```

若脚本报告缺失必填字段、非法 `status`/`layer` 或重复 `id`，必须在合并前修复。
