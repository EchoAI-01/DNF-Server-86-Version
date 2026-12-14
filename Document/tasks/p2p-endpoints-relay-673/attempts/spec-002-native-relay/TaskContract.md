---
kind: rks-task-contract
revision: 2
state: ready
parent: ../../TaskContract.md
contributes_to: [SC-4, SC-5, SC-6, SC-7, SC-8]
depends_on: []
---

# A21 原生组队中继
## Context
### Source Request
用户确认第一步加入独立可停用的原生 P2P 中继，遥测另做。
### Current Situation
登录存在候选地址，发现服务不转发。客户端路径 2 的 TCP 握手及收发可静态追踪。
## Goal
由原版客户端自行选路，直连受阻时可经中继双向通信。
## Scope
### In
取证、登录、配置、授权与回收、隔离回归、关联信息及双端验收说明。
### Out
不改客户端、不强制选路、不扩其他玩法、不做统计。
## Root Intent Coverage
| Intent ID | Disposition | 归属与理由 |
|---|---|---|
| RI-2、RI-3、RI-4、RI-6 | in_scope | 中继授权、转发与验收 |
| RI-1 | preserved_upstream | [端点子契约](../spec-001-session-endpoints/TaskContract.md) 承接 SC-1 至 SC-3 |
| RI-5 | preserved_upstream | 根契约指定的 feature/telemetry-module 负责遥测 |
| RI-7、RI-8 | not_applicable | 根契约排除主动切路、其他玩法和附带问题 |
## Constraints
继承根契约全部约束，禁止开放代理。仅允许当前会话与当前同队对端，停用或故障保留既有登录及直连。
## Success Conditions
根契约 SC-4 至 SC-8 原文适用。隔离自动验证和真实 A21 选路分别报告，实机未完成仅交付候选。
## Authorization
| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 用户“可以，开始实施吧。” | 隔离实现和验证，未授权上线或 PR |
