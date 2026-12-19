# NOTI `0x01E8` `CHARACTER_ADD_BUFF`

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
| Type | `0x01E8` | 同上 |
| 名称 | `CHARACTER_ADD_BUFF` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：布局部分可得** — 已读出部分字段，但存在下列因素使其不完整。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

```text
BodyLength = 未知（字段集合已知不完整）
已读出字段合计 = 17   ← 下界，不是总长
```

| Offset | Size | Enc | 可能含义 | 置信度 | 证据 |
|---:|---:|---|---|---|---|
| 0 | 1 | `u8` | 其后 buff 记录的条数；上游恒写 1，且只跟一条 16 字节记录 | Hypothesis | 上游 Network/Builders/Dungeon/SpecialDungeonNotificationBuilder.cs:38 WriteByte(1)，:39-42 随后只写一条 buffId + 3 个 i32，取自 `[ebp - 0xd]` |
| 1 | 4 | `u32` | buff id（副本临时 buff 的编号） | Confirmed | 上游 SpecialDungeonNotificationBuilder.cs:39 WriteInt32(buffId)；唯一调用点 Network/Handlers/Dungeon/DungeonBuffNotificationSender.cs:28-32 传 addedBuffIds[i]，取自 `[ebp - 0x14]` |
| 5 | 4 | `u32` | builder 形参 field1；上游唯一调用点恒传 0，语义未知 | Confirmed | 上游 SpecialDungeonNotificationBuilder.cs:35,40 WriteInt32(field1)；唯一调用点 DungeonBuffNotificationSender.cs:28-32 三个 field 均传 0，取自 `[ebp - 0x18]` |
| 9 | 4 | `u32` | builder 形参 field2；上游唯一调用点恒传 0，语义未知 | Confirmed | 上游 SpecialDungeonNotificationBuilder.cs:35,41 WriteInt32(field2)；唯一调用点 DungeonBuffNotificationSender.cs:28-32 三个 field 均传 0，取自 `[ebp - 0x1c]` |
| 13 | 4 | `u32` | builder 形参 field3；上游唯一调用点恒传 0，语义未知 | Confirmed | 上游 SpecialDungeonNotificationBuilder.cs:35,42 WriteInt32(field3)；唯一调用点 DungeonBuffNotificationSender.cs:28-32 三个 field 均传 0，取自 `[ebp - 0x20]` |

