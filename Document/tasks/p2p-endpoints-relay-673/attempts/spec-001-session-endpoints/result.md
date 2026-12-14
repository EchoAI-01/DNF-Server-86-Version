# 端点候选验证

Release 定向验证通过应用层 76 项、协议层 164 项。使用 dev PVF 和独立临时 SQLite，组队建立、登录和发现服务集成组 21 项通过，1 项失败，无跳过。街头争霸旁观者测试 PartyEstablishmentWireTests.cs 第 158 行预期 4 人、实际 3 人。在未改动的 df75d8d65ef6 源码归档单独运行，结果相同。保留原断言，不扩大范围。

SC-1 至 SC-3 已有隔离证据。发布与清理见 SessionEndpointPolicyTests、UserServiceTests、PartyNotificationTests、PartyEstablishmentWireTests。SC-7、SC-8 由中继验收说明合并展示。同机 A21 直连已通过[双端实测](../../acceptance.md#本地实机记录)，不同公网出口的下发由隔离测试覆盖。
