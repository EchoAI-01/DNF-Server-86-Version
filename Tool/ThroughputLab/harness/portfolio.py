"""Aggregate completed, audited cases. Every number is from an on-disk measurement."""

import json
import os
import re
import sys
from pathlib import Path

from gather import export, one

root = Path(__file__).resolve().parent
load = lambda p: json.loads(p.read_text())


def single(d):
    meta = load(d / "case.json")
    plan = meta["case"]
    opt = meta["options"]
    p = load(d / "proof.json")
    row = one(d)
    # The pilot scorer truncated labels containing another literal "On".
    # Validate the full path against the recorded case before using its label.
    assert d.name == f"N{plan['n']}C{plan['channels']}On{plan['label']}0jp"
    row["name"] = plan["label"]
    assert (
        meta["status"] == 0
        and not p["bad"]
        and not row["failure"]
        and row["players"] == row["exit"]
        and not row["retry"]
        and not row["postPending"]
    )
    assert (
        row["players"] == plan["n"]
        and row["channels"] == plan["channels"]
        and row["hosts"] == plan["hosts"]
        and row["seconds"] == plan["sec"]
    )
    assert row["pub"] == "pub" + plan["tag"]
    assert (
        row["killMs"] == plan["pace"]
        and row["market"] == plan["market"]
        and row["spread"] == plan["spread"]
    )
    assert row["fixture"] == plan["fixture"]
    assert row["sold"] is not None if row["market"] else True
    assert row["seen"] == row["sent"] and row["sent"] > 0
    row.update(
        bossLast=plan.get("bossLast", 1) if plan.get("audit") else "-",
        driver=meta["driver"],
        seedHash=meta["seed"]["test.db"],
        buildHash=meta["hashes"],
    )
    row.update(
        pressure=meta["memoryChange"].get("SwapoutsMiB"), swapin=meta["memoryChange"].get("SwapinsMiB")
    )
    row.update(
        fightFactor=opt.get("LAB_FIGHT_FACTOR"),
        visualFactor=opt.get("LAB_VISUAL_FACTOR"),
        entryFactor=opt.get("LAB_ENTRY_FACTOR"),
        biasMs=opt.get("LAB_MAX_SKEW"),
    )
    row.update(
        matched=None,
        recorded=None,
        credit=None,
        itemsVerified=None,
        serverLevels=None,
        partyKill=None,
        partyPickup=None,
        extraKills=None,
        questTarget=None,
    )
    row.update(
        reads=opt.get("LAB_READS"),
        distinct=plan.get("distinct", 0),
        sameBank=opt.get("LAB_SAME_BANK"),
        drainBank=opt.get("LAB_BULK"),
    )
    assert int(load(d / "run-config.json").get("LAB_TEMPO", "100")) == plan.get("tempo", 100)
    row.update(
        readbuffer=None,
        rx=None,
        tx=None,
        frames=None,
        moveShare=None,
        motionMib=None,
        windowSlipMs=None,
    )
    if "tempo" in plan:
        t = load(d / "traffic.json")
        assert (
            int(t["buffer"]) == plan.get("readbuffer", 0)
            and 0 < t["moves"] <= t["frames"]
            and t["tx"] > 0
            and t["rx"] > 0
        )
        row.update(
            readbuffer=int(t["buffer"]),
            rx=round(t["rx"] / 1048576, 2),
            tx=round(t["tx"] / 1048576, 2),
            frames=t["frames"],
            moveShare=round(100 * t["moves"] / t["frames"], 2),
            motionMib=round(t["moveBytes"] / 1048576, 2),
            windowSlipMs=round(1000 * (t["cutoffElapsed"] - row["seconds"]), 2),
        )
    row.update(tempo=plan.get("tempo", 100))
    row.update(home=plan.get("home", 0), sweeps=None, refunds=None)
    if plan.get("audit") and row["market"] and (d / "refund-audit.json").exists():
        m = load(d / "refund-audit.json")
        assert not any(
            m[v] for v in ["returned", "failures", "custody", "wrongHost", "orphan", "scheduledReturns"]
        )
        row.update(sweeps=m["scans"], refunds=m["returned"])
    if plan.get("distinct"):
        assert load(d / "distinct-audit.json")["accounts"] == row["players"] and not row["file"]
    row.update(goodsEligible=None, goods95=None)
    if plan["fixture"] == "goods":
        m = load(d / "goods-audit.json")
        assert not m["mismatch"] and m["active"] == row["players"] * 8 // 20 and m["eligible"] > 0
        row.update(goodsEligible=m["eligible"], goods95=m["delivery95"])
    if plan["fixture"] in ("goods", "rich"):
        q = load(d / "rich-audit.json")
        assert not q["mismatch"] and q["actors"] == row["players"] // 10 and not q.get("wrongTarget")
        row.update(questTarget=q["progress"])
    if plan.get("audit"):
        a = load(d / "fact-audit.json")
        assert not a["issues"]
        row.update(
            matched=a["actors"],
            recorded=a["networkKills"],
            credit=a["creditedKills"],
            itemsVerified=a["slotsInspected"],
            serverLevels=a["levelEvents"],
            extraKills=a["pickupType"].get("suppressed", 0),
        )
        party = load(d / "party-audit.json")
        if plan.get("bossLast", 1):
            for m in party.values():
                assert not (m["mismatch"] or m["extra"] or m["missing"]) and m["measured"] > 0
            assert not row["extraKills"]
            row.update(partyKill=party["member"]["kill"][1], partyPickup=party["member"]["pickup"][1])
        s = load(d / "series.json")
        v = load(d / "peer-delay.json")
        assert (
            s["p95"] == row["core95"]
            and s["coreCompleted"] == row["critical"]
            and v["planned"] == row["walkPlan"]
        )
        row.update(
            crossed=s["coreAfter"],
            startedCore=s["coreStarts"],
            core50=s["p50"],
            maxInFlight=s["maxInFlight"],
            corePeople=s["distinct"],
            networkRate=s["timedRate"],
            p95ByPlayer=s["perPlayerUpper"],
        )
        for ms in [100, 250, 500, 1000]:
            row.update(
                {
                    f"playersOver{ms}": s["exposed"][str(ms)],
                    f"coreOver{ms}": s["waits"][str(ms)],
                    f"pctOver{ms}": round(100 * s["waits"][str(ms)] / s["coreStarts"], 4),
                }
            )
        row.update(
            peerPlan95Lb=v["delay95Lower"],
            peerPlan99Lb=v["delay99Lower"],
            peerPlanOver1sLb=v["over1sLower"],
            peerUnissued=v["notStarted"],
            peerOut=v["beyond"],
            peerSetup95=v["sentWait95"],
        )
    return row


def collect(selection=None):
    for folder in [root, root / "worldbench"]:
        for p in folder.glob("N*0jp/case.json"):
            if selection and not any(
                re.fullmatch(name, p.parent.name.split("On", 1)[1][:-3]) for name in selection
            ):
                continue
            try:
                yield single(p.parent)
            except Exception as ex:
                print("excluded", p.parent.name, type(ex).__name__, str(ex)[:135], file=sys.stderr)


def aligned(rows):
    fields = list(dict.fromkeys(k for row in rows for k in row))
    return [{k: r.get(k) for k in fields} for r in rows]


if __name__ == "__main__":
    rows = sorted(collect(sys.argv[1:]), key=lambda a: a["at"])
    keys = os.getenv(
        "COLS",
        "name players hosts clears planned ops core95 core99 spike peerPlan95Lb rel95 peak pressure",
    ).split()
    print(*keys)
    for a in rows:
        print(*("-" if a.get(k) is None else a[k] for k in keys))
    if rows:
        export(aligned(rows), Path(os.getenv("OUT", "cases.csv")))
