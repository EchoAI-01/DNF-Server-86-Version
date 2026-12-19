# 普通 NPC 增幅活动方案

[Issue #138](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/138) · 0.4.2 · 结算与专属图标已实测。调研基线为 `af9d559`。以下数值示例只用于验收。

## 已确认规则

| 问题 | 方案 |
| --- | --- |
| 活动范围 | 限普通 NPC 增幅。排除普通及公开强化、勋章、便携工具、固定券、幸运类器具和幻影铁砧。沿用品类与报价资格，单看请求的 method 不足以判断。 |
| 成功率 | 同类秘药取最高值，活动独立加 N 个百分点，最终封顶 100%。例如 +10 冲 +11 的基础概率为 40%，秘药加 5 点、活动加 10 点，合计 55%。 |
| 保护范围 | 成功不掷保护。有惩罚的增幅失败才独立掷一次 X%，覆盖当前 +4 至 +6 减一、+7 至 +9 归零、+10 及以上损毁。档位沿用 PVF 判罚。 |
| 保护券 | 保留显式券合法性校验。活动先于券生效。命中仍算失败，正常扣金币和矛盾的结晶体，装备原 UID、原等级，无损毁产物，不扣任何券。未命中沿用显式券和自动选券规则，自动选择时超级券 10007841 优先于普通券 10004511。 |
| 启停 | GM 保存后提交刷新，定时起止复用每分钟对账。结算按服务端读取权益的时刻判定，图标可能晚一个调度周期。 |

## 实现边界

1. **活动与 GM**。按[托管活动规范](../../../knowledge/domains/activities/README.md)在 Application 的 Events/Features/Amplification 下独立声明并注册 `npc-amplification`，分配本服活动编号 61038，不借用已有客户端活动入口。默认关闭，无进度和换期需求。GM Web 沿用启停、开始和结束时间、修订号及审计，新增成功率加成（百分点）和失败保护概率（%）两个必填整数，均为 0 至 100。允许任一项或两项均为零。前后端校验，复用配置 JSON 与活动清单，不新增表。按爆率活动的动态日历说明展示 N、X 与范围，日历显示需实测。
2. **开放判断**。活动领域读取同一份配置，规则服务调用 `IEventPeriodRuleService` 判断启用且开始时刻 ≤ 当前时刻 < 结束时刻。统一使用传入的查询时刻和 `TimeProvider`。客户端投影与权益共用此判定，不把开关复制到角色表、秘药计时表或调度水位。
3. **Buff 投影**。使用独立的 `29056`「幸运增幅」。服务端与客户端使用同一 PVF，客户端还需配套的 [dstr.dat](user-test.md#专属图标)。活动切片实现 `IManagedEventClientParticipant`，复用选角参与者链和 [CharacterBuff 消息](../../../Server/src/Dfo.Server.Protocol/Game/CharacterBuffs/CharacterBuffMessages.cs)。入场在选角批次按准备时刻补发，重连和切角色重新判定。配置或启停变化只处理本活动的 `RefreshTail`，向当前精确会话按最新状态发送单项 `0x01E8` 或 `0x01E9`。入图和本人回城核对显示，避免每次房间移动刷包。回选、掉线随旧会话释放，已断开的连接不补发移除，不向下一角色投递旧通知。投影只组帧，不开事务、不直接发送。默认关闭不增加入场帧。
4. **结算**。参照 DropRate 的权益贡献，登记 `IGameplayBenefitSource<SelectedSessionIdentity>`。在 [EquipmentReinforcementDomainService](../../../Server/src/Dfo.Server.Application/Inventory/EquipmentReinforcementDomainService.cs) 已有的权益快照同时取成功率及新增失败保护效果。成功率复用 [ApplyChanceBenefits](../../../Server/src/Dfo.Server.Application/Inventory/EquipmentUpgradeRuleService.Reinforcement.cs)，限定 Amplification，独立权重 N × 1000，满值 100000。失败保护以领域提供的独立随机值作为规则输入，禁止复用成功抽样或产物抽样。由 [失败规则](../../../Server/src/Dfo.Server.Application/Inventory/EquipmentReinforcementFailureRuleService.cs) 完成表和档位校验后、应用超级券及普通处罚前判定。命中返回 `Retained`、原等级、不耗券、空奖励。继续走原效果计划、预检、单事务和提交后回执。增幅 CMD 不感知活动编号。重放沿用原命令去重，回滚不留扣费或通知。

## 证据和限制

- **ContentStatic / Confirmed**。只读探查 ClientStore 开发通道 `0.3.6-dev.1`，Script.pvf SHA-256 为 `CEDE9FB09D57CD616235A96233E86DF3B7653A469F109CDE513535C3F28FE61A`。用 PvfProbe 读取 `etc/amplifyupgrade.etc`、`etc/variousbufflist.etc`、`etc/variousbuffstackablelist.etc`。436 项 Buff 里未见专用增幅项。1097–1099 和 1180 系列声明普通强化效果，1228、1229 带经验效果，均不借用。1017、1018 均为 DailyBuff、图标 189、仅含 buff_icon_only 73134，映射表未见这两个编号。A21 实测 1017 显示「天天Buff时间！」，保留其原生用途。
- **ClientStatic / Confirmed**。[添加通知](../../../protocol/game/server-to-client/NOTI-0x01E8.md) 的 A21 接收循环按编号新建或更新。[移除通知](../../../protocol/game/server-to-client/NOTI-0x01E9.md) 有静态入口和已有 TCP 回归。沿用当前活动药剂的三个零状态值，不将 N、X 填入未知字段。
- **CurrentImplementation**。[增幅秘药](../../../protocol/game/client-to-server/0x002C.md#2026-12-13-增幅秘药) 经 StartTimedPotionEffect 和 TimedPotionBenefits 计入权重。[PotionBuffProjection](../../../Server/src/Dfo.Server.Protocol/Game/CharacterBuffs/PotionBuffProjection.cs) 处理另一类活动药剂，可复用其消息与接入方式。两者的持久化与到期逻辑分开。普通增幅请求与结果见 [0x0050](../../../protocol/game/client-to-server/0x0050.md) 和 [响应](../../../protocol/game/server-to-client/CMD-0x0050.md)。
- **70Reference**。只读核对 70 版 df_game_r（SHA-256 前缀 CF45F4E8），`_DoProcUpgrade` 入口 0x0854755A 可见全局效果、炼金药剂和随机判定调用，`_ProcPenalty` 位于 0x08546BBA。见[既有对照](../equipment-development/attempts/spec-001-reinforcement/evidence-and-design.md)。未据此推定 A21 的 X 或券优先级。
- **UpstreamReference**。ServerS4A21 的 ItemUpgradePotionBonus 同类取最高，InventoryItemUpgradeService 分开判定成功与失败保护，DungeonBuffNotificationSender 以编号和三个零值添加临时 Buff。上游也考虑便携场景，本次遵循本仓普通 NPC 范围。
- **ClientVerified / CurrentImplementation**。1123 实测活动日历和旧图标可见。+12 冲 +13 连续 19 次失败均保级，普通和超级保护券各保留一张。成功率加成调至 100 后，用户确认符合预期。
- **ClientVerified**。A21 实测确认 29056 的「幸运增幅」标题与 79138 正文分开显示，见[实测记录](user-test.md#实测记录)。
- **Unknown**。跨图和回选清理、NPC 面板概率显示未逐项取得玩家确认。

## 验证顺序

自动测试使用隔离数据库。[增幅用例](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/EquipmentAmplificationTests.cs)覆盖加算、封顶、保护边界、显式和自动券、便携与固定券排除、事务回滚、同序列重放和无调度过期。[托管活动集成测试](../../../Server/tests/Dfo.Server.Host.Tests/Game/ManagedEventBaseline/AmplificationActivityTests.cs)验证 GM 和分钟调度刷新、本人回城和入图投影。[独立 Host 测试](../../../Server/tests/Dfo.Server.Host.Tests/AmplificationEventTcpTests.cs)验证选角 TCP 帧。

按[实测操作与记录要点](user-test.md)进行 A21 验证。用户确认通过后再同步并变基最新主干、提 PR、完成 Codex 复审与当前提交 CI。分支不改版本号。
