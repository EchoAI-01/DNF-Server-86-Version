---
id: domain.dungeon.fatigue-weakness-revive
title: 疲劳值、死亡、虚弱、复活币与回城落点
layer: domain
domain: dungeon
status: active
protocols:
  - 0x0009
  - 0x001E
  - 0x0023
  - 0x0024
  - 0x0028
  - 0x0029
  - 0x002A
  - 0x00CF
  - 0x036F
  - NOTI-0x000E
  - NOTI-0x0016
  - NOTI-0x0017
  - NOTI-0x0018
  - NOTI-0x0020
  - NOTI-0x0021
  - NOTI-0x0024
  - NOTI-0x00B1
code_roots:
  - Server/src/Dfo.Server.Application/Characters/CharacterFatigueDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/WeaknessDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/WeaknessRuleService.cs
  - Server/src/Dfo.Server.Application/World/DungeonFatigueRuleService.cs
  - Server/src/Dfo.Server.Application/World/DungeonFatigueCosts.cs
  - Server/src/Dfo.Server.Application/World/DungeonRevivalDomainService.cs
  - Server/src/Dfo.Server.Application/World/EntryPlacementRuleService.cs
  - Server/src/Dfo.Server.Application/World/TownMovementDomainService.cs
  - Server/src/Dfo.Server.Application/World/TownTransitDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/FatiguePotionDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/ReviveCoinDomainService.cs
  - Server/src/Dfo.Server.Application/Events/Features/UnlimitedFatigue
  - Server/src/Dfo.Server.Protocol/Game/Fatigue
  - Server/src/Dfo.Server.Protocol/Game/CharacterDeath
  - Server/src/Dfo.Server.Protocol/Game/Weakness
  - Server/src/Dfo.Server.Protocol/Game/RecoverStamina
  - Server/src/Dfo.Server.Protocol/Game/ReviveCoin
  - Server/src/Dfo.Server.Protocol/Game/TownProjection
  - Server/src/Dfo.Server.Persistence/Accounts/SqliteCharacterFatigueTable.cs
evidence:
  - eacd6d279731:Docs/DungeonEntryNotes.md
  - Document/普通地下城准入规则取证-101.md
  - eacd6d279731:Document/tasks/unlimited-fatigue/implementation.md
  - Document/地下城死亡第一阶段.md
  - eacd6d279731:Document/复活币初始赠送.md
  - Document/复活币实现与实测-20260921.md
  - Document/ReviveCoins-20261019.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/ReviveCoins-Deployment-20261019.md
  - eacd6d279731:Document/地下城虚弱与自然恢复.md
  - eacd6d279731:Document/weakness-dungeon-entry-followup.md
  - Document/免费解除虚弱实施与验收.md
  - eacd6d279731:Document/免费解除虚弱次数用尽提示-issue.md
  - Document/虚弱恢复后金币异常-20260922.md
  - eacd6d279731:Document/虚弱投影临时实验-20260921.md
  - Document/ch100-sainthorn-20261007.md
updated: 2026-12-13
---

# 疲劳值、死亡、虚弱、复活币与回城落点

本专题沉淀地下城域中与角色续航及进出城状态相关的四条核心子链路：疲劳值账本、副本死亡与复活币、虚弱惩罚与解除、以及离场回城与赛丽亚旅馆落点同步。总览与主链路见 [地下城与副本域总览](README.md)。

## 1. 疲劳值系统

### 1.1 扣减、上限与每日重置

- **每日总量**：基础 **156** + 黑钻会员额外 **+32** = **188**（黑钻资格由 [契约域](../contracts/README.md) 控制）。
- **普通扣减规则**：
  - 初次进入首房及后续首次进入未访问的新房间各扣 **1** 点疲劳，重访旧房间不重复扣除；扣点下限为 **0**（`remaining = max(0, remaining - 1)`）。
  - **局内 0 可继续，新入场 0 拒绝**：已在副本中疲劳降为 0 时仍可继续切房直至通关；剩余疲劳为 0 时不允许再次进入耗疲劳副本（客户端零疲劳仍可能发 `0x0010`，服务端必须独立拦截并返回 `0x16`）。
  - **PVF 例外声明**：`[no fatigue]` 副本跳过疲劳余额检查与扣除；`[use fatigue only start dungeon]` 副本在入场时一次性扣除冻结疲劳值，后续切房不再扣除（余额大于 0 但不足一次扣费时夹取至 0）。
