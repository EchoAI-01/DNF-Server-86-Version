---
id: domain.contracts.black-diamond
title: 黑钻特权专项规格
layer: domain
domain: contracts
status: active
protocols:
  - 0x0041
  - 0x0047
  - 0x00D7
  - NOTI-0x0023
  - NOTI-0x0024
  - NOTI-0x01F7
code_roots:
  - Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceDomainService.cs
  - Server/src/Dfo.Server.Application/Accounts/PremiumServiceDomainService.cs
  - Server/src/Dfo.Server.Application/Accounts/PremiumServiceRuleService.cs
  - Server/src/Dfo.Server.Application/Characters/CharacterFatigueDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/FatiguePotionDomainService.cs
  - Server/src/Dfo.Server.Application/Inventory/VendingMachineDomainService.cs
  - Server/src/Dfo.Server.Application/World/ExperienceBenefitSources.cs
  - Server/src/Dfo.Server.Application/World/ExperienceRuleService.cs
  - Server/src/Dfo.Server.Application/World/ClearRewardRuleService.cs
  - Server/src/Dfo.Server.Infrastructure/Configuration/ServerConfigService.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPremiumServiceDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfVendingMachineDefinitionSource.cs
  - Server/src/Dfo.Server.Protocol/Game/GenCeraTicket/GenCeraTicketSlice.cs
  - Server/src/Dfo.Server.Protocol/Game/DungeonClear/DungeonClearSlice.cs
  - Server/src/Dfo.Server.Protocol/Game/CardReward/DungeonCardSelectionProjection.cs
  - Server/src/Dfo.Server.Protocol/Game/CardReward/GameCardCommandHandler.Award.cs
  - Server/src/Dfo.Server.Protocol/Game/Fatigue/FatigueProjection.cs
  - Server/src/Dfo.Server.Protocol/Game/VendingMachine/VendingMachineSlice.cs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/SelectedSessionRefreshCommands.cs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/StateSynchronizationPayloadCodec.Entry.cs
evidence:
  - Document/黑钻默认权益.md
  - Document/黑钻经验加成.md
  - Document/黑钻翻牌.md
  - Document/黑钻最终验收-20260929.md
updated: 2026-12-13
---

# 黑钻特权专项规格

黑钻会员在 A21 客户端中对应 `PremiumServiceType.BlackDiamond = 56`，在本服中作为**服务端统一配置驱动的账号级默认权益**运行，而非可购买的期限商品。

---

## 1. 默认权益与配置控制

- **配置项**（`ServerConfigService`）：
  - `Premium:BlackDiamondEnabled`：默认 `true`。启动时读取，修改后需重启服务并重新登录生效。
  - `Premium:BlackDiamondExtraFatigue`：默认 `32`（`ushort`）。
- **资格判定与滚动期限**：
  - `PremiumServiceDomainService.For(account).IsActiveAsync(BlackDiamond)` 直接返回配置开关；即使 `account_premiums` 中存在历史 `type 56` 记录，关闭配置时也不提供黑钻资格（历史记录保留但不参与判定）。
  - `ReadAtAsync` 在开启时动态合成唯一的 `type 56` 记录（`at + 365 天`，登录投影约 `31536000` 秒），**绝不写入 `account_premiums`**；客户端在线倒计时不影响服务端资格，重登自动顺延。
  - 购买与续期入口（`ExtendAsync` / `SetExpiryAsync`）显式拒绝 `BlackDiamond`。
  - 分钟定时刷新（`SelectedSessionRefreshCommands`）将黑钻编码为 `56:default` 仅比较是否存在，避免滚动到期秒导致每分钟重复下发 `CMD 0x036F`。
  - 黑钻不进入魔王契约八槽快照。
- **商城黑钻按钮拦截**：客户端点击商城黑钻按钮发出 `CMD 0x0041`（`GenCeraTicketSlice`），服务端返回原有失败信封并追加 `NOTI-0x01F7` 提示“黑钻权益由服务器统一设置，无需购买。”，无支付或网页跳转。
- **姓名黑钻图标**：经角色公开状态投影 `StateSynchronizationPayloadCodec.Entry.cs`（`BuildSubtypeZeroTail` 的 `tail[1]`，源自 `HasBlackDiamond`）同步；单人与多人场景均已 ClientVerified。

---

## 2. 疲劳总量与关联能力

- **总量计算**：`CharacterFatigueDomainService` 读取 `Fatigue:BaseTotal`（默认 `156`）并与 `IAccountPremiumServices.GetExtraFatigueAsync`（黑钻开启为 `32`、关闭为 `0`）求和（默认总计 `188`，须满足 `ushort` 范围）。
- **已验证闭环**：疲劳持久化、业务日重置、首进房扣 1、重访不扣、最低 0、零疲劳拒绝进入新副本并返回城镇均已实机通过，经 `NOTI-0x0024`（`FatigueProjection`）同步。
- **疲劳药联动**：`FatiguePotionDomainService` 按各物品独立限次计数并同步客户端，恢复 30 点与限次显示已实机通过。

---

## 3. 通关经验加成

- **计算公式**：采用评分后经验作为基数，独立向下取整，不与成长契约、精灵秘药等复利，不影响怪物击杀或任务经验：
  ```text
  黑钻加成 = floor((基础通关经验 + 评分奖励) × 黑钻倍率)
  ```
