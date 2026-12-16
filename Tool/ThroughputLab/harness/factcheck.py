"""Reconcile observed protocol facts with settled databases, off the clock.
The inventory comparison is a lower bound: cards and separate rewards can add items.
No identifier from a credential or raw frame is logged.
"""

import json
import re
import sqlite3
import struct
import sys
from collections import Counter
from pathlib import Path

root = Path(__file__).resolve().parent


def load(p):
    return json.loads(p.read_text())


def db(path):
    assert path.is_file()
    return sqlite3.connect(
        path.resolve().as_uri()
        + ("?mode=ro" if Path(str(path) + "-wal").exists() else "?mode=ro&immutable=1"),
        uri=True,
    )


def stats(c, shard=0, total=1):
    query = "select account_id,character_id,level,exp,carried_gold from characters join character_stats using(character_id) where slot_index=0"
    return {
        a - 1: (cid, l, e, g)
        for a, cid, l, e, g in c.execute(query)
        if ((a - 1) // 20) % total == shard
    }


def items(c, active):
    data = Counter()
    bad = Counter()
    missing = c.execute(
        "select count(*) from items i left join item_slots s on s.core_uid=i.item_uid where s.core_uid is null"
    ).fetchone()[0]
    conflicts = c.execute("select count(*)-count(distinct core_uid) from item_slots").fetchone()[0]
    if missing:
        bad["orphan"] = missing
    if conflicts:
        bad["duplicateOwner"] = conflicts
    checked = 0
    for scope, owner, group, slot, kind, code, uid, count, b in c.execute(
        "select owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count,item_core from item_slots left join items on core_uid=item_uid"
    ):
        if b is None or len(b) != 82:
            bad["invalidBody"] += 1
            continue
        item, num = struct.unpack_from("<ii", b, 1)
        if kind == "template":
            if (item, num) != (code, count):
                bad["stack"] += 1
        elif kind == "world":
            if count != 1 or code != uid:
                bad["world"] += 1
        else:
            bad["unknown"] += 1
        checked += 1
        if scope == "character" and group in (0, 7) and owner in active:
            # Main slots 140..176 overlap Pet. Equipment uses a non-stack instance value
            # in the drop and item core. Compare it, not just the slot and item code.
            if kind == "world":
                if not (group == 0 and 9 <= slot <= 64 or group == 7 and 140 <= slot <= 188):
                    bad["worldSlot"] += 1
                data[owner, slot, item, num] += 1
            else:
                data[owner, slot, item, None] += count
    return data, checked, bad


def audit(d, debug=False):
    cfg = load(d / "run-config.json")
    f = load(d / "summary.json")
    n = f["n"]
    world = int(cfg.get("LAB_HOSTS", 1))
    multi = "LAB_HOSTS" in cfg
    total = 1 if cfg.get("LAB_ONE_FILE") == "1" else world
    fixture = cfg.get("FIXTURE", "seed")
    c = db(root / (fixture + str(n)) / "Data/test.db")
    before = stats(c)
    assert len(before) == n
    actor = {i: a[0] for i, a in before.items()}
    {v: i for i, v in actor.items()}
    active = {cid for i, cid in actor.items() if i % 20 < 8}
    initial, _, initBad = items(c, active)
    c.close()
    assert not initBad, initBad
    wire = {
        int(i): int(uid)
        for i, uid in re.findall(r"^ready (\d+) (\d+)$", (d / "client.log").read_text(), re.M)
    }
    assert len(wire) == n
    kills = Counter()
    rank = Counter()
    rewards = Counter()
    overlap = []
    receivedGold = Counter()
    actions = Counter()
    exceptions = Counter()
    problems = Counter()
    for line in (d / "actors.tsv").read_text().splitlines():
        kind, *info = line.split()
        a = list(map(int, info))
        i = a[0]
        assert i % 20 <= 6
        group = [i, i + 1] if i % 20 == 6 else [i]
        actions[kind] += 1
        if kind == "K":
            _, dun, mob, t, *after = a
            rank[t] += 1
            if after == [1]:
                exceptions["suppressed"] += 1
                continue
            if t <= 3:
                for j in group:
                    kills[actor[j], dun, mob, t] += 1
            elif t != 8:
                problems["type"] += 1
        elif kind == "P":
            _, drop, item, raw, receiver, slot, gold = a
            targets = [j for j in group if wire[j] == receiver]
            if len(targets) != 1:
                problems["wrongReceiver"] += 1
                continue
            cid = actor[targets[0]]
            if slot == -1:
                if gold < 0:
                    problems["negativeGold"] += 1
                receivedGold[cid] += gold
                exceptions["goldPackets"] += 1
            elif slot == 0:
                exceptions["special"] += 1
            else:
                if 140 <= slot <= 188:
                    overlap.append((cid, slot, item, raw))
                elif 9 <= slot <= 64:
                    rewards[cid, slot, item, raw] += 1
                elif raw < 1:
                    problems["quantity"] += 1
                    continue
                else:
                    rewards[cid, slot, item, None] += raw
                exceptions["inventoryPackets"] += 1
        else:
            raise ValueError(kind)
    evidence = Counter()
    bag = Counter()
    post = {}
    levels = []
    completions = Counter()
    slotCount = 0
    for k in range(total):
        c = db(d / (f"server{k}" if multi else "server") / "Data/test.db")
        current = stats(c, k, total)
        assert not post.keys() & current.keys()
        post.update(current)
        valid = {a[0] for a in current.values()}
        contents, count, err = items(c, valid & active)
        slotCount += count
        problems.update(err)
        bag.update(contents)
        for ty, data in c.execute(
            "select event_type,payload_json from domain_events where event_type in ('character.monster-defeated','character.dungeon-completed','character.level-changed') order by sequence"
        ):
            v = json.loads(data)
            cid = v["CharacterId"]["Value"]
            if cid not in valid:
                problems["eventShard"] += 1
            if ty == "character.monster-defeated":
                evidence[cid, v["DungeonId"], v["MonsterId"], v["Rank"]] += 1
            if ty == "character.dungeon-completed":
                completions[cid, v["DungeonId"]] += 1
            if ty == "character.level-changed":
                levels.append((cid, v["Before"], v["After"]))
        c.close()
    assert before.keys() == post.keys()
    expected = Counter()
    for line in (d / "events.jsonl").open():
        item = json.loads(line)
        if (
            item.get("kind") == "Network"
            and item["phase"] in ("measure", "drain")
            and item["outcome"] == "success"
            and item["action"] == "free-card"
        ):
            i = item["i"]
            expected[actor[i], 145 if i % 20 in (4, 5) else 144] += 1
    states = {v[0]: v[1] for v in before.values()}
    for cid, a, b in levels:
        if states[cid] != a or b <= a:
            problems["levelChain"] += 1
        states[cid] = b
    lower = Counter()
    for i, (cid, l, e, g) in post.items():
        if cid != actor[i] or l != states[cid]:
            problems["level"] += 1
        if cid in active:
            if e < before[i][2] or (any(completions[cid, t] for t in (144, 145)) and e == before[i][2]):
                problems["xp"] += 1
            if g - before[i][3] < receivedGold[cid]:
                lower[cid] = receivedGold[cid] - (g - before[i][3])
    for cid, slot, item, raw in overlap:
        # The response has a wire index but no list type. A pet equipment pickup
        # must match the full world instance, otherwise require the stack in Main.
        if bag[cid, slot, item, raw]:
            rewards[cid, slot, item, raw] += 1
            exceptions["petEquipment"] += 1
        elif raw < 1:
            problems["quantity"] += 1
        else:
            rewards[cid, slot, item, None] += raw
    deficit = (rewards + initial) - bag
    for k, v in {
        "missingKills": sum((kills - evidence).values()),
        "extraKills": sum((evidence - kills).values()),
        "completions": sum((expected - completions).values()) + sum((completions - expected).values()),
        "goldLowerBound": len(lower),
        "slotLowerBound": len(deficit),
        "pickupCount": abs(actions["P"] - f["Pickups"]),
    }.items():
        if v:
            problems[k] += v
    summary = dict(
        actors=len(active),
        networkKills=actions["K"],
        rank=dict(rank),
        creditedKills=sum(evidence.values()),
        completed=sum(completions.values()),
        pickups=actions["P"],
        pickupType=dict(exceptions),
        slotsInspected=slotCount,
        levelEvents=len(levels),
        issues=dict(problems),
    )
    (d / "fact-audit.json").write_text(json.dumps(summary, indent=1))
    print(d.name, summary)
    if debug:
        print("kill", list((kills - evidence).items())[:3], list((evidence - kills).items())[:3])
        print(
            "items",
            [(key, q, bag[key]) for key, q in list(deficit.items())[:4]],
            "gold",
            list(lower.items())[:3],
        )
        print(
            "clears",
            list((expected - completions).items())[:4],
            list((completions - expected).items())[:3],
        )
    return not problems


if __name__ == "__main__":
    assert len(sys.argv) > 1
    sys.exit(int(not all(audit(Path(a), True) for a in sys.argv[1:])))
