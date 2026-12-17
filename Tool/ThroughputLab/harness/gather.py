"""Aggregate pre-audited measurements across the single-authority and disjoint-world tables."""

import csv
import json
import os
import sys
from pathlib import Path


def load(p):
    return json.loads(p.read_text())


def round2(v):
    return round(v, 2) if isinstance(v, float) else v


def one(d):
    cfg = load(d / "run-config.json")
    s = load(d / "score.json")
    p = load(d / "proof.json")
    debt = load(d / "debt.json")
    a = load(d / "policy-audit.json")
    r = load(d / "result.json")
    stats = load(d / "stats.json")
    opt = json.loads(cfg.get("SERVER_ENV", "{}"))
    w = p["demand"]
    settle = w["clears"]
    lat = a["latency"]
    seen = p.get("visibility") or {}
    econ = p.get("economy") or {}
    samples = load(d / "samples.json")
    elapsed = [x for x in samples if x[1] == "measure"]
    totalCPU = elapsed[-1][3] - elapsed[0][3]
    sec = s["seconds"]
    g = dict(
        name=s["name"],
        pub=cfg["PUB"],
        model=s["model"],
        F1=cfg.get("Gameplay__SelectionPreparation") == "true",
        players=s["players"],
        channels=stats["channels"],
        hosts=int(cfg.get("LAB_HOSTS", "1")),
        fused=int(cfg.get("LAB_FUSED", "0")),
        file=int(cfg.get("LAB_ONE_FILE", "0")),
        common=int(cfg.get("LAB_COMMON_WRITE", "0")),
        sharePvf=int(cfg.get("LAB_PVF", "0")),
        fixture=cfg.get("FIXTURE", "seed"),
        market=int(s["market"]),
        spread=int(cfg.get("SPREAD", 0)),
        killMs=int(cfg.get("KILL_MS", 60)),
        seconds=sec,
        gc=s["gc"],
        width=int(opt.get("LAB_ADMISSION", 0)),
        ratio=int(opt.get("LAB_RATIO", 0)),
        gap=int(opt.get("LAB_MOTION_GAP", 0)),
        entry=int(opt.get("LAB_ENTRY_GAP", 0)),
        due=int(opt.get("LAB_DUE", 0)),
        timedOps=s["n"],
        ops=s["ops"],
        critical=s["core"],
        coreRate=s["core"] / sec,
        clears=s["clears"],
        planned=settle["demand"],
        hit=100 * s["clears"] / settle["demand"],
        start=settle["started"],
        postSec=p["afterSeconds"],
        wait95Lb=settle["wait95Lower"],
        end95Lb=settle["elapsed95Lower"],
        walk95Lb=w["walk"]["elapsed95Lower"],
        walkDone=w["walk"]["completed"],
        walkPlan=w["walk"]["demand"],
        core95=s["core95"],
        core99=s["core99"],
        spike=s["spike"],
        early=s["early"],
        killCount=s["kills"],
        pickupCount=s["pickups"],
    )
    for action, alias in [
        ("monster-death", "kill"),
        ("tower-monster-death", "tower"),
        ("pickup", "pickup"),
        ("town-position", "position"),
        ("return-town", "town"),
        ("select-character", "select"),
        ("enter-dungeon", "dungeon"),
        ("free-card", "card"),
        ("finish-quest", "quest"),
        ("buy", "buy"),
        ("_reward", "reward"),
        ("_all", "all"),
    ]:
        v = lat.get(action, [None] * 6)
        for i, name in enumerate(["Started", "50", "95", "99", "Over1s", "Over250"]):
            g[alias + name] = v[i]
    for k1, k2 in [("Reliable", "rel"), ("LiveOnly", "live")]:
        x = p["events"].get("_" + k1, [None] * 4)
        z = debt.get(k1, {})
        g[k2 + "N"], g[k2 + "95"], g[k2 + "99"], g[k2 + "End"] = x
        for i, j in [
            ("areaMean", "Avg"),
            ("peak", "Peak"),
            ("over1s", "Over1s"),
            ("over2s", "Over2s"),
            ("tailMs", "Tail"),
        ]:
            g[k2 + j] = z.get(i)
    next((x for x in samples if x[1] == "measure"), None)
    g.update(
        peak=s["rss"],
        medianRss=stats["server"]["rss"],
        peakAll=r["peak"],
        serverCpu=s["cpu"],
        driverCpu=s["client"],
        cpuMsPerOp=1000 * totalCPU / s["n"],
        sent=seen.get("sent"),
        seen=seen.get("received"),
        peer95=seen.get("p95"),
        peer99=seen.get("p99"),
        settled=p["settlements"],
        mapCount=p["maps"],
        quests=p["quests"],
        sold=econ.get("sold"),
        failure=s["failure"],
        exit=s["exits"],
        retry=s["retry"],
        postPending=a["pending"],
        fault="|".join(p["bad"]) or "ok",
        at=round2((d / "ticks").stat().st_mtime),
        path=str(d),
    )
    return {k: round2(v) for k, v in g.items()}


def export(rows, path):
    if not rows:
        return
    with open(path, "w") as f:
        w = csv.DictWriter(f, list(rows[0]))
        w.writeheader()
        w.writerows(rows)


def rows():
    for p in [Path("."), Path("worldbench")]:
        for d in p.glob("N*0jp"):
            if all((d / (k + ".json")).exists() for k in ("proof", "score", "debt", "run-config")):
                yield one(d)


if __name__ == "__main__":
    cols = os.getenv(
        "COLS",
        "name players channels hosts ops core95 kill95 spike pickup95 town95 position95 peer95 rel95 relPeak clears planned peak fault",
    ).split()
    print(*cols)
    allrows = sorted(rows(), key=lambda d: d["at"])
    for r in allrows:
        if len(sys.argv) == 1 or r["name"] in sys.argv[1:]:
            print(*(r[k] if r[k] != None else "-" for k in cols))
    export(allrows, "confirmed.csv")
