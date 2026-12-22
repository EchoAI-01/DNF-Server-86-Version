---
id: domain.mail.overview
title: 邮箱系统总览
layer: domain
domain: mail
status: active
protocols:
  - 0x001E
  - 0x005E
  - 0x005F
  - 0x0060
  - 0x0086
  - 0x013B
  - 0x0144
  - 0x0314
  - CMD-0x001E
  - NOTI-0x000E
  - NOTI-0x0061
  - NOTI-0x0062
  - NOTI-0x0063
  - NOTI-0x02CE
code_roots:
  - Server/src/Dfo.Server.Abstractions/Mail
  - Server/src/Dfo.Server.Abstractions/Content/MailItemContent.cs
  - Server/src/Dfo.Server.Abstractions/Inventory/IMailItemRuleService.cs
  - Server/src/Dfo.Server.Abstractions/Administration/IGmOfficialMail.cs
  - Server/src/Dfo.Server.Application/Mail
  - Server/src/Dfo.Server.Application/Inventory/MailItemRuleService.cs
  - Server/src/Dfo.Server.Application/Inventory/ItemDeliveryDomainService.cs
  - Server/src/Dfo.Server.Application/Administration/GmOfficialMailDomainService.cs
  - Server/src/Dfo.Server.Application/Administration/OfficialMailDelivery.cs
  - Server/src/Dfo.Server.Application/PlayerPortal/PlayerPortalMailDomainService.cs
  - Server/src/Dfo.Server.Data/Mail/Mail.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfMailItemDefinitionSource.cs
  - Server/src/Dfo.Server.Persistence/Mail/SqliteMailboxRepository.cs
  - Server/src/Dfo.Server.Persistence/Characters/CharacterMailboxTables.cs
  - Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.Mail.cs
  - Server/src/Dfo.Server.Protocol/Game/Mailbox
  - Server/src/Dfo.Server.Protocol/Game/MailRecipientRoster
  - Server/src/Dfo.Server.Protocol/Game/MailboxIds.cs
evidence:
  - eacd6d279731:Document/MailboxCore.md
  - eacd6d279731:Document/邮箱系统-70流程与A21核对.md
  - Document/调查报告-兵书邮箱忙碌与逐暗者礼盒-20261015.md
  - Document/gm-official-mail.md
  - eacd6d279731:Document/tasks/item-container-lifecycle/mail-implementation-report.md
  - eacd6d279731:Document/tasks/mailbox-protocol/implementation-status.md
  - eacd6d279731:Document/tasks/mailbox-protocol/verification/closeout-20260925.md
  - eacd6d279731:Document/tasks/a21-issue-44-mail-recipient-roster/TaskContract.md
  - eacd6d279731:Document/outputs/mail-protocol-integration/player-mail-marker.md
  - eacd6d279731:Document/outputs/mail-protocol-integration/send-ack-local-state.md
  - Document/Verification/H16-magic-box-no-room-20261001.md
  - eacd6d279731:Document/掉落重构与任务助手后续计划/mail.md
  - E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/gm-mail-workflow-deployment-20261005.md
updated: 2026-12-22
---

# 邮箱系统总览

邮箱域负责管理玩家邮件与系统邮件的投递、收件箱分页查询、阅读与安全删除、独立附件提取、道具托管生命周期、在线新邮件提醒，以及面向溢出奖励、商城赠礼、任务助手与 GM/自助门户的统一邮件交付能力。

## 1. 边界与职责

- **负责**：
  - 邮件正文（`message_id`）与附件（`attachment_id`）的双身份建模、状态机维护与持久化。
  - 玩家发信（`0x005E` / `0x013B`）、收件人查询（`0x0144`）、写信「我的角色」快捷名单（`0x0314` → `NOTI-0x02CE`）、收件箱打开（`0x0060` → `NOTI-0x0061`）、附件逐项提取（`0x005F`）与已读/删除（`0x0086`）。
  - 邮件附件在背包之外的**托管生命周期**（`IMailItemCustodySession`）：装备 UID 独占托管与堆叠片段 `ItemRecord` 无损保真。
  - 玩家可寄送性裁定（`IMailItemRuleService`）：实例锁、交易限制与 PVF `[attach type]` 规则。
  - 系统邮件与溢出投递入口（`ItemRewardMail`、`SendPreparedAsync`、`SendCeraShopGiftAsync`、`RevokeSystemDeliveryAsync`），以及投递后经 Outbox 驱动的在线提醒（`MailCreated` → `MailDelivered` → `NOTI-0x0063`）。
