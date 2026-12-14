---
id: domain.contracts.overview
title: 契约系统总览
layer: domain
domain: contracts
status: active
protocols:
  - 0x0012
  - 0x0040
  - 0x0041
  - 0x0047
  - 0x00D2
  - 0x00D7
  - 0x0218
  - 0x036F
  - NOTI-0x000E
  - NOTI-0x0023
  - NOTI-0x0024
  - NOTI-0x0025
  - NOTI-0x0042
  - NOTI-0x00B4
  - NOTI-0x01F7
  - NOTI-0x0353
  - NOTI-0x036A
code_roots:
  - Server/src/Dfo.Server.Application/PremiumContracts
  - Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceRuleService.cs
  - Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceUsageDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Accounts/ICrystalContractDomainService.cs
  - Server/src/Dfo.Server.Abstractions/Characters/ILetheContractDomainService.cs
  - Server/src/Dfo.Server.Application/Accounts/PremiumServiceDomainService.cs
  - Server/src/Dfo.Server.Application/Accounts/PremiumServiceRuleService.cs
  - Server/src/Dfo.Server.Application/Accounts/PremiumServiceUsageDomainService.cs
  - Server/src/Dfo.Server.Application/Accounts/CrystalContractDomainService.cs
  - Server/src/Dfo.Server.Application/Characters/LetheContractDomainService.cs
  - Server/src/Dfo.Server.Application/World/ExperienceBenefitSources.cs
  - Server/src/Dfo.Server.Application/World/DropBenefitSources.cs
  - Server/src/Dfo.Server.Application/World/DungeonPremiumBuffDomainService.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfPremiumServiceDefinitionSource.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfExpertSkillContractDefinitionSource.cs
  - Server/src/Dfo.Server.Persistence/Accounts/SqlitePremiumServiceUsageTable.cs
  - Server/src/Dfo.Server.Persistence/Characters/SqliteCharacterLetheSnapshotTable.cs
  - Server/src/Dfo.Server.Protocol/Game/CrystalContract
  - Server/src/Dfo.Server.Protocol/Game/OneDayLethe
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/SelectedSessionRefreshCommands.cs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/PremiumServiceUsageReport.cs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/GamePremiumServiceUsageReportCommand.cs
  - Server/src/Dfo.Server.Protocol/Game/StateSynchronization/PremiumDailyRefreshService.cs
evidence:
  - eacd6d279731:Document/PremiumContracts.md
  - eacd6d279731:Document/tasks/premium-contract-plugins/README.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-architecture-note-20261213.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-refactoring-signals-20261213.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-target-architecture-20261213.md
  - eacd6d279731:Document/达人与霸王契约验收.md
  - Document/成长契约与精灵秘药经验.md
  - eacd6d279731:Document/growth-contract-boss-equipment.md
  - Document/晶之契约购买与期限.md
  - Document/晶之契约最终验收-20260926.md
  - Document/魔王契约购买验收.md
  - eacd6d279731:Document/魔王契约BUFF用量闭环-20260922.md
  - eacd6d279731:Document/魔王契约最终验收-20260926.md
  - eacd6d279731:Document/OpeningSync-DevilContract-20261015.md
  - Document/黑钻默认权益.md
  - Document/黑钻最终验收-20260929.md
updated: 2026-12-13
---

# 契约系统总览

## 1. 域边界

契约域负责解释**账号级限时增值服务**的资格、期限与**角色级每日行为额度**，向商城、开包、初始化、玩法结算（经验/掉落/技能/装备/修理/翻牌等）和协议同步提供统一事实与快照。

- **本域覆盖**：霸王契约、达人契约、遗忘之契约、成长契约、晶之契约、魔王契约八项独立服务，以及以服务端配置驱动的黑钻会员（详见专项规格 [black-diamond.md](black-diamond.md)）。
- **共用边界但不归属本域**：摆摊许可证（`PrivateStoreLicense = 8`）与拍卖行优惠券（`AuctionCoupon = 29`）仅复用 `account_premiums` 期限存储与读取适配，其具体业务规则由各自领域维护；精灵秘药（如 `7377` 远古精灵秘药）属于在线角色运行时会话效果（`IOnlineCharacterRuntimeDomainService`），不持久化为契约订阅。
- **职责切分**：契约模块只提供资格、期限决定、用量扣次与快照；业务写入跟随原命令事务，玩法系统保留触发条件与结算执行权，协议层掌握 A21 线格式与通知顺序。

