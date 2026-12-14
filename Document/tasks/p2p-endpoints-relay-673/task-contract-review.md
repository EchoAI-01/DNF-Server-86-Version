---
kind: rks-task-contract-review
contract_path: Document/tasks/p2p-endpoints-relay-673/TaskContract.md
contract_revision: 1
reviewer: /root/contract_review
selection_basis: 全新独立审查者，未参与意图对齐、契约建模或路线选择，按任务所需的协议证据与验收边界核查能力选取
verdict: approved
---

# A21 端点与中继第一阶段契约审查

**通过，无阻断项。** 结论仅适用于上述路径的第 1 版，可进入开发准备。此次审查没有验证客户端兼容性，也不代替用户测试、上线或发布授权。

## 裁定依据

- 用户说明跨公网测试环境难以准备，提出按会话在内存里保留端点、增加 P2P 中继，明确遥测已有另一项工作负责。用户在第一阶段范围对齐后指示“可以，先确定一下任务契约，我们准备开始实施吧”。本轮授权覆盖契约与启动准备。
- 已对齐的范围包括内外地址独立保留、校验发布、NAT 与 MTU、可配置的 Host 中继组件、原生登录地址和握手、双向转发、鉴权与清理、保留直连、提供关联信息。主动切路和线路优化推迟。
- [仓库规范](../../../AGENTS.md)、[新功能接入流程](../../../knowledge/architecture/layering-and-feature-guide.md)、[宿主规则](../../../knowledge/architecture/runtime-and-clock.md)、[协议切片](../../../knowledge/architecture/networking-and-protocol-slices.md)、[组队与 P2P](../../../knowledge/domains/party-p2p/README.md)及[协议证据规则](../../../protocol/README.md)约束状态所有权、组件装配、隔离验证与用户验收。独立开关可按宿主配置生效，不要求新增进程或在线热切换。
- [静态调查第 3 至 5 节](../../issue-673-p2p-static.md)支持候选路径与参数的区分。A 端口有 TCP 连接证据，B 进入候选。握手与转发尚待补证，无法据此认定线上卡顿会消失。

## 意图与排除项核对

| 意图 | 处置 | 核对结果 |
|---|---|---|
| RI-1 | in_scope | SC-1、SC-2 可对照报告、观察值与实际下发，检验参数、异常处理及补发。 |
| RI-2 | in_scope | SC-3、SC-6 区分 Game 会话端点和队伍转发权，覆盖重连、迟到清理和重启。 |
| RI-3 | in_scope | SC-4 至 SC-6 要求原版双端直连与中继对照、异常降级和拒绝未授权转发。 |
| RI-4 | in_scope | SC-7 保留会话、队伍、对端和中继连接的关联交付，重连前后可区分。 |
| RI-5 | preserved_upstream | 用户确认遥测并行开发，已核对独立工作区 `.worktrees/telemetry-module` 对应 `feature/telemetry-module`。采集与分析归该任务，其进度不计入本次验收。 |
| RI-6 | in_scope | SC-8 允许本地受控双端验证，跨公网结论单列。无法证明选路时仍为候选。 |
| RI-7 | not_applicable | 第一阶段保留原生选路，排除客户端改造、按延迟主动切路、线路优化和全面消除卡顿的承诺。 |
| RI-8 | not_applicable | 其他玩法扩展、交易解码及未认证 TCP 空闲连接治理超出本次组队目标，SC-4 仍要求共享消费者回归，SC-6 仍要求中继连接超时清理。 |

八项意图各有唯一处置。排除遥测不排除提供关联信息，排除其他玩法扩展不免除共享路径回归。用户测试仍按仓库要求准备主干实际使用库的一致性副本，用户明确反馈通过前不得创建 PR。

## 五项评估

| 维度 | 证据等级 | 依据 | 实际影响 |
|---|---|---|---|
| quality | observed | SC-4、SC-5 明列双端动作、实际路径和双向流量，SC-6 明列拒绝与回收条件。 | 可识别仅建连成功或仅有汇总统计的证据缺口。 |
| efficiency | proxy | SC-7、SC-8 允许在遥测上线前进行本地双端对照。 | 预计减少等待外部环境的时间，实际耗时未知。 |
| cost | proxy | 范围复用会话内存存储，不增加持久化或重复遥测。 | 预计减少存储与集成工作，协议补证及运行带宽成本尚未测量。 |
| cognitive burden | proxy | SC-1 至 SC-8 将端点、选路、授权、关联与验证边界分别列出。 | 便于按失败位置复核，尚无测试者操作反馈。 |
| actual human participation | observed | 用户亲自说明网络条件、提出存储和中继需求、明确遥测分工并同意先定契约。 | 可据此启动准备，尚无用户对实现的实机验收结论。 |