- **不负责**：
  - 背包容器内部槽位布局、穿戴、仓库存取与普通丢弃规则归属[背包域](../inventory/README.md)（邮箱通过统一容器入口 `Take` / `Put` / `Split` 与 `IMailItemCustodySession` 协作）。
  - 任务助手每日人偶的资格判定、06:00 业务日调度与道具内容生成归属[任务域](../quest/README.md)与[契约域](../contracts/README.md)（邮箱仅提供 `delivery_key` 持久化与 `RevokeSystemDeliveryAsync` 原子作废）。
  - 商城购买、魔盒预检与礼包开箱规则归属[商城域](../shop/README.md)与[掉落域](../drops/README.md)（邮箱仅承接溢出或赠礼投递）。
  - 线级字节布局、字段偏移与反汇编样本归属 `protocol/`，本页仅记录业务规则与协议角色映射。

---

## 2. 领域模型与双身份分离

### 2.1 正文与附件的双身份
- 70 端与 A21 客户端均将**邮件正文**（`message_id` / `letter_id`）与**附件邮包**（`attachment_id` / `postal_id`）视为两个独立对象：
  - `0x0086`（已读/删除）与 `NOTI-0x0062`（本地移除）操作邮件正文 ID。
  - `0x005F`（领取附件）按单个附件 ID 请求，每次领取仅结算该附件，不自动删除正文。
  - 当前 A21 协议编码通过 `MailboxIds` 为附件 ID 加上 `0x40000000` 偏移（`AttachmentBase`）与正文 ID 区分；领域层始终将两者作为独立主键，不得混淆。

### 2.2 附件资产类型 (`MailAsset`)
| 资产类型 | 说明与规则 |
|---|---|
| `Equipment(Identity)` | 引用由物品系统合法创建的真实装备/时装/宠物实例（按 `ItemIdentity` UID 唯一标识），禁止用模板重新生成。 |
| `Stackable(ItemId, Count)` | 可堆叠物品；玩家发信时可指定精确源槽 `SourceSlot`，托管与领取均保留真实 `ItemRecord` 片段。 |
| `Gold(Amount)` | 独立金币附件，可与物品附件分次领取；领取时若被角色携带金币上限截断则整单回滚。 |
| `TokenCera(Amount)` | 代币券系统邮件附件（固定模板 ID `2681762`，仅限系统来源）；领取时直接计入收件角色所属账号的代币券钱包（`AccountCurrency.TokenCera`），并标记 `AccountCurrencyChanged`。 |

### 2.3 发件人来源与客户端标志
- `MailSource` 仅支持 `FromCharacter(CharacterId)` 与无参 `FromSystem()`。
- **客户端「玩家邮件 / DNF管理员」显示规则**（A21 ClientStatic + 2026-09-25 实机确认）：
  - 客户端不存在独立的 wire `IsPlayerMail` 标志位；当 `sender_character_id == 0`（或 `2000000000`）且发件人名不为「公会管理员」时，隐藏「玩家邮件」标签与风险提示，并由客户端自动显示「DNF管理员」。
  - 系统邮件持久化空 `sender_name`，协议投影对系统来源强制覆盖为空字符串，避免自定义名称被追加在「DNF管理员」之后。
  - `MailSource.FromSystem()` 仅限服务端可信内部路径调用，免扣玩家资产；协议入口不得接受客户端传入的系统来源声明。

---

## 3. 收发件、附件提取、删除与过期规则

### 3.1 玩家发信与收件人解析
- **收件人查询 (`CMD 0x0144`)**：通过 `IMailboxQueryDomainService.FindRecipientAsync` 复用角色域精确姓名查询（返回等级、职业、转职）；禁止向自己发信（拒绝码 `7`）。
- **写信「我的角色」快捷名单 (`CMD 0x0314` → `NOTI-0x02CE`)**：
  - 仅当前物理连接上的已入场角色可查询，只读返回当前账号下未软删除的角色名单（支持本服组 `1`，其他组返回空名单；客户端读取后丢弃的 `u32` 字段以 `0` 填充）。
  - 当前选角仍会出现在名单中，自寄限制仍由发信与 `0x0144` 路径统一拦截。
