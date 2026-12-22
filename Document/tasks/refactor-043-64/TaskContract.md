# 任务契约 — 统一限次交易物品取出后的属性应用

**请求与目标** — 按父会话派工完成 [#64](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/64) 的重构、测试、独立只读验收和本地提交。归档 [#683](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/683) 仅供对照。

**范围与授权** — 直接交易、邮件、拍卖和个人商店共用 Application 内的取出后属性操作。保留既有交易规则、拆堆与选堆、成交与返还、价格、容量、来源刷新和事务。公会仓库、通用发物、商城、协议、Schema、版本号、公共总表及其他 Issue 均在范围外。测试使用隔离构建、临时库与日志。交付止于本地提交，保留工作树，GitHub Issue 保持开放。

**起点** — T3 工作树 `G:/T3Worktree/DNF/refactor-043-64-ec0b62dd974d0a36/DNF-Server-86-Version`，分支 `refactor/043-64`，起始状态干净，HEAD 与派工基线 `origin/main` 均为 `d136af3fe16955f148891822b7865ddc41d1a20b`。独立工作树的 Git 元数据与主仓共享对象库，源码和仓内任务目录为普通目录。

## 验收

| 编号 | 可观察条件 | 检查方式 | 结果与证据 |
|---|---|---|---|
| AC1 | 四处调用同一个取出后操作。空属性保留原 record，有值时保留完整快照并仅替换 Attribute，使用当前 lifecycle 删除后重建的 record | 核对生产差异、身份与快照测试 | 自验通过。两项 `ItemTransferTests` 验证同一对象、零属性、完整快照和删除重建顺序。 |
| AC2 | 直接交易仅更新成交份额，剩余原堆保持属性，来源容器能反映最终数量，交付失败原子回滚 | 交易结算回归 | 自验通过。实际资产结算从三件取出一件，验证来源快照、收件快照和放置失败后的完整恢复。调用差异保留取出后 `FlushAsync`。 |
| AC3 | 邮件保留同账号和跨堆筛选语义，仅处理已取出的合格份额，来源变化可见，后续失败时资产回滚 | 邮件发送回归 | 自验通过。同账号及跨账号两例均跳过已耗尽堆，从两个有效堆寄出，验证来源变化、领取属性和插入邮件失败后回滚。 |
| AC4 | 拍卖部分成交仅更新交付份额，剩余托管和未售退回保留属性，结算失败恢复原状态 | 拍卖结算回归 | 自验通过。验证部分成交、托管数量、取消后领取的退回属性，以及成交记录写入失败后买方金币、托管与邮件回滚。持久化专项覆盖未售到期与原装备身份。 |
| AC5 | 摆摊部分成交仅更新买方收到的数量，剩余托管和退回保留属性，无空间时恢复托管及双方金币 | 摆摊购买、关闭与失败回归 | 自验通过。验证部分购买、满包拒绝后的双方余额与剩余托管快照，以及收摊后返还属性与托管结清。 |
| AC6 | 生产改动限于四条路径和共用操作，本地提交位于指定分支，隔离测试未使用实际服务、玩家库或客户端 | 检查差异、测试配置、Git 状态及提交 | 已核对差异、分支和隔离配置。按契约将通过验收的代码、测试及任务记录提交到本地分支。 |

## 自动验证

- 定向测试 11 项通过。Application 单测及相关回归 2,191 项通过，包含上述定向用例。Persistence 托管和结算回归 34 项通过。均为零失败、零跳过。
- `python -B Tool/ProjectReferences/check.py` 通过，覆盖 14 个生产项目及 35 条直接引用。`git -c core.whitespace=cr-at-eol diff --check` 通过，保留原文件的 CRLF 格式。
- 构建使用此工作树的 `bin/obj` 和单 MSBuild 节点。测试库位于单独的 `TEMP/TMP`，本次测试未启动网络监听器。Application 测试只读加载 ClientStore 固定版本 `content:0.3.6-dev.1` 的 PVF。拆堆用例使用测试声明支持限次的普通消耗品，真实胶囊的堆叠上限为 1。
- 结果位于工作树外层 `refactor-043-64-evidence/`，对应 `focused-v2.trx`、`application.trx`、`persistence.trx`。测试结果属于服务端自动验证，A21 实机未运行。

从仓库根目录运行以下过滤条件可复核。执行时将 `TEMP/TMP` 指向任务专用目录，将 `PVF_ARCHIVE_PATH` 指向上述固定版本。

```powershell
dotnet test Server/tests/Dfo.Server.Application.Tests -m:1 /nodeReuse:false -p:UseSharedCompilation=false --filter 'Category=Unit|FullyQualifiedName~CreatureSealEndToEndTests|FullyQualifiedName~MailboxCoreIntegrationTests|FullyQualifiedName~MailboxProtocolIntegrationTests|FullyQualifiedName~MailboxProtocolCommandFlowTests|FullyQualifiedName~PrivateStoreVisitTests|FullyQualifiedName~MailItemRuleServiceTests|FullyQualifiedName~AuctionRuleServiceTests'
dotnet test Server/tests/Dfo.Server.Persistence.Tests -m:1 /nodeReuse:false -p:UseSharedCompilation=false --filter 'FullyQualifiedName~AuctionCustodyAndStoreTests|FullyQualifiedName~PrivateStoreCustodyTests|FullyQualifiedName~MailCustodyTests'
```

## 独立验收

**通过。** 全新验收者以只读方式核对了基线 `d136af3`、候选暂存树 `2369de87470b547ed82d0f361f8928deaa356c7c`、实际断言和三份 TRX，复查了项目引用约束。AC1 至 AC5 的实现与测试证据通过，AC6 的候选范围及隔离通过。本次只读验收复核了留存测试结果。

摆摊部分成交用例以测试声明支持限次的普通消耗品替代原真实胶囊摆摊用例，验证服务端购买、满包回滚和退回语义。A21 和真实胶囊摆摊交互未在本次运行。
