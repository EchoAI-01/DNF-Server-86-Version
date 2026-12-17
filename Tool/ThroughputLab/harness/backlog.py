import bisect
import collections

# Project the queue of records created inside this window only.
import json
import math
import sys
from pathlib import Path

from worlddb import latest, open_world


def read(p):
    return json.loads(p.read_text())


policy = read(Path("subscriber-policies.json"))


def debt(d):
    t = (d / "ticks").stat().st_mtime_ns / 1e6
    w = 1000 * read(d / "stats.json")["reps"]
    a = open_world(d)
    groups = collections.defaultdict(list)
    for k, b, e in a.execute(
        "select subscriber_id, occurred_at, processed_at from domain_event_deliveries join domain_events using(event_id) where "
        + latest(d)
        + " and occurred_at>=? and occurred_at<?",
        (t, t + w),
    ):
        for key in (policy.get(k, "Unknown"), "All", k):
            groups[key].append((max(0, b - t), max(0, e - t) if e else math.inf))
    a.close()
    r = {}
    for k, values in groups.items():
        starts = sorted(x[0] for x in values)
        ends = sorted(x[1] for x in values)
        samples = [
            bisect.bisect_right(starts, at) - bisect.bisect_right(ends, at)
            for at in range(0, w + 1, 1000)
        ]
        total = sum(max(0, min(e, w) - b) for b, e in values)
        high = 0
        for at in starts:
            high = max(high, bisect.bisect_right(starts, at) - bisect.bisect_right(ends, at))
        x = {
            "n": len(values),
            "areaMean": round(total / w, 3),
            "atEnd": samples[-1],
            "peak": high,
            "over1s": sum(e - b > 1000 for b, e in values),
            "over2s": sum(e - b > 2000 for b, e in values),
            "tailMs": round(max(0, ends[-1] - w), 2),
        }
        if k in ["Reliable", "LiveOnly", "All"]:
            x["eachSecond"] = samples
        r[k] = x
    return r


if __name__ == "__main__":
    for l in sys.argv[1:]:
        (d,) = Path().glob("N*On" + l + "0jp")
        a = debt(d)
        (d / "debt.json").write_text(json.dumps(a, indent=1))
        print(l, {k: v for k, v in a["Reliable"].items() if k != "eachSecond"})
