"""Planned movement to another screen's protocol receipt, including requests not started by cutoff."""

import json
from collections import defaultdict
from pathlib import Path

from series import pct


def audit(d):
    f = json.loads((d / "summary.json").read_text())
    cfg = json.loads((d / "run-config.json").read_text())
    start, hz = map(int, (d / "ticks").read_text().split())
    n = f["n"]
    sec = f["reps"]
    market = int(f["market"])
    stagger = int(cfg.get("SPREAD", "0"))
    R = defaultdict(list)
    S = defaultdict(list)
    expected = defaultdict(list)
    for row in (d / "visibility.tsv").read_text().splitlines():
        what, i, t, x, y = row.split()
        (R if what == "R" else S)[int(i)].append((int(t) - start) / hz)
    extra = ("-" + cfg["LAB_TEMPO"]) if int(cfg.get("LAB_TEMPO", 100)) != 100 else ""
    p = Path(__file__).resolve().parent / "targets" / f"{n}-{sec}-{market}-{stagger}{extra}.tsv"
    for line in p.read_text().splitlines():
        i, j, r, t = line.split()
        if r == "walk":
            assert int(j) == len(expected[int(i)])
            expected[int(i)].append(float(t))
    xs = []
    wait = []
    missing = 0
    late = 0
    before = 0
    for i, plan in expected.items():
        assert len(R[i]) == len(S[i]) <= len(plan)
        for j, t in enumerate(plan):
            if j < len(R[i]):
                elapsed = (R[i][j] - t) * 1000
                wait.append((S[i][j] - t) * 1000)
                late += R[i][j] > sec
            else:
                elapsed = (sec - t) * 1000
                missing += 1
            if elapsed < -5:
                before += 1
            xs.append(max(0, elapsed))
    assert not before, (before, min(wait, default=None))
    rec = dict(
        planned=len(xs),
        notStarted=missing,
        beyond=late,
        issued=len(wait),
        sentWait95=pct(wait),
        delay95Lower=pct(xs),
        delay99Lower=pct(xs, 0.99),
        over250Lower=sum(x > 250 for x in xs),
        over1sLower=sum(x > 1000 for x in xs),
    )
    (d / "peer-delay.json").write_text(json.dumps(rec, indent=1))
    return rec


if __name__ == "__main__":
    import sys

    for p in sys.argv[1:]:
        print(p, audit(Path(p)))