- **玩家发信 (`CMD 0x005E` / `CMD 0x013B`)**：
  - 单封最多 10 个附件槽（槽位不可重复），金币非负；有效期固定为 `now + 30 天`。
  - 附件来源限角色随身业务容器（`QuickSlot`、`CarriedEquipment`、`Consumable`、`Material`、`Quest`、`ExpertMaterial`、`AvatarEmblem`、`Avatar`、`CreatureInventory`、`CreatureEquipment`、`CreatureConsumable`），不支持穿戴中装备。
  - 发信前实时核对选中槽位归属、物品 ID 与持久化会话快照，防止并发换槽或跨角色扣物。
  - 写信成功后在事务内将 `MailCreated` 写入 Outbox；提交后由 `MailCreatedNotificationSubscriber` 投影为定向通知 `MailDelivered`，向在线收件人推送 `NOTI-0x0063`（`MailboxAlarm`，携带当前收件箱活信总数，上限夹紧至 `ushort.MaxValue`）。

### 3.2 玩家可寄送性规则 (`MailItemRuleService`)
玩家寄出物品前依次校验实例级限制（`ItemId > 0`、无装备锁 `EquipmentLockId == 0`、无实例交易限制 `TradeRestriction == 0`）与 PVF `[attach type]`：

| PVF `[attach type]` | 现行服务规则 |
|---|---|
| `[free]` | 允许跨账号与同账号寄送。 |
| `[sealing]` | 仅已封装实例（`SealFlag != 0`）允许；未封装拒绝（`Unsealed`）。 |
| `[account]` | 仅同账号角色间允许（`sameAccount == true`）；跨账号拒绝（`AccountBound`）。 |
| `[trade limit]` | 仅可堆叠物且高 3 位剩余交易次数 `Attribute >= 32`（`1 << 5`）时允许，寄出时扣除一次（`Attribute - 32`）并经 `lifecycle` 重建携带新属性的 `ItemRecord`；次数耗尽或非堆叠物拒绝。 |
| `[trade]`、`[trade delete]`、`[sealing trade]`、缺失或未知 | 拒绝玩家寄送（`TemplateTradeRestricted` / `UnknownTemplate`）。 |

> 系统奖励、GM 邮件与溢出投递校验合法模板/实例与收件人，但不要求奖励可由玩家再次交易。

### 3.3 附件提取 (`CMD 0x005F`)
- 校验角色存在、邮件可见且未过期（`now < expiresAt`）、附件未领取、非 `LegacyUnsupported`。
- **物品附件（`Equipment` / `Stackable`）**：通过 `IMailboxRepository.TakeItemAsync`（底层走 `TakeMailAttachmentAsync`）原子标记已领取并发行本事务 `ItemRecord`，再由 `MailItemTransfers.GrantAsync` 经统一业务容器入口落位（账号共享材料自动入账号材料袋；普通物品按 `IItemArrivalRuleService` 路由目标容器；容量不足整单回滚）。
- **宠物同步**：若领取结果中包含宠物（`ItemKind == 5`），`MailboxAssetDomainService` 额外读取角色宠物运行时列表并随资产投影下发，上限为 `byte.MaxValue`。
- **金币与代币券**：条件更新 `claimed_flag = 0 → 1` 后入账；金币须满足 `(long)after - before == gold.Amount`，超携带上限则抛出 `MailFailure.GoldLimit` 并回滚领取标记。

### 3.4 状态操作、列表分页、到期与兼容
- **收件箱打开与登录加载 (`CMD 0x0060` → `NOTI-0x0061`)**：
  - 按注入时钟过滤可见活信（`folder=0 AND saved_flag=0 AND deleted_flag=0` 且 `expiresAt is null || expiresAt > now`）。
  - 保留最早 20 封、页内按 `CreatedAt DESC, Id DESC` 逆序展示；`NOTI-0x0061` 同时上报超出本页的未展示活信数（`TotalCount - PageMessages.Count`）。
- **状态操作 (`CMD 0x0086`)**：
  - `action = 2`：标记已读（要求邮件存活）。
  - `action = 0`：安全软删除（`deleted_flag = 1`）；若邮件仍存活且存在未领取附件则拒绝（`UnclaimedAttachments`）；目标已不存在时幂等成功。
  - `action = 3`（保存）及其他未支持动作当前明确拒绝（`InvalidMail`）。
