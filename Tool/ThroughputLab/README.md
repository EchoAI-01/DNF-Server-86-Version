# 86 服混合压测实验室

这是独立复现实验的工具。服务端和负载端从固定 Git 对象导出，候选只在新的隔离目录内应用。不会执行 checkout、更新分支或修改现有数据库。不要向这个目录放入生产数据。不要把补丁直接应用到主干。

- [实测报告](../../Document/tasks/throughput-lab/Report.md) 说明结果和适用条件。[候选设计](DesignDraft.md) 单列跨分区事务、会话归属与待决策事项。
- 服务端 `d9aac9c354ec7691389d87522bc4cb1f3fa940b6`，JP86-Benchmark `832251a53f60b7f48b26df6ae42d5c27f67f2c6d`。缺少对象或 PVF 哈希不符会失败，不自动改用其他分支。
- 预期归档 74,904,030 字节，SHA-256 为 `8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345`。归档和数据均由操作方自行保管。
- 已用 macOS、.NET SDK 10.0.302、Python 3.12.14、psutil 7.2.2 验证。使用启用断言的 Python 3.11 或以上版本。需要 git、dotnet、可正常还原的包源、空闲端口和建立符号链接的权限。采样计划依赖 macOS 的 `/usr/bin/sample`。

## 操作

下面从服务端仓库根目录启动。将两个变量改为本机对应路径。入口仅绑定回环地址。先停同机其他压测，测试进程会使用 7001–7008、10010–10017、18785–18792 中的部分端口。每轮必须独占端口。请预留足够的磁盘空间，完整计划包含多组独立发布目录、客户端记录和 SQLite 文件。

```sh
bench="/Users/gloria/project/JP86-Benchmark"
pvf="$bench/testoutput/dec14/Script.pvf"
python="$bench/testoutput/setup/venv/bin/python3"
export PATH="$HOME/.dotnet:$PATH"
lab="$PWD/Tool/ThroughputLab"
(cd "$lab" && "$python" -B -m unittest -q test_harness)
"$python" -B "$lab/replay.py" --benchmark "$bench" --pvf "$pvf" --plan "$lab/plans/smoke.json"
```

新目录位于 `JP86-Benchmark/testoutput`，可用 `--parent` 指定其他已有目录。首行 `Private results in …` 指向本次根目录。下方把 `run` 替换为该路径。第二次导出要用新的输出目录，避免覆盖记录。

```sh
run="/absolute/path/to/throughput-xxxxxxxx"
"$python" -B "$lab/report.py" "$run/lab" --out "$run/evidence"
"$python" -B "$lab/chart.py" "$run/evidence/runs.csv" "$run/evidence/compare.html"
```

完整复测用 `plans/formal.json` 替换 `plans/smoke.json`。同一计划按书写顺序串行运行，复用初始数据，每轮更换整个进程和测试库。不要用几次单独启动生成的初始库混成同一组。不同启动的账号注册时间和随机材料会变，报告以文件摘要阻止混用。

|入口|用途|
|---|---|
|`--plan plans/smoke.json`|跑通原始构建、单宿主、共库、分库和含任务数据的小场景。各行输入不同，供检查链路|
|`--plan plans/formal.json`|正式同负载交错对照，按 series 和 arm 分组|
|`--plan plans/limit.json`|4480 人调度补测，单独重建，使用新的种子，不与正式同人数的轮次合算|
|`--plan plans/quests.json`|专门检查任务 1880，覆盖账号共享材料、角色持有、独立分区归属和真实拾取|
|`--plan plans/native.json`|单独复核 2560 人时原生统计及精简读取的差异|
|`--plan plans/locks.json`|仅对本次新启动、父进程和目录均有核对的本机服务端子进程采样。25 秒、8 毫秒间隔。性能结果须与常规轮分开|
|`--test Raw`、`--test Field` 等|独立构建后运行 Category=Unit，增加对应专项用例。结果在 tests 下的 TRX，测试失败返回非零|
|`--restart`|隔离环境内确认四笔摊位购买，暂缓 quest.inventory，强制结束本次新建的服务端后冷启动两次，对账成交、托管、邮件和旧投递|

