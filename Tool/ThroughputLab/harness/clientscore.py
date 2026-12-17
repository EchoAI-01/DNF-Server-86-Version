"""Scores a run from what the load client saw, so different servers are judged the same way.

The definitions of ops, p95, core95 and the schedule follow stats.py, score.py and due.py; nothing here reads
the server's database, which the upstream comparison server does not share with ours.
"""

import json
import math
import re
import sys
from collections import Counter
from pathlib import Path

from due import schedule

CRITICAL = {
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


def pct(xs, p=0.95):
    xs = sorted(xs)
    return round(xs[math.ceil(len(xs) * p) - 1], 2) if xs else None


def score(d):
    summary = json.loads((d / "summary.json").read_text())
    cfg = json.loads((d / "run-config.json").read_text())
    n, secs = summary["n"], summary["reps"]
    stats = d / "stats.json"
    if not stats.exists():
        # due.schedule only needs these fields; servers scored here have no database audit.
        stats.write_text(json.dumps(dict(n=n, reps=secs, market=summary["market"])))
    demand = schedule(d)
    events = [json.loads(line) for line in open(d / "events.jsonl")]
    measured = [e for e in events if e.get("phase") == "measure" and e.get("kind") == "Network"]
    failed = Counter(e["outcome"] for e in measured if e["outcome"] != "success")
    ops = [e for e in measured if e["outcome"] == "success" and e["action"] != "card-layout" and e["t"] <= secs]
    origin, freq = map(int, (d / "ticks").read_text().split())
    # As score.py: critical latency keeps operations started in the window even if they ended after it.
    critical = [
        e["ms"]
        for e in measured
        if e["outcome"] == "success" and e["action"] in CRITICAL and 0 <= (e["start"] - origin) / freq < secs
    ]
    by_action = {k: pct([e["ms"] for e in ops if e["action"] == k]) for k in sorted({e["action"] for e in ops})}
    samples = [x for x in json.loads((d / "samples.json").read_text()) if x[1] == "measure"]
    span = samples[-1][0] - samples[0][0]
    ready = re.findall(r"^ready \d+ (\d+)$", (d / "client.log").read_text(), re.M)
    exits = sum(e.get("action") == "exit" and e.get("outcome") == "success" for e in events)
    cycles = Counter(e["action"] for e in events if e["type"] == "cycle" and e["t"] <= secs)
    row = dict(
        name=d.name.split("On", 1)[1][:-3],
        flavor=cfg.get("LAB_FLAVOR", "ours"),
        players=n,
        channels=int(cfg.get("CHANNELS", 1)),
        seconds=secs,
        market=int(summary["market"]),
        ops=round(len(ops) / secs, 2),
        p95=pct([e["ms"] for e in ops]),
        p99=pct([e["ms"] for e in ops], 0.99),
        core95=pct(critical),
        core99=pct(critical, 0.99),
        actions=by_action,
        cycles=dict(cycles),
        clears=demand["clears"],
        failures=summary["failures"],
        failedOps=dict(failed),
        ready=len(set(ready)),
        exits=exits,
        serverCpu=round((samples[-1][3] - samples[0][3]) * 100 / span, 2),
        clientCpu=round((samples[-1][5] - samples[0][5]) * 100 / span, 2),
        serverRss=round(max(x[2] for x in samples), 1),
    )
    checks = {
        "failures": not row["failures"] and not failed,
        "ready": row["ready"] == n,
        "exits": exits == n,
        "started": demand["clears"]["started"] == demand["clears"]["demand"],
    }
    row["check"] = ",".join(k for k, ok in checks.items() if not ok) or "ok"
    (d / "clientscore.json").write_text(json.dumps(row, indent=1))
    return row


if __name__ == "__main__":
    for name in sys.argv[1:]:
        r = score(Path(name))
        c = r["clears"]
        print(
            r["name"],
            f"ops={r['ops']} p95={r['p95']} core95={r['core95']} clears={c['completed']}/{c['demand']}",
            f"cpu={r['serverCpu']} rss={r['serverRss']} check={r['check']}",
            flush=True,
        )