- **到期与旧数据兼容**：
  - `now >= expiresAt` 即视为到期，不可阅读/领取且不出现在登录或打开列表中；无限期邮件写 `unlimited_flag = 1` 与 `9999-12-31 23:59:59` 哨兵。
  - 无法证明原装备身份的历史旧附件标记 `asset_kind = 'legacy'`（`LegacyUnsupported`）：查询保留、领取拒绝，无限期旧信亦不允许普通删除，防止掩盖资产缺失。

---

## 4. 系统邮件、溢出投递与扩展生产者

| 生产者 / 场景 | 核心入口 | 关键规则 |
|---|---|---|
| **通用奖励与满包溢出投递** | `ItemDeliveryDomainService` → `ItemRewardMail.SendAsync` | 支持直接发信（`GrantByMailAsync`）或入包溢出转信（`GrantToInventoryAsync(..., mailOverflow: true)`）。按每封最多 **10 个物品附件**自动分批，金币随首封附带；通过 `SendPreparedAsync` 移交已创建的真实 `ItemRecord`。典型场景包括任务结算满包兜底、魔盒 N=2 预检通过后放不下的奖品与幸运加倍份数（不过期系统邮件）。 |
| **任务助手每日人偶** | `QuestHelperPuppetDomainService` → `ItemDeliveryDomainService` / `RevokeSystemDeliveryAsync` | 4 种人偶合并为一封系统邮件，携带 `delivery_key = quest-helper:<periodStartUnixSeconds>` 并绑定至下一北京时间 `06:00`；跨日整理时调用 `RevokeSystemDeliveryAsync` 校验 `sender_character_id == 0` 与 `delivery_key` 匹配后原子软删上一期旧信。 |
| **商城赠礼邮件** | `CeraShopDomainService` → `MailboxDomainService.SendCeraShopGiftAsync` | 禁止自赠；按 `CeraShopGiftMailPolicy.AttachmentsPerMail` 分批以赠礼角色名义发信，直接移交购买生成的 `ItemRecord`，由外层购买事务统一回滚控制（`rollbackByCaller: true`）。 |
| **GM 官方邮件与玩家自助门户** | `GmOfficialMailDomainService` / `OfficialMailDelivery` / `PlayerPortalMailDomainService` | 统一复用 `GmMailRuleService` 与 `OfficialMailDelivery`：系统来源、提交起 30 天有效、每人最多 10 个展开物品附件 + 1 份金币、正文总长上限 511 UTF-8 字节（超限拒绝不截断）。GM 指定收件人单批最多 100 个角色，或改用「全服玩家」开关（`GmMailInput.AllPlayers`，不展开成角色列表）：规则服务判定两者互斥，领域服务在发送事务内按角色 ID 每批 200 个顺序展开，收据只记人数（`AllPlayersCount`）。支持永久普通装备的封装/强化/增幅/锻造/开孔与固定品级种子（0→`999999993` .. 4→`999999998`）；通过 UUID 请求号与载荷哈希保证幂等防重发，自助门户额外叠加总开关、角色归属与每日限额校验。所有邮件单物品附件数量受物品**携带上限**（PVF 堆叠上限，一个附件就是一堆）约束，没有携带上限的物品（账号共享材料、每件占一个附件位的装备）不限制数量。单物品规则（`PlayerPortalItemPolicy.Overrides`）只约束玩家后台的自助邮件：`MaxPerMail` 为正数时收紧玩家单次可领取的数量（由 `GmMailRuleService` 在 `MailGrantKind.PlayerClaim` 下解析，取「规则上限」与「携带上限」的较小值），留空即跟随携带上限；`Allowed` 覆盖玩家自助领取的分类开关，禁止的物品不进入玩家后台的检索、详情与发送路径。GM 官方邮件（`MailGrantKind.OfficialGrant`）不读取单物品规则，始终只按携带上限校验，因为运营的规则不能约束最高权限。超限按 `GmMailRefusal.LimitExceeded` 拒绝，玩家后台据此答 `limit_exceeded`；规则保存时 `MaxPerMail` 只接受正数或空，禁止由 `Allowed` 表达。GM 页的预览与发送在同一事务内读取当前单物品规则。自助门户按商城目录识别商城道具与时装礼包，由独立的“商城道具 / 时装礼包”开关控制是否允许玩家自助领取；关闭时这些物品不进入物品检索、详情或发送路径。物品检索按显示名称合并同名的多个模板，单物品规则也按名称展示并一次设置全部同名变体。 |

