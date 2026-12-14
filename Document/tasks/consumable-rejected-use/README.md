# 消耗品被拒使用：全量统计与可做性分级

统计当前 PVF 中玩家可使用、但服务端规则会拒绝的消耗品，并按“现有信息能否直接实现”分级，
作为后续逐批实现的范围依据。动作族与客户端证据沿用
[#371 动作矩阵](../consumable-actions-371/README.md)，普通使用效果沿用
[#374 效果矩阵](../consumable-use-374/effect-matrix.md)，本文不重复这些事实。

2026-12-13 补充：下表和 CSV 保留首轮统计。四本回归之书随后已完成服务端实现及自动验证，见[复核记录](handoff.md#回归之书复核)。未重跑全量分类。

个人金库 14 个无参扩展券已接入，两张完成实机验证，见[个人金库复核](handoff.md#个人金库扩展券复核)。

## 基线

| 项目 | 值 |
|---|---|
| 主干 | `a850882ab`（#659 合入后）；本表为任务分支 `task/consumable-rejected-use` 实现 A、B 档后的结果 |
| PVF | 基线 `Script.pvf`，SHA 前缀 `DF748896`（见 [构建与测试](../../BuildAndTest.md)） |
| 判定方式 | `CurrentImplementation`：在宿主组合出的真实规则服务上逐物品调用，不启动网络 |

## 方法

1. `scripts/dump`：遍历 `stackable/stackable.lst` 的 43,041 个物品，导出各自的根段落（`items.jsonl`）。
2. `scripts/harness`：以 `AssemblyName=Dfo.Server.Host.Tests` 借用 InternalsVisibleTo，
   `ServerConfiguration.Load` + `Host.CreateDefaultBuilder().Compose(...)` 构建宿主但不启动网络，
   对每个物品调用使用规则、0x0204 动作、经验道具、礼包／罐子（`ILotteryRuleService.Roll`）、
   传送、强化／增幅、异界、装扮合成、配方、扩容等规则服务，写出 `server.jsonl`。
3. `scripts/classify.py`：把服务端结果归为 ok／reject／专用入口／不可使用等类别，输出 `classified.json`；
   脚本内的 0x0204 动作表、特判 ID 名单与已理解标签集合对应当前实现，新增入口后需同步修改。
4. `scripts/tiers.py`：对 reject 项分 A／B／C／D 档，输出 `拒绝项可做性分级.csv`。

重跑（`$OUT` 为任意临时目录）：

```sh
dotnet run -c Release --project scripts/dump -- <Script.pvf> $OUT/dump/items.jsonl
PVF_ARCHIVE_PATH=<Script.pvf> dotnet run -c Release --project scripts/harness -- $OUT/dump/items.jsonl $OUT/server.jsonl
python3 scripts/classify.py $OUT && python3 scripts/tiers.py $OUT
```

## 结果

| 类别 | 全部 | 有名称 |
|---|---:|---:|
| 服务端接受 | 16,791 | 10,582 |
| **服务端拒绝** | **1,883** | **1,192** |
| 专用协议入口（未逐项验证） | 2,682 | 2,498 |
| 获得时展开 | 2,560 | 1,604 |
| 不可使用 | 9,317 | 4,210 |
| `[etc]` 无效果声明（按 ID 由客户端决定） | 684 | 544 |
| 图纸 | 9,124 | 8,937 |

逐项结果见 `evidence/classified.csv`；拒绝项分级见 `evidence/rejected-tiers.csv`
（列：分级、依据、物品 ID、名称、类型、动作、拒绝原因、PVF 路径）。

## 分级

主干 `a850882ab` 上原有 2,499 项拒绝，分为 A 352、B 243、C 944、D 960。任务分支实现了 A 档全部、B 档中有证据可做的部分。
复核后归入 C 档的项、仍需实机确认的项和测试步骤，见 [交接](handoff.md)。当前剩余：

| 档 | 数量 | 含义 |
|---|---:|---|
| A | 0 | 协议与玩法已通，只缺规则或声明解析 |
| B | 92 | 领域已有，但缺该模板的动作号、回包或参数含义 |
| C | 1,021 | 请求路径、回包或效果未知，需要 A21 抓包或客户端静态分析 |
| D | 770 | 691 个无本地化名称、79 个旧版韩文残留，建议不做 |

### B 档剩余

| 数量 | 内容 |
|---:|---|
| 23 | 异界次数重置券，缺 0x0204 动作号与回包 |
| 17 | 活动开关 `[usable event]` 8 个，解封等级限制 `[unseal scroll level limit]` 9 个 |
| 16 | `[upgrade cargo]` 无参数扩容券；A21 动作 45 只在静态分析中指向金库升级 |
| 11 | 变装与投掷形状逐项核对 |
| 9 | `[upgrade inventory]`、`[upgrade account cargo]` 无参数扩容券 |
| 6 | 品级调整 `[kaleido]` 动作版入口 |
| 4 | 回归之书 `[class change] 1..4` |
| 2 | 改名卡 `[character name change]` 动作版入口 |
| 2 | 异界净化表外项 |
| 2 | 乔安船票（副本 4000），不能套用赫拉斯次数 |

### C 档

| 数量 | 内容 |
|---:|---|
| 244 | 动作号／请求／语义未取证，多为活动玩法（#371 矩阵 B3／R），含障碍物建造书 145 |
| 263 | 普通消耗品无效果声明（含只有限制标签的 62 个），效果按物品 ID 写在客户端 |
| 151 | 整类无协议证据：`[contract]`、`[set]`、`[quest receive]`、`[auto use special buff]`、`[avatar gift]` 等 |
| 93 | 召唤怪物／NPC |
| 93 | 其他额外效果标签 |
| 88 | 觉醒、绝望之塔、成就完成券 |
| 27 | 坐骑胶囊 |
| 62 | 宠物、装备期限变更、合成及其他候选动作 39，`[cooltime group]` 重复声明冲突 10，`[expUpByPercent]` 7，参数含义未知 5，`[pall]` 1 |

## 边界

- 统计只说明本仓当前规则是否接受，不说明客户端会发出何种请求；“专用协议入口”与
  `[etc]` 无声明两类未逐项验证，实际可用性仍可能需要客户端证据。
- A 档部分物品（任务完成券、金币罐）需先核对当前游戏能否获得；#371 曾发现部分券只出现在旧活动商店。
- 以基线 PVF 跑全量测试，主干 `a850882ab` 与任务分支各有约 70 个既有失败，名单一致，例如：
  - `GrowthEquipmentPlayTests.Registered_weapon_becomes_permanent_before_it_accepts_the_reinforcement_coupon`
  - `PvfStackableActionDefinitionSourceTests.Batch_coupon_has_action_and_level_ceiling_independent_of_item_id`（期望 84，实际 86）
  - `PvfQuestDefinitionSourceTests.Projects_every_neutral_eligibility_input_from_the_real_archive`

  这些用例的快照来自另一个 PVF 版本，与本任务无关。主干上另有两个 `ChannelControlMessagesIntegrationTests` 偶发失败，在分支上通过。
