import collections as c
import json
import sys
from pathlib import Path

from ages import audit as ageAudit
from due import schedule
from economy import audit as market
from visibility import visibility
from worlddb import open_world


def read(p):
    return json.loads(p.read_text())


def evaluate(d, refresh=False):
    s = read(d / "stats.json")
    f = read(d / "summary.json")
    read(d / "run-config.json")
    agents = f["n"]
    stats = read(d / "score.json")
    f["reps"]
    if (
        (d / "proof.json").exists()
        and not refresh
        and (d / "proof.json").stat().st_mtime
        >= max(
            Path(k + ".py").stat().st_mtime
            for k in ["proof", "due", "economy", "ages", "visibility", "score", "stats"]
        )
    ):
        return read(d / "proof.json")
    demand = schedule(d)
    counts = c.Counter()
    failures = 0
    for line in (d / "events.jsonl").open():
        e = json.loads(line)
        if e.get("kind") == "Network" and e["phase"] in ("measure", "drain"):
            if e["outcome"] == "success":
                counts[e["action"]] += 1
                if e["action"] == "town-position" and (
                    12 <= e["i"] % 20 <= 15 or (e["i"] % 20 >= 18 and not f["market"])
                ):
                    counts["walk-self"] += 1
            else:
                failures += 1
    phases = ageAudit(d)
    cs = s["drained"]
    people = cs.get("solo144", 0) + cs.get("solo145", 0) + 2 * cs.get("party144", 0)
    tower = cs.get("tower", 0)
    quests = cs.get("quests", 0) * 2
    runs = people - cs.get("party144", 0) + tower

    def k(row):
        v = json.loads(row)
        return v["RunId"]["Value"], (v.get("Character") or v.get("CharacterId"))["Value"]

    def maps(row):
        v = json.loads(row)
        return v["RunId"]["Value"], v["RoomVersion"]

    db = open_world(d)
    a = db.execute(
        'select count(*) from domain_event_deliveries where state!=1 or attempt_count!=1 or processed_at is null or coalesce(last_error,"") not in ("","Coalesced live hint.")'
    ).fetchone()[0]

    def events(t, fn=k):
        return c.Counter(
            fn(p)
            for (p,) in db.execute("select payload_json from domain_events where event_type=?", (t,))
        )

    settle = events("dungeon.clear-settled")
    left = events("dungeon.participant-left")
    rooms = events("dungeon.map-cleared", maps)
    byRun = c.Counter(x[0] for x in settle.keys())
    rollup = c.Counter(byRun.values())
    source = set(r for r, v in rooms)
    claimed = db.execute(
        "select count(*) from domain_events where event_type='character.quest-completed'"
    ).fetchone()[0]
    db.close()
    checks = {
        "base": stats["check"] == "ok",
        "allOps": not failures,
        "delivery": not a and not phases["pending"] and not phases["custody"],
        "party": rollup
        == c.Counter({1: people + tower - 2 * cs.get("party144", 0), 2: cs.get("party144", 0)}),
        "clearExactlyOnce": len(settle) == people + tower
        and all(v == 1 for v in settle.values())
        and left == settle,
        "rooms": counts["move-map"] + runs == len(rooms)
        and all(v == 1 for v in rooms.values())
        and source == set(byRun),
        "schedule": demand["clears"]["completed"] == stats["clears"]
        and demand["clears"]["started"] == people + tower,
        "killCount": counts["monster-death"] + counts["tower-monster-death"] == f["Kills"],
        "pickupCount": counts["pickup"] == f["Pickups"],
        "mainRewards": counts["return-town"]
        == counts["free-card"]
        == counts["clear-rewards"]
        == people,
        "tower": s["audit"]["floors"]
        == counts["tower-rewards"]
        == counts["tower-return-town"]
        == tower,
        "quests": s["audit"]["quests"]
        == counts["finish-quest"]
        == claimed
        == f["CompletedQuests"]
        == quests,
        "connections": s["audit"]["exits"] == agents,
        "eventTypes": "_Unknown" not in phases["events"],
    }
    result = dict(
        label=stats["name"],
        checks=checks,
        demand=demand,
        anomalousDeliveries=a,
        settlements=len(settle),
        departures=len(left),
        maps=len(rooms),
        soloAndTower=rollup[1],
        duo=rollup[2],
        allKills=f["Kills"],
        allPickups=f["Pickups"],
        quests=claimed,
        afterSeconds=phases["gap"],
        events={k: v for k, v in phases["events"].items() if k.startswith("_")},
        outcomes=phases["why"],
    )
    if f["market"]:
        sales = result["economy"] = market(d)
        checks["market"] = sales["mismatch"] == 0 and counts["buy"] == sales["sold"] == 2 * cs.get(
            "market", 0
        )
    if (d / "visibility.tsv").exists():
        seen = result["visibility"] = visibility(d)
        checks["visibility"] = (
            seen["mismatch"] == seen["missingOrExtra"] == 0
            and seen["sent"] == seen["received"] == counts["walk-self"] == demand["walk"]["started"]
            and seen["sent"] > 0
        )
    result["bad"] = [k for k, v in checks.items() if not v]
    (d / "proof.json").write_text(json.dumps(result, indent=1))
    return result


if __name__ == "__main__":
    for l in sys.argv[1:]:
        (d,) = Path().glob("N*On" + l + "0jp")
        a = evaluate(d)
        print(
            l,
            a["bad"] or "all checks OK",
            a["settlements"],
            a["maps"],
            a["events"]["_Reliable"],
            a.get("visibility", {}).get("p95"),
            flush=True,
        )