- **抗疲劳药与重置**：抗疲劳药剂（`FatiguePotionDomainService`）通过退款减少当日已用疲劳，**不倒扣**当日累计消耗；每日按 `Game:DailyResetTime`（默认 UTC+8 `06:00`）惰性重置并刷新在线会话。
- **无限疲劳活动（#230）**：
  - 活动编号 `1`（`unlimited-fatigue`）。业务层通过中立接口 `IFatigueConsumptionQuery` 查询是否免扣，不直接耦合活动编号。
  - 开启期间普通入场、首次换房与竞技每轮均免扣（不写疲劳行、不计入累计消耗），零余额亦放行；关闭后不补满、不追扣，疲劳药与重置仍按真实账本运行。
- **协议同步**：选角初始化携带疲劳三元组；局内扣点与恢复推送 `NOTI 0x0024`（5×`u16`）。

---

## 2. 地下城死亡、全灭倒计时与复活币

### 2.1 死亡上报与全灭自动回城（ClientVerified）

1. **死亡上报（`CMD 0x0028`）**：接受 4B 或 6B 载荷，不从载荷取角色身份，必须校验当前精确会话与已完成房间加载。在共享 `DungeonRun` 内记录死亡（旧 run/room 与重复上报幂等忽略）。
2. **回包与广播**：向死亡者发 `CMD 0x0028` 成功 ACK（`01`）并向本人及同副本原会话队员广播 `NOTI 0x0020`（`u16 actorId, 0, 0`）。
3. **全灭 10 秒倒计时**：领域服务维护 run 级全灭截止时间（由 `DungeonDeadlineScheduler` 监控，首次观察全灭起保留 **10 秒**，不因重复扫描重置）。到期复核仍全灭、未开通关且未结算后，原子结束整局并回城，**保留队伍**，不发未经请求的 `0x002A` ACK。
4. **取消条件**：倒计时内任一成员复活或手动退出后立即清除该截止时间，旧实例计时绝不回收新实例。

### 2.2 复活币消耗与补给

- **初始赠送与存储**：新建角色在创建事务中获得 **10** 个复活币，存放于 Main 虚拟槽位 `1`（资源 ID `1`）。
- **副本内复活（`CMD 0x0029`，ClientVerified）**：
  - 付款人（发起请求者）可自救或复活同实例已死亡队友（需玩法 `DungeonRunCapabilities.Revival` 允许，如领主之塔/守护者祭坛禁止）。
  - 扣币与运行时恢复存活状态在**同一领域事务**内提交，提交后立即清除全灭截止时间；广播 `NOTI 0x0020`、仅向付款人发 `CMD 0x0029` ACK（默认 `ackFlag=1`）并同步付款人复活币绝对余额。复活后若再次全灭则重新起 10 秒计时。
- **复活币消耗品与开包**：
  - 普通消耗品 `42`（复活币道具）在 A21 走 `CMD 0x001E`（兼容 `0x002C`），由共享 `ReviveCoinDomainService` 扣 1 件并向虚拟槽 1 加 1 币，回 `0x001E` 成功 ACK（无直接属性变更的 `FF`）后同步来源槽与复活币绝对余额。
  - 金银角复活币包（`490001565`）走 `0x00A0` / `0x0207` 开包流程发放，不二次扣除购买材料价。
- **每日免费领取（`CMD 0x00CF` / `NOTI 0x00B1`）**：
  - 每角色每业务日（UTC+8 `06:00`）限领 1 个，**且当前余额必须为 0**；余额非零拒绝不占用资格，当日领取并耗尽后不可再领。
  - 额度记录于 `character_daily_counters`（键 `revive_coin_daily_claim:yyyy-MM-dd`），与发币同事务提交。成功 ACK（`01 01`）必须**先于**绝对库存更新发送，避免客户端本地加币叠加到最终余额上；在线跨日主动推 `NOTI 0x00B1`。

---

## 3. 虚弱状态与解除机制

### 3.1 施加、自然恢复与入图保持（ClientVerified）

