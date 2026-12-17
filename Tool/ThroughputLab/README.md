# 混合负载压测实验室

用真实协议客户端（外部仓 JP86-Benchmark，rewio 的 MIT 代码）对服务端做同机混合负载测量，并与上游 ServerS4A21 对照。测量口径、指标和判读规则见[性能测量规范](../../knowledge/architecture/performance-measurement.md)，本页只写怎么跑。

服务端与压测端都从固定 Git 对象导出到新的隔离目录，不检出、不改动任何工作区和已有数据库。不要放入生产数据；原始输出（数据库、日志、登录材料、采样栈）留在本机，不提交。

## 依赖

- macOS，.NET SDK 10.0.302，Python 3.11 以上（必须开断言，不能用 `-O`），`psutil`。采样计划依赖 `/usr/bin/sample`。
- JP86-Benchmark 仓中存在 `832251a`（`replay.py` 的 `BENCH`）。实验室在导出的压测端上应用 [Client.patch](overlays/Client.patch)（逐人记账、Boss 最后击杀）与 [Tempo.patch](overlays/Tempo.patch)（节奏、收包缓冲、收发计数）。
- Script.pvf 的 SHA-256 为 `8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345`（74,904,030 字节），不符即失败。
- 上游对照另需 rewio 的 A21 版 ServerS4A21 克隆（默认 `~/project/ServerS4A21-rewio`，对照提交 `5ea893b`）。
- 端口：7001–7008、10010–10017、18785–18792 中的部分端口，每轮独占。先停同机其他压测。

```sh
bench=~/project/JP86-Benchmark
pvf=$bench/testoutput/dec14/Script.pvf
python=$bench/testoutput/setup/venv/bin/python3
lab=$PWD/Tool/ThroughputLab
(cd "$lab" && "$python" -B -m unittest -q test_harness)
```

## 准备

用基点构建注册账号和角色，生成种子和压测端，不测量。同一计划里所有构建的 schema 必须与种子一致，服务端拒绝打开其他版本的库；改了 `CharacterDatabaseSchema.Version` 之后要用新基点重新准备。

```sh
"$python" -B "$lab/replay.py" --benchmark "$bench" --pvf "$pvf" \
  --build Base=<基点提交> --seed Base --plan <只含基点一行、gc 为 0 的计划> --prepare
```

首行 `Private results in …` 给出本次根目录，其下 `lab/` 是后续 `--borrow` 的准备目录，内含 `paceclient/`、`targets/`、`seed<n>/`、`pub<Tag>/`。需要更多人数档时，在 `lab/` 下运行 `harness/make-seeds.py <n>...`（20 的倍数，非 80 的倍数只能用普通存档）。

## 小步测量（1280 档）

[profiling](profiling/) 下的脚本是性能改动的日常测量链路：

1. `profiling/labsnap.sh <name>`：把当前工作区（含未提交改动）快照成 `refs/lab/<name>-src`，再叠加 [LabStats.patch](profiling/LabStats.patch)（执行器忙碌率、按命令类型累计墙钟、账本与读缓存计数）成为 `refs/lab/<name>`。不动 HEAD 和索引。实验引用带探针，不合并、不推送。
2. `profiling/labrun.sh <Build> refs/lab/<name> <label>`：发布该引用并跑一轮 1280 人、8 频道、45 秒、tempo 100、pace 60、spread 0 的混合负载，不开采样器，运行时配置保持默认。客户端结果写在 `run.log` 打印的 `compare-*` 目录；服务端统计写在 `$LAB_RUNS/<label>`（默认 `JP86-Benchmark/testoutput/lab-runs/<label>`）。准备目录由 `LAB_PREPARED` 指定。
3. `profiling/sat.sh <label>...`：饱和窗口（执行器忙碌 ≥95%）的作业速率与单次耗时，以及执行器时间最多的命令类型。
4. `profiling/latdist.py dist|actions <run 目录>...`：客户端全部动作与 core 动作的分位数、超过 100 ms 与 1 秒的比例、失败数，或按动作的分位数。run 目录是 `compare-*/lab/N1280C8On<label>0jp`。
5. `profiling/ExceptionCensus`：启动钩子，按“异常类型 + 调用栈”给本服务端的托管异常计数。先 `dotnet build profiling/ExceptionCensus -c Release -o <out>`，跑压测时传 `LAB_SERVER_HOOK=<out>/ExceptionCensus.dll`（只注入本服务端，不进客户端和上游），结果每 5 秒写到各 run 目录的 `server/exception-census.txt`，覆盖整个进程生命周期，含启动与停服；收到 SIGTERM/SIGINT 之后抛出的带 `[stop]` 前缀，停服时的取消属正常。`profiling/ExceptionCensus/census.py <文件>...` 按类型和第一个业务帧汇总，多轮并列成列。钩子本身会拖慢抛异常的路径，计数轮次不参与性能对照。

