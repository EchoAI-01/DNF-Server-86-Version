# 角色权益盘点与接入建议

2026-12-13 · task/consumable-rejected-use · 基线 460dd0c9a。范围为当前分支服务端的玩法权益、相邻的契约和道具状态、失效及展示路径。下方先记录本次落地结果。第 1 至 4 节保留改动前的盘点，第 5 至 6 节为当时的建议。

**结论**　已有统一读取机制。建议保留账号、角色会话、活动、副本各自的状态归属，为道具补一个角色效果写入口。结算方只关心本次能获得什么效果。到期由读取时判定，物理删除、客户端刷新各有自己的时机。

## 已落地的会话权益

[SessionBenefits](../../../Server/src/Dfo.Server.Application/Benefits/SessionBenefits.cs) 归本次选角持有。玩法调用方通过 `runtime.BenefitsOf(session)` 取得本次会话的权益。账号契约、持久化强化药、活动和副本仍由各自领域持有。冷却独立处理。

|入口|行为|
|---|---|
|`Grant(grant, transaction)`|定义携带互斥组（默认用 Key）及 Reject、Replace、Refresh、Extend 或 Stack 策略。刷新只改截止时间，续期从原截止时间起加，独立叠加分配实例键。扣物时必须传入同一事务|
|`Read()`|读取已提交状态。`Read(transaction)` 可读取同一写事务暂存的结果。过滤截止时间已到或次数耗尽的项，玩法执行器内顺便清理，执行器外与只读事务只过滤|
|`TryConsume<TEffect>(transaction)`|先消费截止时间最近的计次实例，一次减一，归零移除。不消耗无限次实例。失败回滚后次数不变|

时长在发放时换算成截止时间，也可以直接指定绝对截止时间。可叠加次数限制。选角结束后释放整个集合，旧事务晚提交不会影响新会话。无定时任务、唤醒回调和通用吊销接口。

[用药规则](../../../Server/src/Dfo.Server.Application/Inventory/ItemUseEffectRuleService.cs)统一生成 `GrantSessionBenefitEffect`，由[发放处理器](../../../Server/src/Dfo.Server.Application/Effects/ItemEffectHandlers.cs)加入当前事务。新增同类药剂只需提供定义及对应结算逻辑。

- 490003164 在 [SetWeakness](../../../Server/src/Dfo.Server.Application/Characters/WeaknessDomainService.cs) 写入待处理惩罚前判断免疫。持续 1800 秒，重复发放刷新。仅预防新虚弱，不治愈已有虚弱，重试时不重新判断。
- 490003405、490001881、490001882、490003159、490003277 复用通关经验药逻辑。读取 PVF 倍率与时长，同类替换。每日购买重置标签只在已识别的药剂路径放行。
- [会话单测](../../../Server/tests/Dfo.Server.Application.Tests/Characters/SessionBenefitTests.cs)覆盖叠加、次数、时间边界、迟到提交与虚弱重试。[真实内容集成测试](../../../Server/tests/Dfo.Server.Application.Tests/Inventory/RealConsumableIntegrationTests.cs)使用 Client-689 的 PVF 和临时数据库，六个物品均覆盖回滚后再次使用和成功扣除。相关回归 682 项通过。另跑全局状态清单检查 5 项通过、1 项失败，列出其他模块 30 个未登记类型，SessionBenefits 已登记。换频道、自然到期及退出选角清除尚未实机验证。

### Client-890 实机结果（2026-12-13，afbc25989）

角色 11232（角色 2，86 级）在 20:35:26 使用 490003164，玩家确认防虚弱符合预期。20:36:04 使用 490003405。两次普通使用日志均为成功、原槽剩余 0。以下仅统计通关结算，不含击杀和任务。

|时间|地下城|基础|评分|成长契约|药剂|黑钻|通关合计|
|---|---|---:|---:|---:|---:|---:|---:|
|20:37:00|194|168544|33708|337088|337088|10112|886540|
|20:38:34|193|177531|35506|355062|355062|10651|933812|

玩家观察到 80 多万。服务端两次 SpiritPotion 均为基础值的两倍，跨图仍与成长契约相加。角色经验已封顶，本次验证结算数值，不证明未满级角色的经验入账。其他四种秘药仅有自动化验证。