`可能含义` 为 `unknown` 表示**字段边界已确定但含义无证据**——这类未知靠实机改值做差分即可解决，与上面的「结构未知」不是一回事。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x00908EF0` |
| handler 所在区 | text |
| 注册路径 | forwarder |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

## A21 接收循环与活动记录

**ClientStatic / Confirmed**。A21 RVA 镜像 `AAAE2421…` 的 `0x00908F1E` 读取 `u8 count`。循环 `0x00908F35–0x009092F5` 每项在 `0x00908F39/42/4B/57` 读四个 `u32`，用接收计数控制循环。计数和记录合计读取 `1 + count × 16` 字节。每项首字段为增益 ID。已存在的 ID 在 `0x009091CF` 走更新分支，未存在的 ID 在 `0x009091E5` 构建，随后 `0x009091F4` 发布至 manager。后三个操作数在巨龙卡中的值待实帧确认。

**CurrentImplementation**。本仓公会增益使用单项通知，入场组队增益发送后以 [NOTI `0x01EA`](NOTI-0x01EA.md) 激活。[巨龙结算 `0x0268`](NOTI-0x0268.md#a21-静态复核s2c-noti-0x0268) 查询共享 manager 的活动记录，巨龙的发包时点与正文需单独采样。证据规则见 [evidence.md](../../evidence.md)。

**CurrentImplementation / TCP 自动化。** [固定 Buff 1023](../client-to-server/0x0204.md#毁灭纪胶囊的独立-buff-映射) 沿用单项添加，后三项填零。A21 速度表现待实测。

## 遗迹药剂的次数提示（2026-12-14）

**ContentStatic / Confirmed**。Client-891，content:0.3.6-duel-exp.1。
`etc/variousbuffstackablelist.etc` 中 10092885–10092890、10092891–10092896 均依次对应
231–236，10157973–10157977 对应 231–235。10092897–10092902 和 10093365–10093370
均对应 237–242，10157978–10157982 对应 238–242。共 34 个模板、12 个 Buff。
`etc/variousbufflist.etc` 中 231–236 的图标 90，标题「成长Buff」，通关经验 +100%，
互斥组 1，dungeon_one_match 参数 5 0。237–242 图标 157，boss_drop_rate 依次为
1000、500、400、300、200、100，互斥组 2，参数 1 0。全部写 level 1 85，均无
`[tooltip duration]`。不要把金色样本说明的 65–74 级副本范围推广到复用同一编号的其他药剂。
[使用采样与说明](../client-to-server/0x002C.md#金色通关经验与幸运药剂2026-12-14)。

**ClientStatic / High**。A21 full b1 e5a34bbf，地址为 RVA。00909B9C、00909BD9 加载两表。
02751535、027516B0 将 dungeon_one_match 映射为类型 0。0275321D 默认清零 +38/+39，
02753F66 将 [tooltip duration] 注册到 90h，02753F60 → 02754288–027542A4 按非零写 +38；
[overlap] 控制另一个字节 +39。00908F42 读到的第二个 u32（单项 body+5）进入状态向量首项
（009090B9），009091CF 更新或 009091E5 新建，00908B94、00908509 复制到对象 +20。
009046DE 按编号取记录，00904796–009047C0 在 +38 非零且类型 0 时读取首项，
0090486E–00904881 用 FILE/102 字符串 22390「(还剩 %d次)」格式化。类型 1 和 6 使用分钟。
0031A20B、0031A40B 分别引用 22308 通关经验值、22393 领主神器装备掉落率文案。

**CurrentImplementation**。服务端以会话权益计数。01E8 单条 body+5 为绝对次数，初始 5 或 1。
通关剩余次数非零时再发同编号 01E8，归零发 01E9。幸运药在符合条件的领主死亡结算时发 01E9。
独立内容包 0.3.6-historic-potion.1 仅为 231–242 开启 [tooltip duration] 1。
TCP 测试覆盖 235 的 5 → 4、241 的 1 → 移除和重复结算。测试使用预设领主，未验证真实地图掉率。

**ClientVerified / 玩家反馈 + 服务端日志，2026-12-14**。Client-892 先后两次用药，巨齿鳄房间 22123 通关后幸运 Buff 仍在，重新登录用药后波迪尔房间 20337 通关后正常消耗。未抓取对应原始帧，无法确认移除发生的精确时点。

**待实测**。客户端可更新同编号的提示数据，未证实有本地独立扣次或清零逻辑。
是否还需 01EA 激活、实际图标、刷新时点、放弃副本与切换角色后的显示均待验。

## 增幅活动 #138

**ContentStatic / Confirmed**。开发内容 0.3.6-dev.1，PVF CEDE9FB0，`etc/variousbufflist.etc` 的 1017 属于 DailyBuff，图标 189，唯一效果为 `buff_icon_only`，参数 73134。该项没有增幅概率或失败保护字段。A21 的 dstr.dat FILE/102 中 73134 为「天天Buff时间！」。

**ClientVerified**。旧版实测日历与 1017 图标可见，悬浮提示与原生日常活动混淆。

**ClientVerified / 29056 首轮**。用户截图显示 A21 将 `[tooltip text]` 中含换行的整段说明连续绘制为黄色标题，白色正文为「活动参与中」，与 `buff_icon_only` 参数 42551 在 dstr.dat 的 FILE/102 中对应的文案一致。

**ContentStatic / Confirmed**。[专属 PVF 工具](../../../Tool/PvfAmplificationPatch/Program.cs) 追加 29056，复用 1097 的图标 3085。`[title str]` 和 `[tooltip text]` 均为「幸运增幅」。`buff_icon_only` 引用 79138，由[字符串工具](../../../Tool/ClientStringPatch/patch_sao_strings.py)的 `--amplification` 模式在 FILE/102 追加正文，保留 42551 和 73134。

**ClientVerified**。用户已确认[配套内容](../../../Document/tasks/amplification-event-138/user-test.md#实测记录)的「幸运增幅」黄色标题与白色说明分开显示。

**CurrentImplementation / TCP 自动验证**。[选角测试](../../../Server/tests/Dfo.Server.Host.Tests/AmplificationEventTcpTests.cs) 收到含本服活动 61038 的日历后收到单条 29056（正文以 `01 80 71 00 00` 开头），三个状态值均为零。在线开启、入图、本人回城沿用同一消息。关闭走 [0x01E9](NOTI-0x01E9.md#增幅活动-138)。图标仅用于提示，实际数值写在日历说明。跨图显示、日常 Buff 共存和 NPC 面板概率未逐项实测。