---

## 2. 现行契约全览矩阵

### 2.1 普通账号契约与特权（Wire `premiumType`）

| 契约 | `PremiumServiceType` / 键值 | 生效范围与核心规则 | 验收 / 状态 |
|---|---|---|---|
| **霸王契约** | `OverEquipmentContract = 22` | 读取 PVF 放宽穿戴等级（A21 为提前 10 级，含装备与装扮）；不改变真实等级或职业/槽位限制。到期后保留已穿戴装备与属性，仅禁止再次越级穿戴（含卸下交换绕过校验）。 | 自动化全覆盖；实机待补验（与达人同批部署） |
| **达人契约** | `ExpertSkillContract = 27` | 读取 PVF `[over skill]` 提前 5 级学习技能；不增加 SP/TP 预算。到期立即禁止越级学习，选角时按 PVF 正值 `over skill` 集合修正超限技能并重算 SP。 | 核心学习与到期重登回退已 ClientVerified |
| **遗忘之契约** | `LetheContract = 33` | 首次激活备份角色 PvE 技能页原始快照，提供免费退点（常规退点与 `0x00D2` 专用重置两路）；续期不覆盖备份；在线到期或重登失效时先恢复技能页再发通知（`NOTI-0x0042` + 技能状态 + `NOTI-0x00B4`）。商城商品 `117465` 仍拒购，支持账号初始化赠送。 | 已合入 main（v106 引入，现行主干 v107） |
| **黑钻会员** | `BlackDiamond = 56` | 由 `Premium:BlackDiamondEnabled`（默认 `true`）统一控制，不落库续期，查询时合成滚动 365 天期限。提供 +32 疲劳、通关评分后 +5% 经验、黑钻翻牌、姓名图标与售货机入口。 | 资格/图标/疲劳/翻牌/售货机已 ClientVerified；经验为自动化验证（详见 [black-diamond.md](black-diamond.md)） |
| **成长契约** | `GrowthContract = 84` | ① 经验：按 PVF `[bonus exp]` 读取（历史样本 20 即 +20%），独立向下取整作用于击杀与通关基础经验（不对评级复乘、不作用于任务）；② 领主神器掉落：按队伍有效持有人数（1–4 人）读取 PVF 20/23/27/30% 四档加成，仅普通地下城普通领主（rank 3）纯领主神器池生效，pending loot 生成时冻结。 | 经验与领主神器两轮掉落/拾取已 ClientVerified |
| **晶之契约** | `CrystalContract = 97` | 商城 `102234`（600 点券/7 天）与 `103061`（150 万金币/7 天）；`CMD 0x0218` 保存角色晶体选择并推 `NOTI-0x036A`；战斗特效扣料走 `CMD 0x0012`（`operation=3`），归零仅回消费 ACK 避免零数量获取图标。需配套客户端 `0170` 兼容插件取消原生特效扣料豁免。 | 金色晶体消费/耗尽/无零数量图标已 ClientVerified |

> 兼容保留：`PrivateStoreLicense = 8`、`AuctionCoupon = 29` 及 `1..127` 范围内未登记的合法旧值可在 `account_premiums` 中按原规则往返，不自动推导新权益。

### 2.2 魔王契约八项独立服务（内部存储键 `580..587`）

魔王契约为**八项独立期限服务**的组合呈现，不建立第九项虚构总订阅；商城单卖按 `[selectable character premium]` 解析，组合包（`100625` 60 天 / `103156` 30 天，各 3880 点券）在商城展开为同事务续期八项。内部键 `580..587` **绝不**作为普通 `premiumType` 写入登录列表，统一经 `CMD 0x036F` 八槽快照同步。

