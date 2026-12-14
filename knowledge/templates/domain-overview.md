<!--
模板说明：复制本文件到 knowledge/domains/<domain>/README.md，替换尖括号占位符并删除本注释块。
-->
---
id: domain.<domain>.overview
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

一句话概括本业务域的核心职责与在服务端中的位置。

## 边界与职责

- **负责**：列出本域拥有权威裁决权的数据、状态机与业务规则。
- **不负责**：明确相邻域的边界，避免职责重叠（附对应域链接）。

## 核心概念与不变量

- 列出跨专题成立的领域概念、核心状态机与全局不变量（例如唯一性、事务边界、幂等要求）。

## 专题文档

| 专题 | 状态 | 说明 |
|---|---|---|
| `<topic>.md` | `draft` | 简述该专题覆盖的业务场景与规则 |

## 关联协议

> 仅列出与本域直接相关的 `protocol/` 链接与角色说明；线级字节布局与样本保留在 `protocol/`，不在此抄写。

- `protocol/game/client-to-server/0xXXXX.md`：简述业务触发点与本域消费关系。

## 代码落点

- `Server/src/Dfo.Server.Application/...`：应用服务与核心用例
- `Server/src/Dfo.Server.Protocol/Game/...`：协议切片（解码、处理、编码）
- `Server/src/Dfo.Server.Persistence/...`：表映射与仓储实现

## 持久化与表归属

- 列出本域独占或读写的数据库表，注明写入权归属（遵循架构层表归属裁定）。

## 已知边界与待决事项

- 记录当前尚未实现、与客户端存在失谐或待实机确认的问题；已解决项直接并入正文并从此处移除。
