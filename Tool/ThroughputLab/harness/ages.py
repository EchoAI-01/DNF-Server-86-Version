import collections
import json
import math
import sys
from pathlib import Path

from worlddb import latest, open_world


def pct(a, p=0.95):
    return round(sorted(a)[math.ceil(p * len(a)) - 1], 3) if a else None


policy = json.loads(Path("subscriber-policies.json").read_text())


def audit(path):
    s = json.loads((path / "stats.json").read_text())
    stop = s["reps"]
    s["n"]
    db = open_world(path)
    t0 = (path / "ticks").stat().st_mtime_ns / 1e6
    end = t0 + stop * 1000
    ages = collections.defaultdict(list)
    after = collections.Counter()
    why = collections.Counter()
    for k, o, t, e in db.execute(
        "select subscriber_id,occurred_at,processed_at,last_error from domain_event_deliveries join domain_events using(event_id) where "
        + latest(path)
        + ""
    ):
        if not t0 <= o < end:
            continue
        if e:
            why[e[:55]] += 1
        for key in [k, "_all", "_" + policy.get(k, "Unknown")]:
            if t:
                ages[key].append(t - o)
            if not t or t > end:
                after[key] += 1
    events = {
        k: [len(a), pct(a), pct(a, 0.99), after[k]]
        for k, a in sorted(ages.items(), key=lambda p: -len(p[1]))
    }
    custody = db.execute("select count(*) from private_store_custody").fetchone()[0]
    pending = db.execute(
        "select count(*) from domain_event_deliveries where state!=1 OR processed_at is null"
    ).fetchone()[0]
    db.close()
    o, f = map(int, (path / "ticks").read_text().split())
    action = collections.defaultdict(list)
    tail = 0
    cycles = collections.defaultdict(list)
    for l in open(path / "events.jsonl"):
        e = json.loads(l)
        k = e["action"]
        if e["type"] == "cycle":
            cycles[k].append(e["ms"])
            tail = max(tail, e["t"] - stop)
        if (
            e.get("kind") != "Network"
            or e.get("phase") != "measure"
            or e.get("outcome") != "success"
            or k == "card-layout"
        ):
            continue
        if not o <= e["start"] < o + f * stop:
            continue
        for kind in ["_all", k]:
            action[kind].append(e["ms"])
        if k != "town-position":
            action["_nonwalk"].append(e["ms"])
        if k in ["monster-death", "pickup", "tower-monster-death", "free-card", "finish-quest", "buy"]:
            action["_reward"].append(e["ms"])

    def agg(b):
        return {
            k: [
                len(a),
                pct(a, 0.50),
                pct(a),
                pct(a, 0.99),
                sum(1 for v in a if v > 1000),
                sum(1 for v in a if v > 250),
            ]
            for k, a in sorted(b.items())
        }

    result = dict(
        events=events,
        why=why,
        custody=custody,
        pending=pending,
        cycles=agg(cycles),
        gap=round(tail, 2),
        latency=agg(action),
        checks=dict(
            quest=2 * len(cycles["quests"]) == s["audit"]["quests"],
            tower=len(cycles["tower"]) == s["audit"]["floors"],
            market=2 * len(cycles["market"]) == len(action["buy"]) and not custody,
            delivery=not pending,
        ),
    )
    (path / "policy-audit.json").write_text(json.dumps(result, indent=1))
    return result


if __name__ == "__main__":
    for path in sorted(Path.cwd().glob("N*0jp")):
        if not (path / "stats.json").exists() or (
            sys.argv[1:] and path.name.split("On", 1)[1][:-3] not in sys.argv[1:]
        ):
            continue
        a = path / "policy-audit.json"
        x = (
            audit(path)
            if not a.exists() or a.stat().st_mtime_ns < Path(__file__).stat().st_mtime_ns
            else json.loads(a.read_text())
        )
        print(path.name, x["events"]["_all"], x["gap"], x["latency"]["_reward"], x["checks"], x["why"])
