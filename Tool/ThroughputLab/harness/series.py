"""Compact latency and throughput decomposition; runs offline after the measured client exits."""

import json
import math
import statistics as st
import sys
from collections import Counter, defaultdict
from pathlib import Path


def load(p):
    return json.loads(p.read_text())


def pct(x, q=0.95):
    return round(sorted(x)[math.ceil(len(x) * q) - 1], 2) if x else None


important = {
    "monster-death",
    "tower-monster-death",
    "pickup",
    "move-map",
    "open-dungeon",
    "enter-dungeon",
    "return-town",
    "free-card",
    "finish-quest",
    "tower-rewards",
    "buy",
    "clear-rewards",
}
rewards = {"monster-death", "tower-monster-death", "pickup", "free-card", "finish-quest", "buy"}
combat = {"monster-death", "pickup", "tower-monster-death"}


def inspect(d):
    n = int(load(d / "summary.json")["n"])
    stats = load(d / "stats.json")
    secs = stats["reps"]
    count = stats["channels"]
    elapsed = [[] for _ in range(count)]
    finished = [[] for _ in range(count)]
    clears = Counter()
    origin, freq = map(int, (d / "ticks").read_text().split())
    by_action = defaultdict(lambda: dict(started=0, completed=0, within100=0, within250=0))
    rate = Counter()
    admission = Counter()
    settled = Counter()
    cross = 0
    players = defaultdict(list)
    nonwalk = defaultdict(list)
    lag = defaultdict(list)
    per = defaultdict(list)
    core = []
    pay = []
    times = []
    starts = Counter()
    with (d / "events.jsonl").open() as stream:
        for row in stream:
            x = json.loads(row)
            i = x["i"]
            # Same assignment as the benchmark's grouped TCP connection.
            channel = i // 20 % count
            k = x["action"]
            if x["type"] == "cycle":
                if x["t"] <= secs and k in ("solo144", "solo145", "party144", "tower"):
                    weight = 2 if k == "party144" else 1
                    settled[min(secs - 1, math.floor(x["t"]))] += weight
                    clears[channel] += weight
                continue
            if (
                x.get("kind") != "Network"
                or x.get("phase") != "measure"
                or k == "card-layout"
                or x["outcome"] != "success"
            ):
                continue
            a = (x["start"] - origin) / freq
            b = (x["end"] - origin) / freq
            if 0 <= b <= secs:
                rate[min(secs - 1, math.floor(b))] += 1
            if not 0 <= a < secs:
                continue
            m = x["ms"]
            action = by_action[k]
            action["started"] += 1
            if b <= secs:
                action["completed"] += 1
                action["within100"] += int(m <= 100)
                action["within250"] += int(m <= 250)
            step = math.floor(a)
            starts[step] += 1
            if k in important:
                assert 0 <= i < n
                elapsed[channel].append(m)
                players[i].append(m)
                lag[step, "core"].append(m)
                core.append(m)
                admission[step] += 1
                if b <= secs:
                    per[math.floor(min(secs - 1, b))].append(m)
                    finished[channel].append(m)
                else:
                    cross += 1
            if k in combat:
                lag[step, "fight"].append(m)
            if k == "town-position":
                lag[step, "move"].append(m)
            if k == "select-character":
                lag[step, "selection"].append(m)
            if k in rewards:
                pay.append(m)
            if k != "town-position":
                nonwalk[i].append(m)
            times.append((a, 1))
            times.append((b, -1))
    assert sum(map(len, per.values())) == load(d / "score.json")["core"]
    pending = 0
    peak = 0
    for _, change in sorted(times):
        pending += change
        peak = max(peak, pending)
    assert pending == 0
    graph = []
    for t in range(0, secs, 5):
        span = range(t, min(t + 5, secs))
        merge = lambda k: [v for z in span for v in lag[z, k]]
        graph.append(
            dict(
                t=t,
                dt=len(span),
                network=sum(rate[z] for z in span),
                entered=sum(admission[z] for z in span),
                completed=sum(len(per[z]) for z in span),
                within100=sum(ms <= 100 for z in span for ms in per[z]),
                within250=sum(ms <= 250 for z in span for ms in per[z]),
                clears=sum(settled[z] for z in span),
                p95=pct(merge("core")),
                p99=pct(merge("core"), 0.99),
                fight95=pct(merge("fight")),
                move95=pct(merge("move")),
                selection95=pct(merge("selection")),
                select=len(merge("selection")),
            )
        )
    assert sum(i["clears"] for i in graph) == load(d / "score.json")["clears"]

    def tails(xs):
        return {str(k): sum(1 for x in xs if x > k) for k in (50, 100, 250, 500, 1000, 2000)}

    stat = dict(
        seconds=secs,
        players=n,
        maxInFlight=peak,
        timedRate=round(sum(rate.values()) / secs, 3),
        coreStarts=len(core),
        coreCompleted=len(core) - cross,
        coreAfter=cross,
        # Only count fully completed foreground actions inside the window. Crossings
        # still count in the latency histogram and per-player exposure below.
        within={
            str(k): sum(ms <= k for values in per.values() for ms in values)
            for k in (50, 100, 250, 1000)
        },
        p50=pct(core, 0.5),
        p95=pct(core),
        p99=pct(core, 0.99),
        waits=tails(core),
        prizeStarts=len(pay),
        prizeWaits=tails(pay),
        distinct=len(players),
        perPlayerMedian=pct([st.median(xs) for xs in players.values()], 0.5),
        perPlayerUpper=pct([pct(xs) for xs in players.values()]),
        exposed={str(k): sum(max(xs) > k for xs in players.values()) for k in [100, 250, 500, 1000]},
        byTime=graph,
        byAction=dict(sorted(by_action.items())),
        byChannel=[
            dict(
                channel=j,
                started=len(elapsed[j]),
                completed=len(finished[j]),
                clears=clears[j],
                p95=pct(elapsed[j]),
                p99=pct(elapsed[j], 0.99),
                within100=sum(m <= 100 for m in finished[j]),
                within250=sum(m <= 250 for m in finished[j]),
            )
            for j in range(count)
        ],
    )
    (d / "series.json").write_text(json.dumps(stat, indent=1))
    return stat


if __name__ == "__main__":
    for a in sys.argv[1:]:
        d = Path(a)
        s = inspect(d)
        print(d.name, s["p95"], s["coreStarts"], s["waits"], s["exposed"])
