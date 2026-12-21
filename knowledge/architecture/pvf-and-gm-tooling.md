---
id: arch.pvf-and-gm-tooling
title: PVF 内容索引、定时任务与 GM/玩家工具链
layer: architecture
domain: architecture
status: active
protocols:
  - 0x0027
code_roots:
  - Server/src/Dfo.Pvf/PvfListIndex.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfItemPathView.cs
  - Server/src/Dfo.Server.Infrastructure/Content/PvfEntryLifecycleContentSource.cs
  - Server/src/Dfo.Server.Application/Scheduling
  - Server/src/Dfo.Server.Application/World/MonsterDeathDomainService.cs
  - Server/src/Dfo.Server.Protocol/Game/MonsterDeath
  - Server/src/Dfo.Server.Application/Administration
  - Server/src/Dfo.Server.Application/PlayerPortal
  - Server/src/Dfo.Server.Persistence/PlayerPortal
  - Server/src/Dfo.Server.GmWeb
  - Tool/CrapMeter
  - Tool/GmIconPack
  - Web/gm-admin
evidence:
  - eacd6d279731:Document/pvf-content-indexes.md
  - eacd6d279731:Document/ScheduledTasks-20261014.md
  - eacd6d279731:Document/MonsterDeathTransaction.md
  - eacd6d279731:Document/CrapMeasurement.md
  - eacd6d279731:Document/gm-item-icons.md
  - Document/gm-cera-grants.md
  - E:/Project/DNF/Document/玩家自助后台设计方案-20261113.md
updated: 2026-12-18
---

# PVF 内容索引、定时任务与 GM/玩家工具链

本规范收敛跨领域的基础设施与工具链事实：PVF 只读列表索引与补给静态声明缓存、注册式定时任务调度器语义、怪物死亡单事务结算边界、GM 后台（点券发放与物品图标包）、已落地的玩家自助后台（#329），以及 CRAP 变更风险测量工具链。

## 一、PVF 只读索引与补给静态声明

- **归档级只读共享（`Dfo.Pvf.PvfArchive.ReadList` / `PvfListIndex`）**：
  - PVF 列表由归档实例按文件索引拥有；同一归档内的大小写路径别名与并发读取共享同一有序只读视图，不同归档实例完全隔离。
  - 返回的行、ID 查找与前缀路径查询均为纯只读视图，**不缓存任何角色、账号或请求态**。
- **重复 ID 策略与视图复用**：
  - `PvfListDuplicates` 明确区分“拒绝重复 / 取首项 / 取末项”；无重复 ID 的列表可在三种策略间共享同一视图。
  - `PvfItemPathView` 供排序与仓库元数据组合查询共享同一列表的相对/完整路径视图，不再另建合并字典；装备与消耗品 ID 冲突仍拒绝。需要排除歧义项或解释领域事实的内容源保留自有派生结构，只复用底层列表与路径字符串。
- **补给静态声明按需缓存（`PvfEntryLifecycleContentSource`）**：
  - 首次读取时解析补给静态声明，按需解析并缓存物品元数据与不可变 `DailyRefillRule`；每次读取仍按本次 `now` 动态筛选数量与有效期，**不会把过期时间固化为当前有效性**，未被选中的声明不提前触发元数据错误。
  - 缓存仅限静态内容读取，选角普通补给与独立在线补票（牛头怪乐园、南部溪谷、领主塔）的工作单元、提交、回滚、事件与出站顺序保持完全独立。

## 二、注册式定时任务调度器（`Application/Scheduling`）

- **职责与注册**：
  - `ApplicationModule` 注册共用调度器（`ScheduledTaskHostedService`），各模块通过 `AddScheduledTask` / `AddScheduledTaskFactory` 以稳定唯一 ID（重复 ID 启动拒绝）、时间计划和异步回调接入，并发上限由 `ScheduledTaskSchedulerOptions(MaximumConcurrency: 4)` 统一控制。
  - 仅承接固定时间表的系统任务（如在线角色每日到期清理），**不承担单局地下城内的到点推进**；调度器本身不读角色、不删物品、不开业务事务、不发 NOTI，回调必须通过 `context.Services` 解析当次尝试的 DI scope。
  - 每日计划显式携带固定 UTC 偏移（不读机器本地时区），正式业务时间必须来自 `IDailyResetRuleService`；间隔计划按时间轴锚点计算，不随上次回调耗时漂移。
- **到期、重试与停止语义**：
  - `Skip`（默认）：启动时等待严格未来一次，同任务仍在执行/重试时丢弃新触发；`RunOnce`：启动时补执行最近已到期一次，忙碌期间重叠触发合并为一次补执行。跨过多周期时二者均只执行最近到期一次。
  - 失败最多重试 `MaximumAttempts`（1..10）次，每次重建并释放 DI scope，重试等待不占全局并发名额；服务停止时取消等待与回调 token 并等待在途回调释放 scope。
  - **非持久化与幂等铁律**：调度器不持久化执行记录，重启或时钟回拨可能重复触发最近一次，所有业务回调必须幂等且不作为业务真源（参见 [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)）。

