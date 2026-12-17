"""Pair a leader's requests with each teammate's actual incoming notifications."""

import json
import math
import sys
from collections import Counter, defaultdict
from pathlib import Path


def dist(x):
    x = sorted(x)
    if not x:
        return []
    return [round(x[math.ceil(len(x) * q) - 1], 3) for q in [0.5, 0.95, 0.99, 1]]


def audit(d, debug=False):
    start, freq = map(int, (d / "ticks").read_text().split())
    s = json.loads((d / "summary.json").read_text())
    end = start + s["reps"] * freq
    leaders = set(range(6, s["n"], 20))
    incoming = defaultdict(list)
    sent = defaultdict(list)
    kinds = Counter()
    for row in (d / "parties.tsv").read_text().splitlines():
        what, i, t, k, u = row.split()
        i, t, k, u = map(int, [i, t, k, u])
        assert k in (38, 39) and i % 20 in (6, 7)
        if what == "S":
            assert i in leaders
        (sent if what == "S" else incoming)[i].append((k, u, t))
        kinds[what, i % 20, k] += 1
    results = {}
    for off, viewer in enumerate(["leader", "member"]):
        diff = []
        delay = defaultdict(list)
        drained = 0
        missing = 0
        extra = 0
        mismatch = 0
        for i in sorted(leaders):
            a, b = sent[i], incoming[i + off]
            missing += max(len(a) - len(b), 0)
            extra += max(len(b) - len(a), 0)
            for j, ((k, u, t), (h, v, r)) in enumerate(zip(a, b)):
                if k != h or u != v or r < t:
                    if len(diff) < 3:
                        diff.append((i, j, (k, u), (h, v)))
                    mismatch += 1
                    continue
                if start <= t < end:
                    delay[k].append(1000 * (r - t) / freq)
                else:
                    drained += 1
        if debug and diff:
            print(viewer, "diverged", diff)
        results[viewer] = dict(
            kill=dist(delay[38]),
            pickup=dist(delay[39]),
            measured=sum(map(len, delay.values())),
            after=drained,
            missing=missing,
            extra=extra,
            mismatch=mismatch,
        )
    if debug:
        print(kinds, results)
    (d / "party-audit.json").write_text(json.dumps(results, indent=1))
    return all(
        not any(v[k] for k in ("missing", "extra", "mismatch")) and v["measured"] > 0
        for v in results.values()
    )


if __name__ == "__main__":
    sys.exit(int(not all(audit(Path(arg), True) for arg in sys.argv[1:])))
