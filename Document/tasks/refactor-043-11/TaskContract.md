# 任务契约｜#11 统一 Host 业务时钟

**来源与目标**　为完整 Host 提供可由进程外测试控制的业务时钟，正常启动继续使用真实时钟。用户已确认按此方案独立执行任务契约。现行单与归档单均无评论。 [#11](https://github.com/Gloria-GK-406/DNF-Server-86-Version/issues/11) · [归档 #283](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/283) · [043版本冲刺内容](t3-thread://v2/aec52a2f-06d8-4fe8-940f-a2047f52be32/503a09f3-9bba-4873-b889-1dbac36e06b0)

**授权与范围**　在已分配工作树内编写契约、实现、隔离自动化验证、委派只读独立验收并本地提交。禁止操作玩家库、现有服务和 A21 实机，禁止部署、推送、PR、合并、改版本或关闭 Issue。保留游戏规则、日切时刻、现有生产调度和报文期望。#3 的完整玩法 E2E 另行推进。

**起点**　独立工作树 G:/T3Worktree/DNF/refactor-043-11-clock-bac74f912e351d33/DNF-Server-86-Version，分支 refactor/043-11-clock，起始干净，HEAD 与本地 origin/main 均为 a81a3d2f792f29192dd838e35a3fd517cb12e69e，已含 #141、#142、#143、#64。仓库及其 Document 为实体目录，外层 Document 和多个资源路径为共享链接。按照仓库规范、[归档 #193](https://github.com/Gloria-GK-406/DNF-JP-86-Server/issues/193) 和[归档 PR #266](https://github.com/Gloria-GK-406/DNF-JP-86-Server/pull/266) 保留按期号惰性结算及现有合并刷新。

| 条件 | 可观察结果 | 验证证据 |
| --- | --- | --- |
| AC1 | 默认完整 Host 使用系统时间，登录与建角 E2E 通过，且没有控制入口。测试 Host 显式启动，初始时间、错误配置、模式日志可核查。 | 默认真实模式登录 TCP 回归通过。正式实录回放 AUTH-001、ROLE-001 均通过，保留原报文期望和固定素材。回放适配现行 Gate，并迁移单次运行库到 schema 113。 |
| AC2 | 同用户本机命名管道按实例寻址；CLI 支持 now、set、advance、pause、resume，接受带偏移时间和 20s、10d，拒绝回拨、错误参数与冲突实例。标准输出/退出码可脚本消费。 | 进程外 CLI 覆盖多个 Host、实例冲突、残缺请求、启动就绪前断连恢复、ISO 绝对时间、20s、10d、非法操作、回拨和未开启的目标。 |
| AC3 | UTC、单调计时、CreateTimer、Task.Delay、PeriodicTimer 观察同一场景时间；取消、停止、Change、释放、重复推进、暂停、速率恢复和十天单次合并均有测试。 | ScenarioTimeProviderTests 覆盖 50ms 周期合并、取消、Change、异步释放、暂停和恢复。暂停的完整 Host 能在客户端保持管道打开时停止并释放实例名。 |
| AC4 | 测试完整 Host 的业务日按 05:59:50 至 06:00:10 跨越，覆盖边界前、上、后；由真实调度和执行器处理，在有界真实等待中观察事务与投影结果。多实例相互独立。 | 生产组合验证 05:59:59、06:00:00、06:00:10 和十天后的业务日。进程外跳十天后收到装备解锁 0x00FC，随后独立 SQLite 连接观察到期限已清除。跳时前签发的登录票据仍可用。 |
| AC5 | 业务和存储路径共享业务时钟，账期规则和 UTC 存储语义保持。Channel、网络、登录凭证、持久化基础设施、性能和日志的真实时间边界有清单。 | 迁移副本结算与效果补偿、邮箱过期 SQL、注册/建角与协议投影的墙钟。凭证、限流、Channel 通信日期、幽灵连接、遥测和提交仍用真实时间。生产遥测解析器及 GM 活动会话查询补了十天偏移回归。见 ClockGuide。 |
| AC6 | 提供 Document 下的启动、CLI、观察边界和数据库/场景重启指南。测试夹具、构建、临时库、日志、端口和管道均隔离。交付当前候选的独立结论及本地提交。 | 指南、构建、临时数据库、端口和回放产物已隔离。独立验收通过，随本契约一并提交到任务分支。 |

## 自动化证据

- Windows .NET 10 隔离回归合计 4,377 项通过，无失败或跳过。最后一次重验 Host 183 项、Application 2,083 项和 Telemetry 27 项，其余项目沿用有效回归。保留在 verified/ 与各 *-verified-integrated.trx。
- 仓内测试见 ScenarioTimeProviderTests、ScenarioClockHostTests、LauncherAuthenticationEndToEndTests 和 EquipmentLockTcpTests。装备锁重启夹具等独立 SQLite 连接可见后再复制。到期测试等待生产出站和持久态。
- 默认时钟使用归档固定素材。运行库从原始 fixture 复制，再用当前 DbMigrate 迁移。runner 只适配 Gate 路由、一次性配置凭证、就绪检测和运行库迁移。保留原报文期望、动态字段范围与持久态断言。局部证据在 artifacts/refactor-043-11/formal-integrated/，结果标志 formalE2E=true，两个场景均通过。 [归档回放提交](https://github.com/Gloria-GK-406/DNF-JP-86-Server/commit/db6f578d0d6d5978a9c91376ae7f607d5ed5aaca)
- 本地适配补丁 formal-gate-adapter.patch 和 formal-migration-adapter.patch 与 TRX 同在忽略的 artifacts/refactor-043-11/。

## 独立验收

首轮独立验收结论为需修正。候选树 cc03314a 中，Windows 客户端在监听开始接收前离开会使实例卡住。Windows 原样复现返回 unavailable，保留原实例并复位后，ClockControlTests 同例通过。第二轮确认管道问题已修复。候选树 da4036a5 仍有两条真实时间边界未接全，分别是生产遥测解析器的接收时刻与 GM 活动会话清单的有效期。隔离自动化分别复现接收时间快进和有效会话列表为空。已接入基础设施时钟，两项回归均通过。

第三轮独立只读验收通过，复核候选树 5015eadfd51e24ae0922b7dcc0aa1c27c063e968。确认 AC1–AC6，包括 Windows 启动窗口复位、可观察的到期结算、两例正式回放、生产遥测时间和 GM 活动会话有效期。独立验收未发现越权改动。Unix 路径只核对实现，本轮 A21 实机未运行。
