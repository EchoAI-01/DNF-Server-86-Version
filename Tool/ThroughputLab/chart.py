"""Render an offline interactive comparison using only the audited runs.csv."""

import argparse
import csv
import json
import math
import statistics
from collections import defaultdict
from pathlib import Path

SCENARIOS = {
    "Main": "常规混合",
    "Scale": "内存统计对照",
    "Peak": "高并发",
    "Burst": "双倍节奏",
    "Goods": "拾取任务",
    "Quiet": "低负载",
    "Normal": "中等负载",
    "Endurance": "长时负载",
    "SharedMaterial": "共享材料任务",
    "Shoulder": "升压",
    "Edge": "容量边缘",
    "Over": "继续升压",
    "Control": "统计开关",
    "Limit": "调度补测",
}
ARMS = {
    "F1": "F1 · 实验基准",
    "Gc": "Gc · F1 用 4 个堆",
    "Stock": "Stock · 4 堆并关闭统计",
    "Unbounded": "Unbounded · 无窗口",
    "Pulse": "Pulse · 单实例窗口 8",
    "Owner": "单实例 · 精简通知",
    "Harbor": "Harbor · 八分区共库",
    "Budget": "Budget · 八库统计关",
    "Counters": "Counters · 八库统计开",
    "Two": "Two · 两个独立库",
    "Four": "Four · 四个独立库",
    "Field": "Field · 每频道独立库",
    "Combat": "Combat · 战斗优先",
    "Balance": "Balance · 温和优先",
    "Monitor": "精简读取 · 统计开",
    "Tuned": "分库 · 调度调整",
    "Steady": "分库 · 错峰",
}
# Value, explanation, display units and direction. Values are medians of complete runs.
METRICS = [
    (
        "within100Rate",
        "100 ms 内完成",
        "次/秒",
        1,
        "已发起、在窗口内结束且耗时不超过 100 毫秒的关键操作。",
    ),
    ("within250Rate", "250 ms 内完成", "次/秒", 1, "延迟预算放宽至 250 毫秒，仍要求在测量窗口内完成。"),
    ("coreRate", "关键操作吞吐", "次/秒", 1, "通关、击杀、拾取、入图、任务等 12 类操作。移动另计。"),
    ("core95", "关键操作 P95", "ms", 0, "按发起时间归窗，计入跨过截止点才收到响应的请求。"),
    ("core99", "关键操作 P99", "ms", 0, "只统计已发起的操作。右侧通关率补充展示未能完成的需求。"),
    ("spike", "换角期击杀 P95", "ms", 0, "测量窗口第 25 至 35 秒内发起的普通图击杀。"),
    ("partyKill", "队友看到击杀 P95", "ms", 0, "从队长发起到队友解码出同一条击杀通知。"),
    (
        "peerPlan95Lb",
        "旁观移动 P95 下界",
        "ms",
        0,
        "从原计划到旁观客户端收到坐标。未发出的移动按截止时已等待的时间估算下界。",
    ),
    (
        "rel95",
        "可靠投递 P95",
        "ms",
        0,
        "记录产生到处理时间戳。它早于提交返回，不等同于客户端收到消息。",
    ),
    ("relEnd", "截止未处理", "条", 0, "只计量测窗内新产生的可靠投递。停服后另行检查数据库排空。"),
    ("kill95", "普通击杀 P95", "ms", 0, "普通图击杀发起到接收结果，塔内击杀另计。"),
    ("pickup95", "拾取 P95", "ms", 0, "模拟客户端发起拾取到收到结果。"),
    ("dungeon95", "入图 P95", "ms", 0, "进入地下城命令的耗时。"),
    ("town95", "回城 P95", "ms", 0, "通关后的回城操作。"),
    ("card95", "免费翻牌 P95", "ms", 0, "完成翻牌操作的耗时。"),
    ("tower95", "塔内击杀 P95", "ms", 0, "塔内战斗的击杀响应。"),
    ("buy95", "购买 P95", "ms", 0, "在玩家摊位上购买物品的耗时。"),
    ("quest95", "交任务 P95", "ms", 0, "完成任务请求的响应时间。"),
    ("select95", "换角 P95", "ms", 0, "测量期内的选角操作，启动时的登录预热不计入。"),
    (
        "pctPeopleOver250",
        "遇到过慢操作的玩家",
        "%",
        0,
        "有过关键动作的登录槽位中，至少一次超过 250 毫秒的占比。",
    ),
    ("serverCpu", "服务端 CPU", "%", 0, "100% 代表使用一个 CPU 核，另有同机负载驱动消耗。"),
    ("driverCpu", "模拟客户端 CPU", "%", 0, "100% 代表使用一个 CPU 核，同机模拟器也受机器总容量影响。"),
    ("peak", "服务端峰值 RSS", "MiB", 0, "同一测量窗口内采样到的服务端最大驻留内存，不含发压客户端。"),
]
UNITS = {
    "players",
    "channels",
    "seconds",
    "tempo",
    "planned",
    "fixture",
    "driver",
    "seedFiles",
    "pvf",
    "readbuffer",
    "spread",
    "killMs",
}


