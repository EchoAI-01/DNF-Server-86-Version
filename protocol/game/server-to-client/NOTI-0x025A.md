# NOTI `0x025A` `RAID_RESULT`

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
| Type | `0x025A` | 同上 |
| 名称 | `RAID_RESULT` | upstream NotiPacketType |
| 身份说明 | notification (server push only) | 普查 |

## Body

**状态：布局部分可得** — 已读出部分字段，但存在下列因素使其不完整。

原因：handler 的调用图上有跟不下去的地方——间接调用（经函数指针或虚表）、超出跟进深度、或递归重访。取字段可能就发生在跟不到的那一侧，因此本表**可能不完整**。**这不等于「载荷是多态的」**——它只说明静态走到此为止。

```text
BodyLength = 未知（字段集合已知不完整）
已读出字段合计 = 10   ← 下界，不是总长
```

| Offset | Size | Enc | 可能含义 | 置信度 | 证据 |
|---:|---:|---|---|---|---|
| 0 | 1 | `u8` | 结算类型 resultType：上游通关结算传 0，攻击超时失败传 1 | Confirmed | 上游 Network/Builders/Raid/RaidPacketBuilder.cs:247 WriteUInt32(resultType)；调用点 Network/Handlers/RaidHandler.Rewards.cs:300 传 0u、Network/Handlers/RaidHandler.Runtime.cs:245 与 :261 传 1u，取自 `[ebp - 0x5b]` |
| 1 | 1 | `u8` | unknown | — | 接收指令，取自 `[ebp - 0x68]` |
| 2 | 4 | `u32` | unknown | — | 接收指令，取自 `[ebp - 0x64]` |
| 6 | 2 | `u16` | unknown | — | 接收指令，取自 `[ebp - 0x6c]` |
| 8 | 1 | `u8` | 本阶段用时秒数 clearTimeSeconds | Confirmed | 上游 RaidPacketBuilder.cs:249 WriteUInt32(clearTimeSeconds)；调用点 RaidHandler.Runtime.cs:263 传 failed.PhaseClearTimeSeconds，取自 `[ebp - 0x59]` |
| 9 | 1 | `u8` | unknown | — | 接收指令，取自 `[ebp - 0x51]` |

`可能含义` 为 `unknown` 表示**字段边界已确定但含义无证据**——这类未知靠实机改值做差分即可解决，与上面的「结构未知」不是一回事。

## 定位

| 项 | 值 |
|---|---|
| handler 入口 | `0x00D764F0` |
| handler 所在区 | text |
| 注册路径 | batch:batch |


支持客户端 SHA-256：`1F8244D3F7309BBE2FDE4299E1863A894F6B28D5707BF01732980585B20B00DD`

<!-- rks:machine:end -->

<!-- 人工区：重新生成不会触碰本节及其之后的一切内容。 -->

## A21 静态证据

