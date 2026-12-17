"""Client-side latency of measured runs.

Usage: python3 latdist.py dist|actions <run dir>...

A run dir is the N<n>C<ch>On<label>0jp directory under the compare-* root that upstream.py prints. "dist" prints
all-action and core-action percentiles with the share over 100 ms and 1 s; "actions" prints the busiest actions.
Core actions are harness/clientscore.py CRITICAL; card-layout is excluded as clientscore does.
"""
import json
import math
import sys
from pathlib import Path

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "harness"))
from clientscore import CRITICAL  # noqa: E402


def pct(xs, p):
    xs = sorted(xs)
    return xs[math.ceil(len(xs) * p) - 1] if xs else float("nan")


mode, dirs = sys.argv[1], [Path(a) for a in sys.argv[2:]]
for d in dirs:
    name = d.name.split("On", 1)[-1].removesuffix("0jp")
    secs = json.loads((d / "summary.json").read_text())["reps"]
    origin, freq = map(int, (d / "ticks").read_text().split())
    with open(d / "events.jsonl") as f:
        meas = [e for e in map(json.loads, f) if e.get("phase") == "measure" and e.get("kind") == "Network"]
    ops = [e for e in meas if e["outcome"] == "success" and e["action"] != "card-layout" and e["t"] <= secs]
    core = [e for e in meas if e["outcome"] == "success" and e["action"] in CRITICAL and 0 <= (e["start"] - origin) / freq < secs]
    fails = sum(1 for e in meas if e["outcome"] != "success")
    if mode == "dist":
        for label, xs in (("all", [e["ms"] for e in ops]), ("core", [e["ms"] for e in core])):
            over = lambda t: sum(1 for x in xs if x > t) / len(xs) * 100
            print(f"{name:10} {label:4} n={len(xs):6} p50={pct(xs, .5):7.1f} p95={pct(xs, .95):8.1f} p99={pct(xs, .99):8.1f} "
                  f"max={max(xs):8.0f} | >100ms {over(100):5.2f}% >1s {over(1000):5.2f}% fails={fails}")
    else:
        acts = {}
        for e in ops:
            acts.setdefault(e["action"], []).append(e["ms"])
        print(f"== {name}")
        for a, xs in sorted(acts.items(), key=lambda kv: -len(kv[1]))[:14]:
            print(f"  {a:20} n={len(xs):6} p50={pct(xs, .5):8.1f} p95={pct(xs, .95):8.1f} p99={pct(xs, .99):8.1f}")