## 三、怪物死亡单事务结算（`CMD 0x0027`）

怪物死亡结算采用单顶层命令 + 单 SQLite 事务边界，消除事务外装配完整角色视图与组队部分提交问题：

```text
MonsterDeathSlice / GameMonsterDeathCommandHandler
  → ProcessMonsterDeathCommand
    → MonsterDeathDomainService
      → MonsterKillRewardsDomainService
```

- **单一事务锁定**：顶层命令打开一笔写事务，锁住全部参与账号与精确会话；所需 SP、经验、身份与任务查询复用该事务，不再装配完整角色/背包/登录视图。
- **组队原子性与令牌参与**：全部有效参与者的经验、任务与直达任务物品奖励一起提交；死亡令牌与队员奖励令牌作为事务参与者执行 Prepare/Commit/Rollback。数据库失败释放令牌，提交后才确认死亡与生成地面掉落；提交结果不确定时封锁本次结算的全部精确会话，禁止盲目重发。
- **外围边界保持**：协议处理器只投影已提交结果（升级时仅查可接任务事实）；镜像清房报告、宠物房间经验与通关投影在死亡提交后执行；幻影塔与破坏对象沿用各自业务命令。

## 四、GM 后台：点券发放与物品图标包

通过 `GmRouteMapping.Map` 注册普通 GM 操作时，端点模块必须指定 `GmFailurePolicy`。注册阶段拒绝默认值和未定义值。新增同类操作沿用模块的注册方法，异常分类与 `HttpRouteOperation` 排列顺序无关。

- 点券、邮件与玩家查询各自处理业务异常。初始化、每日补给和活动共用配置策略。退出和审计将未处理的异常继续向上抛出。
- GM 管理玩家门户使用 `PlayerPortal` 策略。设置版本冲突返回 409，其他 `PlayerPortalException` 返回 400。玩家自助端继续通过 `PlayerRouteReplyMapper` 独立返回错误码和写入结果。
- 新增路由模块时，在 `GmRouteFailureTests` 中验证实际注册的响应映射，并保留 `GmGameplayRouteTests` 对命令入口与豁免项的检查。

### 1. GM 点券发放（`/gm/wallet`，`/api/gm/v1/cera`）

- **权限与范围**：仅需独立 `GrantCera` 权限即可选账号、预览、发放与查询个人成功收据（不附加 `QueryPlayers` / `SendMail` / `ViewAudit`）；全局审计仍需 `ViewAudit`。支持离线与无角色账号，同账号多角色只增款一次。
- **校验与事务**：支持 `Cera` / `TokenCera` / `HappyTokenCera`，单批最多 100 账号（服务端去重排序），增量 `1..2147483647`，原因 `1..256` UTF-16 单元，请求上限 `32 KiB`。任一账号缺失、钱包异常或超上限整批回滚；余额变更、成功收据与审计同事务提交。
- **幂等与待确认恢复**：确认时冻结账号/币种/增量/原因与 `requestId`（UUID）；同编号同内容重试恢复原结果，改内容返回冲突；网络超时或结果未确认时保留原编号供“查询原编号结果”或“按原内容安全重试”，禁止凭查询 404 或“在线提醒未确认”更换编号重发。
- **接口**：`GET /accounts`、`POST /preview`、`POST /grant`、`GET /operations`、`GET /operations/{requestId}`；隔离浏览器验证夹具见 `Server/tests/Dfo.Server.Host.Tests/`（`GmCeraBrowserFixtureTests`）。

### 2. GM 物品图标包（`Tool/GmIconPack` + `GmIconPackStore`）

- **版权与部署红线**：图标从客户端 `ImagePacks2` NPK 解码为 `icons/{itemId}.png`（28×28 RGBA）+ `manifest.json`（含 `generatedAt`、`pvfSha256`、`count`）并打包为单个 zip（默认 `GmWeb:IconPack = Data/gm-icons.zip`），**只放部署目录，绝不提交源码仓或随开源发布包分发**（`.gitignore` 已忽略）。
- **构建与热换**：`Tool/GmIconPack` 读取 `equipment.lst` 与 `stackable.lst` 的 `[icon]`（默认排除时装与宠物装备，`--all` 全量包含），支持 IMG v2（ARGB1555/4444/8888/帧链接/zlib）与 v4；先写临时文件再删旧改名，服务端 `GmIconPackStore` 懒打开并缓存中央目录，文件大小或修改时间变化时自动重开，读取串行化。
- **接口**：`GET /api/gm/v1/items/icon-pack`（对比 `pvfSha256` 与 `/api/gm/v1/server-info`）与 `GET /api/gm/v1/items/{itemId}/icon`（`Cache-Control: private, max-age=86400`，缺包或单条目 `> 64 KiB` 返回 404）。包缺失时后台正常降级为首字方块。

