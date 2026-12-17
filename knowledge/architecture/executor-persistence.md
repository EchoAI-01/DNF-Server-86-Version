---
id: arch.executor-persistence
title: 执行器数据库路径、读缓存与持久性规范
layer: architecture
domain: architecture
status: active
protocols: []
code_roots:
  - Server/src/Dfo.Server.Persistence/Database/SqliteLedger.cs
  - Server/src/Dfo.Server.Persistence/Database/SqliteOwnerCache.cs
  - Server/src/Dfo.Server.Persistence/Database/SqliteResidentRows.cs
  - Server/src/Dfo.Server.Persistence/Database/SqliteResidentConnections.cs
  - Server/src/Dfo.Server.Persistence/Database/SqliteStoredOwnerChanges.cs
  - Server/src/Dfo.Server.Persistence/Characters/CharacterResidentRow.cs
  - Server/src/Dfo.Server.Abstractions/Persistence/IStoredOwnerChanges.cs
  - Server/src/Dfo.Server.Application/Characters/TownParticipantViews.cs
evidence:
  - Document/tasks/perf-memory-first/README.md
  - Server/tests/Dfo.Server.Persistence.Tests/Database/SqliteLedgerTests.cs
  - Server/tests/Dfo.Server.Persistence.Tests/Database/SqliteOwnerCacheTests.cs
  - Server/tests/Dfo.Server.Persistence.Tests/Database/SqliteResidentRowsTests.cs
  - Server/tests/Dfo.Server.Persistence.Tests/Database/SqliteResidentConnectionsTests.cs
updated: 2026-12-17
---

# 执行器数据库路径、读缓存与持久性规范

本规范说明玩法执行器上的 SQLite 读写怎样批量提交、怎样避免重复读，以及宕机时哪些数据必须保住。SQL 仍是唯一事实源，业务层代码感知不到这些机制。执行器外的路径照旧每个用例一笔事务。

## 背景与目标

- 单执行器 1280 人混合负载下，基线的执行器时间里数据库占约 68%（读约 41%、每作业提交约 33%、写约 9%），GC 停顿约 19%，纯业务逻辑约 4.4%。每次操作约 78 条读语句、4 条写语句，读大多是同一属主的重复点查。
- 因此执行器路径只做两件事：写和提交移出每个作业（账本），重复读不再进 SQLite（属主读缓存与常驻行）。
- 已定边界：单库不分库；先解决数据库，再改线程模型；只在数据证明基础设施层不够时才加业务层机制。运行时开关（如 Server GC）不算优化。

## 启用方式

- 宿主配置 `Database:ResidentConnections`（默认 `true`）同时打开常驻连接与账本：`SqliteResidentConnections` 为数据库文件建 `SqliteLedger`，读缓存挂在账本上。
- 配置关闭时（多数自动测试的默认）每个用例新开连接、各自提交，没有账本和读缓存；行为语义相同，只是慢。

## 账本批事务（`SqliteLedger`）

- **连接**：每个数据库文件一条执行器专用连接，`synchronous=NORMAL`、`wal_autocheckpoint=0`、`temp_store=MEMORY`、页缓存 256 MiB。`temp_store=MEMORY` 让保存点子日志不落临时文件；大页缓存避免批事务中途溢写。
- **用例即保存点**：执行器上的 SQLite 参与者不自开事务。批事务以 `IMMEDIATE` 开启，写用例建保存点，提交即 `RELEASE`，回滚即 `ROLLBACK TO` 加 `RELEASE`。只读用例用 `PRAGMA query_only` 拦住写。执行器上的非事务读也走账本连接，能看到批内已提交的用例。
- **持有**：作业首次用到账本时持有它，作业结束钩子里归还。执行器同步等待账本，因为异步等待会让作业换到别的线程继续。账本的提交计时器、检查点线程与作业轮流使用同一条连接。
- **批提交**：作业结束时队列为空，或批次已满 `BatchAge`（20 ms），就提交；空闲时由计时器提交。执行器外的读只看到已提交的批次；领域事件派发器每轮读取前先等当前批次提交。
- **检查点**：检查点线程每秒先对 WAL 文件句柄 fsync，再做一次被动检查点。日志超过 16384 帧且未回填不足 2048 帧时，短暂占用账本做 `RESTART`，让 WAL 回到文件头复用。
- **外来写**：批事务从开启起持有写锁，其他连接只能在两个批次之间提交。每个批次开启时读一次 `PRAGMA data_version`，变了就让读缓存全部作废。
- **失败**：批提交、WAL 同步或批内回滚失败，意味着已应答的用例可能没有落库，直接 `Environment.FailFast` 交给运维重启。作业结束时仍未结算的用例按回滚处理，并让作业失败。

