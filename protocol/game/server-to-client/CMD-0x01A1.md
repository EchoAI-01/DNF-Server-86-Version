# CMD 0x01A1 ACHIEVEMENT_TRIGGER响应

成功11B：u8=1，i32achievementID，3×u16remaining；失败6B：u8=0，u8error，i32achievementID。失败也必须包含ID，因为客户端在判断分支前读取它。

响应返回本次处理后的持久化剩余量。接受单次上报的条件见[条件通关称号](../client-to-server/0x01A1.md#条件通关称号6)。ClientStatic D2FCAE、D2FCC4/CD0/CDC；完整证据与局限见[核对记录](../../../Document/tasks/achievement-title-book/protocol-evidence.md)。CurrentImplementation 已通过虚拟测试，未实机验证。