---

## 5. 道具托管生命周期 (Item Custody)

邮箱与物品系统共享同一套 `ItemReference → Take → ItemRecord → Put/Split` 生命周期契约（`SqliteItemDomainStore.Mail.cs`）：

1. **寄出托管 (`AcceptMailAttachmentAsync`)**：
   - 玩家装备/堆叠物从随身容器 `Take` 得到脱离位置的 `ItemRecord`；系统奖励/GM 物品由 `IItemLifecycleDomainService.CreateAsync` 创建。
   - 邮件附件插入拿到 `attachment_id` 后，在**同一 SQLite 物品会话事务**内交由 `AcceptMailAttachmentAsync` 接管：
     - 校验 `ItemRecord` 归属当前事务、未占背包位置、模板与数量一致。
     - **装备/时装/宠物**：原 `items` 行及附属属性完整保留，仅脱离容器槽位；通过部分唯一索引 `idx_mailbox_pending_equipment_uid` 保证同一 UID 最多被一封未领取邮件独占托管，并核对 `item_core` 字节一致。
     - **堆叠物**：将各真实片段的 82 字节 core 以 `item-records-v1:` 前缀 JSON 数组写入 `mailbox_attachments.detail_json`（并清理临时行），保留不同有效期/扩展字段，避免旧路径重建默认 core 导致字段丢失。
   - 会话提交前校验本事务接收的托管附件均仍有效；同事务内若已合法领取则撤销对应接收登记。
2. **领取释放 (`TakeMailAttachmentAsync`)**：
   - 联合校验收件人、可见性、未过期、未领取、非 `legacy` 及装备独占性；原子置 `claimed_flag = 1` 并向本事务发行 `ItemRecord` 列表。
   - 堆叠附件优先从 `item-records-v1:` 还原各片段（仅允许 `Snapshot.CanStackWith` 相同的堆合并，拆分经会话 `Split` 完成）；旧数据 `detail_json` 为空时兼容从 `item_core` 恢复；非空且非本版本前缀的堆叠格式明确拒绝。
   - 若后续 `Put/Split` 失败或未安置所有 `ItemRecord`，事务提交拒绝并整体回滚，附件恢复未领取状态。
3. **软删除与过期边界**：过期或软删除邮件不会自动物理销毁托管中的 `items` 行；物理清理/销毁策略独立设计。

---

## 6. 并发事务、出站帧序与客户端邮箱忙碌边界

### 6.1 事务与并发防重
- **外层事务强制加入**：`MailboxDomainService.RunAsync` 要求调用方已开启 `DomainTransaction`，绝不私自提交；协议命令层（`GameMailboxCommandHandler`）采用 `WriteSelfSettledResultAsync` 自结算模式，任何业务拒绝或异常均触发整单回滚。
- **SQLite 写入资格前置**：所有写操作先执行 `AcquireWriteAsync`（空条件 `UPDATE` 提升事务为写锁），再读取余额、背包与附件状态，避免 deferred 事务读后升级引发并发竞态。
- **幂等防重领**：金钱/代币券领取以条件更新（`claimed_flag = 0 → 1`）加受影响行数校验防重；物品领取由托管会话条件更新与事务提交校验保障，不依赖客户端 `seq` 作为资产幂等依据。

### 6.2 发信与领取的出站帧序差异 (`MailboxCompletedHandler`)
- **玩家发信 (`0x005E` / `0x013B`)**：必须严格按 **`CMD ACK → 权威资产投影 (NOTI-0x000E，含最终携带金币)`** 顺序下发。
  - 根因（2026-09-25 实机与静态确认）：A21 发信成功回调（`0x01A52BA0` → `0x01A44B60` → `0x01A42FE0`）会清理本地发送状态并改写本地显示；若先推资产投影再发 ACK，客户端本地估算会覆盖权威余额。即使纯文字发信（0 金币），服务端也在事务内读取最终携带金币并在 ACK 后推送绝对值纠正。
