---
id: arch.ops-and-release-pointers
title: 构建、测试、运维与工作区发布索引
layer: architecture
domain: architecture
status: active
protocols: []
code_roots:
  - Server/src/Dfo.Server.Host
  - Server/src/Dfo.Server.HttpApi
  - Server/src/Dfo.Server.GmWeb
  - Web/gm-admin
  - Tool/Release
  - Tool/DbMigrate
evidence:
  - eacd6d279731:Document/BuildAndTest.md
  - Document/server-ci-release.md
  - Document/GateApi.md
  - Document/gm-web-admin.md
  - Document/DatabaseSchemaMigration.md
updated: 2026-12-13
---

# 构建、测试、运维与工作区发布索引

汇总服务端构建与测试排障、CI/PR/发布流程、HTTP Gate 与 GM Web/玩家自助运维边界，以及工作区级 `ClientStore` 与客户端发布文档的索引指针。

## 一、构建、测试与失败归因（`BuildAndTest`）

- **SDK 与构建**：以仓库根 `global.json`（`10.0.100` + `rollForward: latestMajor`）与 `Server/Directory.Build.props`（`TreatWarningsAsErrors`）为准。
  ```powershell
  dotnet build Server/86JP.Server.slnx
  # PR 同口径单元测试 + 架构守护（无需 PVF）
  dotnet test Server/86JP.Server.slnx --filter 'Category=Unit'
  # 本地完整内容验证（需指定 Script.pvf）
  $env:PVF_ARCHIVE_PATH = 'E:\Project\DNF\ClientStore\mounts\dev\content\Script.pvf'
  dotnet test Server/86JP.Server.slnx -c Release
  ```
- **测试边界**：
  - 仅纯规则、编解码、内存替身与架构守护测试标记 `Category=Unit`；真实 SQLite、Socket、Host 与 PVF 测试在 Release 全量运行。
  - 修改玩法状态的测试必须经 `Server/tests/Support/TestGameplay.cs` 进入执行器；缺失 `PVF_ARCHIVE_PATH` 时 PVF 测试会显式跳过，须核对跳过数而非误当全绿。
  - Unit 覆盖率采集（Coverlet）需先跑无插桩 `Category=Unit`，再排除 IL 白名单守护用例顺序采集，避免共享被插桩程序集。
- **已知失败归因（须完整核对异常、栈根与隔离复跑）**：
  1. **SQLite 并行释放偶发**：`ObjectDisposedException('SQLitePCL.sqlite3')` 且栈根命中已知表项、隔离复跑即绿。
  2. **PVF 随机奖励缺失 `[minimum level]`**：`IllusionTowerPublicFlowTests` 偶发命中缺字段装备（`PvfEquipmentDefinitionSource.RequiredInt`），属已知生产健壮性缺口。
  3. **用错未打补丁的 PVF**：融合异界 7100（`DimensionDungeonTests` 报 `dimension.dgn` 布局错）或镜像 `Odesa.dgn` 需经对应 `Tool/Pvf*LayoutPatch` 补丁的服务端 PVF。
  4. **满载超时与 deferred 写竞争**：`Host.Tests` / `Networking.Tests` 满载 `TaskCanceledException` 须单独复跑确认；外部工具或并发测试先读后写同库会遇 30 秒 SQLite BUSY 失败（无通用重试）。

## 二、CI、PR 审核与服务端发布（`server-ci-release`）

- **版本号铁律**：唯一声明为 `Server/Directory.Build.props` 的 `VersionPrefix`（`MAJOR.MINOR.PATCH`）。**任何开发分支与 PR 禁止修改 `VersionPrefix`**，仅在用户授权后于 `main` 修改。
- **PR 合并流程**：
  1. 同步主干：`git fetch origin` → `git rebase origin/main`（不 merge 主干进分支）→ 重跑构建与测试；
  2. 提交 PR 并完成 `chatgpt-codex-connector[bot]` 审核闭环（修复或说明理由后留言纯文本 `@codex review` 复审，不选 `Codex [agent]`）；
  3. 确认当前提交的 Linux `Category=Unit` CI（含 GM 前端单测）与 Codex 审核均通过 → merge commit 合并 → 删除远端/本地任务分支与 worktree。
- **Release 打包与升级**：
  - 从 `main` 推送带注释 tag（`vMAJOR.MINOR.PATCH` 或 `-rc.1`）触发双平台（Ubuntu 24.04 / Windows Server 2022）完整测试、自包含打包、GM 启动冒烟与 GitHub Release。
  - 本地候选打包：`$env:RELEASE_RID='win-x64'; python Tool/Release/release.py package`（自动重新 `npm ci` + build `Web/gm-admin`、校验 `LauncherAuth:GateToken` 未泄露、自带 `tools/DbMigrate` 并做旧库迁移冒烟）。
  - 线上升级顺序：**停服 → 运行 `tools/DbMigrate/DbMigrate <db路径>`（自动备份）→ 启动新版本**。