def build(source: Path, supplement: Path | None = None):
    byseries = defaultdict(lambda: defaultdict(list))
    names = set()
    primary = set()
    # A new replay has a new seed. Never add its runs to an existing group or capacity curve.
    for batch, path in enumerate([source, supplement]):
        if path is None:
            continue
        with path.open(newline="") as stream:
            for row in csv.DictReader(stream):
                if row["sample"] == "1":
                    continue
                if (
                    row["fault"] != "ok"
                    or int(row["postPending"])
                    or int(row["refunds"])
                    or int(row["failure"])
                    or not 0 < int(row["clears"]) <= int(row["planned"])
                ):
                    raise ValueError("Only audited runs may be shown")
                if row["name"] in names or (batch and row["series"] in primary):
                    raise ValueError("Overlapping series or run labels")
                names.add(row["name"])
                byseries[row["series"]][row["arm"]].append(row)
        if batch == 0:
            primary = set(byseries)
        elif not byseries.keys() - primary:
            raise ValueError("Missing audited supplement")
    if not primary:
        raise ValueError("Missing audited primary data")
    series = []
    capacity = []
    for name, groups in byseries.items():
        runs = [r for values in groups.values() for r in values]
        if any(len({r[k] for r in runs}) > 1 for k in UNITS):
            raise ValueError(f"Different workloads in {name}")
        first = runs[0]
        items = []
        for arm, rows in groups.items():
            if any(
                len({r[k] for r in rows}) > 1
                for k in ("buildHash", "optionsHash", "hosts", "model", "F1", "gc", "native")
            ):
                raise ValueError(f"Different builds in {name}/{arm}")
            stats = []
            for key, *_ in METRICS:
                values = [float(r[key]) for r in rows if r[key]]
                if not values or len(values) != len(rows):
                    stats.append(None)
                    continue
                if not all(math.isfinite(n) and n >= 0 for n in values):
                    raise ValueError("Invalid measure")
                stats.append(
                    [round(n, 3) for n in (statistics.median(values), min(values), max(values))]
                )
            clears = [int(r["clears"]) for r in rows]
            items.append(
                dict(
                    label=ARMS.get(arm, arm),
                    tag=arm,
                    n=len(rows),
                    values=stats,
                    done=round(statistics.median(clears) * 100 / int(first["planned"]), 2),
                    complete=min(clears) == int(first["planned"]),
                    pressure=sum(float(r["pressure"] or 0) > 0 for r in rows),
                )
            )
        if (
            name in primary
            and "Field" in groups
            and first["channels"] == "8"
            and all(r["hosts"] == "8" and r["distinct"] == "1" for r in groups["Field"])
            and first["seconds"] == "45"
            and first["fixture"] == "seed"
            and first["tempo"] == "100"
        ):
            item = next(x for x in items if x["tag"] == "Field")
            capacity.append((int(first["players"]), groups["Field"][0], item))
        items.sort(key=lambda x: list(ARMS).index(x["tag"]) if x["tag"] in ARMS else 100)
        series.append(
            dict(
                name=f"{first['players']} 人 · {SCENARIOS.get(name, name)}",
                info=("" if name in primary else "独立补测 · ")
                + f"{first['channels']} 频道 · {first['seconds']} 秒 · 计划通关 {first['planned']} 人次",
                rows=items,
            )
        )
    if len(capacity) > 1:
        fixed = (UNITS - {"players", "planned", "seedFiles"}) | {
            "hosts",
            "model",
            "optionsHash",
            "buildHash",
            "native",
        }
        if any(len({r[k] for _, r, _ in capacity}) != 1 for k in fixed):
            raise ValueError("Capacity comparisons require the same configuration")
        if len({n for n, _, _ in capacity}) != len(capacity):
            raise ValueError("Overlapping capacity groups")
        series.insert(
            1,
            dict(
                name="在线规模 · 8 个独立库",
                info="同一构建 · 8 频道 · 常规节奏 · 45 秒 · 在线人数和计划量随行变化",
                rows=[{**item, "label": f"{n} 人"} for n, _, item in sorted(capacity)],
            ),
        )
    if not series:
        raise ValueError("No measurements")
    payload = json.dumps(
        dict(series=series, metrics=METRICS), ensure_ascii=False, separators=(",", ":")
    )
    return (
        Path(__file__)
        .with_name("chart.html.in")
        .read_text()
        .replace("__PAYLOAD__", payload.replace("<", r"\u003c"))
    )


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("csv", type=Path)
    cli.add_argument("destination", type=Path)
    cli.add_argument("--supplement", type=Path, help="Distinct replay with its own series")
    args = cli.parse_args()
    html = build(args.csv, args.supplement)
    with args.destination.open("x") as out:
        out.write(html)