来源为 `ClientStatic`。原版 A21、分析镜像 SHA-256 见 [客户端证据绑定](../../../Document/tasks/anton-raid/research/04-jp86-protocol-client-pvf.md#0-绑定版本与标签)，以下地址为 VA。

VA `0x01176524`、`0x01176536`、`0x01176549`、`0x01176560`、`0x0117656B`、`0x01176581` 顺序读取 `u8/u8/u32/u16/u8/u8`，共 10 字节。首字段在 `0x01176611/0x0117661C` 分派 `0/2` 与 `1/3`，末字段在 `0x01176589/0x0117658D` 按是否为 0 传给结果处理。读宽和测试为 **Confirmed**；结果细分、名次与金币档的对应及资格显示待对照。

`0x01176C3C` 跳表的 0/2 选择成功 AVI、1/3 选择失败 AVI，第二字段 0/1 分别选择两阶段的资源（A21 字面量表的 `1-S`、`2-S` 和 `1-F`、`2-F`）。成功路径 `0x01176999–0x011769B9` 提交本地任务事件 `0x23`（`0x00E68B03` 对应 `QUEST_EVENT_RAID_PHASE_CLEAR`，`0x00E68D1A` 映射事件）。是否进一步发 `0x0021`、客户端任务显示及服务器去重待联调。

### 2026-12-20 标题动画和影片窗口

**ClientStatic / Confirmed**。同一镜像，VA。阶段 0 成功在 `0x01176690/0x011766BB` 取 `02_success_back.ani`、`1-S.avi`，阶段 1 成功在 `0x01176632/0x0117665D` 取 `02_success_back_1.ani`、`2-S.avi`。`0x01176B42/0x01176B60` 分别准备两个对象，后者经 `0x02306CAC → 0x00AD0DC0` 保存路径及两个回报标志。

[024C](NOTI-0x024C.md) 状态 3 从 `0x0115EC4F` 进入，分两次检查并启动标题和影片控制器。后者 `0x00AD0730` 检查标题对象，`0x00AD0F39` 条件通过后切到子状态 2，`0x00AD0C3E` 请求打开窗口 `0x219`。`0x00AD0F58` 的本地计时比较值为 15000，子状态变化会重置计时，不能据此推导整段演出固定持续 15 秒。影片窗口关闭可发 [0294](../client-to-server/0x0294.md)。结算影片与战斗中 [0248](NOTI-0x0248.md) 的 121–128 符号是不同入口。

### 2026-12-21 二阶段影片早退

**ClientVerified / Confirmed（用户观察与服务端收包）**。隔离服 `20261220-181246.log`，12 月 21 日 08:21:31.141 登记四人结算投影。以下是 [00BF](../client-to-server/0x00BF.md) 的 `00 01` / `01 01` 接收时间，同一分钟内。它们为窗口生命周期提供证据，不能证明 AVI 已渲染。

| 角色 | 打开 | 关闭 | 间隔 |
| --- | --- | --- | --- |
| RaidThird (5) | 35.753 | 38.804 | 3.051 s |
| RaidMate (3) | 35.755 | 46.159 | 10.404 s |
| RaidLead (1) | 35.769 | 46.151 | 10.382 s |
| RaidSpare (8) | 35.782 | 46.156 | 10.374 s |

RaidThird 在后台，用户未看到影片。该角色关闭时还发了 [0294](../client-to-server/0x0294.md) 的 `01`，此前未见它发 `00`。服务端仍等 3 人，未开启翻牌。08:21:46.142 才到全团兜底。此次早退发生在兜底前约 7.34 秒。四目录 `2-S.avi` SHA-256 相同，`E41CF5B47A3F189721001DF01F7C21B3AF23FDE2FA62C4B1E81A0FD202EBADD0`。AVI 头给出 810 帧、每帧 33366 µs，名义时长约 27 秒。现有 15 秒兜底可能截断正常播放，无法解释本次单窗提前退出。

**ClientStatic / Confirmed**。同一分析镜像，VA。`0x01518741` 调用 `CNVideoSystem::Open` 后未在该调用点判成功。`0x0151885C` 按窗口 `+0x1A8` 分派，跳表 `0x01518A68`。播放分支 `0x015189D0 → 0x02846F30` 检查底层查询值是否等于 3，未满足则 `0x015189DF` 转状态 2，后续再到状态 3。`0x00AD0C15 → 0x01517830` 的两段默认参数为 2000、1000。

**Hypothesis**。3.051 秒与只走两段过渡相符。尚无该次 Open 返回值、底层播放状态或逐窗渲染证据，无法归因于后台、多开或解码。复测交换前后台，记录有无标题、影片及窗口时长。不要用补发结算或延长全团等待来重放单窗影片。

**2026-12-21 续核，ClientStatic / Confirmed**。`0x00AD0F00` 对标题子状态和影片子状态分别更新，后者 `0x00AD0F21–0x00AD0F33` 检查窗口 `0x219`。两处可到达 `0x00AD0F58` 的 15000 比较，超限走状态 3，`0x00AD0E89–0x00AD0EAC` 可请求关闭该窗口。`0x00AD0E1D–0x00AD0E29` 在切换子状态时重置计时。因此客户端自身也可能提前关闭，不能据 AVI 头推断实播长度。服务端已移除以结果登记时间为起点的 15 秒强制开牌，见 [0294](../client-to-server/0x0294.md)。