- **附件领取 (`0x005F`)**：保持 **`权威资产投影 (NOTI-0x000E / 宠物状态) → CMD ACK`** 顺序，确保客户端收到领取成功时背包与余额已就绪。

### 6.3 客户端「邮箱忙碌 / 请关闭其他窗口」边界
- **机制根因**（2026-10-15 兵书故障调查确认）：A21 客户端在邮箱单次领取（VA `0x01A4E720`）与批量领取（VA `0x01A4F8F0`）前会检查库存管理器（`inventory manager`）的 **pending 队列**；只要 pending 队列非空，客户端直接弹出 `A5C3` 提示（「请关闭其他窗口」/ 忙碌）并返回，**根本不会向服务端发送 `CMD 0x005F`**。
- **典型诱因与防线**：任何改变库存的客户端请求若缺失服务端 `CMD ACK`（例如当时特级牛头怪兵书 `CMD 0x001E` 未注册 handler），会导致客户端库存 pending 永久残留，使玩家在重登前无法领取任何邮件。
- **治理原则**：所有会写入客户端库存 pending 队列的道具/库存指令（如 `CMD 0x001E` 经验兵书）必须保证**事务提交后先回 `CMD ACK` 弹出 pending，再推送 `NOTI-0x000E` / `NOTI-0x0025` 绝对投影**；重复请求仅重建投影、不重复扣物或重放多余 ACK。单改邮箱领取 handler 无法解除其他协议遗留的 pending 阻塞。

---

## 7. 关联协议表

| 协议号 | 方向 / 形态 | 在邮箱域中的用途 | 协议资料 |
|---|---|---|---|
| `0x005E` | C2S / S2C CMD | `GameMailboxSend`：玩家单附件/纯文发信与应答（先 ACK 后投影） | [0x005E.md](../../../protocol/game/client-to-server/0x005E.md) |
| `0x013B` | C2S / S2C CMD | `GameMailboxSendMulti`：玩家多附件发信与应答（与 `0x005E` 共用成功/失败回调） | [0x013B.md](../../../protocol/game/client-to-server/0x013B.md) |
| `0x005F` | C2S / S2C CMD | `GameMailboxClaim`：按编码附件 ID 提取单个附件（先投影后 ACK） | [0x005F.md](../../../protocol/game/client-to-server/0x005F.md) |
| `0x0060` | C2S / S2C CMD | `GameMailboxOpen`：空体请求打开/刷新收件箱（响应后推送 `NOTI-0x0061`） | [0x0060.md](../../../protocol/game/client-to-server/0x0060.md) |
| `0x0086` | C2S / S2C CMD | `GameMailboxAction`：邮件正文状态操作（`action=0` 删除，`action=2` 已读） | [0x0086.md](../../../protocol/game/client-to-server/0x0086.md) |
| `0x0144` | C2S / S2C CMD | `GameMailboxQuery`：写信时按角色名查询收件人信息 | [0x0144.md](../../../protocol/game/client-to-server/0x0144.md) |
| `0x0314` | C2S CMD | `GameMailRecipientRoster`：写信界面「我的角色」快捷名单查询 | [0x0314.md](../../../protocol/game/client-to-server/0x0314.md) |
| `0x001E` / `CMD-0x001E` | C2S / S2C CMD | 经验兵书等属性道具使用入口；补齐其 ACK 是解除库存 pending 阻塞邮箱领取的关键边界 | [0x001E.md](../../../protocol/game/client-to-server/0x001E.md) · [CMD-0x001E.md](../../../protocol/game/server-to-client/CMD-0x001E.md) |
| `NOTI-0x000E` | S2C NOTI | 发信扣物/扣金与领取入账后的绝对库存与携带金币同步 | [NOTI-0x000E.md](../../../protocol/game/server-to-client/NOTI-0x000E.md) |
| `NOTI-0x0061` | S2C NOTI | 登录入场与 `0x0060` 打开时的收件箱列表与附件投影（最早 20 封，页内逆序） | [NOTI-0x0061.md](../../../protocol/game/server-to-client/NOTI-0x0061.md) |
| `NOTI-0x0062` | S2C NOTI | 客户端按正文 ID 移除本地邮件对象通知（到期主动推送尚未接入） | [NOTI-0x0062.md](../../../protocol/game/server-to-client/NOTI-0x0062.md) |
| `NOTI-0x0063` | S2C NOTI | `GameMailboxAlarm`：在线新邮件提醒通知（由 `MailCreated` → `MailDelivered` 驱动） | [NOTI-0x0063.md](../../../protocol/game/server-to-client/NOTI-0x0063.md) |
| `NOTI-0x02CE` | S2C NOTI | `GameMailRecipientRoster`：下发当前账号下「我的角色」名单 | [NOTI-0x02CE.md](../../../protocol/game/server-to-client/NOTI-0x02CE.md) |

