"""Validate selected cases and export small, non-identifying cross-run comparisons."""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import re
import statistics
import sys
from collections import defaultdict
from pathlib import Path

from replay import PVF_SHA, require

sys.path.insert(0, str(Path(__file__).resolve().parent / "harness"))
from portfolio import single  # noqa: E402
from series import important  # noqa: E402

# Each series uses the same arrivals and client. Each arm fixes the exact build
# and settings. Use separate series to explore different offered loads.
FIXED = """sample players channels fixture market bossLast spread killMs tempo readbuffer seconds
         planned walkPlan driver seedHash seedFiles pvf""".split()
ARM = """tag model F1 hosts file common home distinct sharePvf gc width ratio reads
       native buildHash optionsHash""".split()
RATES = """coreRate within50Rate within100Rate within250Rate within1000Rate networkRate clearPct core50 core95 core99 pctOver250 pctOver1000
        kill95 pickup95 dungeon95 tower95 town95 card95 buy95 quest95 select95 spike
        p95ByPlayer pctPeopleOver250 wait95Lb end95Lb partyKill partyPickup peer95 peerPlan95Lb peerPlan99Lb rel95 rel99 relEnd relTail
        live95 liveEnd peak medianRss peakAll serverCpu driverCpu""".split()
RAW = """sample sqliteHits sqliteWaitHits series arm name tag players channels hosts model F1 gc width ratio file common home
      distinct sharePvf reads native nativeProbe panel loot fixture market bossLast spread killMs tempo readbuffer
      seconds planned clears clearPct networkRate critical coreRate core50 core95 core99
      channelFast95 channelSlow95 channelMinDone channelMaxDone
      within50Rate within100Rate within250Rate within1000Rate p95ByPlayer pctPeopleOver250
      start wait95Lb end95Lb postSec startedCore crossed coreOver250 pctOver250 pctOver1000 corePeople playersOver250
      kill95 kill99 pickup95 pickup99 tower95 dungeon95 town95 card95 quest95 buy95 select95
      early spike partyKill partyPickup peer95 peer99 peerPlan95Lb peerPlan99Lb peerUnissued
      walkDone walkPlan seen sent relN rel95 rel99 relEnd relPeak relOver2s relTail live95
      live99 liveEnd liveTail peak medianRss peakAll serverCpu driverCpu rx tx frames
      moveShare windowSlipMs pressure swapin retry failure exit postPending fault refunds
      sweeps sold settled mapCount quests matched recorded credit itemsVerified goodsEligible
      goods95 pvf driver seedHash seedFiles buildHash optionsHash evidenceHash""".split()
FILES = """case proof result score stats summary policy-audit debt demand series fact-audit
          party-audit peer-delay refund-audit""".split()


