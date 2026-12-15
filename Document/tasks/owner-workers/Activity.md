# Activity

<!-- Optional. Keep, replace or delete these notes as useful for the work. -->

## 起点与测试意图

原有固定队列测试只能说明不同分区能并行，无法排除同一分区被慢写许可占住，或放行时同场队友越过未完成击杀。以执行器调用方能观察到的开始、提交和结束顺序验证。用受控许可和真实配置选择模型，不用线程 ID 或内部队列长度代替结果。验证旧模式，隔离新开关。

## 实施

- 基线仓库 DNF-Server-86-Version，主分支 main，原工作区干净。沿用当前性能分支。任务使用运行时、分层及运维规范。
- 在基线运行 OwnerWorkers 新增 6 项，全部按预期失败。未识别模式未拒绝，两种路由均沿用旧配置，3 个同分区写许可冲突场景超时。首版通过 32 项 GameplayOwnershipTests。
- 追加写许可到达但分区仍忙的断言，B/C 两项均失败，另 34 项通过。修正后分区已被占用时先预约恢复并归还未使用的许可。另覆盖配置冲突、默认异步等待、交接、旧票据和强制停机。
- 证据目录为同级 JP86-Benchmark/testoutput/dec14/c22。publish.sh Precise 仅向临时副本注入前次计时探针，start.sh 对同一发布物依次运行 640 C、640 B、1280 B、1280 C。每次复制独立数据库，脚本等待退出后再检查数据库。

## 第一阶段复核

执行 Release 测试，设置 PVF_ARCHIVE_PATH 为基准目录下 Script.pvf。GameplayOwnershipTests 45 项通过后重复 5 次均通过，联合 MonsterDeathTransactionTests 与 DungeonClearConditionTests 为 61 项通过。Persistence.Tests 中筛选 BufferedPersistenceTests 与 SqliteDatabaseParticipant 为 24 项通过。LockRemovalSourceTests 要求精确记录每处信号量的用途及引用次数，已登记每分区一个执行权及其传递，既有扫描和限制保留。

`dotnet test Server/86JP.Server.slnx -c Release --filter Category=Unit -p:NuGetAudit=false -m:4 -nr:false` 通过 3421，失败 1，跳过 0。在 4f0c678 独立导出副本复跑 RequiredDependencyArchitectureTests.No_production_constructor_takes_an_optional_service，同样列出 EquipmentGrowthDomainService、DungeonClearDomainService、MonsterDeathDomainService 共五个原有可选依赖。此次未改动这些构造函数或该检查。

每档每模式一次，普通混合场景未开启摆摊。毫秒为单位，击杀按服务端入队统计，完成数仅计窗内入队且窗内完成，RSS 为测量期采样。原始数据与分析在本机 JP86-Benchmark/testoutput/dec14/c22，report.md 可读，python3 metrics.py 与 python3 summarize.py 可复核。A 复用同日相邻 model-validation 的 Precise 数据。

|人数|模式|网络 P95|击杀排队 P95|击杀执行 P95|窗内完成击杀|峰值 MiB|
|---:|---|---:|---:|---:|---:|---:|
|640|B|124.60|112.55|0.64|20852|1005.03|
|640|C|121.00|109.62|2.58|20860|903.17|
|1280|B|1347.70|910.19|0.72|20852|1025.41|
|1280|C|1359.24|937.68|6.37|20768|1001.98|

C 在 1280 人下击杀平均排队 422.50 ms，投递前依赖 421.99 ms，执行内申请写许可至恢复平均 0.812 ms。第 25–35 秒入队的击杀排队 P95 为 3662.95 ms，这些排队时长的 56.95% 与选角执行重叠。重叠不能直接换算为可消除的延迟。优先继续 F1。完整方案没有实测结论，保留默认关闭。