- 关联协议流程：[flow-item-effects.md](../../../protocol/patterns/flow-item-effects.md)

---

## 8. 服务端代码入口

| 层级 | 核心文件 / 目录 | 职责 |
|---|---|---|
| **Data** | `Server/src/Dfo.Server.Data/Mail/Mail.cs` | `Mail`、`MailBuilder`、`MailSource`、`MailAsset`（含 `TokenCera`）、`MailFailure` 与回执/视图模型 |
| **Abstractions** | `Server/src/Dfo.Server.Abstractions/Mail/`<br>`Server/src/Dfo.Server.Abstractions/Content/MailItemContent.cs`<br>`Server/src/Dfo.Server.Abstractions/Inventory/IMailItemRuleService.cs`<br>`Server/src/Dfo.Server.Abstractions/Administration/IGmOfficialMail.cs` | 邮箱核心/发送/资产/仓储/托管会话契约、可寄送性规则接口、GM 官方邮件契约与 `MailCreated` / `MailDelivered` 事件 |
| **Application** | `Server/src/Dfo.Server.Application/Mail/`（`MailboxDomainService.cs`、`MailboxSendDomainService.cs`、`MailboxQueryDomainService.cs`、`MailboxAssetDomainService.cs`、`MailboxProjection.cs`、`MailItemTransfers.cs`、`ItemRewardMail.cs`、`MailCreatedNotificationSubscriber.cs`）<br>`Server/src/Dfo.Server.Application/Inventory/MailItemRuleService.cs`<br>`Server/src/Dfo.Server.Application/Inventory/ItemDeliveryDomainService.cs`<br>`Server/src/Dfo.Server.Application/Administration/GmOfficialMailDomainService.cs` / `OfficialMailDelivery.cs`<br>`Server/src/Dfo.Server.Application/PlayerPortal/PlayerPortalMailDomainService.cs` | 核心收发/领取/删除/撤销服务、道具转移与统一溢出投递、可寄送性规则、在线提醒订阅者、GM 与玩家自助发信 |
| **Infrastructure** | `Server/src/Dfo.Server.Infrastructure/Content/PvfMailItemDefinitionSource.cs` | 读取 PVF `[attach type]` 与 `[trade limit]` 定义供 `MailItemRuleService` 使用 |
| **Persistence** | `Server/src/Dfo.Server.Persistence/Mail/SqliteMailboxRepository.cs`<br>`Server/src/Dfo.Server.Persistence/Characters/CharacterMailboxTables.cs`<br>`Server/src/Dfo.Server.Persistence/Inventory/SqliteItemDomainStore.Mail.cs` | 邮箱三表读写与写锁前置、登录投影批读、道具托管 `AcceptMailAttachmentAsync` / `TakeMailAttachmentAsync` 实现 |
| **Protocol** | `Server/src/Dfo.Server.Protocol/Game/Mailbox/`<br>`Server/src/Dfo.Server.Protocol/Game/MailRecipientRoster/`<br>`Server/src/Dfo.Server.Protocol/Game/MailboxIds.cs` | `0x005E`/`0x013B`/`0x005F`/`0x0060`/`0x0086`/`0x0144`/`0x0314` 编解码与命令处理、`NOTI-0x0061`/`0x0063`/`0x02CE` 投影与 `0x40000000` 附件 ID 映射 |

---

## 9. 持久化与表归属

