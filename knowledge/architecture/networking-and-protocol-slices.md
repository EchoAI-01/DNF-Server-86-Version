---
id: arch.networking-and-protocol-slices
title: 传输帧、协议切片与失谐边界规范
layer: architecture
domain: architecture
status: active
protocols:
  - 0x0001
  - 0x0003
  - 0x0004
  - 0x0008
  - 0x000F
  - 0x0010
  - 0x0084
  - 0x00AB
  - 0x0252
  - NOTI-0x0001
  - NOTI-0x0002
code_roots:
  - Server/src/Dfo.Server.Networking
  - Server/src/Dfo.Server.Networking/Framing
  - Server/src/Dfo.Server.Networking/Runtime
  - Server/src/Dfo.Server.Protocol
  - Server/src/Dfo.Server.Telemetry
  - Server/src/Dfo.Server.Data
evidence:
  - eacd6d279731:Docs/NetworkingFrameProtocol.md
  - eacd6d279731:Docs/ProtocolSliceArchitectureNotes.md
  - Docs/ProtocolScaffoldDissonances.md
  - eacd6d279731:Document/ProtocolCommands.md
  - eacd6d279731:Document/Architecture.md
updated: 2026-12-19
---

# 传输帧、协议切片与失谐边界规范

规范 `Dfo.Server.Networking` 与 `Dfo.Server.Protocol` 的职责边界、TCP 帧编解码策略、协议纵向切片组织、副本归属路由与陈旧帧规则，以及当前保留的结构/协议失谐项。

## 一、与 `protocol/` 知识库的分界