| 槽位 | 存储键 | 服务名称 (`PremiumServiceType`) | 角色日计次键 (`character_daily_counters`) | 核心规则与当前状态 |
|---|---|---|---|---|
| 0 | `580` | 黄金卡牌免费翻 (`FreeGoldCard`) | `premium_free_gold_card_used` | 每日免费翻黄金牌限次，第 10 次免费、耗尽后恢复金币费用（已实机通过）。 |
| 1 | `581` | 双倍袖珍罐 (`DoublePot`) | `lottery_double_reward_used` + `lottery_double_reward_total_used` | 双份奖励、单轮 8 次额度、当日总计 30 次封顶；商城续购会按规则折算本轮占用并保留日总计基线（已实机通过）。 |
| 2 | `582` | 任务助手 (`QuestHelper`) | —（另记 `quest_helper_puppets_checked`） | 提供任务材料掉落加成（`QuestHelperDropBenefits`）及登录懒检查补齐 4 种每日人偶邮件（发件 ID=0，人偶实机通过）。 |
| 3 | `583` | 7 种副本 Buff (`DungeonBuff`) | `premium_dungeon_buff_used` | 每日 10 次（PVF `[buff_service]`）；客户端 `0x036F` 上报 slot 3 触发事务扣次，同副本实例仅扣 1 次，不撤销客户端已施加效果（已实机通过）。 |
| 4 | `584` | HP/MP 自动恢复 (`AutoHpMpRecovery`) | —（仅展示状态） | `0x036F` 上报 slot 4 为只读快照刷新，单局恢复及次局再触发已实机通过。 |
| 5 | `585` | 免费解除虚弱 (`FreeWeaknessRecovery`) | `premium_free_weakness_used` | 契约免费恢复与次数用尽拦截已实机通过（客户端耗尽文案显示为购买提示，遗留 #116）。 |
| 6 | `586` | 自动修理 (`AutoRepair`) | `premium_auto_repair_used` | 触发后全身适用装备修复与每日扣次已实机通过。 |
| 7 | `587` | 高效开罐 (`FastPot`) | — | 客户端动画加速与连续开罐路径已实机通过。 |

---

## 3. 统一模型

### 3.1 期限计算、事务与持久化
- **归属**：有效期归**账号**（表 `account_premiums`），每日行为用量与晶体选择/遗忘快照归**角色**（表 `character_daily_counters` 等）。
- **续期公式**：商城、初始化与开包预演共用 `ContractTermRuleService.Decide`，`nextExpiry = max(nowUnixSeconds, oldExpiryUnixSeconds) + durationSeconds`（整秒、正时长、受检运算）。生效条件为 `ExpiresAtUnixSeconds > nowUnixSeconds`（等于当前秒即视为无效）。
- **唯一落账点**：商城购买、账号初始化（`ExtendAsync`）与背包开包（`OpeningEffectHandlers`）最终都经 `PremiumServiceDomainService.SetExpiryAsync` 校验 `expectedExpiry` 后调用 `IAccountPremiumTable.UpsertExpiryAsync`，跟随调用方原有领域事务提交或整单回滚。
- **用量落账**：角色每日用量通过 `IUsageQuotaDomainService` 读取，并在写事务内发送一次直接领域事件 `PremiumUsageRecorded` 落账，遵守 `0..255` 单字节投影上限。