| 表名 / 索引 | 写入归属 | 用途 |
|---|---|---|
| `mailbox_messages` | 邮箱域（`SqliteMailboxRepository`） | 邮件正文元数据：发件人 ID/名称、收件人 ID、标题/正文、创建时间、`unlimited_flag`、`expire_at`、`delivery_key`（如 `quest-helper:<period>`） |
| `mailbox_recipients` | 邮箱域（`SqliteMailboxRepository`） | 收件人可见性与状态：`folder`、`read_flag`、`saved_flag`、`deleted_flag`，唯一键 `(message_id, character_id, folder)` |
| `mailbox_attachments` | 邮箱域（`SqliteMailboxRepository`）+ 物品托管会话（`SqliteItemDomainStore.Mail` 更新 `detail_json` / `claimed_flag`） | 附件明细：`asset_kind`（`equipment` / `stackable` / `gold` / `token_cera` / `legacy`）、`source_item_uid`、`item_template_id`、`item_count`、`gold_amount`、`claimed_flag`、`item_core`、`detail_json`（含 `item-records-v1:` 片段载荷） |
| `idx_mailbox_pending_equipment_uid` | 邮箱域唯一索引 | `mailbox_attachments(source_item_uid) WHERE asset_kind='equipment' AND claimed_flag=0 AND source_item_uid>0`，在数据库层保证单件装备至多被一封未领取邮件独占托管 |

---

## 10. 已知边界与待决事项

- **邮资与手续费尚未建模**：当前玩家发信仅扣除实附金币，不扣固定邮资或 5% 手续费；客户端写信页会显示预计手续费/邮资差额（如 100 金币显示 105 提示），该差异作为后续邮资设计项保留。
- **保存 (`action=3`)、退信与 COD（货到付款）**：`0x0086` 当前仅开放 `action=0`（删除）与 `action=2`（已读）；保存邮件、玩家退信及付费邮件（COD）均未实现。
- **到期物理清理与在线移除推送 (`NOTI-0x0062`)**：过期邮件当前靠查询与领取时的时钟判断屏蔽，不自动物理删除或销毁托管物品，也未主动向在线客户端推送 `NOTI-0x0062`。
- **姓名长度兼容差**：`NOTI-0x02CE` 写信「我的角色」名单读取器最多接受 29 字节姓名，而现有发信（`0x005E` / `0x013B`）与普通收件人查询（`0x0144`）上限为 19 字节，超长角色名的寄送兼容性仍需另行核实。
- **线协议未闭环字段与实机验收边界**：
  - `NOTI-0x0063` 的 `u16` 字段已实机确认可驱动双向在线提示与重复提示，但未做改值差分证明其语义是累计数、新增数还是未读数。
  - `0x005E` / `0x013B` 末尾 `u32`（当前严格要求 `0`）、`NOTI-0x0061` 若干未知尾字节与长度块保持零基线。
  - 时装/宠物复杂附件、非 ASCII 收件人姓名、GM 官方邮件全量前端/客户端矩阵（`MAIL-01`..`MAIL-16`）及过期/满包 GUI 表现仍以自动化或部分实机为证，尚未整体标为 `ClientVerified`。

---

## 11. 历史证据回链

- **仓库内文档（`Document/`）**：
  - 核心设计与 70/A21 核对：`eacd6d279731:Document/MailboxCore.md`、`eacd6d279731:Document/邮箱系统-70流程与A21核对.md`
  - 道具托管生命周期迁移：`eacd6d279731:Document/tasks/item-container-lifecycle/mail-implementation-report.md`
  - 协议接入、玩家标志与发送帧序：`eacd6d279731:Document/tasks/mailbox-protocol/implementation-status.md`、`eacd6d279731:Document/tasks/mailbox-protocol/verification/closeout-20260925.md`、`eacd6d279731:Document/outputs/mail-protocol-integration/player-mail-marker.md`、`eacd6d279731:Document/outputs/mail-protocol-integration/send-ack-local-state.md`
  - 写信「我的角色」名单：`eacd6d279731:Document/tasks/a21-issue-44-mail-recipient-roster/TaskContract.md`
  - 邮箱忙碌边界与兵书故障：`Document/调查报告-兵书邮箱忙碌与逐暗者礼盒-20261015.md`
  - 溢出投递与任务助手排期：`Document/Verification/H16-magic-box-no-room-20261001.md`、`eacd6d279731:Document/掉落重构与任务助手后续计划/mail.md`
  - GM 官方邮件：`Document/gm-official-mail.md`
- **工作区根资料（仓库外 `E:\Project\DNF\Document\`）**：
  - `E:/Project/DNF/Backups/docs-retired-202612/workspace-document-root/Document/gm-mail-workflow-deployment-20261005.md`
