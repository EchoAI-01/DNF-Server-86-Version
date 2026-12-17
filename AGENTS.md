# AGENTS.md — 86JP 服务端

DNF 日服 Act.86 客户端的服务端仿真，使用 .NET 10。
本仓承载服务端、服务端工具和协议知识库；客户端补丁与调试研究属于
`DNF-JP-86-ClientHack`，Windows 登录器属于 `DNF-JP-86-Launcher`。
旧单体 `E:\Project\86JP` 只供行为对照，不作为结构参考。

## 项目结构

| 目录 | 内容 |
|---|---|
| `Server/` | 服务端解决方案 `86JP.Server.slnx`、共享构建配置与测试 |
| `Server/src/` | Data / Abstractions 契约，Application 领域编排，Infrastructure 内容源，Persistence 存储，Protocol 协议，Networking 传输；Host 组合 HTTP、GM 与游戏组件 |
| `Web/gm-admin/` | GM 管理页面源码 |
| `protocol/` | 协议逆向结论与证据的权威知识库 |
| `Tool/` | PVF 探针、打线工具、CRAP 采集及发布工具 |
| `knowledge/` | **常青资料库（SSOT）**：业务领域规格（`domains/`）、架构与工程规范（`architecture/`）、自动索引（`INDEX.md`、`protocol-map.md`）与迁移台账 |

请求主线：薄消息 handler → 协议 CMD → 领域服务 → 规则／存储；
CMD 在唯一玩法执行器中划分事务并登记投影，作业结束后由发送端交付。

## 按任务读取

开始相关工作前，读取对应文档；这些专项约束与本文件共同构成开发要求。
按任务选择，无需每次读取全部文档。跨主题改动读取涉及的各项。

| 任务 | 阅读入口 |
|---|---|
| 检索全部业务域或按协议号反查域 | [资料库总地图](knowledge/INDEX.md)、[协议反查表](knowledge/protocol-map.md) |
| 开发新功能、新建模块、调整职责／依赖／接口或重构判断 | [分层架构、领域建模与新功能接入规范](knowledge/architecture/layering-and-feature-guide.md) |
| 新增或修改协议、handler、CMD | [传输帧、协议切片与失谐边界规范](knowledge/architecture/networking-and-protocol-slices.md)、[协议知识库规则](protocol/README.md) |
| 开展 A21 客户端逆向、排查 `.vmp1` / 包装器 / B1 重定位或取证避坑 | [A21 客户端逆向、壳层与 VMP 流水线指南](knowledge/architecture/client-reversing-and-vmp-guide.md)、[A21 普查锚点与原语](protocol/patterns/data/probes/a21-census-anchors.md) |
| 修改执行器、事务、调度、发件箱、时钟、宿主组件或领域事件 | [宿主运行时、执行器、时钟与周期规范](knowledge/architecture/runtime-and-clock.md) |
| 修改角色、会话、当前状态、经验、技能或外貌 | [角色域总览](knowledge/domains/character/README.md) |
| 修改物品、容器、移动、装备、分解或副职业 | [背包与物品总览](knowledge/domains/inventory/README.md)、[新版背包底座与统一资产赋予](knowledge/architecture/inventory-and-asset-core.md) |
| 新增或修改地下城、特殊副本、塔、深渊、虚弱或复活币 | [地下城与副本总览](knowledge/domains/dungeon/README.md) |
| 修改地面掉落抽取、掉落倍率、翻牌或袖珍罐 | [掉落、翻牌与开罐总览](knowledge/domains/drops/README.md) |
| 修改契约（黑钻、达人、霸王、成长、晶之、遗忘、魔王） | [契约系统总览与插件开发](knowledge/domains/contracts/README.md) |
| 修改商城、NPC 商店、礼包或秘密商店 | [商城系统总览](knowledge/domains/shop/README.md) |
| 新增或修改托管活动、限时玩法或城镇活动 NPC | [活动系统总览](knowledge/domains/activities/README.md)、[重点托管活动专题](knowledge/domains/activities/featured-events.md) |
| 修改决斗场（房间、对局、结算、离场、决斗大厅） | [决斗场与 PVP 总览](knowledge/domains/pvp/README.md) |
| 修改组队、匹配大厅、P2P、任务、邮箱、宠物、拍卖行、公会或结婚婚房 | [业务领域注册表](knowledge/domains/index.md) |
| 修改数据库表结构、迁移旧库、Gate API、GM/玩家工具链 | [分层与 Schema 迁移](knowledge/architecture/layering-and-feature-guide.md)、[Gate 接口](Document/GateApi.md)、[PVF 索引与 GM/玩家工具链](knowledge/architecture/pvf-and-gm-tooling.md) |
| 构建、运行、测试、提交 PR、分支收尾或发布 | [构建、测试、运维与发布索引](knowledge/architecture/ops-and-release-pointers.md) |
| 编写或整理文档、注释、证据与退役旧文档 | [资料库规范](knowledge/README.md)、[历史资料定位](knowledge/migration/README.md)（仅溯源时读取） |

## 功能开发、审核与版本号

- 新功能必须按 [分层架构、领域建模与新功能接入规范](knowledge/architecture/layering-and-feature-guide.md) 执行：新建独立工作区，收集
  客户端探查、70 服务端及上游参考资料，阅读审核规范并确定方案，再实现与验证。
  使用当前主干实际使用的数据库准备用户测试，明确功能测试步骤及顺序；用户测试通过后才创建 PR。
- 创建 PR 前先拉取主干，有更新则先把任务分支变基到最新主干、处理冲突，再提 PR
  （见 [构建、测试、运维与发布索引](knowledge/architecture/ops-and-release-pointers.md)）。
- 所有 PR 都要完成 Codex 审核闭环：等待审核结果，
  逐条修复或回复理由后留言纯文本 `@codex review` 复审，直到当前提交通过；再等当前提交 CI 通过后合并，
  并删除远端、本地任务分支及任务工作区（见 [构建、测试、运维与发布索引](knowledge/architecture/ops-and-release-pointers.md)）。
- 版本号只由用户授权后在主干上修改，任何开发分支和 PR 都不改
  （见 [构建、测试、运维与发布索引](knowledge/architecture/ops-and-release-pointers.md)）。

## Code Review Rules

- PR 审核只评估架构漂移，不重复功能正确性或实机验收。审核前必须读取
  [分层架构、领域建模与新功能接入规范](knowledge/architecture/layering-and-feature-guide.md)，并按变更范围读取相关专项约束。
- 先检查职责归属、既有能力复用和周边同类实现，再区分实现错位与架构本身的限制。
- 严重结构信号或明确放错的实现不通过，轻微错位只作建议；当前架构完整承接则通过；
  范围小且孤立的架构例外可通过但须说明；
  结构较大且与架构存在根本冲突时不通过，交由人工接手。具体证据与裁定条件以专项规范为准。

## 简单约定

- 注释说明代码表达不了的原因、来源、不变量和刻意保留的边界，不复述代码。
- 异常只表达失败。预期内的状态（虚拟槽、等待被唤醒或到点、计时被先到的操作取消）走普通分支，不抛也不记日志；不影响继续运行的数据或内容异常记 warning 后降级处理；请求无法完成、非法输入和停机取消才抛异常。
- 文档保留当前规则、设计考量、有效的坑及证据边界；不记录演化过程、评审轮次或修复流水账。
- 每种事实只在所属专项文件维护，其他位置引用；修改结论时直接更新正文。
- 区分实现、自动测试与 A21 实机验收；参照资料和设计意图不能当作本仓已实现的证据。
