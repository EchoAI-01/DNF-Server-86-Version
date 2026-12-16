import json
import math
import subprocess
import sys
from collections import defaultdict
from pathlib import Path


def pct(xs, p=0.95):
    return round(sorted(xs)[math.ceil(len(xs) * p) - 1], 3) if xs else None


def read(path):
    return json.loads(path.read_text())


def schedule(d):
    s = read(d / "stats.json")
    cfg = read(d / "run-config.json")
    n = s["n"]
    secs = s["reps"]
    sig = list(map(str, [n, secs, int(s["market"]), int(cfg.get("SPREAD", "0"))]))
    if int(cfg.get("LAB_TEMPO", 100)) != 100:
        sig.append(cfg["LAB_TEMPO"])
    p = Path("targets") / ("-".join(sig) + ".tsv")
    if not p.exists():
        q = subprocess.run(
            ["dotnet", "targets/bin/Release/net10.0/targets.dll", *sig],
            stdout=subprocess.PIPE,
            check=True,
        )
        p.write_bytes(q.stdout)
    plans = {}
    for l in p.read_text().splitlines():
        i, j, role, t = l.split()
        plans[int(i), int(j)] = (role, float(t))
    observed = {}
    mismatch = 0
    for l in (d / "events.jsonl").open():
        if '"cycle"' not in l:
            continue
        v = json.loads(l)
        if v["type"] != "cycle":
            continue
        key = (v["i"], v["j"])
        if key in observed or key not in plans:
            raise RuntimeError((d, key))
        observed[key] = v
        expected = plans[key]
        if v["action"] != expected[0] or abs(v["planned"] - expected[1]) > 1e-6:
            mismatch += 1
    assert not mismatch, (d, "plan differences", mismatch)
    agg = defaultdict(list)
    for k, (role, t) in plans.items():
        v = observed.get(k)
        a = v["start"] if v else secs
        b = v["t"] if v else secs
        record = (v is not None, bool(v and b <= secs), 1000 * (a - t), 1000 * (b - t))
        agg[role].append(record)
        if role in ["solo144", "solo145", "party144", "tower"]:
            agg["clears"].extend([record] * (2 if role == "party144" else 1))
    result = {
        r: dict(
            demand=len(xs),
            started=sum(x[0] for x in xs),
            completed=sum(x[1] for x in xs),
            wait95Lower=pct([max(0, x[2]) for x in xs]),
            elapsed95Lower=pct([max(0, x[3]) for x in xs]),
        )
        for r, xs in sorted(agg.items())
    }
    (d / "demand.json").write_text(json.dumps(result, indent=1))
    return result


if __name__ == "__main__":
    for label in sys.argv[1:]:
        (d,) = Path().glob("N*On" + label + "0jp")
        q = schedule(d)
        print(label, q["clears"], q["walk"])
