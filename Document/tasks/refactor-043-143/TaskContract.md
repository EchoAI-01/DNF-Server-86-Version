# 任务契约 · #143 七个玩法规则的显式随机输入

**请求与目标** · 按 [Issue #143](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/143) 及父会话派工，让七个规则服务可以用相同内容、事实、时间和种子独立复现结果。2026-12-22 核对了开放原单及全部评论，评论为空。

**授权与范围** · 仅调整七个玩法的随机输入、真实调用方、契约及测试替身，完成隔离自动测试、只读独立验收和本地提交。保留各玩法抽取口径、顺序、短路、资产结算、重放和协议语义。保留 EquipmentQualitySeeds、时钟、安图恩聊天入口、配额编号以及其他重构任务的边界。工作区保留，禁止推送、建 PR、合并、发版、关闭 Issue 或操作实服、玩家库、客户端。

**起点** · T3 独立 Git worktree 内的 refactor/043-143，基线 d136af3fe16955f148891822b7865ddc41d1a20b 与 origin/main、GitHub main 一致。开始时工作树干净。仓库根、Server、仓内 Document 和 tasks 为本地目录，工作区顶层的共享符号链接不作为工作路径。主线最新商城修复 13f39cb 已包含在基线，改动属于 NPC 商店职业分页。

## 验收

| 编号 | 可观察条件 | 核验方法 | 结果与证据 |
|---|---|---|---|
| AC1 | 七个规则服务的 11 处隐式随机输入全部显式化，同输入可独立复现 | 对照基线、正式调用及测试替身，运行七类复现测试 | 7 条新增固定种子测试均通过。逐个核对正式调用与 ICeraShopRuleService 契约及 QuoteGate 替身。规则层扫描仅余范围外的 EquipmentQualitySeeds。 |
| AC2 | 概率边界、权重、洗牌、嵌套礼包和地图选择保留原抽取顺序与条件 | 固定种子断言、边界和拒绝场景、对照原流程 | 覆盖命中等值边界、佣兵和安图恩两级权重、抓娃娃机扣款后的连续取样、麻将牌堆洗牌、碎片商店两次洗牌和报价替换、CERA 嵌套 booster 的多子种子、莫罗布局及拒绝条件。 |
| AC3 | 资产、重放、协议与并行任务边界得到保留 | 执行回归和架构测试，检查变更范围 | Release 构建通过，0 警告、0 错误。Category=Unit 通过 3574 项，3 项因未提供 PVF 跳过，0 失败。带开发 PVF 的专项通过 418 项，0 跳过，3 项失败均在原始 d136af3 同档复现。 |
| AC4 | 交付可审查的契约、独立结论及本地提交 | 确认工作树、构建、测试汇总及提交 | 生产者自检和独立验收均通过。有效证据与本地提交一并保留在本分支。 |

## 自动验证

- 构建命令为 `dotnet build Server/86JP.Server.slnx -c Release -m:2 -nr:false`。测试沿用 Release 输出，以 `dotnet test Server/86JP.Server.slnx -c Release --no-build -m:1 --filter 'Category=Unit'` 运行全仓 Unit。
- 专项测试以 FullyQualifiedName 子串选取 MercenaryExpedition、Mahjong、CeraShop、PackageOpening、CraneMinigame、AntonRaidReward、EpicPieceShop、MoroLaboratory、ExplicitEffectExecution、PvfNpcShopDefinitionSource。同一份 ClientStore 开发 PVF 下，候选和独立基线快照均复现礼包扫描的旧条目 27 已可开启、CERA 102237 礼包组断言、采样 NPC 商店商品断言。
- 专项包含莫罗实验室 5 条线级用例，以及商城购买、资产结算和重放、抓娃娃机取奖、史诗碎片刷新、安图恩奖励和麻将活动流程。项目依赖检查通过 14 个生产项目、35 条直接引用。
- 工作区同级本地证据目录 `issue-143-local/` 保存 build.log、unit.log、focused.log、baseline-tests.log 和对应 TRX。A21 实机未执行。

## 独立验收

**通过**。验收者对照 d136af3 检查 refactor/043-143 的全部候选差异、真实调用、复现及重放顺序和变更边界。独立执行 8 项测试全部通过，其中 7 项为本次新增的种子用例。复核 Unit 和专项 TRX、莫罗实验室 5 条线级结果及同 PVF 基线的 3 条同断言失败。独立复跑记录为本地 issue-143-local/acceptance/results/seed-rules.trx。A21 实机未执行。