### 3.2 登录同步、分钟定时刷新与每日重置
- **登录投影**：普通契约列表过滤已过期记录（防止负/零剩余秒导致客户端显示异常天数），同时排除 `580..587`；角色入场末尾固定下发一次 `CMD 0x036F` 完整八槽快照（无订阅也发空快照，清除客户端缓存）；晶之契约恢复 `NOTI-0x036A`；遗忘之契约执行登录校正与提示参与者。
- **每日重置**：由 `IDailyResetRuleService` 按业务日判定 `last_consumed_at`（完整 UTC 毫秒时间戳）是否仍在当期；跨日自动归零读取，由分钟调度器 `SelectedSessionRefreshService`（定义于 `SelectedSessionRefreshSources.cs`，复用 `PremiumDailyRefreshService.cs` 中的 `PremiumSnapshotReader`）刷新在线会话。
- **在线到期清零（分钟调度 `SelectedSessionRefreshCommands`）**：
  - 定期快照比较活跃集合（黑钻按 `56:default` 比较是否存在，避免因滚动 365 天期限每分钟重复推送）。
  - 遗忘之契约（33）在线失效且存在技能快照时，**必须先**在写工作单元中执行 `RestoreExpiredOnlineAsync` 恢复技能页，再生成通知。
  - 同时到期时的严格清零与通知顺序：`NOTI-0x0042(97, 0)` → `NOTI-0x0042(84, 0)` → `NOTI-0x0042(33, 0)` →（若有恢复）技能状态与 `NOTI-0x00B4` → `CMD 0x036F` 八槽快照。通知发送登记成功后才更新会话前态，保留去重与失败重试语义。

---

## 4. 关联协议表

| 协议号 | 方向 / 形态 | 在契约域中的用途 | 协议资料 |
|---|---|---|---|
| `0x0040` | C2S / S2C CMD | 商城购买单品、魔王契约单槽及组合包（`100625`/`103156`） | [0x0040.md](../../../protocol/game/client-to-server/0x0040.md) · [CMD-0x0040.md](../../../protocol/game/server-to-client/CMD-0x0040.md) |
| `0x0041` | C2S / S2C CMD | 商城网页票据请求（黑钻按钮触发，返回失败信封并伴随 `NOTI-0x01F7`） | [0x0041.md](../../../protocol/game/client-to-server/0x0041.md) |
| `NOTI-0x0042` | S2C NOTI | 普通契约授予/续期（`subtype=2, type, i64 剩余秒`）与在线到期清零（`剩余秒=0`） | [NOTI-0x0042.md](../../../protocol/game/server-to-client/NOTI-0x0042.md) |
| `0x036F` | C2S / S2C CMD | S2C：魔王契约八槽完整快照（u32 绝对秒 + u8 已用次数）；C2S：客户端上报 slot 3 (Buff) / slot 4 (HP/MP) 用量 | [0x036F.md](../../../protocol/game/client-to-server/0x036F.md) · [CMD-0x036F.md](../../../protocol/game/server-to-client/CMD-0x036F.md) |
| `0x0218` | C2S / S2C CMD | 晶之契约角色晶体选择请求与应答 | [0x0218.md](../../../protocol/game/client-to-server/0x0218.md) |
| `NOTI-0x036A` | S2C NOTI | 晶之契约当前晶体选择状态同步（`CONTRACT_OF_CUBE_INFO`） | [NOTI-0x036A.md](../../../protocol/game/server-to-client/NOTI-0x036A.md) |
| `0x0012` | C2S / S2C CMD | 物品消费/丢弃；`operation=3` 处理晶之契约特效材料扣除（配 `NOTI-0x000E` 非零余额同步） | [0x0012.md](../../../protocol/game/client-to-server/0x0012.md) · [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) |
| `0x00D2` | C2S / S2C CMD | 遗忘之契约专用技能重置（`ONEDAY_LETHE`） | [0x00D2.md](../../../protocol/game/client-to-server/0x00D2.md) |
| `NOTI-0x00B4` | S2C NOTI | 遗忘之契约快照保存/到期恢复提示（`OneDayLetheInitNotification`） | [NOTI-0x00B4.md](../../../protocol/game/server-to-client/NOTI-0x00B4.md) |
| `NOTI-0x0023` | S2C NOTI | 通关结算：含黑钻经验分项（i2）、成长经验分项（i9/i18）、精灵秘药（i1）及黑钻翻牌第三组 | [NOTI-0x0023.md](../../../protocol/game/server-to-client/NOTI-0x0023.md) |
| `NOTI-0x0025` | S2C NOTI | 击杀经验提示：含成长契约分项（`+0x1E`） | [NOTI-0x0025.md](../../../protocol/game/server-to-client/NOTI-0x0025.md) |
| `NOTI-0x0024` | S2C NOTI | 角色疲劳值同步（含黑钻 +32 额外上限） | [NOTI-0x0024.md](../../../protocol/game/server-to-client/NOTI-0x0024.md) |
| `0x0047` | C2S / S2C CMD | 翻牌选择（普通牌同事务附赠黑钻奖励；免费金牌消耗 slot 0 额度） | [0x0047.md](../../../protocol/game/client-to-server/0x0047.md) |
| `0x00D7` | C2S / S2C CMD | 黑钻普通/高级售货机抽奖 | [0x00D7.md](../../../protocol/game/client-to-server/0x00D7.md) |
| `NOTI-0x01F7` | S2C NOTI | 服务端提示（黑钻商城按钮点击提示无需购买） | [NOTI-0x01F7.md](../../../protocol/game/server-to-client/NOTI-0x01F7.md) |
| `NOTI-0x0353` | S2C NOTI | 魔王契约购买提示计数（语义未定，暂维持 0/0 兼容投影，遗留 #122） | [NOTI-0x0353.md](../../../protocol/game/server-to-client/NOTI-0x0353.md) |