## 持久性分级与落盘屏障

- **默认档**：批量提交，WAL 每秒 fsync。进程崩溃不丢已提交批次；系统崩溃或断电最多丢约 1 秒加一个未提交批次。低价值数据（怪物经验、任务进度、每日计数）在这一档，丢失窗口远小于可接受的约 1 分钟。
- **屏障档**：用例在事务内调用 `IDomainTransaction.RequireDurable()` 后，最外层用例结算时立即提交整批并 fsync WAL，然后才进入发件箱与交付。批次是用例的前缀，屏障用例落盘时它之前的用例也已落盘，崩溃恢复不需要额外日志。
- **应接屏障的规则**（由领域规则在事务内声明，不按 CMD 维护名单）：物品跨属主转移和进出托管（交易、邮件、拍卖、个人商店、公会仓库）；装备强化、增幅、锻造的结果及成功或失败回退；点券与契约类资产变更。
- **当前缺口**：屏障机制已实现并有测试，但上述高价值规则**尚未调用** `RequireDurable()`。在接入前，这些已应答操作在系统崩溃或断电时可能丢失约 1 秒。接入是待办风险，不是可选优化。

## 属主版本读缓存（`SqliteOwnerCache`）

- **键与值**：键是 `(语句, SqliteOwner)`，`SqliteOwner` 是属主种类（角色、账号、活动）与编号，外加语句另绑的一个数值或文本。值是读取结果本身，后续读直接拿到同一对象。
- **接入条件**：调用方逐条语句选择接入，并保证三件事：
  1. 语句绑定的值只有键里这些；
  2. 语句从“持有该种属主的表”读到的行都属于该属主；联表读到其他属主行的语句（如按账号列出各角色装备）不得接入；
  3. 结果不可变；接入的行类型都是不可变记录，其中的 `byte[]`（时装插槽、宠物文本、技能附加值等）约定只读，调用方不得原地修改。
- **失效**：
  - 账本连接上为每张表建 `TEMP` 触发器，把行的属主列（`character_id`、`account_id`、`event_id`、`owner_scope`/`owner_id`）在变更前后的值报给缓存；`items` 没有属主列，按持有它的 `item_slots` 位置报属主。库结构自身的触发器和级联造成的变更同样会被捕获。
  - 语句首次接入时，在缓存自己的只读连接上预编译，用 `sqlite3_set_authorizer` 收集它读取的表。
  - 每次变更推进一个时钟，并记在 `(表, 属主种类, 编号)` 与 `(表)` 上。读到的表如果持有该属主种类，只看该属主的变更时刻，否则看整表的变更时刻；都早于读取时刻才算命中。
  - 用例回滚时，把保存点以来报过的变更再报一次，使期间读到的未提交结果作废。读取期间时钟走动的结果不保存。
  - 外来写或条目超过 20 万时整体清空，同时丢弃变更记录。
- **范围**：只在执行器持有账本时生效；执行器外的读照常走 SQLite。

## 常驻行、所有权戳与参与者视图