- **倍率来源**：`PvfPremiumServiceDefinitionSource.ReadBlackDiamondExperienceBonusRate()` 读取 A21 PVF `etc/premiumlist_new.etc` 中 `[type] 56` 的 `[exp] 5`（转为 `0.05`），由 `PremiumServiceRuleService` 延迟加载并缓存；缺失或非法抛错。
- **结算链**：`PremiumExperienceBenefits`（`ExperienceBenefitSources.cs`）仅在 `ExperienceEvent.DungeonClear` 时查询 `GetBlackDiamondExperienceBonusRateAsync`，通过 `ExperienceRuleService` 生成 `ExperienceBonusKind.BlackDiamond`（基数 `ExperienceBonusBasis.BaseAndClearRank`），记入 `ExperienceBreakdown.BlackDiamond` 并计入总经验入账。
- **协议投影**：通关结算 `NOTI-0x0023`（`DungeonClearSlice.cs`）的 `i2`（body+25，`u32`）写入本次黑钻加成；不改动击杀经验 `NOTI-0x0025`。
- **证据边界**：已随版本部署且自动化测试覆盖全公式与字节偏移，但**尚未完成专项实机 UI 分项与入账核对**（由 #135 跟踪，保留自动化验证等级，不标 ClientVerified）。

---

## 4. 黑钻翻牌

- **设计依据**：参照 70 服务端 `CClearReward` 的 PC bonus 机制，沿用 A21 既有三组翻牌线格式（不照搬 70 的四列协议）。
- **结算与抽卡规则**（`ClearRewardRuleService`）：
  - 副本通关结算时按队伍各成员账号查询黑钻资格，一次性冻结普通牌、黄金牌与可选的黑钻额外奖励，后续领取不再重查或重抽。
  - 拥有黑钻资格时依次使用 `pcroom default`、`pcroom event`、`pcroom bonus` 三档奖励池；额外奖励随机种子混入角色 ID，避免同图队员产出完全一致序列。
  - 黑钻奖励复用装备池、品级与等级算法，**不额外产出金币**；PC-room 空奖励保底开关默认关闭，允许出现空牌。
- **协议布局**：
  - `NOTI-0x0023`（`DungeonClearSlice.WriteBlackDiamondRow`）第三组按队伍座位写入个人黑钻奖励：无资格 `count = 0`；有资格先保留金币占位 `(0, 0)`，有物品再写第二条。
- **领取与事务边界**（`CMD 0x0047`）：
  - 领取**普通牌**时在同一事务内一并发放普通奖励与黑钻奖励，共用普通牌领取记录保证幂等；领取**黄金牌**不重复发放黑钻奖励。
  - 内部 `BlackDiamond` 枚举禁止作为 `SELECT_CARD` 请求类型。
  - 任一物品无法投递（如满包）时整事务回滚并释放领取预留，不建立溢出邮件；物品变更仅私发给领取者（`DungeonCardSelectionProjection`），队友仅接收共享牌面。
- **验收状态**：单人（含空奖励实帧核对）与组队翻牌均已 ClientVerified；配置关闭、满包回滚、重复请求由自动化测试覆盖。

---

## 5. 黑钻售货机

- **协议与开放机器**：`CMD 0x00D7`（`VendingMachineSlice` / `VendingMachineDomainService`），当前仅开放已采样的两种机器：
  - 机器 `1` / 组 `1`（普通售货机）：消耗黑钻硬币 `7454 × 1`；
  - 机器 `3` / 组 `1`（高级售货机）：消耗高级硬币 `2749933 × 1`。
- **结算规则**：启动时从 PVF 缓存奖池（`PvfVendingMachineDefinitionSource`）并按累计权重抽取；扣币与发奖在单事务内完成，失败整单回滚；原生响应先于权威背包投影发送。
- **验收状态**：普通（3 连单抽）与高级（4 连单抽）售货机均已 ClientVerified；缺币、错币、满包与回滚由自动化覆盖。

---

## 6. 关联协议与未实现边界

### 6.1 关联协议
- [0x0041.md](../../../protocol/game/client-to-server/0x0041.md) / [NOTI-0x01F7.md](../../../protocol/game/server-to-client/NOTI-0x01F7.md)：商城黑钻按钮拒购与服务端提示。
- [NOTI-0x0024.md](../../../protocol/game/server-to-client/NOTI-0x0024.md)：角色疲劳值与黑钻额外上限同步。
- [NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md)：通关经验黑钻分项（`i2`）与翻牌第三组黑钻奖励。
- [0x0047.md](../../../protocol/game/client-to-server/0x0047.md)：普通牌同事务附赠黑钻翻牌奖励。
- [0x00D7.md](../../../protocol/game/client-to-server/0x00D7.md)：普通/高级黑钻售货机。

### 6.2 已知未实现 / 后续跟踪项
- **黑钻 5% 通关经验实机核对**与**普通/高级硬币自然获取渠道**：由 #135 跟踪（人工发币验收不代表自然产出已实现）。
- **售货机稀有中奖全服公告**：保留奖池公告标志，协议与广播实现移交聊天系统 #61，当前不伪造聊天通知。
- **未纳入本域的黑钻周边**：燃烧疲劳、累计 150 疲劳消耗赠币、塔类特殊计次规则均未作为黑钻功能实现。