- **触发条件**：失败退出副本（主动放弃、全灭回城、副本内断线/崩溃清理）且角色等级 `≥ Weakness:MinimumLevel`（默认 `20`），并且当前玩法 `AppliesFailureWeakness = true`、无 `NoGiveupPenalty` / `IsPractice` 豁免时，施加初始虚弱值 **10%**（`stamina` 刻度）。已开启通关结算的离开或入场回滚不施加虚弱。
- **内存状态与自然恢复**：`WeaknessDomainService` 仅保存进程内内存状态（服务重启全员恢复正常）。统一周期调度（默认每 **60 秒** 恢复 **9** 点：`10 → 19 → 28 → ... → 91 → 100`，满值移除记录，总计约 9–10 分钟）。
- **暂停与离线上线语义**：进入地下城暂停恢复，退出恢复；离线期间继续自然恢复，重登投影当前值。
- **带虚弱入图同步**：因入图会重发 `USERINFO subtype 1`，在首房首次 `FINISH_LOADING` 放行 `NOTI 0x001E` 后，紧随其后补发角色保留的 `NOTI 0x0021` 虚弱值（`RoomVersion != 0` 或重复加载不补发）；带虚弱通关离开保留原值并恢复计时。

### 3.2 金币解除与魔王契约免费解除（`CMD 0x0009`）

- **前置校验**：角色必须在线、精确会话匹配且不在副本中；非虚弱返回错误码 `18`，未知模式返回 `4`。
- **模式分流**：
  - `mode = 0`（金币恢复）：按规则扣除金币并执行 `Recover()`，不自动消费契约额度。
  - `mode = 1`（魔王契约槽 5 免费解除，ClientVerified）：校验账号槽 5 订阅有效，通过 `PremiumServiceUsage` 在 `character_daily_counters`（键 `premium_free_weakness_used`）按业务日原子记账，上限读自 PVF `etc/chn_characpremium.etc` 的 `[free_stamina]`（当前 **10 次/日**）。无资格或超额直接拒绝，不回退扣金币。
- **必带 4 字节金币余额（防 8 亿显示异常）**：A21 客户端 `CMD 0x0009` 成功分支必读 `u32` 写入库存首槽金币，短包（仅 `01`）会越界读到填充字节导致显示 `0x30303030`（808,464,432）。服务端成功应答统一发送 `u8(1) + u32 当前实际金币余额`（金币恢复为扣款后余额，契约恢复为未扣款的当前余额），并配合 `NOTI 0x0021(100)` 与 `CMD 0x036F` 八槽快照。
- **已知客户端表现**：第 11 次免费解除时客户端本地拦截并弹出购买提示（遗留低优先级客户端行为 #116）。

---

## 4. 回城投影、城镇同步与赛丽亚旅馆落点

- **城镇移动与换区持久化**：
  - `CMD 0x0023`（`SET_USER_POSITION`）上报镇内坐标与朝向，A21 回复 `NOTI 0x0016`（首条上报也是进城完成判据，并触发满级成长胶囊同步）。
  - `CMD 0x0024`（`SET_USER_AREA`）换区必须成对回复 `NOTI 0x0017`（定位）+ `NOTI 0x0018`（含本人在内的区域名册），缺名册会导致客户端原地重发。
  - 会话结束时向 `characters.town_id/area_id/pos_*` 写回位置（CH100 圣者之鸣号 `town 17` 等特殊频道为临时会话位置，**不覆盖**普通频道持久化城镇）。
- **登录与赛丽亚旅馆 `[gate]` 落点**：`EntryPlacementRuleService` 登录时仅恢复持久化 `town_id`（缺省用默认镇），落点统一重算为该镇的 `[gate]` 区域（赛丽亚旅馆出口），不直接恢复上次镇内散落坐标；历史普通频道若误存 `town 17` 则安全回退初始城镇。
- **副本离场统一回城**：放弃（`0x002A`）、通关回城（`0x0048`）、全灭超时回城与断线清理均通过 `IDungeonDepartureTrigger` 复用同一回城投影（`NOTI 0x0017` / `0x0018` 等），并保留角色进图前的城镇位置（在 CH100 进图返回船上原位，不重算普通城镇出生点）。

---

## 5. 关联协议表