运行调度补测后，同样用 report.py 将补测结果导出到单独目录。把补测表作为下方的补充输入可在同一张图中切换查看。补测与正式组使用不同名称，规模对比只取正式输入。Balance 的战斗、移动、选角权重为 130、100、90，普通动作权重 100，等待分数的调整上限为 55 毫秒。

```sh
"$python" -B "$lab/chart.py" "$run/evidence/runs.csv" "$run/evidence/combined.html" --supplement "$limit/evidence/runs.csv"
```

分别对 Raw 和候选执行 `--test`，再执行一次 `--restart`。以三次输出的根目录作为以下参数。同一次测试中的原有失败会照常使测试命令返回非零。结果核对会检查基线用例是否减少，并按用例名和完整报错摘要区分回归。它不会把原有失败算成通过。

```sh
"$python" -B "$lab/checks_report.py" --raw "$raw" --suite "Field=$field" --restart "$restart" --out "$run/checks.json"
```

## 负载构成

每 20 人由同一频道接待。下表是 tempo=100 的计划。组队动作由队长发起，计通关人次时计入两人。摊主安排来访者实际浏览和购买。测量时间由客户端统一计时。各角色按计划时刻启动一轮动作，后续一轮会等待自己前一轮结束。

|人数|行为|正常间隔|
|---|---|---|
|4 + 2|单人分别通关地下城 144、145|15、18 秒|
|2|组队通关 144|21 秒|
|2|刷塔，后续轮次先换角色|22 秒|
|2|任务 101、1016，后续轮次先换角色|22 秒|
|4|城镇走动，旁观者检查收到的位置|300 到 800 毫秒，每 12 次另加一段停留|
|2 + 2|摆摊、每摊四次来访，其中两次购买、撤摊|36 秒|

普通图、组队、塔、任务、摆摊在最后 8 秒不再开新一轮。塔和任务最多六轮。走动在最后 150 毫秒停止提出新需求。将速度调到两倍时，计划间距、初始错峰和击杀间距减半，交互脚本内部的某些等待仍有固定时长。[目标生成器](harness/targets/Program.cs) 独立重建计划，逐个比对真实事件的角色、轮次和计划开始时刻。

## 变量和构建

[replay.py](replay.py) 的 STACKS 是可搜索的补丁顺序。每一项对应 [overlays](overlays/) 中同名补丁。实验构建名只用于关联数据。补丁间有依赖，不能随意调换。主机复测构建以 manifest 中实际应用的补丁摘要为准。

|构建|内容|
|---|---|
|Raw、Stock|Raw 不改服务端源码。Stock 只增加 SQLite 启动探针和开关。两者都不用实验预编译命令池|
|Link、Staff、Common|按需投递、查询与反查索引、语句复用、事务入口统一、调度窗口和出站共享。Staff 再加只读租用，Common 可共享命令池|
|Locker、Cabin|将已归属的普通副本拾取缩小到本房依赖，分别用于单实例和独立文件对照。未推广到其他动作|
|Home、Island|同进程内多个服务宿主。Home 使用共同数据库和进程内写许可，并按账号过滤。Island 每个宿主只保存分给本组的测试账号|
|Panel、PanelGroup|给单实例和独立分区加入每日挑战通知精简视图|
|Owner、Budget|在 Panel、PanelGroup 上分别加入原生统计开关|
|Grove、Nook|在 Budget 上分别减少任务规则扫描分配、减少构建完整房间视图|
|Pulse、Field、Harbor|两项减少分配的改动同时启用。依次为单宿主、独立文件分区、共同文件分区|

