import json
import math
import sys
from collections import defaultdict
from pathlib import Path


def visibility(d):
    groups = defaultdict(lambda: {"S": [], "R": []})
    origin, f = map(int, (d / "ticks").read_text().split())
    for l in (d / "visibility.tsv").read_text().splitlines():
        a, i, t, x, y = l.split()
        groups[i][a].append((int(t), x, y))
    gap = 0
    times = []
    n = 0
    m = 0
    bad = 0
    skew = 0
    for i, r in groups.items():
        s = r["S"]
        v = r["R"]
        n += len(s)
        m += len(v)
        gap += abs(len(s) - len(v))
        if len(s) != len(v):
            bad += 1
        for (a, x, y), (b, u, w) in zip(s, v):
            if (x, y) != (u, w) or b < a:
                skew += 1
            times.append(1000 * (b - a) / f)
    times.sort()
    return dict(
        tracked=len(groups),
        sent=n,
        received=m,
        missingOrExtra=gap,
        gapsByActor=bad,
        mismatch=skew,
        **{
            f"p{k}": round(times[math.ceil(len(times) * k / 100) - 1], 2) if times else None
            for k in (50, 95, 99, 100)
        },
    )


if __name__ == "__main__":
    for arg in sys.argv[1:]:
        d = Path(arg)
        v = visibility(d)
        print(d, v)
        (d / "visibility.json").write_text(json.dumps(v, indent=1))
