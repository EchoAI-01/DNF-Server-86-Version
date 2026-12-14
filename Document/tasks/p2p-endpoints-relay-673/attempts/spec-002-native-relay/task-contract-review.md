---
kind: rks-task-contract-review
contract_path: Document/tasks/p2p-endpoints-relay-673/attempts/spec-002-native-relay/TaskContract.md
contract_revision: 2
reviewer: /root/relay_contract
selection_basis: 独立审核者，未参与建模、对齐或选路，按原生组队通信与验收范围核对
verdict: approved
---

# 原生组队中继契约审核

**通过，无阻断项。** 依据用户确认第一阶段范围及“可以，开始实施吧。”、[根契约第 1 版](../../TaskContract.md)、[根审核](../../task-contract-review.md)、[分工表](../../multi-spec-map.md)、本仓 AGENTS.md 和[子契约第 2 版](TaskContract.md)。授权覆盖隔离实现和验证，尚无实机验收、PR 或上线许可。

## 意图与范围

八项意图均有唯一处置。

- RI-1 为 preserved_upstream，[端点子契约](../spec-001-session-endpoints/TaskContract.md) 承接 SC-1 至 SC-3 的独立内外网端点与发布。
- RI-2、RI-3、RI-4、RI-6 为 in_scope。根约束与 SC-4 至 SC-8 保留内存授权失效、直连和中继对照、停用回退、双向同步、共享消费者回归、关联字段和本地双端验收。公网困难不豁免原生选路证据，未验收仅交付候选。
- RI-5 为 preserved_upstream，已核实 feature/telemetry-module 独立工作区。遥测采集由其负责，关联信息仍由本任务交付。
- RI-7、RI-8 为 not_applicable。根契约明确排除客户端改造、主动切路、线路优化、消除所有卡顿、其他玩法扩展及附带问题。中继自身的授权与超时清理仍须验证。

| 维度 | 证据 | 依据 | 影响 |
|---|---|---|---|
| quality | observed | SC-4 至 SC-6 规定双端动作、双向流量和拒绝条件 | 可识别仅建连成功的证据缺口 |
| efficiency | proxy | SC-8 允许本地对照 | 预计减少等待公网环境的时间 |
| cost | proxy | 继承内存约束，遥测另做 | 可避免重复存储，带宽成本未测 |
| cognitive burden | proxy | 覆盖表注明端点与遥测责任方 | 便于定位验收归属 |
| actual human participation | observed | 用户已认可根范围并授权实施 | 可启动隔离开发，尚无实机通过结论 |