- **常驻行（`SqliteResidentRows`，如 `CharacterResidentRow`）**：同一行被多条语句分别读不同列时（如 `characters` 的属主、进度、站位、入场、奖励点、当前技能组），把整行常驻在一个对象里原地覆写。是否最新只看一个标志：缓存听到该行变更、回滚或可能被外来写改过时清除，只有一次没被变更打断的读才重新置位。新值永远来自重读该行，不取自变更通知，因为语句可能在触发器运行后失败、行保持原样。常驻对象不离开持久层，调用方拿到的是从它投影出的值。
- **所有权戳（`IStoredOwnerChanges.StampOf`）**：角色或其账号持有的任何行被写入（包括当前作业内）时戳就会前进。只在执行器上存在。给“由很多表拼成、被读的频率远高于其中任何一张表被改的频率”的构建者用：记住开始构建时的戳，戳前进了再重建。戳只覆盖角色与账号持有的行，构建者读到的其他内容要自己设上限。
- **城镇参与者视图（`TownParticipantViews`）**：他人眼中的角色按“戳未前进且存活不超过 1 秒”复用。本角色或账号的写入立即可见；不经本角色写入就会变化的内容（疲劳恢复、会员或称号到期、每日配额重置、他人改公会名）他人最多晚 1 秒看到。实时位置、副本状态与变装每次读取时重新叠加，不进缓存。

## 常驻连接（`SqliteResidentConnections`）

- 连接在用例之间保持打开，并保留已编译的语句：编译远比执行贵，经验更新连同等级触发器的编译时间约是执行的 60 倍。
- 常驻连接把自动检查点阈值从默认 1000 页调到 8192 页，让提交时顺带的检查点（要等数据文件落盘）少发生、中间被重写的页只拷一次。检查点刻意留在写入者身上：旁边另起的检查点在持续写入时永远做不完，WAL 会一直长。
- 只共享连接与已编译语句，不跨用例携带状态；结算失败的连接直接关闭，不放回。

## 反例与禁止事项

- 联表读到其他属主行、读映射里捕获了键外变量、调用方原地修改缓存结果，都会读到旧值。接入承诺靠代码审查保证。
- 检查点依赖读者让路，不能当落盘手段；落盘只靠对 WAL 文件句柄的显式 fsync。
- 只做被动检查点时，长批事务下 WAL 永不重置（实验中曾涨到 4.7 GB）。
- 每个作业的保存点子日志超过 64 KiB 会落临时文件，必须 `temp_store=MEMORY`。
- 热路径不得调用 `ConcurrentDictionary.Count`：它要拿全部分段锁，曾占执行器约 6.8%。
- 执行器上不得异步等锁：作业会换线程继续，按线程归属的执行器状态和剖析都会失效。
- 批事务持有写锁，执行器外的写只能在批次之间进行；不得让批次长时间不提交。
- 缓存只认账本连接上的变更，执行器外的写靠 `data_version` 整体作废兜底；外来写频繁时命中率会下降，需看计数。

## 未采用的方向

以下思路有测量或推演依据但本轮没有采用，留给将来换数据库或改线程模型时参考：

- **在线状态以内存为准、写后台化**：在线属主的热状态以内存分区为准，会话暂存、提交后记脏、批前写回，配合未迁移 SQL 的一致性兜底与外来写驱逐。它能让写与提交离开执行器，但机制多、迁移面大。读缓存与账本落地后，执行器上的数据库占比已不再是首要瓶颈，所以没做。
- **独立写线程**：只有热作业不再需要账本连接后才有意义；在此之前两条线程共用一条连接只会互相等待。
- **加长 `BatchAge`**：批提交写 WAL 页约占执行器 9%，是可试的低成本方向。

## 落点与验收方式

- **代码参考**：见本页 `code_roots`。
- **自动测试**：账本（批内可见、用例回滚只撤自己、屏障先落盘、只读用例不能写、作业结束时未结算用例回滚、释放时写出批次、派发器等待提交）；读缓存（跨作业命中、本属主写立即可见而他人写不影响、库结构触发器改写可见、删除可见、无属主表整表失效、回滚作废、物品按位置属主失效、外来写作废）；常驻行与常驻连接各自的测试。
- **性能验证**：按[性能测量规范](performance-measurement.md)跑 1280 档混合场景。

## 关联文档

- [宿主运行时、执行器、时钟与周期规范](runtime-and-clock.md)：执行器、显式工作单元、领域事件跟进与执行器外车道。
- [分层架构、领域建模与新功能接入规范](layering-and-feature-guide.md)：存储读取与表归属。
- [性能测量规范](performance-measurement.md)：压测口径、统计方法与上游对照。
