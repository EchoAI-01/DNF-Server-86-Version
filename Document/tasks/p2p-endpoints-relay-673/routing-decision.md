# 第一阶段实施边界

- TaskContract: [Document/tasks/p2p-endpoints-relay-673/TaskContract.md](TaskContract.md)
- [独立审查](task-contract-review.md) 对应根契约第 1 版。第 2 版按用户要求取消直连地址白名单，中继授权和验收分工不变。
- 基线提交为 `df75d8d65ef62423eb25f058382df36fe9ffa110`。

## SDD Readiness

用户已确定内存会话端点、原生中继及遥测分工。对端地址的可信度、原生握手和会话授权需要通过实现前取证确定，验收目标可独立检查。

## Structural Selection

- Selected workflow: `multi-spec-workflow`
- Rationale: 分开验证两项可独立停用或回退的能力。先按 SC-1 至 SC-3 验证发布与会话回收，保护现有直连和共享消费者。再按 SC-4 至 SC-6 验证中继授权及原版 A21 双向通信。两项共同满足 SC-7、SC-8，集成后复测中继关闭、启用及不可用时的直连。这样既能避免把监听或模拟互通当作原生兼容，也能在中继协议仍待补证时独立验证端点。
- Reroute conditions: 如果 A21 证据表明端点发布与中继必须共同切换才能保持直连兼容，重新评估拆分。若原生会话绑定无法成立，保留中继未验收状态，未经确认不改成自定义代理或客户端改造。

## 实施前对照

Release 定向测试中，PartyCommandHandlerTests 与 PartyNotificationTests 共 68 项通过，A21UdpDiscoveryServiceTests 的 Unit 子集 4 项通过，均无跳过。现有端点测试包含对 TCP 覆盖行为的断言，实施时需用新的发布规则重新检查。该结果只说明原代码的基线，未覆盖新中继、真实网络或 A21 验收。
