<!--
模板说明：复制本文件到 knowledge/domains/<domain>/<topic>.md，替换尖括号占位符并删除本注释块。
-->
---
id: domain.<domain>.<topic>
title: <中文标题>
layer: domain
domain: <domain>
status: draft # active | draft | stub | deprecated
protocols: []
code_roots: []
evidence: []
updated: YYYY-MM-DD
---

# <中文标题>

一句话说明本专题解决的具体业务场景与适用范围。

## 触发入口与前置条件

- **触发方式**：客户端请求 / 定时任务 / 其他领域事件。
- **前置校验**：角色状态、权限、资源余额、冷却或开关等硬性门槛。

## 核心规则与状态流转

- 按清晰条目或状态表写明业务规则、数值计算口径与边界条件。
- 涉及多步流程时，说明每一步的状态变更与提交时机。

## 数据模型与持久化

- 涉及的核心实体、字段语义与数据库表更新范围。
- 注明事务边界与跨表一致性要求。

## 协议交互说明

> 字段偏移、宽度与实机样本以 `protocol/` 为准，本节只说明本域消费哪些语义字段、返回何种业务结果码以及附带哪些推送通知。

- 请求与响应：`protocol/game/client-to-server/0xXXXX.md`
- 关联推送：`protocol/game/server-to-client/NOTI-0xYYYY.md`

## 错误处理、幂等与并发约束

- 常见失败分支及预期错误码/回滚行为。
- 重复请求、并发操作或断线重连时的保护机制。

## 代码与测试映射

- **实现路径**：列出核心 Handler、Service 与 Repository 路径。
- **测试覆盖**：列出对应的单元测试与集成测试类/场景。

## 证据与参考

- 链接支撑本专题客户端行为断言的 `protocol/` 文档或已归档证据。