---

## 5. 服务端代码入口

| 层级 | 核心文件 / 目录 | 职责 |
|---|---|---|
| **Abstractions** | `Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceDomainService.cs`<br>`Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceUsageDomainService.cs`<br>`Server/src/Dfo.Server.Abstractions/Accounts/IPremiumServiceRuleService.cs`<br>`Server/src/Dfo.Server.Abstractions/Accounts/ICrystalContractDomainService.cs`<br>`Server/src/Dfo.Server.Abstractions/Characters/ILetheContractDomainService.cs` | `PremiumServiceType` / `PremiumBenefit` 枚举与账号期限、角色用量、晶体、遗忘契约接口 |
| **Application** | `Server/src/Dfo.Server.Application/Accounts/PremiumServiceDomainService.cs`<br>`Server/src/Dfo.Server.Application/Accounts/PremiumServiceUsageDomainService.cs`<br>`Server/src/Dfo.Server.Application/Accounts/PremiumServiceRuleService.cs`<br>`Server/src/Dfo.Server.Application/Accounts/CrystalContractDomainService.cs`<br>`Server/src/Dfo.Server.Application/Characters/LetheContractDomainService.cs`<br>`Server/src/Dfo.Server.Application/World/ExperienceBenefitSources.cs`<br>`Server/src/Dfo.Server.Application/World/DropBenefitSources.cs`<br>`Server/src/Dfo.Server.Application/World/DungeonPremiumBuffDomainService.cs` | 账号期限读写/续期、角色日计次扣减与双倍开罐双账、晶体选择、遗忘技能快照恢复、经验/掉落权益来源与副本 Buff 防重 |
| **Infrastructure** | `Server/src/Dfo.Server.Infrastructure/Content/PvfPremiumServiceDefinitionSource.cs`<br>`Server/src/Dfo.Server.Infrastructure/Content/PvfExpertSkillContractDefinitionSource.cs` | 读取 A21 PVF `etc/premiumlist_new.etc`（倍率、等级放宽、每日限次等） |
| **Persistence** | `Server/src/Dfo.Server.Persistence/Accounts/SqlitePremiumServiceUsageTable.cs`<br>`Server/src/Dfo.Server.Persistence/Characters/SqliteCharacterLetheSnapshotTable.cs` | SQLite 角色日用量计数与遗忘技能快照持久化（账号期限由 `IAccountPremiumTable` 负责） |
| **Protocol** | `Server/src/Dfo.Server.Protocol/Game/StateSynchronization/SelectedSessionRefreshCommands.cs`<br>`Server/src/Dfo.Server.Protocol/Game/StateSynchronization/PremiumDailyRefreshService.cs`<br>`Server/src/Dfo.Server.Protocol/Game/StateSynchronization/PremiumServiceUsageReport.cs`<br>`Server/src/Dfo.Server.Protocol/Game/StateSynchronization/GamePremiumServiceUsageReportCommand.cs`<br>`Server/src/Dfo.Server.Protocol/Game/CrystalContract/`<br>`Server/src/Dfo.Server.Protocol/Game/OneDayLethe/`<br>`Server/src/Dfo.Server.Protocol/Game/Mailbox/ContractPuppetsEntryParticipant.cs` | 分钟刷新与在线到期通知编排、`0x036F` 编解码与上报、晶之/遗忘协议切片、任务助手登录人偶补齐 |