发布包随附的 9 份手册见 [Document 交付清单](../../Document/README.md)，调整文件名或路径时同步 [打包入口](../../Tool/Release/release.py)。

## 三、HTTP 运维接口：Gate API 与 GM Web / 玩家自助后台

[Gate 接口手册](../../Document/GateApi.md)列出请求、响应和错误码。注册要求 HTTP 就绪，登录还要求游戏服务就绪，状态查询另需 PVF 摘要。未就绪返回 503。方法错误优先返回 405 和 `Allow`，即使在 GM 端口或未配置令牌时也一样。方法正确但误投 GM 端口返回 404，两种情况均不认证、不计数。

三类监听面物理隔离，路由互不跨端口，默认开关均为 `false`：

| 监听面 | 开关与配置 | 路径与认证 | 核心运维要点 |
|---|---|---|---|
| **LauncherAuth（Gate）** | `LauncherAuth:Enabled` / `ListenUrl` | `/api/gate/v1/{status,register,login}`；`Authorization: Bearer <GateToken>` | `GateToken` 须 ≥32 可打印非空白 ASCII（仅放部署配置/环境变量，禁止入库或打包）；方法正确但未配置时返回 404；按 TCP 对端 IP 限流（默认 10 次/900 秒返回 429）；公网必须配 HTTPS 或反代 TLS |
| **GmWeb（管理 + 玩家后台）** | `GmWeb:Enabled` / `ListenUrl`（默认本机 18081） | `/api/gm/v1/*`（`Dfo.Gm.Session`）、`/api/player/v1/*`（`Dfo.Player.Session`）、`/gm/*` | 首次启动通过环境变量 `GmWeb__Bootstrap__LoginName`/`Password` 初始化管理员（12–256 字符）；所有写操作校验 `X-GM-CSRF` 与同源；反代部署必须配置 `GmWeb:TrustedProxies` 单 IP 列表，避免玩家登录限流互相锁死；玩家每账号执行器在途上限 2 个请求 |
| **Game / Channel（TCP）** | `Networking:Enabled` | Channel 7001 + Game 端口（脚本目录默认 10000+ID）+ 可选 UDP 12311/12312 | `PVF_ARCHIVE_PATH` 指定 `Script.pvf`，`Database__Path` 指定 SQLite 路径 |

- **托管活动前端清单同步**：新增服务端托管活动声明后，须运行 `UPDATE_MANAGED_EVENT_TYPES=1 dotnet test Server/tests/Dfo.Server.Host.Tests -c Release --filter FullyQualifiedName~ManagedEventTypeManifestTests` 刷新 `Web/gm-admin/src/events/managed-event-types.json` 并一并提交。

## 四、工作区级客户端与发布管理指针（非本仓）

以下运维与发布资产位于工作区根 `E:\Project\DNF\`（不属于 `DNF-JP-86-Server` git 仓），变更客户端或组装发布包时按此索引查找：

| 工作区位置 | 定位与职责 | 关键约定 |
|---|---|---|
| `E:\Project\DNF\ClientStore\` | **本地客户端与发布包唯一事实源**（本地 git 仓） | 管理 8 类不可变组件（`content`/`patch`/`launcher-local`/`launcher-online`/`server`/`kit`/`runtime`/`debug`）与 `dev`/`release` 通道；使用 `python -m clientstore client new/sync/verify/clean/remove` 与 `channel set` 操作 |
| `E:\Project\DNF\Client-NN\` | 工具生成的本地测试客户端（`play` / `trace` / `--debug`） | **严禁手工修改游戏文件或手拷补丁/登录器**；`DNF.exe` 与 `Script.pvf` 使用只读硬链接（不可用符号链接），`az.dll` 必须在客户端目录 |
| `E:\Project\DNF\ClientEvidence\` | 调试证据目录（116 MiB 内存 dump、b1 exe、抓包日志） | 通过 `clientstore evidence add` 收录，不长期留在客户端目录 |
| `E:\Project\DNF\Document\client-release-spec-20261115\` | 客户端组件登记、通道切换、发布包组装与验收规范 | 含 `README.md` 与 `实施方案.md`；禁止将 `debug` 组件打入发布包 |
| `E:\Project\DNF\Document\client-version-store-20261114\` | ClientStore 版本仓设计与设计背景 | 配合 `ClientStore/README.md` 阅读 |
| `E:\Project\DNF\Document\多实例端口隔离方案.md` | 本机多 agent 并行运行实机测试服的端口规划 | 槽位 0（默认端口）仅供用户实机，agent 实例须避开默认端口及 Windows 动态端口段；注意脚本频道端口基址与 UDP 12311/12312 冲突点 |
| `E:\Project\DNF\Document\docker-linux-deployment-20260927.md` | Linux / Docker 部署参考记录 | Linux 部署须配合 `Tool/DbMigrate` 与原生运行库（glibc/ICU/OpenSSL） |

## 关联文档

- [服务端架构与工程规范总览](README.md)
- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)
- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)
