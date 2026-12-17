import csv
import json
import math
import re
import sys
from collections import defaultdict
from pathlib import Path

from worlddb import latest, open_world


def pct(xs, p=0.95):
    return round(sorted(xs)[math.ceil(len(xs) * p) - 1], 2) if xs else None


def load(f):
    return json.loads(f.read_text())


def summarize(d):
    s = load(d / "stats.json")
    n = s["n"]
    t = s["reps"]
    audit = s["audit"]
    a = s["actions"]
    cfg = load(d / "run-config.json") if (d / "run-config.json").exists() else {}
    kills = ["monster-death", "tower-monster-death"]
    row = dict(
        name=d.name.split("On", 1)[1][:-3],
        players=n,
        seconds=t,
        market=s["market"],
        pub=cfg.get("PUB", ""),
        model=cfg.get("Gameplay__OwnerWorkers", "C"),
        gc=json.loads(cfg.get("SERVER_ENV", "{}")).get("DOTNET_GCHeapCount", "W"),
        ops=s["ops"],
        n=s["all"]["n"],
        p95=s["all"]["p95"],
        p99=s["all"]["p99"],
        cpu=s["server"]["cpu"],
        client=s["client"]["cpu"],
        rss=s["server"]["peak"],
        kills=sum(a[k]["n"] for k in kills if k in a),
        pickups=a.get("pickup", {}).get("n", 0),
        lag=s["lag"]["p95"],
        late=s["lateCycles"],
        failure=s["failures"],
        **audit,
    )

    def clears(z):
        return sum(z.get(k, 0) for k in ["solo144", "solo145", "party144", "party144", "tower"])

    row["clears"] = clears(s["cycles"])
    row["drain"] = clears(s["drained"])
    for k in [
        "monster-death",
        "pickup",
        "move-map",
        "enter-dungeon",
        "open-dungeon",
        "tower-monster-death",
        "select-character",
        "town-position",
        "return-town",
        "finish-quest",
        "free-card",
        "buy",
    ]:
        for v in ["n", "p50", "p95", "p99"]:
            row[k + v] = a.get(k, {}).get(v, None)
        row[k] = row[k + "p95"]
    tail = defaultdict(list)
    windows = defaultdict(list)
    o, h = map(int, (d / "ticks").read_text().split())
    rt = 0
    other = 0
    users = set()
    for l in open(d / "events.jsonl"):
        e = json.loads(l)
        if e.get("phase") != "measure" or e.get("kind") != "Network" or e["action"] == "card-layout":
            continue
        if e["outcome"] != "success":
            continue
        when = (e["start"] - o) / h
        if not 0 <= when < t:
            continue
        if e["action"] == "monster-death":
            windows["early" if when < 25 else "spike" if when < 35 else "post"].append(e["ms"])
        if e["action"] in (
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
        ):
            tail["critical"].append(e["ms"])
            users.add(e["i"])
            if (e["end"] - o) / h <= t:
                rt += 1
        if e["action"] not in ("town-position", "card-layout") and (e["end"] - o) / h <= t:
            other += 1
    for k in ["early", "spike", "post"]:
        row[k] = pct(windows[k])
    row.update(
        core=rt,
        other=other,
        core95=pct(tail["critical"]),
        core99=pct(tail["critical"], 0.99),
        coreMean=sum(tail["critical"]) / max(1, len(tail["critical"])),
        coreUsers=len(users),
    )
    cx = open_world(d)
    age = cx.execute(
        "select subscriber_id,processed_at-occurred_at,attempt_count from domain_event_deliveries join domain_events using(event_id) where "
        + latest(d)
        + ""
    ).fetchall()
    row["event95"] = pct([a for k, a, z in age if a != None])
    row["map95"] = pct([a for k, a, z in age if k == "quest.map-clear" and a != None])
    row["inv95"] = pct([a for k, a, z in age if k == "quest.inventory" and a != None])
    row["delivered"] = len(age)
    row["retry"] = sum(z > 1 for _, _, z in age)
    cx.close()
    host = (d / "host.log").read_text()
    checks = {
        "failures": s["failures"] == 0 and not s["failedOps"],
        "pvf": s["sha"] == "8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345",
        "storage": audit["integrity"] == "ok" and not audit["fk"] and not audit["pending"],
        "settled": row["drain"] == audit["settled"],
        "exits": audit["exits"] == n,
        "ready": len(set(re.findall(r"^ready \d+ (\d+)$", (d / "client.log").read_text(), re.M))) == n,
        "host": not re.search(r" (fail|crit): ", host)
        and "gameplay executor stopped after draining" in host,
    }
    row["check"] = ",".join(k for k, v in checks.items() if not v) or "ok"
    return {k: round(v, 2) if type(v) is float else v for k, v in row.items()}


if __name__ == "__main__":
    cols = "name players model gc ops p95 core core95 kills monster-death pickup enter-dungeon return-town early spike select-character rss cpu event95 check".split()
    print(*cols)
    rows = []
    for d in sorted(Path(".").glob("N*0jp"), key=lambda p: p.stat().st_mtime):
        if not (d / "stats.json").exists():
            continue
        dest = d / "score.json"
        if not dest.exists() or dest.stat().st_mtime < max(
            Path("score.py").stat().st_mtime, (d / "stats.json").stat().st_mtime
        ):
            dest.write_text(json.dumps(summarize(d), indent=2))
        row = load(dest)
        rows.append(row)
        if not sys.argv[1:] or row["name"] in sys.argv[1:]:
            print(*[row[k] for k in cols])
    if rows:
        with open("score.csv", "w") as f:
            w = csv.DictWriter(f, fieldnames=rows[0].keys())
            w.writeheader()
            w.writerows(rows)
