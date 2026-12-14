---
kind: rks-multi-spec-map
contract:
  path: ./TaskContract.md
  revision: 2
workspace:
  repository_root: E:/Project/DNF/DNF-JP-86-Server
  task_root: Document/tasks/p2p-endpoints-relay-673
  code_root: E:/Project/DNF/DNF-JP-86-Server/.worktrees/p2p-673
  branch: feature/p2p-endpoints-relay-673
  baseline: df75d8d65ef62423eb25f058382df36fe9ffa110
  baseline_evidence: ./routing-decision.md
---

# 组队端点与原生中继

## Multi-Spec Boundary
当前执行根契约第 2 版，用户已取消直连地址白名单。首版审核与子契约只反映当时范围。会话端点可独立验证。原生中继另有登录、授权、转发和生命周期，双端验收结果按下表记录。

## Success Condition Progress
| SC | Requirement | Progress | Evidence | Remaining gap | Constraint |
|---|---|---|---|---|---|
| SC-1 至 SC-3 | 会话与发布 | satisfied | [第 2 版直连发布验证](acceptance.md#自动验证)（707d5424e） | A21 属于 SC-4/5 | aligned |
| SC-4、SC-5 | 原生中继 | satisfied | [A21 同机双端三轮对照](acceptance.md#本地实机记录) | 未测跨公网及已建立直连恶化后的切换 | aligned |
| SC-6 | 授权与失效 | satisfied | [隔离结果](attempts/spec-002-native-relay/result.md) | 实机对应 SC-4、SC-5 | aligned |
| SC-7 | 关联 | satisfied | [关联样例](acceptance.md) | 未读取内部路径变量 | aligned |
| SC-8 | 验收 | satisfied | [验收步骤与实机记录](acceptance.md) | 失效和停用回归由自动测试覆盖 | aligned |

## Spec Attempts
| # | Attempt | TaskContract | Outcome | Affects | Result | Git result |
|---:|---|---|---|---|---|---|
| 1 | session-endpoints | [端点](attempts/spec-001-session-endpoints/TaskContract.md) | verified | SC-1 至 SC-3、SC-7、SC-8 | [结果](attempts/spec-001-session-endpoints/result.md) | 7fed02866 |
| 2 | native-relay | [原生中继](attempts/spec-002-native-relay/TaskContract.md) | verified | SC-4 至 SC-8 | [结果](attempts/spec-002-native-relay/result.md) | 10d468a5d |