- 压测端以 [Client.patch](overlays/Client.patch) 增加逐人记账和 Boss 最后击杀。[Tempo.patch](overlays/Tempo.patch) 增加节奏、收包缓冲和收发流量计数。初始数据从 80 人的注册建角过程生成，按组扩展。标签 `rich` 和 `goods` 额外创建有正向命中的任务。
- `n` 为在线人数，`channels` 为服务端游戏端口数，`hosts` 为同进程内宿主数。固定每 20 名账号同组，按组对频道数取余，再按频道对宿主数取余。队伍和买卖双方都固定在同一个宿主。账号不得跨组迁移。
- `gc=0` 保留运行时设置，正数指定 Server GC 堆数。B、C 沿用实验分支的玩法调度布局。所有正式对照都显式指定分区、固定工作队列、房间写和击杀批次，Raw 指未改源码的实验基线。
- `tempo=100` 为原始动作间隔，200 表示间隔减半。击杀间隔由 `pace` 独立指定。缓冲区大小只影响压测客户端。所有可比组必须保持客户端、频道、PVF、初始数据、节奏、时长和目标量一致。
- `LAB_MEMSTATUS` 只在带有 NativeOne 或 NativePacked 的专用进程使用。0 关闭 SQLite 内存统计，1 开启。会检查返回码和打开内存库后的实际读数。关闭会影响内存使用、高水位、软硬堆上限和状态查询等接口。参见 [SQLite 配置](https://www.sqlite.org/c3ref/c_config_covering_index_scan.html#sqliteconfigmemstatus)。它不修改同步等级。
- `LAB_DUE` 给分发器查询启用独占连接租用。`LAB_READS` 的 1 扩展到独立 SELECT，2 再覆盖手写只读入口。`LAB_PANEL` 的 1 用精简通知，2 同时读取完整结果比对。`width` 限制已登记依赖的在途作业，`ratio` 用于前台与投递皆有积压时分配机会。两项都不保证网络入口有界。
- `LAB_SWEEP=1` 为故障验证使用每秒一次的摊位清理，不用于常规容量结果。`--restart` 的专用 Withheld 补丁只暂缓测试中指定的投递。

[正式计划](plans/formal.json) 中的 arm 是报告中的候选名。F1 和 Gc 共用 Raw，前者保留宿主 GC 设置，后者指定 4 堆。Stock 还关闭原生内存统计。Pulse 的 Unbounded 对照关闭路由窗口。Counters 与 Budget 使用同一个发布物，显式开启或关闭内存统计。Two 和 Four 使用 Field 二进制，仅调整为两个或四个独立分区。Combat 在高负载下单独提高战斗和展示的调度权重，降低选角权重，偏移上限 125 毫秒。排队顺序仍受已有依赖约束。

## 核验和结果解释

每组由注册和预热、固定测量窗口、排空、退出和离线对账组成。网络动作按客户端发起时间归窗，跨窗响应仍计延迟。吞吐只算窗内完成的动作。计时门槛包含等于边界的样本。每个角色按计划发起整轮活动，遇到等待会推迟自己后续操作。服务端停服前处理完全部工作不等于窗内满足了全部需求。

- `runs.csv` 逐轮结果及输入、构建和证据摘要。`medians.csv` 为每轮统计量的中位数，另有最小、最大。不能把它当作合并所有请求后重算的分位数。
- `quests.csv` 在主动任务组导出。每行记录击杀目标、持久化结果、错误目标以及三种材料任务的达标和剩余情况。
- `actions.csv` 按实际网络动作列出发起、完成、跨越窗口、100 和 250 毫秒内完成数和 P50、P95、P99。critical 为 1 的行求和与关键操作表对账。移动应优先看旁观者指标。
- `periods.csv` 每五秒的关键操作量、战斗延迟和选角数量。`channels.csv` 按实际端口回算操作数和通关。`subscribers.csv` 给出各订阅组的数量、处理年龄、积压峰值、窗末待处理和停压尾部。处理时间戳不包含最后的事务提交等待。
- 原始目录在 `lab/N…` 或 `lab/worldbench/N…`。其中 `case.json`、`series.json`、`demand.json`、`peer-delay.json`、`debt.json`、`party-audit.json`、`fact-audit.json`、`refund-audit.json` 等给出复核依据。给 report.py 指定 `--plan` 可按标签抽取子集，脚本会核对显式传入的设置。
- 所有正式输入都启用摆摊、Boss 最后击杀、队长与队员通知比对。击杀、通关和任务核对持久化事实，拾取核对实例和数量下界，摊位独立核对金币与物品。没有把随机奖励等所有来源恢复为一份严格的全量资产账。进度与资格通知的到达时间也不等同于客户端渲染完成。
- 失败轮留在原始目录并返回非零，不能以缺失值代替零。脚本只从隔离目录取样和出表。不要提交实验数据库、临时登录材料、PVF、原始消息或采样栈。对外分发仅使用核查过的汇总表。

JP86-Benchmark 衍生代码的授权见 [Benchmark-LICENSE](Benchmark-LICENSE)。