def digest(items):
    return hashlib.sha256(json.dumps(items, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def export(path, rows, fields):
    with path.open("x", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=fields, lineterminator="\n")
        writer.writeheader()
        for row in rows:
            writer.writerow({k: row[k] for k in fields})


def deliveries(policy, clocks, debt):
    """Join independently calculated age and queue statistics per subscriber."""
    result = []
    groups = {"Reliable", "LiveOnly", "All"}
    keys = set(debt) - groups
    require(keys == {k for k in clocks if not k.startswith("_")}, "Subscription list mismatch")
    for k in sorted(keys):
        item = debt[k]
        n, p95, p99, unsettled = clocks[k]
        require(k in policy and policy[k] in ("Reliable", "LiveOnly"), "Missing delivery policy")
        require((n, unsettled) == (item["n"], item["atEnd"]), "Subscriber count mismatch: " + k)
        result.append(
            dict(
                subscriber=k,
                policy=policy[k],
                p95=p95,
                p99=p99,
                **{
                    key: item[key]
                    for key in ("n", "atEnd", "peak", "over1s", "over2s", "tailMs", "areaMean")
                },
            )
        )
    for group in groups & set(debt):
        selected = [r for r in result if group == "All" or group == r["policy"]]
        for metric in ("n", "atEnd", "over1s", "over2s"):
            require(
                sum(r[metric] for r in selected) == debt[group][metric],
                "Delivery total mismatch: " + group,
            )
    return result


def actions(latency, counts, row, within):
    """Check player action totals against independently grouped latency measurements."""
    keys = {k for k in latency if not k.startswith("_")}
    require(keys == set(counts), "Different sets of recorded actions")
    results = []
    for key in sorted(keys):
        require(re.fullmatch(r"[a-zA-Z][a-zA-Z0-9._-]*", key), "Unexpected action name")
        n, p50, p95, p99, slow, late = latency[key]
        c = counts[key]
        require(
            c["started"] == n and 0 <= c["within100"] <= c["within250"] <= c["completed"] <= n,
            f"Invalid action counts for {key}",
        )
        require(
            0 <= slow <= late <= n - c["within250"] and late >= c["completed"] - c["within250"],
            f"Invalid action tail for {key}",
        )
        results.append(
            dict(
                action=key,
                critical=int(key in important),
                **c,
                crossed=n - c["completed"],
                p50=p50,
                p95=p95,
                p99=p99,
                over250=late,
                over1000=slow,
            )
        )
    main = [r for r in results if r["critical"]]
    for key, total in (
        ("started", row["startedCore"]),
        ("completed", row["critical"]),
        ("crossed", row["crossed"]),
        ("over250", row["coreOver250"]),
        ("within100", within["100"]),
        ("within250", within["250"]),
    ):
        require(sum(r[key] for r in main) == total, "Inconsistent action totals for " + key)
    return results


def confirm_native(setting, log):
    probes = re.findall(r"^SQLite memory reporting ([01]) result (-?\d+) reported (\d+)$", log, re.M)
    require(len(probes) == 1, "Expected one SQLite allocator probe")
    mode, status, reported = probes[0]
    require(
        mode == str(setting) and status == "0" and (int(reported) > 0) == (mode == "1"),
        "SQLite memory counter setting did not take effect",
    )
    return int(reported)


def verify_request(recorded, requested):
    """Permit a short catalog of labels, but never silently relabel different options."""
    for key, value in requested.items():
        if key not in ("arm", "series", "skip"):
            require(
                key in recorded and recorded[key] == value,
                f"{requested['label']} did not run with the requested {key}",
            )


def measured(directory, case):
    label = case["label"]
    sources = [
        d
        for parent in (directory, directory / "worldbench")
        for d in parent.glob(f"N*C*On{label}0jp")
        if d.is_dir()
    ]
    require(len(sources) == 1, f"{label} needs exactly one on-disk run")
    run = sources[0]
    row = single(run)
    require(
        row["name"] == label and row["market"] == 1 and row["bossLast"] == 1,
        f"Not an audited market run: {label}",
    )
    meta = json.loads((run / "case.json").read_text())
    result = json.loads((run / "result.json").read_text())
    cfg = meta["case"]
    opts = meta["options"]
    verify_request(cfg, case)
    row.update(native=opts.get("LAB_MEMSTATUS"), nativeProbe=None)
    if row["native"] is not None:
        row["nativeProbe"] = confirm_native(row["native"], (run / "host.log").read_text())
    require(result["sha256"] == PVF_SHA, f"Mismatched PVF for {label}")
    require(row["critical"] + row["crossed"] == row["startedCore"], f"Window mismatch for {label}")
    require(
        0 < row["clears"] <= row["planned"] and row["refunds"] == 0, f"Incomplete audit for {label}"
    )
    files = list(FILES)
    row.update(sample=int(bool(cfg.get("sample"))), sqliteHits=None, sqliteWaitHits=None)
    if row["sample"]:
        files.append("native-counts")
        profile = json.loads((run / "native-counts.json").read_text())
        require(
            not profile["unparsed"] and profile["samples"].get("sql", 0) > 0, "Invalid native samples"
        )
        row.update(
            sqliteHits=profile["samples"]["sql"], sqliteWaitHits=profile["samples"].get("sqliteWait", 0)
        )
    else:
        require(
            not (run / "native.sample").exists() and not (run / "alloc.nettrace").exists(),
            "Unexpected diagnostic trace",
        )
    if row["hosts"] > 1:
        files.append("host-audit")
    if row["distinct"]:
        files.append("distinct-audit")
    if row["fixture"] in ("goods", "rich"):
        files.append("rich-audit")
    if row["fixture"] == "goods":
        files.append("goods-audit")
    if "tempo" in cfg:
        files.append("traffic")
    checksums = {k: hashlib.sha256((run / (k + ".json")).read_bytes()).hexdigest() for k in files}
    series = json.loads((run / "series.json").read_text())
    within = series.get("within")
    if within is not None:
        require(
            0 <= within["50"] <= within["100"] <= within["250"] <= within["1000"] <= row["critical"],
            "Invalid budget counts",
        )
        for k in (100, 250):
            require(
                sum(x["within" + str(k)] for x in series["byTime"]) == within[str(k)],
                "Inconsistent time series",
            )
    for limit in (50, 100, 250, 1000):
        row[f"within{limit}Rate"] = (
            None if within is None else round(within[str(limit)] / row["seconds"], 4)
        )
    row.update(
        pctPeopleOver250=round(100 * row["playersOver250"] / row["corePeople"], 4),
        series=case.get("series", label),
        arm=case.get("arm", cfg["tag"]),
        tag=cfg["tag"],
        clearPct=round(100 * row["clears"] / row["planned"], 3),
        pvf=result["sha256"],
        seedFiles=digest(meta["seed"]),
        optionsHash=digest(opts),
        evidenceHash=digest(checksums),
        panel=opts.get("LAB_PANEL", 0),
        loot=opts.get("LAB_ROOM_LOOT", 0),
    )
    audit = json.loads((run / "policy-audit.json").read_text())
    row["actions"] = (
        actions(audit["latency"], series["byAction"], row, within) if "byAction" in series else []
    )
    row["subscribers"] = deliveries(
        json.loads((Path(__file__).resolve().parent / "harness/subscriber-policies.json").read_text()),
        audit["events"],
        json.loads((run / "debt.json").read_text()),
    )
    row["questAudit"] = None
    if row["fixture"] in ("rich", "goods"):
        kills = json.loads((run / "rich-audit.json").read_text())
        check = dict(
            killActors=kills["actors"],
            credited=kills["progress"],
            kills=kills["succeeded"],
            killMismatch=kills["mismatch"],
            wrongTarget=kills["wrongTarget"],
        )
        if row["fixture"] == "goods":
            goods = json.loads((run / "goods-audit.json").read_text())
            require(
                goods["active"] == goods["eligible"] + goods["pending1"] + goods["pending2"],
                "Unexpected collection counts",
            )
            check.update(goods)
        row["questAudit"] = check
    row["periods"] = series["byTime"]
    channels = row["perChannel"] = series.get("byChannel", [])
    if channels:
        require(
            len(channels) == row["channels"]
            and {ch["channel"] for ch in channels} == set(range(row["channels"])),
            "Channel mismatch",
        )
        for key, total in (
            ("started", row["startedCore"]),
            ("completed", row["critical"]),
            ("clears", row["clears"]),
            ("within100", within["100"]),
            ("within250", within["250"]),
        ):
            require(sum(ch[key] for ch in channels) == total, "Channel counts do not match " + key)
        valid = [ch["p95"] for ch in channels if ch["started"]]
        row.update(
            channelFast95=min(valid),
            channelSlow95=max(valid),
            channelMinDone=min(ch["completed"] for ch in channels),
            channelMaxDone=max(ch["completed"] for ch in channels),
        )
    else:
        row.update(channelFast95=None, channelSlow95=None, channelMinDone=None, channelMaxDone=None)
    return row


def summarize(rows):
    series = defaultdict(list)
    arms = defaultdict(list)
    for row in rows:
        series[row["series"]].append(row)
        arms[(row["series"], row["arm"])].append(row)
    for label, group in series.items():
        for key in FIXED:
            require(len({r[key] for r in group}) == 1, f"{label} has inconsistent {key}")
    out = []
    for (label, arm), group in arms.items():
        for key in ARM:
            require(len({r[key] for r in group}) == 1, f"{label}/{arm} has inconsistent {key}")
        summary = dict(
            series=label,
            arm=arm,
            n=len(group),
            runs=" ".join(x["name"] for x in group),
            swapoutRuns=sum((x["pressure"] or 0) > 0 for x in group),
        )
        for key in RATES:
            values = [r[key] for r in group]
            if None in values:
                summary[key] = None
            else:
                summary[key] = round(statistics.median(values), 3)
        for key in ("coreRate", "core95", "core99", "clearPct", "peerPlan95Lb", "rel95", "peak"):
            summary[key + "Min"] = min(x[key] for x in group)
            summary[key + "Max"] = max(x[key] for x in group)
        out.append(summary)
    return out


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("root", type=Path, help="The lab directory printed by replay.py")
    cli.add_argument("--plan", type=Path)
    cli.add_argument("--out", type=Path, required=True, help="New output directory")
    args = cli.parse_args()
    require(__debug__, "Assertions must be enabled")
    plan = json.loads((args.plan or args.root / "plan.json").read_text())
    require(plan and len({x["label"] for x in plan}) == len(plan), "Empty or duplicate case list")
    for x in plan:
        for key in ("label", "arm", "tag", "series"):
            require(re.fullmatch(r"[A-Za-z][A-Za-z0-9._-]*", x.get(key, "none")), f"Invalid {key}")
    rows = [measured(args.root, case) for case in plan]
    summary = summarize(rows)
    args.out.mkdir(parents=True, exist_ok=False)
    export(args.out / "runs.csv", rows, RAW)
    periods = [
        {"series": r["series"], "arm": r["arm"], "name": r["name"], **period}
        for r in rows
        for period in r["periods"]
    ]
    export(args.out / "periods.csv", periods, list(dict.fromkeys(k for p in periods for k in p)))
    channels = [
        {
            "series": r["series"],
            "arm": r["arm"],
            "name": r["name"],
            "owner": ch["channel"] % r["hosts"],
            **ch,
        }
        for r in rows
        for ch in r["perChannel"]
    ]
    if channels:
        export(args.out / "channels.csv", channels, list(channels[0]))
    quests = [
        {"series": r["series"], "arm": r["arm"], "name": r["name"], **r["questAudit"]}
        for r in rows
        if r["questAudit"] is not None
    ]
    if quests:
        fields = list(dict.fromkeys(k for q in quests for k in q))
        export(args.out / "quests.csv", [{k: q.get(k) for k in fields} for q in quests], fields)
    by_action = [
        {"series": r["series"], "arm": r["arm"], "name": r["name"], **a}
        for r in rows
        for a in r["actions"]
    ]
    if by_action:
        require(all(r["actions"] for r in rows), "Action detail is missing for part of the batch")
        export(args.out / "actions.csv", by_action, list(by_action[0]))
    subscribers = [
        {"series": r["series"], "arm": r["arm"], "name": r["name"], **sub}
        for r in rows
        for sub in r["subscribers"]
    ]
    if subscribers:
        export(args.out / "subscribers.csv", subscribers, list(subscribers[0]))
    export(args.out / "medians.csv", summary, list(summary[0]))
    print(f"Audited {len(rows)} runs across {len(summary)} configurations")


if __name__ == "__main__":
    main()