`LabStats.patch` 基于第一阶段代码生成；改动执行器或账本后若补丁打不上，按新代码重做补丁，统计列保持不变。

## 上游对照

`upstream.py` 的计划行格式为 `{"label", "flavor": "ours" | "upstream", "build", "n", "channels", "sec", "tempo", "pace", "spread"}`。`flavor` 写 `upstream` 的行按上游 `publish.sh` 构建 osx-arm64 自包含单文件，用协议登录造数一次（`harness/upseed.py` 补齐等级与任务标记），各档裁出前 n 个账号。两边都关摆摊：上游没有个人商店，16、17 号闲置，18、19 号改为城镇走动。停机发 SIGINT，上游只在 Ctrl+C 路径上落库。只比较客户端可见的吞吐、延迟、完成对局与进程 CPU、内存，按客户端事件评分（`harness/clientscore.py`），不读服务端数据库。

```sh
"$python" -B "$lab/upstream.py" --benchmark "$bench" --pvf "$pvf" \
  --borrow <准备目录> --build Cand=<候选提交> --plan <计划>
```

## 带数据库审计的完整测量

需要可靠投递年龄、任务、摊位与队伍通知对账时，用 `replay.py` 直接跑计划，再用 `summarize.py`、`report.py`、`chart.py` 出表出图。`summarize.py` 逐行列出每次运行，包括被判无效的运行；审计在过载时仍可能判“有效”，比较时同时看实达吞吐和通关数。

- **计划行必须写 `"gc": 0`**：`replay.py` 的默认值是 `gc=4`，会给服务端加 `DOTNET_gcServer=1`、`DOTNET_GCHeapCount=4`。运行时开关不算优化，测量一律用默认配置。
- `harness/subscriber-policies.json` 登记每个持久化订阅的投递策略。它仍是主干时期的订阅表；当前击杀与背包事实已改为提交后跟进、不再落投递，用审计前要按当前订阅注册刷新，否则 `ages.py`、`backlog.py` 会缺项或误报。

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

## 实验分支遗留

本目录整体迁自已废弃的吞吐实验分支，以下内容只对归档提交 `d9aac9c`（`replay.py` 的 `SERVER`）有效，当前测量链路不用：`overlays/` 中除 `Client`、`Tempo`、`StopClient` 外的服务端补丁，`replay.py` 的 `STACKS`、`OPTIONS` 与 `--test`、`--restart`，`checks/` 与 `checks_report.py`，`harness/worldbench/` 与 `harness/restart-test.py`，`plans/*.json`，以及分区整合草案 [DesignDraft.md](DesignDraft.md)。这些实验的结论与数据见 `Document/tasks/perf-memory-first/rejected-approaches.md`。这些路径与审计链路（`matrix.py`、`portfolio.py`、`report.py`、`chart.py`、`gather.py`）共用字段，暂整体保留；精简列为第二阶段工程项，见 [phase2-candidates.md](../../Document/tasks/perf-memory-first/phase2-candidates.md) 第五节。

JP86-Benchmark 衍生代码的授权见 [Benchmark-LICENSE](Benchmark-LICENSE)。
