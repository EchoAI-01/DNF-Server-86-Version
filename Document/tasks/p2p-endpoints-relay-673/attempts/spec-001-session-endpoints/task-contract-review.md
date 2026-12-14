---
kind: rks-task-contract-review
contract_path: Document/tasks/p2p-endpoints-relay-673/attempts/spec-001-session-endpoints/TaskContract.md
contract_revision: 1
reviewer: /root/endpoints_contract
selection_basis: 独立审核者，未参与契约建模、意图对齐或路线选择，按会话生命周期和验收范围核查能力选取
verdict: approved
---

# 精确会话端点契约审核

**通过，无阻断项。** 依据用户确认的[根契约第 1 版](../../TaskContract.md)、后续授权“可以，开始实施吧。”、[任务分工](../../routing-decision.md)、[仓库规范](../../../../../AGENTS.md)和[新功能流程](../../../../../knowledge/architecture/layering-and-feature-guide.md)，本次仅放行[子契约第 1 版](TaskContract.md)的隔离开发与验证。用户验收前不得创建 PR，未授权上线。

八项意图均有唯一归属。对照根契约核查如下。

- RI-1、RI-2 为 `in_scope`。按 SC-1 至 SC-3 对照内外网原报、TCP 观察和获准发布值，检查端口序、异常与补发、会话替换及迟到写入。端点仅存在内存，退队保留有效会话端点。重启后中继授权的验证由根契约统筹。
- RI-4、RI-6 为 `in_scope`。按 SC-7、SC-8 核实脱敏关联、重连区分和隔离记录。自动测试、A21 实测和未测跨公网结果分列。
- RI-3、RI-5、RI-7、RI-8 为 `preserved_upstream`。根契约将原生中继交第二子规格，将遥测交 `feature/telemetry-module`，保留对主动切路、线路优化、其他玩法扩展及附带问题的排除。共享消费者仍须回归。端点通过不能替代原生中继验收。

| 维度 | 证据等级 | 依据 | 影响 |
|---|---|---|---|
| quality | observed | 引用 SC-1 至 SC-3 的输入、会话和下发比对条件 | 能判别覆盖、误发和旧会话污染 |
| efficiency | proxy | 端点验证独立于中继握手补证 | 预计减少等待 |
| cost | proxy | 复用会话内存存储，无迁移 | 预计减少存储改造工作 |
| cognitive burden | proxy | 成功条件沿用根契约编号 | 便于复核，需对照根文档 |
| actual human participation | observed | 用户明确范围并授权开始实施 | 可开始开发，实机结果尚待用户确认 |
