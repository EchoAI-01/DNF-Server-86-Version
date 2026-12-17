import collections
import json
import sqlite3
import sys
from pathlib import Path


def read(db):
    c = sqlite3.connect(
        db.resolve().as_uri()
        + ("?mode=ro" if Path(str(db.resolve()) + "-wal").exists() else "?mode=ro&immutable=1"),
        uri=True,
    )
    data = {
        acc - 1: (gold, n)
        for acc, gold, n in c.execute("""SELECT account_id,carried_gold,IFNULL((SELECT SUM(i.count) FROM item_slots i WHERE i.owner_scope='character' AND i.owner_id=c.character_id AND i.list_type=0 AND i.kind='template' AND i.id=3151),0)
 FROM characters c JOIN character_stats g USING(character_id)
 WHERE (account_id-1)%20>=16 AND c.slot_index=0""")
    }
    c.close()
    return data


def audit(d):
    s = json.loads((d / "summary.json").read_text())
    n = s["n"]
    sales = collections.Counter()
    opened = collections.Counter()
    closed = collections.Counter()
    buys = collections.Counter()
    for line in open(d / "events.jsonl"):
        e = json.loads(line)
        i = e["i"]
        if e["action"] == "market" and e["type"] == "cycle":
            sales[i] += 1
        if e.get("outcome") == "success":
            if e["action"] == "buy":
                buys[i] += 1
            if e["action"] == "open-stall":
                opened[i] += 1
            if e["action"] == "close":
                closed[i] += 1
    seed = read(Path("seed" + str(n)) / "Data/test.db")
    hosts = int(json.loads((d / "run-config.json").read_text()).get("LAB_HOSTS", 1))
    if json.loads((d / "run-config.json").read_text()).get("LAB_ONE_FILE") == "1":
        hosts = 1
    final = {}
    for j in range(hosts):
        shard = read(
            d / "server/Data/test.db" if (d / "server").is_dir() else d / f"server{j}/Data/test.db"
        )
        for idx, balance in shard.items():
            if idx // 20 % hosts == j:
                final[idx] = balance
            else:
                assert seed[idx] == balance, (j, idx)
    bad = []
    for i in range(n):
        if i % 20 < 16:
            continue
        seller = i % 20 < 18
        j = i if seller else i - 2
        count = sales[j] * 2
        expect = (count * 99, -count) if seller else (-count * 100, count)
        actual = tuple(b - a for a, b in zip(seed[i], final[i]))
        if actual != expect or buys[j + 2] != count or opened[j] != sales[j] or closed[j] != sales[j]:
            bad.append((i, actual, expect))
    return {
        "stalls": sum(sales.values()),
        "sold": sum(buys.values()),
        "characters": len(seed),
        "mismatch": len(bad),
        "example": bad[:2],
    }


if __name__ == "__main__":
    for name in sys.argv[1:]:
        d = Path(name)
        print(name, audit(d))
