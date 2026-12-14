---
kind: rks-task-contract
revision: 1
state: ready
parent: ../../TaskContract.md
contributes_to: [SC-1, SC-2, SC-3, SC-7, SC-8]
depends_on: []
---

# 精确会话端点

## Context
### Source Request
用户要求保留内外网独立信息，按会话失效，只存内存。
### Current Situation
同一 TCP 地址覆盖两条候选，固定 NAT 与 MTU，报告丢失。
## Goal
保存报告、独立观察和可授权发布的端点，保证刷新和清理正确。
## Scope
### In
组队报告、共享读取者回归、会话生命周期、端口字节序、日志关联。
### Out
原生中继由第二子规格负责。遥测和公网实测边界沿用上级。
## Root Intent Coverage
| Intent ID | Disposition | 归属与理由 |
|---|---|---|
| RI-1、RI-2 | in_scope | SC-1 至 SC-3 的端点部分 |
| RI-4、RI-6 | in_scope | SC-7、SC-8 的端点部分 |
| RI-3、RI-5、RI-7、RI-8 | preserved_upstream | 根契约保留中继及排除范围 |
## Constraints
遵循上级所有约束。未经授权的目的地不可发布，不能凭 TCP 拼出不同出口的 UDP 映射。
## Success Conditions
以根契约 SC-1、SC-2、SC-3 原文为准。SC-7、SC-8 提供会话级脱敏关联和隔离验证记录。实机结果单列。
## Authorization
| Capability | Evidence | Authorized scope |
|---|---|---|
| task | 用户“可以，开始实施吧。” | 隔离实现与验证，不发布 |