## 1. 已有机制能做什么

- [声明与快照](../../../Server/src/Dfo.Server.Abstractions/Benefits/GameplayBenefits.cs#L8)定义全局、账号、角色作用域，也能用自定义键表达副本运行实例。同一来源、同一作用域是一批声明，批内 key 唯一。每项可有多个强类型效果、顺序和可空起止时间。生效区间为 `[StartsAt, EndsAt)`，缺省端点无限制。
- [查询与注册表](../../../Server/src/Dfo.Server.Application/Benefits/GameplayBenefitRegistry.cs#L46)由 [ApplicationModule](../../../Server/src/Dfo.Server.Application/ApplicationModule.cs#L145) 注册。`ReadAsync` 取当前 UTC 时间，`ReadAtAsync` 接受业务时间。先截取指定作用域的内存批次，再逐个调用注册到该上下文的 `IGameplayBenefitSource<TContext>.DescribeAsync`。来源返回未请求的作用域会抛错，同一来源和作用域重复也会抛错。角色不会自动继承账号或全局作用域。
- `Declarations` 包含失效项，`Active` 按查询时间筛选并稳定排序，`Effects<T>()` 提取生效效果。排序不决定能否叠加。快照不会自行过期，适合一次结算内复用。各来源依次读取，传入同一时间也无法还原已被覆盖的历史状态。
- [Registry.Replace](../../../Server/src/Dfo.Server.Application/Benefits/GameplayBenefitRegistry.cs#L7) 要求玩法写入上下文，按来源和作用域比较版本。更高版本会替换整批，旧版和同版忽略。用更高版本空批次可撤回，版本记录仍驻留。它是进程内单例，没有事务回滚、重启恢复、定时回收。当前生产代码未找到直接发布调用，已有测试覆盖。若每次用药只 Replace 一项，同批其他药会被覆盖。

## 2. 现在谁写入，谁持有

|来源|写入和事实来源|有效期及退出行为|
|---|---|---|
|普通账号契约|[账号服务](../../../Server/src/Dfo.Server.Application/Accounts/PremiumServiceDomainService.cs#L26) 的 AddDaysAsync、ExtendAsync、SetExpiryAsync，按预期旧值更新 [account_premiums](../../../Server/src/Dfo.Server.Persistence/Accounts/AccountTables.cs#L213)，键为账号与类型，结束时间用 Unix 秒|[期限规则](../../../Server/src/Dfo.Server.Application/PremiumContracts/Terms/ContractTermRuleService.cs#L16)判断结束时间大于当前时间。跨角色、跨登录。原始列表可能含过期行，不能只判断行存在|
|黑钻|[账号服务](../../../Server/src/Dfo.Server.Application/Accounts/PremiumServiceDomainService.cs#L47)读取 Premium 配置，排除库里的 56，开启时为展示合成查询时间加 365 天|实际由配置控制，展示期限不会自然倒计时到零。疲劳上限直接读配置加值，通关经验通过来源读取 PVF 加成，当前为 5%。[黑钻知识页](../../../knowledge/domains/contracts/black-diamond.md)|
|经验药（SpiritPotion）|[用药规则](../../../Server/src/Dfo.Server.Application/Inventory/ItemUseEffectRuleService.cs#L108)用正经验加成和持续时间构造效果，[处理器](../../../Server/src/Dfo.Server.Application/Effects/ItemEffectHandlers.cs#L59)在提交后写入[在线角色](../../../Server/src/Dfo.Server.Application/Characters/OnlineCharacterRuntimeDomainService.cs#L147)的单个 Potion 槽|从提交时起算，后一次覆盖倍率和截止时间。只加地下城通关经验。原始 SpiritPotionOf 可返回过期对象，来源携带 EndsAt，由快照过滤。选角会话结束清除|
|强化药|[处理器](../../../Server/src/Dfo.Server.Application/Effects/StartReinforcementPotionEffectHandler.cs)在扣物事务内 TryStartAsync，[限时效果表](../../../Server/src/Dfo.Server.Persistence/Inventory/SqliteTimedItemEffectTable.cs)以角色和物品为键，UTC ticks 存截止时间|同物品有效时拒绝，到期可条件覆盖，重登仍按自然时间计算。[强化来源](../../../Server/src/Dfo.Server.Application/Inventory/ReinforcementPotionBenefits.cs)按当前 PVF 解析有效行，配置变化可能影响已用药|
|幸运角色|[进图规则](../../../Server/src/Dfo.Server.Application/World/LuckyDungeonEntryBenefits.cs#L20)按活动期、职业和副本条件写入参与者 IsLuckyCharacter|副本内沿用进图结果。任务在[交任务时](../../../Server/src/Dfo.Server.Application/Quests/QuestExperienceBenefits.cs)另查当期资格，跨活动边界可能不同|
|燃烧疲劳|[玩家开关](../../../Server/src/Dfo.Server.Application/Characters/LuckyCharacterPlayerDomainService.cs#L42)校验城镇、频道、疲劳等，按选角会话及版本写入。进图再按模式、消耗与排除规则确定 BurnsFatigue|开关跟会话，参与资格跟本局，房间还记录实际燃烧者。一个权益同时产生双倍疲劳消耗和经验加成|
|其他动态来源|频道、公会、冒险团、HotTime、掉率活动、成长契约及任务助手按各自业务状态提供效果|来源按事件、活动期、成员和上下文计算，未发现统一复制成角色常驻行的流程|

## 3. 现在谁读取

当前生产调用覆盖八种查询上下文。表内列的是调用方明确传入的作用域，新增来源还要注册到对应的上下文。

|上下文与读取点|作用域|如何使用|
|---|---|---|
|DungeonExperienceBenefitContext · [地下城经验](../../../Server/src/Dfo.Server.Application/World/ExperienceBonusDomainService.cs#L13)|全局、账号、角色|查询前后校验在线身份。[经验来源](../../../Server/src/Dfo.Server.Application/World/ExperienceBenefitSources.cs)等提供加成，[结算规则](../../../Server/src/Dfo.Server.Application/World/ExperienceRuleService.cs#L51)按击杀或通关、基数、阶段、取整和上限结算|
|QuestExperienceBenefitContext · [任务经验](../../../Server/src/Dfo.Server.Application/Quests/QuestCompletionDomainService.cs#L95)|全局、角色|幸运角色对符合条件的普通、史诗、支线任务加 10%。若要支持账号经验权益须补账号作用域和来源|
|DungeonFatigueContext · [疲劳扣费](../../../Server/src/Dfo.Server.Application/World/DungeonFatigueCosts.cs#L36)|全局、账号、角色|读取消耗倍率和足额要求，记录实际扣费|
|SelectedSessionIdentity · [装备强化](../../../Server/src/Dfo.Server.Application/Inventory/EquipmentReinforcementDomainService.cs#L151)|全局、账号、角色|读取强化概率效果，作用于强化结算|
|DungeonCellCreationContext · [房间创建](../../../Server/src/Dfo.Server.Application/World/DungeonCellFactory.cs#L39)|全局、本局|建立房间时读取共享掉落权益|
|MonsterDropContext · [怪物掉落](../../../Server/src/Dfo.Server.Application/World/MonsterDropDomainService.cs#L60)|全局、本局|按掉落事件读取本局效果，如成长契约相关首领掉落|
|GlobalDropBenefitContext · [全局抽取倍率](../../../Server/src/Dfo.Server.Application/GameplayParameters/DropDrawMultiplierBenefits.cs)|全局|由参数规则合成活动等抽取倍率|
|AccountId · [任务敌人掉落](../../../Server/src/Dfo.Server.Application/World/QuestEnemyDropDomainService.cs)和[地面奖励](../../../Server/src/Dfo.Server.Application/World/QuestHelperGroundBonusDomainService.cs)|账号|检查 QuestHelperDropBenefit 是否存在|

[幸运和燃烧规则](../../../Server/src/Dfo.Server.Application/Characters/LuckyCharacterBenefitRuleService.cs#L14)展示了为什么叠加规则应留在结算处。幸运本人击杀加 10%、通关加 15%，符合条件的其他队员通关加 10%，另有共享稀有度 Unique 的掉落效果。燃烧要求双倍足额消耗，经验按基础加成后的小计再加 100%。击杀还区分入场一次扣费和当前房间已燃烧，通关按参与者标记判断。把所有百分比直接相加会改变结果。

仍有直接读取路径。比如[疲劳上限](../../../Server/src/Dfo.Server.Application/Characters/CharacterFatigueDomainService.cs#L25)调用 GetExtraFatigueAsync，[自动修理](../../../Server/src/Dfo.Server.Application/Inventory/EquipmentRepairDomainService.cs#L102)调用 HasBenefitAsync，[契约使用次数](../../../Server/src/Dfo.Server.Application/Accounts/PremiumServiceUsageDomainService.cs#L98)另行管理。免费恢复虚弱有次数成本，预防虚弱不应消耗这类次数。

## 4. 失效和清理现状

|状态|何时失效|何时移除|
|---|---|---|
|限时声明、契约、强化药|新查询时间达到截止时间即无效。持续读取旧快照不会刷新|普通过期行允许留存，后续可覆盖。未见上述表统一按到期时间删除的任务|
|在线药、燃烧开关|在线药还受到期时间限制。两者都绑定本次选角|[离开协调器](../../../Server/src/Dfo.Server.Application/Sessions/Lifecycle/SessionDepartureCoordinator.cs#L325)按精确会话 EndExact 清理，旧连接退出不能清掉新会话。过期药槽可能留到覆盖或退出|
|副本和活动|本局冻结的资格按本局使用，动态来源在下次查询重算|随本局状态释放或来源停止返回，不需要遍历角色逐个撤回|
|Registry 批次|到期过滤，或更高版本替换|空批仍保留版本，不能当作内存回收机制|

**冷却、效果和界面要分开看。** [冷却策略](../../../Server/src/Dfo.Server.Application/Characters/PlayingCharacter.cs#L168)和[冷却写入](../../../Server/src/Dfo.Server.Application/Inventory/ConsumableCooldownDomainService.cs)决定是否跨图持久化。符合持久化条件时，组 99、101 走共享键，其他通常按物品。冷却表按到期时间过滤和条件覆盖。0x00AC 展示冷却。经验药完全可能退出后效果已清、冷却仍在，不应据此恢复药效。

[进游戏装配](../../../Server/src/Dfo.Server.Application/Inventory/InventoryEntryAssembly.cs#L321)会把有效限时道具行按剩余秒数向上取整投影，已在旧效果行出现的物品会跳过。旧 character_item_effects 和 character_timed_item_effects 语义有别。把任意权益塞进限时道具表可能额外发给客户端。需主动通知的状态可参考[城镇变身](../../../Server/src/Dfo.Server.Protocol/Game/TownDisguise/TownDisguiseSlice.cs#L62)的到期清理与通知，具体包要另验。

## 5. 建议的写入、读取、失效约定

### 写入

1. 账号契约沿用账号服务，活动由活动系统发布，进图资格由副本保存。只给角色道具效果补一个语义入口。先用已有在线槽或限时表能表达的模式，出现跨来源续期、独立多层等需求后再扩存储。
2. 在[道具使用流程](../../../Server/src/Dfo.Server.Application/Inventory/ItemUseEffectDomainService.cs#L100)中把物品定义解析成效果计划，注明来源物品、效果键、互斥组、参数、适用事件、时长、生命周期和重复使用策略。物品号只在定义或解析处识别。重复使用明确选拒绝、替换、刷新至 now + duration 或从 max(now, oldEnd) 续期。冷却组不直接充当互斥组。
3. 建议接口 `TryGrant(session, plan, useId, tx)` 和 `Revoke(owner, effectKey, expectedVersion, tx)`。useId 指一次已识别的使用请求，重试不能重复续期或扣物。先校验身份与冲突，持久效果和扣物、冷却同事务写入，失败一起回滚。在线效果在事务内锁定本次选角和冲突结果，提交后只向原会话发布，回滚释放预留。禁止把旧会话效果转给下一次选角。
4. 时钟策略至少区分自然时间到期且跨登录、限时且退出清除、纯会话、本局、活动期。仅在线计时且离线暂停需要另存剩余时长和恢复点，等出现明确需求再做。若换频道会结束选角，要单独决定是否转移，不能把断开 TCP 直接等同于退出角色。

### 读取

让对应场景的来源把已提交状态映射为 `GameplayBenefitBatch`，经依赖注入注册。消费者传入可信的账号、角色、事件、需要的作用域和业务时间。一次结算只读一次，分别按效果类型取值。下列为拟新增的虚弱读取示意。

```csharp
var snapshot = await benefits.ReadAtAsync(context, occurredAt, ct,
    GameplayBenefitScope.Global,
    GameplayBenefitScope.For(accountId),
    GameplayBenefitScope.For(characterId));
var prevented = snapshot.Effects<PreventWeakness>().Any();
```

布尔免疫取任一满足，经验沿用已有分阶段计算，次数权益必须走原有原子扣次接口。若要显示角色拥有的全部权益，另做展示查询，保留来源、剩余时间和适用条件。某次通关的快照无法代表这个角色所有权益。

### 失效

- **结算立即失效**。统一使用服务端时间，等于结束时间就排除。若业务要冻结资格，在进图或事件发生时保存判定结果。仅保存过去时间再查当前状态无法保证一致。
- **按需主动移除**。会话结束按精确身份清槽，本局结束释放参与者。撤销、驱散、替换和定时通知校验实例版本或原截止时间，防止旧定时器删除续期后的效果。影响面板、上限或外观的效果到期后重算并通知，纯结算效果无需每秒轮询。
- **持久记录延后回收**。先保持现有过滤与条件覆盖。需要控制表大小时，仅对可丢弃的过期行分批条件删除，校验截止时间与版本。契约旧值参与续期并发校验，不能共用无条件清表逻辑。

## 6. 两个道具如何落地

**史派克的成长秘药 490003405**　[分类记录](evidence/rejected-tiers.csv)中的阻断标签为 `[reset daily purchase item]`。本轮 PVF 核对为 600 秒、经验加成参数 +2、组 99。该标签属于商店每日购买规则，不据此推断右键成本。建议先让这一类命中现有经验药规则，复用在线槽和通关来源，保留独立冷却策略。按现有加成口径 +2 表示额外 200%，不能直接写成最终两倍。再核同标签的 490001881、490001882、490003159、490003277。是否覆盖击杀、是否离线保留和界面显示仍待验证。

**防虚弱药剂 490003164**　PVF 有 1800 秒时长，未见明确免疫效果标签。建议专门定义，第一版仅预防新虚弱，限时且选角结束清除。是否立即治愈已有虚弱、免疫哪些离场原因和换频道是否保留均属待定规则。

- [离场](../../../Server/src/Dfo.Server.Application/World/DungeonRunStore.Departure.cs#L88)和[计时路径](../../../Server/src/Dfo.Server.Application/World/DungeonRunStore.Timer.cs#L118)会进入 [SetWeakness](../../../Server/src/Dfo.Server.Application/Characters/WeaknessDomainService.cs#L112)。目前先写 pending，再读等级尝试施加，失败会重试。Recover 会同时清除当前值与待处理惩罚。
- 建议在公共入口携带原因、账号、角色和发生时间，**在写 pending 前、在线状态清理前判定一次**。免疫时跳过本次惩罚，不清旧虚弱，不扣金币和免费次数。未免疫时保留本次裁定，重试不重新套用后来喝的药。离线触发须从离场上下文保留所需身份及判定，不能假设还能查到在线角色。查询失败须保留待裁定事件和当时必要状态，不能默认免费免疫或静默丢弃。
- 若后续确定喝药还应立即治愈，再在用药事务内调用 Recover，单独验证旧 pending 的处理。

**建议顺序**　先用成长秘药验证现有写入、读取和到期链路，再接防虚弱这个新消费者。黑钻、幸运和燃烧保留原有状态归属与结算时点，无需先迁表。

**验证边界**　本轮运行 Application.Tests 的 11 个相关测试类，141 通过、0 失败、0 跳过。覆盖注册表、经验、契约期限、疲劳、幸运、在线角色、虚弱与金币恢复、经验药和混沌卡。未验证新增方案。实现时应补扣物回滚、重复请求、到期前一刻和到期瞬间、续期后旧回调、退选重登、换频道、断线惩罚重试、跨活动期、黑钻与燃烧叠加，以及客户端冷却与效果展示分离的用例。