遵循 [知识库总览](../README.md#与-protocol-的三条分界铁律)：
- **线级字节事实归 `protocol/`**：帧头字段偏移、opcode body 布局、跨协议顺序与逆向证据以 [protocol/patterns/game-frame.md](../../protocol/patterns/game-frame.md) 和 [protocol/catalog.md](../../protocol/catalog.md) 为权威，本页只描述服务端网络/协议层的架构设计与工程约束。

## 二、传输层与非对称帧编解码（`Dfo.Server.Networking`）

`Dfo.Server.Networking` 只负责 TouchSocket TCP 流拆帧、编码器/解码器注册表查找与每连接发送队列，**完全不知道任何单个业务协议**。

| 端点与方向 | 包头长度 | 载荷加密 / 压缩 | 服务端实现 |
|---|---:|---|---|
| Channel C↔S | 11 字节 | 响应 `0x06` 只加密，`0x0A`、`0x12` 先加密再 zlib 压缩，`0x0C` 明文。加密使用 AES-128-ECB（零填充至 16B）；密钥为本地日期 `yyyyMMdd000006` UTF-8 补零至 16B | `ChannelFrameDataHandlingAdapter`、`ChannelFrameEncoder`、`ChannelPayloadCipher` |
| Game C→S（A21） | **14 字节** | 明文（A12 旧版为 13 字节，现行服务仅面向 A21） | `GameClientFrameDataHandlingAdapter`、`GameClientFrameRequestInfo` |
| Game S→C | **15 字节** | 明文 | `GameServerFrameEncoder` |

- **非对称硬规则**：入站（14B）与出站（15B）必须保持独立 codec，严禁合并为对称包头。
- **不透明 Selector**：Networking 将 Game 首字节视为不透明 `Selector` 原样搬运；Protocol 层才解释 `0x01 = CMD`（`IGameCmdMessage`）与 `0x00 = NOTI`（`IGameNotiMessage`）。
- **非法帧与解码异常策略**：
  - `TotalLength < HeaderLength` 或 `TotalLength > 1 MiB`（临时保护上限）：直接拒绝帧并关闭连接（无 magic 字节，不做扫描重同步）。
  - **解码异常**：Game 解码异常会在 `NetworkPlugins` 记录后重抛，Channel 直接向上传播。
  - 未注册的线级键记录 Warning（搜索 `Unhandled Channel frame` 或 `Unhandled Game frame`）后返回空消息；连接关闭时未收完的半帧记为 truncated frame，不投递业务层。

### Game 遥测分流

新增上报时，先确认是否需要向客户端应答，以及是否需要进入遥测库。

| 场景 | 登记与交付 |
|---|---|
| 单向采集，无需应答 | 在 [`TelemetryModule.RegisterDefaultRoutes`](../../Server/src/Dfo.Server.Telemetry/TelemetryModule.cs) 登记线级键。`NetworkPlugins` 在 Game 解码前调用 `IGameTelemetryIngress.TryAccept`，命中后由独立队列交给后台解析和存储，不进入玩法执行器。关闭采集时，已登记的键仍由该入口消费。 |
| 需要应答且要采集 | 保留协议解码器、薄 handler 和 CMD。以 [`0x0252`](../../protocol/game/client-to-server/0x0252.md) 为例，[`GameSecurityStatusCommandHandler`](../../Server/src/Dfo.Server.Protocol/Game/MapEntryReports/GameSecurityStatusCommand.cs) 调用 `ITelemetryCollector.TryRecord` 采集，再通过命令发件箱登记应答。 |
| 只记日志，无需应答 | 由协议切片解码后走 `RegisterTelemetryMessageHandler`，handler 仅注入日志，不发 CMD。参见 `HiddenCharacterInfoHandler`、`SecretShopWindowHandler`。 |

同一个 `(Selector, Type)` 只能登记在独立遥测路由或 Game 解码器中的一处。[`GameMessageDecoderRegistry`](../../Server/src/Dfo.Server.Networking/Runtime/ClientMessageDecoderRegistries.cs) 在启动时拒绝重叠登记。对应守护见 `ClientMessageDecoderRegistryTests` 和 `TelemetryWireIsolationTests`。

## 三、协议纵向切片规范（`Dfo.Server.Protocol`）

一个协议对应 `Dfo.Server.Protocol/<Endpoint>/<Protocol>/` 下一个独立目录，最多包含六类制品：

| 制品 | 文件形态 | 说明 |
|---|---|---|
| 消息 record | `Messages.cs` | 从不可省；出站消息必须且只能实现 `IGameCmdMessage` 或 `IGameNotiMessage` 之一 |
| Payload codec | `*PayloadCodec.cs` | Channel 简单无体消息可省 |
| 入站解包器 | `*MessageDecoder.cs` | 纯出站协议可省 |
| 出站编码器 | `*ResponseEncoder.cs` / `*NoticeEncoder.cs` | 纯入站遥测可省；通过 `OnePayload(message, ...)` 读取消息类型 |
| 薄消息 handler | `*Handler.cs` | 在执行器外仅原样传入消息与精确 `NetworkDispatchContext` 调用一次 `ICommandBus.SendAsync`；登记过的执行器外车道先尝试，车道不接手时再发 CMD |
| 协议 CMD + Handler | `<Verb>Command.cs` | 实现 `IProtocolCommand<TResult>` 与 `ICommandHandler<TCommand,TResult>`；仅记录日志的上报切片可省 CMD |

### 切片硬约束

1. **禁止跨切片引用**：公共常量与共享结构上提到 endpoint 层（`Game/GameProtocol.cs`、`Channel/ChannelProtocol.cs`）或对应领域服务。
2. **目录名避冲突**：目录名不得与任何被引用类型同名，避免 C# 外层命名空间优先导致 `CS0118`。
3. **切片自注册**：所有注册集中在 `<切片>Registration.cs` 的 `Add<切片>Slice()`，`ProtocolModule` 只加一行调用；`Dfo.Server.Data/Networking/NetworkMessages.cs` 只增删目录枚举成员（`ClientMessageType` / `ServerMessageType`），不放消息 record。
4. **双向闭合与 Opcode 守护**：
   - `AddGameCmdMessageDecoder<T>(ClientMessageType.X)` 由目录成员推出线级 opcode（多 opcode 解到同成员用 `AddGameCmdFamilyDecoder`）；
   - `AddProtocolCommandHandler` 与 `RegisterProtocolMessageHandler` 精确配对绑定；启动时检查**所有已注册解码器可产出的成员都必须有对应 handler**（缺失即启动失败）；
   - 遥测上报按[入口分流规则](#game-遥测分流)登记，需应答的消息保留完整的命令绑定；
   - 协议 handler 构造器只允许注入 `ICommandBus`、日志与继承 `IOffExecutorLane` 的具名车道接口（如 `ITownStepLane`）。每条车道都是单执行器的例外，须在[运行时规范](runtime-and-clock.md#执行器外车道)登记它触碰的状态与保持的顺序；
   - `OpcodeArchitectureTests` 校验解码键并扫描源码拒绝 `OnePayload` 首参写魔法数字。
5. **扇出变长字段上限证明**：凡客户端可控且会向其他连接扇出的变长字段，必须在解码或领域规则中证明存在长度上限与编码字节上限，防止挤爆第三方连接的 1 MiB 发送队列导致误断线。

### 副本归属分发与陈旧帧守卫

13 个副本相关命令（`0x002B`、`0x0028`、`0x0027`、`0x0025`、`0x002D`、`0x0048`、`0x0084`、`0x000F`、`0x0029`、`0x002A`、`0x000D`、`0x000E`、`0x0079`）在路由方法入口严格遵循三步形态（由 `DungeonOwnerRoutingSourceTests` 源码扫描守卫）：

1. **入口判陈旧**：调用 `GameRequestFreshness.IsStale`（仅当 `InboundOrdinal > 0 && SequenceIsFresh == false` 为陈旧）；陈旧帧在任何位置一律静默丢弃、不写不回。
2. **定位一次**：按 `IDungeonParticipationDomainService` 调 `DungeonLocator.Locate`（组队类命令用 `LocatePartyOf` + `LocateParty` 按整队定位，优先级 Boss 塔 > 幻影塔 > 普通/非副本）。
3. **单次路由**：`switch` 到唯一通道（Boss 塔 / 幻影塔 / 普通），通道内不再判陈旧或查塔归属。唯一例外为 `0x000F`（Boss 塔释放副本后直接进入普通城镇选图，不二次定位或判陈旧）。

## 四、已知架构与协议失谐清单（评审避坑）

以下为从历史架构记录与脚手架比对中提炼、仍需在开发与逆向中留意的边界项：

### 结构边界（来自 `ProtocolSliceArchitectureNotes` 复核）

- **`ServerMessageType` 偏文档性质**：出站编码表按消息 CLR 类型查找，未与 DTO 自报的 `ServerMessageType` 做额外一致性断言（但 `OpcodeArchitectureTests` 已守卫 `OnePayload` 与解码键）。
- **解包器声明与实际产出**：启动闭合检查核对注册行声明的 `ClientMessageType`，不静态校验解包器 `return` 的实际类型。
- **登录失败体缺口**：Game `LOGIN`（`0x0001`）拒绝时撤销身份并登记关闭连接，尚无编码后的登录失败响应体。
- **命令注册不对称**：已注册协议消息与 CMD 在启动期双向闭合；未知内部命令（`SendInternalAsync`）仍在 dispatch 时拒绝。
- **测试目录组织**：`Dfo.Server.Application.Tests` 仍按功能组织并引用 `Protocol`，未完全按切片拆入 `Protocol.Tests`。
- **`Dfo.Server.Utilities`**：空占位项目，保持现状即可。

### 协议与上游失谐纪律（来自 `ProtocolScaffoldDissonances`）

- **枚举名 ≠ 分发语义**：客户端枚举名与上游分发表可能不一致（如 `0x00A0`、`0x0218`、`0x03EA`），实现前必须核对真实分发目标与 A21 证据，不得望文生义。
- **重复组名义偏移**：重复组之后的偏移按 `n=0` 标注为名义值（`*`），实机样本才能定死真实布局。
- **上游未解析 Body ≠ 客户端空 Body**：部分 CMD（如 `0x0003`、`0x0025` 等）上游忽略 body，但客户端仍会写入字段，不可反推为空体。
- **反汇编盲点**：位于混淆区的构包点（如 `0x0084`、`SET_UDP_IP_PORT`）静态索引可能缺失，须以真实 A21 抓包建手写协议页。
- **权威裁决**：`ServerS4A21` 只是第三方参照实现而非官方权威；当参照与 A21 客户端行为冲突时（例如 `NOTI 0x0015` 排除已持有任务避免主线重复弹窗），以客户端反汇编与实机表现为准。

## 关联文档

- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)
- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)
- [帧级协议权威记录](../../protocol/patterns/game-frame.md)
- [协议权威目录](../../protocol/catalog.md)