| 协议号 | 方向 / 形态 | 用途 | 协议资料 |
|---|---|---|---|
| `0x0009` | C2S / S2C CMD | 解除虚弱（`mode=0` 金币 / `mode=1` 契约免费）；成功回 `01 + u32 实际金币` | [0x0009.md](../../../protocol/game/client-to-server/0x0009.md) |
| `0x001E` | C2S / S2C CMD | 普通消耗品使用（含道具 `42` 复活币入账） | [0x001E.md](../../../protocol/game/client-to-server/0x001E.md) |
| `0x0023` | C2S CMD | 城镇内移动坐标与朝向上报 | [0x0023.md](../../../protocol/game/client-to-server/0x0023.md) |
| `0x0024` | C2S CMD | 城镇换区 / 换镇请求 | [0x0024.md](../../../protocol/game/client-to-server/0x0024.md) |
| `0x0028` | C2S / S2C CMD | 副本内角色死亡上报与成功 ACK | [0x0028.md](../../../protocol/game/client-to-server/0x0028.md) |
| `0x0029` | C2S / S2C CMD | 使用复活币自救或复活队友 | [0x0029.md](../../../protocol/game/client-to-server/0x0029.md) |
| `0x00CF` | C2S / S2C CMD | 每日免费复活币领取（空 body；成功 `01 01`） | [0x00CF.md](../../../protocol/game/client-to-server/0x00CF.md) |
| `0x036F` | S2C CMD | 魔王契约八槽快照（同步 slot 5 免费解除虚弱已用次数） | [0x036F.md](../../../protocol/game/client-to-server/0x036F.md) |
| `NOTI-0x000E` | S2C NOTI | 物品/金币/复活币绝对余额增量更新 | [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) |
| `NOTI-0x0016` | S2C NOTI | 城镇角色坐标同步 | [NOTI-0x0016.md](../../../protocol/game/server-to-client/NOTI-0x0016.md) |
| `NOTI-0x0017` | S2C NOTI | 角色所在城镇与区域定位 | [NOTI-0x0017.md](../../../protocol/game/server-to-client/NOTI-0x0017.md) |
| `NOTI-0x0018` | S2C NOTI | 当前区域人物名册（含本人） | [NOTI-0x0018.md](../../../protocol/game/server-to-client/NOTI-0x0018.md) |
| `NOTI-0x0020` | S2C NOTI | 副本内角色死亡/复活状态广播 | [NOTI-0x0020.md](../../../protocol/game/server-to-client/NOTI-0x0020.md) |
| `NOTI-0x0021` | S2C NOTI | 角色虚弱状态值同步（`10..100`） | [NOTI-0x0021.md](../../../protocol/game/server-to-client/NOTI-0x0021.md) |
| `NOTI-0x0024` | S2C NOTI | 角色疲劳值更新（5×`u16`） | [NOTI-0x0024.md](../../../protocol/game/server-to-client/NOTI-0x0024.md) |
| `NOTI-0x00B1` | S2C NOTI | 每日免费复活币领取状态标记 | [NOTI-0x00B1.md](../../../protocol/game/server-to-client/NOTI-0x00B1.md) |

---

## 6. 历史证据回链

- 疲劳值与无限疲劳：`eacd6d279731:Docs/DungeonEntryNotes.md`、`Document/普通地下城准入规则取证-101.md`、`eacd6d279731:Document/tasks/unlimited-fatigue/implementation.md`
- 死亡与复活币：`Document/地下城死亡第一阶段.md`、`eacd6d279731:Document/复活币初始赠送.md`、`Document/复活币实现与实测-20260921.md`、`Document/ReviveCoins-20261019.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/ReviveCoins-Deployment-20261019.md`
- 虚弱与免费解除：`eacd6d279731:Document/地下城虚弱与自然恢复.md`、`eacd6d279731:Document/weakness-dungeon-entry-followup.md`、`Document/免费解除虚弱实施与验收.md`、`eacd6d279731:Document/免费解除虚弱次数用尽提示-issue.md`、`Document/虚弱恢复后金币异常-20260922.md`、`eacd6d279731:Document/虚弱投影临时实验-20260921.md`
- 城镇与回城落点：[world-entry.md](../../../protocol/patterns/world-entry.md)、`Document/ch100-sainthorn-20261007.md`