## 五、玩家自助后台（#329，已落地）

玩家自助后台已在 `Dfo.Server.Application/PlayerPortal`、`Dfo.Server.Persistence/PlayerPortal`、`Dfo.Server.GmWeb`（`PlayerPortalEndpoints.cs`、`GmPlayerPortalEndpoints.cs`）与 `Web/gm-admin` 落地，与 GM 后台共用同一 Kestrel 端口与 SPA，但实施严格的边界隔离：

- **身份与路由隔离**：
  - 玩家前缀 `/api/player/v1/*` 与 GM 前缀 `/api/gm/v1/*` 分别由独立边界校验与 Cookie 隔离；`PlayerIdentity` 仅含账号身份、不含任何 GM 权限位，玩家 Cookie 访问 GM 接口一律 `401`，反之亦然。
  - 登录复用 `LauncherCredentialReader.VerifyLoginAsync`（在执行器外经 `PasswordComputationLimiter` 计算，不回写旧 MD5 迁移哈希）与独立限流器 `PlayerRequestLimiter`。
- **范围裁剪（核心安全约束）**：
  - 所有玩家写接口与 `/me` 一律从会话取 `AccountId`，请求体中出现未声明字段（包括 `accountId` 或装备强化/锻造等高级选项）直接拒绝；涉及角色时校验 `character.account_id == session.account_id && !deleted`。
- **管理员即时开关与限额**：
  - 持久化三表：`player_portal_settings`（单行 + 乐观 `revision`，默认 `Enabled = false`、`CeraEnabled = true`、`MailEnabled = true`，含 6 项每账号单次/每日限额 `0` 表示不限）、`player_portal_sessions`（仅存 `token_hash`）、`player_portal_operations`（按 `(account_id, request_id)` 幂等、记录游戏日 `period_day` 用于每日限额统计与操作历史）。
  - 管理员通过 `/api/gm/v1/player-portal`（要求 `GmPermission.All`）读写设置（`GET/POST /settings`，旧 `revision` 返回 `409`）、查看在线会话（`GET /sessions`）与踢下线（`POST /sessions/kick`、`/sessions/kick-all`）；关闭总开关时同事务清空全部玩家会话并立即生效。道具类别含独立的“商城道具 / 时装礼包”开关；物品检索按显示名称合并同名模板，单物品规则按名称成组展示并一次修改全部同名变体。
- **玩家端路由**：`GET /auth/status`、`GET /auth/csrf`、`POST /auth/login`、`GET /auth/session`、`POST /auth/logout`、`GET /me`、`POST /cera/grant`、`POST /mail/send`、`GET /operations`，以及只读物品目录/图标/说明代理（`GET /mail/items`、`GET /mail/items/{itemId}`、`GET /items/icon-pack`、`GET /items/{itemId}/icon`、`GET /items/{itemId}/tooltip`）。

## 六、CRAP 变更风险测量工具链（`Tool/CrapMeter`）

- **定位与公式**：独立于 `Server/86JP.Server.slnx` 的质量度量工具（`dotnet run --project Tool/CrapMeter/CrapMeter.csproj -c Release --`），对生产项目做函数级 Roslyn 复杂度 + OpenCover 序列点覆盖率计算：`CRAP(f) = C(f)^2 × (1 − Cov(f))^3 + C(f)`，产物写入被 `.gitignore` 忽略的 `.crap/YYYY-MM-DD_HH-mm-ss/`（含 `manifest.json`、前后文件 SHA-256 快照、`function-details.json`、各层级分布与可复跑 `rerun.ps1`）。
- **测量边界与诚实口径**：
  - 检测到正在运行的 `Dfo.Server.Host` 或源码/测试/PVF 快照在采集期间变化时立即拒绝计算；覆盖点映射冲突或跨快照差异直接报错留证。
  - **已知部分测量限制**：Host 集成测试启动子进程时其命中未进入覆盖报告，Host 源码方法标为 `Missing`（不计 CRAP），整体状态为 `MeasurementStatus=partial`，不能当作全域健康基线；源码审阅优先项（`Reporting/SourceFindings.cs`）绑定源码与测试 SHA-256，变更后强制重新审阅。
- **自身测试**：`dotnet test Tool/CrapMeter.Tests/CrapMeter.Tests.csproj --nologo`。

## 关联文档

- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)
- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)
- [运维、部署与客户端版本仓指针](ops-and-release-pointers.md)
- [怪物死亡协议 0x0027](../../protocol/game/client-to-server/0x0027.md)