---

## 6. 契约插件开发

从 [PremiumContractsRegistration](../../../Server/src/Dfo.Server.Application/PremiumContracts/PremiumContractsRegistration.cs) 的声明列表找到契约。每个目录持有业务身份、旧期限键、动作、专属规则与可选贡献。注册表是进程内只读索引，玩家的期限在账号表，用量在角色配额表。插件随服务端编译，在组合根显式接入。

### 增加一个同类契约

1. 在 [Features](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features) 新建功能目录，参考 [自动修理](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/AutoRepair/AutoRepairContract.cs)。给定稳定的 ContractId 和旧期限键，动作的身份由契约和动作名共同确定。计数键按全库唯一命名。下例的 120 仅用于隔离测试。生产插件通过规则服务读取额度和计算续购结果。声明负责选择规则并将结果映射到已声明的计数键。
2. 将定义加入 PremiumContractsRegistration.BuiltIn 的列表一次。已有触发点需要新的权益来源时，在定义的 Contributions 中放入 `ContractContribution.Benefit<TContext, TSource>(source)`。同一上下文的来源名必须唯一，声明和返回结果共用同一常量。来源从上下文取得主体，返回玩法已认识的权益和正确作用域，参考 [组队掉落](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/Growth/GrowthBossDropBenefits.cs)。无需再到玩法模块登记同一个来源。
3. 在测试里创建包含内置定义和试验定义的新 ContractRegistry，交给空 IServiceCollection 的 AddPremiumContracts(registry) 检查实际登记。用 ShopFixture 做落账测试时，可在其配置回调里用 AddSingleton(registry) 替换默认索引。涉及来源登记时，按 [PluginTrialTests](../../../Server/tests/Dfo.Server.Application.Tests/PremiumContracts/PluginTrialTests.cs) 的 CreateShopWithPlugins 移除夹具默认索引及其已登记贡献，再调用一次 AddPremiumContracts(registry)。每个用例使用独立容器和临时数据库，不修改 BuiltIn。验证移除后的新容器、冲突、到期、回滚和重放。

```csharp
internal static readonly ContractId Id = new("sample");
internal static readonly ContractActionKey Repair = new(Id, new("repair"));
internal static readonly ContractActionKey Draw = new(Id, new("draw"));
internal static readonly ContractDefinition Definition = new(Id, (PremiumServiceType)120,
    Actions: [new(Repair.Action, [new("sample_repair", r => r.AutoRepairDailyLimit)]),
              new(Draw.Action, [new("sample_draw", r => r.FreeGoldCardDailyLimit)])]);
```

已有加成类型可以直接复用。权益来源按照查询传入的 `at` 读取期限，试验插件中的 TrialQuestDropBenefits 展示了完整例子。使用即时扣次测试到期时，需要推进夹具时钟。经验与黑钻共用原有经验来源和一次账号读取，使用定义的 Experience 回调给这个来源贡献有序条目。

不需要计数的契约可省略 Actions。动作使用空计数集合表示不设次数上限。规则函数只读规则服务或常量，日上限为 1 至 255。新内容语法由内容层提供，PVF 读取限于规则服务。仅当现有玩法确实需要旧 PremiumBenefit 身份时才绑定它。

### 接入玩法

