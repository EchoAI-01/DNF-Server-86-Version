# 条件通关称号验收（#6）

本次采用虚拟测试验收，未进行 A21 实机测试。客户端判断依据见 [A21 的判定与上报路径](../../../protocol/game/client-to-server/0x01A1.md#条件通关称号6)。dev 内容 `0.3.6-dev.1`，PVF SHA-256 `cede9fb09d57cd616235a96233e86df3b7653a469f109cde513535c3f28fe61a`。

- [协议测试](../../../Server/tests/Dfo.Server.Application.Tests/Achievements/TitleProtocolCommandFlowTests.cs) 覆盖单次上报、剩余量回包、旧序号与异常增量不计数、提交失败回滚。
- [称号测试](../../../Server/tests/Dfo.Server.Application.Tests/Achievements/AchievementTitleBookTests.cs) 使用 dev PVF 和隔离 SQLite，验证普通通关不计数、6548 一次和 6557 十次达成、重开数据库恢复进度及重复上报不重复发奖。

## 可选的 A21 复核步骤

1. 使用隔离测试服、主干玩家库的一致备份和 trace 客户端。选择可进死亡之塔、异界且两个称号未解锁的角色，记录初始 P1 和称号簿。全新进度应为 6548 剩 1、6557 剩 10。
2. 先在死亡之塔前几层使用塔内药剂，换层后打完，检查 6548 未推进。再开新局，全程不用塔内消耗品并通关，检查仅上报一次 6548，获得称号物品 26662。另测中途失败是否上报，保留实际结果。
3. 在黑色大地或巴卡尔之城分别测低难度、勇士级以上前房用药、勇士级以上只消耗无色小晶块。前两种预期 6557 不动，第三种每次剩余量减 1。记录实际地下城 ID，另核对 PVF `[limit dungeon index] 65 66 67` 与文案的范围差异。
4. 中途正常退出再登录，核对进度。合格累计满 10 次应解锁 26665。再次通关和重登后，两个称号各保留同一件，进度不回退。
5. 逐局比对 C2S `01A1` 的 ID 和三个 u16、CMD 回包剩余量、NOTI `0167` 及首次解锁 `0168`。核对隔离库 `character_achievement_complete` 和 `title_book_unlocked`。如果实际判定和文案不符，先分清客户端未上报、重复上报、服务端未提交或未发奖。

参照边界：ServerS4A21 的 `TitleBookMutationService.TriggerAchievement` 接受三个增量。70 参考二进制仅核对到 `Dispatcher_AchievementTrigger` 符号。两者均不证明 A21 的具体触发时机。
