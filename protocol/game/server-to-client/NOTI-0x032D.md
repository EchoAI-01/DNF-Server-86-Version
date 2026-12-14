# NOTI `0x032D` `AUTO_USE_SPECIAL_BUFF_ITEM_USE_ITEM`

<!-- rks:machine:begin -->

> **本区由静态分析自动生成，重新运行会整体覆盖；请勿手工编辑。**
> 需要修正字段含义时改 `patterns/data/meanings/*.tsv`，需要修正布局请改提取器。
> 本区之外的一切内容属于人工区，重新生成不会触碰。

## 身份

| 项 | 值 | 来源 |
|---|---|---|
| Endpoint | Game | 帧协议基线 |
| Direction | Server → Client | 接收注册表普查 |
| Command 族 | `0x00`（NOTI） | 客户端两张注册表的分表证据 |
| Type | `0x032D` | 同上 |
| 名称 | `AUTO_USE_SPECIAL_BUFF_ITEM_USE_ITEM` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：布局部分可得** — 已读出部分字段，但存在下列因素使其不完整。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

```text
BodyLength = 未知（字段集合已知不完整）
已读出字段合计 = 4   ← 下界，不是总长
```

| Offset | Size | Enc | 可能含义 | 置信度 | 证据 |
|---:|---:|---|---|---|---|
| 0 | 4 | `bytes` | unknown | — | 接收指令，取自 `[ebp - 0xd0]` |

`可能含义` 为 `unknown` 表示**字段边界已确定但含义无证据**——这类未知靠实机改值做差分即可解决，与上面的「结构未知」不是一回事。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x00D98700` |
| handler 所在区 | text |
| 注册路径 | batch:batch |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

## A21 静态复核（S2C NOTI 0x032D）

**ClientStatic / Confirmed**。RVA `0x00D9AFFA` 登记 `0x00D98700`，`0x00D9873E` 仅读 `u32 itemTemplateId`，正文固定 4 字节。`0x00D9879F` 创建临时对象，核堆叠物及子类型 `0x22`，用 `-1` 调共享效果虚槽后释放。共享回调 `0x012E7360` 由 `-1` 取道具配置时长，维护启用时按模板记录时长和到期，经中日 DSTR `0xA433` 显示剩余时间。本帧未读角色、背包槽或数量，服务器授予和消耗待证。相关指令在两份登记镜像一致。共用 [NOTI 0x0101](NOTI-0x0101.md) 效果组件。

**ContentStatic / Confirmed**。dev 和 upstream 各有同样 19 件 `[auto use special buff]` 道具，属国服十分钟活动 `2680813/2680821–2680830`、塞勒斯药剂 `10002199`、彩虹垂钓音乐盒 `10002928`、配对拼图 `10003418–10003423`。塞勒斯药剂文案写有 2013 年删除期限。

**CurrentImplementation**。已获取主线 `c17afb271` 未接本通知，[同号 CMD](../client-to-server/0x032D.md) 为黑暗精灵遗迹领奖。ServerS4A21 与第三方同版只见枚举，归档未定位本通知实帧。

## 2026-12-13 通用自动使用效果

**Confirmed · 旧服日志、SQLite 和玩家观察。** Client-890，服务端 264f1f499，角色 11232。领取邮件 163 后 10003418 留在槽 4，数量 1。玩家未见自动效果，右键后服务端没有对应的 0x002C 使用记录。该次操作未推送 0x032D，不能据此判断客户端收到通知后的表现。

**ContentStatic · PVF CEDE9FB0。** 拼图活动的 10003418 配置自身生效 600000 毫秒，`[appendage stackable buff index]` 为 22。`etc/chn_appendagestackablebufflist.etc` 的第 22 项为 `+ 50 physical attack`，对应力量 +50。

**CurrentImplementation · 自动化验证。** 业务在在线角色的效果事务中提交 `GrantAutoUseSpecialBuffEffect(itemId)`。该效果检查 PVF 类型与时长，在当前选角会话的发件箱登记一条 NOTI，正文为小端 u32 模板号。`AutoUseSpecialBuffQueued` 表示通知已登记。道具资格、奖励去重、扣件和入包由具体业务决定。此效果不写角色药剂表、冷却或登录恢复记录。事务重放不重复推送。与 [CMD 0x032D](../client-to-server/0x032D.md) 分开注册。

真实 PVF 的 19 个模板已通过编码验证。`EffectReplayWireTests` 仅在测试宿主里附加赠礼，真实 TCP 收到一次 10003418，重放后仍为一次。尚未接到具体活动奖励。

**ClientVerified · 2026-12-13，显示及背包。** Client-890，角色 11232，隔离服基于 9cf710986 临时将 10003418 绑定到一次幸运星使用。日志记录一次赠礼通知登记，账号幸运星从 103 变到 104，背包槽 4 的赠礼仍有一件。玩家看到「物理攻击系上升」，提示没有数值。力量 +50 和 10 分钟为内容配置，实际增量和到期未验。已撤掉隔离服触发路径。

## 待实机补全

- [ ] 字段真实含义（把上表中的 `unknown` 逐个换成有证据的结论）
- [ ] 用真实样本校验 `BodyLength` 规则是否闭合

## 逆向工作日志

<!-- 走过的死胡同也要写：它能避免下一个人重复同样的尝试。 -->