- [期限](../../../Server/src/Dfo.Server.Application/PremiumContracts/Terms/ContractTermRuleService.cs) 使用 Unix 秒，恰好到期即失效。购买和初始化通过账号 ExtendAsync 续期。开包预演逐项传递上次结果，写入前核对旧值。商城单卖使用 SoldDirectly，初始化列表使用 InitializationName，各自独立。
- [行为用量](../../../Server/src/Dfo.Server.Application/Accounts/PremiumServiceUsageDomainService.cs) 使用 ContractSubject 和 ContractActionKey。ReadActionAsync 返回每个计数的已用和上限，Remaining 取最少剩余次数，null 表示无限次。Denial 区分失效、耗尽与可用。TryUseAsync 在当前写事务立即扣次。需要预演的玩法先 DecideAsync，在同一操作中用原主体和动作 ApplyAsync。不得跨请求保存决定。回放只查询现状。
- [双倍开罐](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/DoublePot/DoublePotContract.cs) 示范一项动作使用本轮和每日总计。总计行不存在时取本轮值。每日总上限和续购后的本轮已用次数由 [PremiumServiceRuleService](../../../Server/src/Dfo.Server.Application/Accounts/PremiumServiceRuleService.cs) 提供。OnPurchase 仅返回本动作声明的更新，商城按订单去重并仅给购买角色结算。所有更新经 PremiumUsageRecorded 校验、写入和刷新。任务助手在契约定义的 `ReservedCounterKeys` 中声明人偶发放的幂等键，与写入方共用同一个常量。注册表只为已登记的插件校验保留键和动作计数键是否冲突。保留键不产生额度或显示槽。
- [遗忘](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/Lethe/LetheContract.cs) 通过 `ContractContribution.Activation<T>()` 登记开包激活参与者。组合时使用所属定义的期限键，每个契约至多一个激活参与者。角色服务保管技能页备份，在激活、入场、退点和到期时读写。协议负责页号转换、技能状态与提示的次序。新增一种领域副作用需要对应玩法提供明确的接口。
- [成长](../../../Server/src/Dfo.Server.Application/PremiumContracts/Features/Growth/GrowthContract.cs) 声明经验适用场景与掉落来源。经验结算经过 ExperienceRuleService.PremiumBenefits，黑钻仍由配置控制。达人学习看类型 27，入场校正检查所有具有正值 `[over skill]` 的旧类型。

### A21 显示边界

魔王八项保持旧存储键 580–587，服务槽 0–7 一一对应。槽 0、1、3、5、6 显示用量。登记新插件不会增加客户端槽位。普通期限列表仅包含仍有效的非槽位记录。定时清零顺序由 [PremiumRefreshState](../../../Server/src/Dfo.Server.Protocol/Game/StateSynchronization/PremiumRefreshState.cs) 声明。恢复遗忘页后，技能状态和提示先于 0x036F。在线恢复在原事务写入 v106 的待发提示，登记成功后再消费。中途跨过刷新周期可重新投影，不会再次写入技能页。登记成功只表示服务端接受投递。新增客户端表达需单独核实协议和字节测试。

测试入口见 [PremiumContracts](../../../Server/tests/Dfo.Server.Application.Tests/PremiumContracts) 和 [构建与测试指南](../../architecture/ops-and-release-pointers.md)。

## 7. 历史证据回链

- 架构分析与演进（2026-12-13）：`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-architecture-note-20261213.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-refactoring-signals-20261213.md`、`E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/contract-target-architecture-20261213.md`
- 达人 / 霸王契约：`eacd6d279731:Document/达人与霸王契约验收.md`
- 成长契约：`Document/成长契约与精灵秘药经验.md`、`eacd6d279731:Document/growth-contract-boss-equipment.md`
- 晶之契约：`Document/晶之契约购买与期限.md`、`Document/晶之契约最终验收-20260926.md`
- 魔王契约：`Document/魔王契约购买验收.md`、`eacd6d279731:Document/魔王契约BUFF用量闭环-20260922.md`、`eacd6d279731:Document/魔王契约最终验收-20260926.md`、`eacd6d279731:Document/OpeningSync-DevilContract-20261015.md`
- 黑钻专项：见 [black-diamond.md](black-diamond.md)
