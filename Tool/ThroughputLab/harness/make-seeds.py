import json
import sqlite3
import sys
from pathlib import Path

src = sqlite3.connect("file:Pool/Data/test.db?mode=ro&immutable=1", uri=True)
src.row_factory = sqlite3.Row
acc = json.load(open("Pool/accounts.json"))
tables = "accounts characters items item_slots account_premiums character_condition character_container_state character_expert_job character_invisible_flags character_pvp_record character_pvp_skill_state character_skills character_settings character_stats".split()
for n in map(int, sys.argv[1:]):
    assert n >= 80 and n % 80 == 0 and 2 * n < 65535
    p = Path("seed" + str(n))
    (p / "Data").mkdir(parents=True, exist_ok=False)
    db = sqlite3.connect(p / "Data/test.db")
    src.backup(db)
    db.execute("pragma foreign_keys=on")
    for g in range(1, n // 80):
        for t in tables:
            cols = [r[1] for r in db.execute(f"pragma table_info({t})")]
            rows = []
            for x in src.execute(f"select {','.join(cols)} from {t}"):
                d = dict(x)
                for k, step in [
                    ("account_id", 80),
                    ("character_id", 160),
                    ("owner_id", 160),
                    ("item_uid", 648),
                    ("core_uid", 648),
                ]:
                    if k in d:
                        d[k] += step * g
                if t == "item_slots" and d["kind"] == "world":
                    d["id"] = d["core_uid"]
                if t == "accounts":
                    d["m_id"] = "benchuser%03d" % (d["account_id"] - 1)
                if t == "characters":
                    d["name"] = "Ct%03dz%s" % (d["account_id"] - 1, d["name"].split("z")[-1])
                rows.append(tuple(d.values()))
            db.executemany(
                f"insert into {t} ({','.join(cols)}) values ({','.join('?' * len(cols))})", rows
            )
    assert src.execute("select count(*) from character_skill_revisions").fetchone()[0] == 0
    db.execute("delete from character_skill_revisions")
    db.commit()
    assert not db.execute("pragma foreign_key_check").fetchall()
    assert db.execute("pragma integrity_check").fetchone()[0] == "ok"
    assert db.execute("select count(*) from characters").fetchone()[0] == 2 * n
    db.close()
    (p / "accounts.json").write_text(
        json.dumps([dict(acc[i % 80], LoginId="benchuser%03d" % i) for i in range(n)])
    )
    print(n, flush=True)
