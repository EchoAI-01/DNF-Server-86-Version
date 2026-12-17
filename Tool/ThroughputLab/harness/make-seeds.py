import json
import sqlite3
import sys
from pathlib import Path

src = sqlite3.connect("file:Pool/Data/test.db?mode=ro&immutable=1", uri=True)
src.row_factory = sqlite3.Row
acc = json.load(open("Pool/accounts.json"))
tables = "accounts characters items item_slots account_premiums character_condition character_container_state character_expert_job character_invisible_flags character_pvp_record character_pvp_skill_state character_skills character_settings character_stats".split()


def trim(db, n):
    """Keep the first n bootstrap accounts, so audits that count the seed see only the players."""
    db.execute("create temp table gone(id integer primary key)")
    db.execute("insert into temp.gone select character_id from characters where account_id > ?", (n,))
    owned = [
        (table, column)
        for (table,) in db.execute("select name from sqlite_master where type='table'")
        for column in ("character_id", "account_id")
        if table not in ("characters", "accounts")
        and column in [r[1] for r in db.execute(f'pragma table_info("{table}")')]
    ]
    for table, column in owned:
        if column == "character_id":
            db.execute(f'delete from "{table}" where character_id in (select id from temp.gone)')
        else:
            db.execute(f'delete from "{table}" where account_id > ?', (n,))
    assert not db.execute("select 1 from item_slots where owner_scope<>'character'").fetchone()
    db.execute("delete from item_slots where owner_id in (select id from temp.gone)")
    db.execute("delete from items where item_uid not in (select core_uid from item_slots)")
    db.execute("delete from characters where account_id > ?", (n,))
    db.execute("delete from accounts where account_id > ?", (n,))
    db.execute("drop table temp.gone")


revisions = src.execute(
    "select 1 from sqlite_master where type='table' and name='character_skill_revisions'"
).fetchone()
for n in map(int, sys.argv[1:]):
    # Copies whole blocks of 80 bootstrap accounts, then trims the last block down to n.
    assert n >= 20 and n % 20 == 0 and 2 * n < 65535
    p = Path("seed" + str(n))
    (p / "Data").mkdir(parents=True, exist_ok=False)
    db = sqlite3.connect(p / "Data/test.db")
    src.backup(db)
    db.execute("pragma foreign_keys=on")
    for g in range(1, -(-n // 80)):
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
    if revisions:
        assert src.execute("select count(*) from character_skill_revisions").fetchone()[0] == 0
        db.execute("delete from character_skill_revisions")
    if n % 80:
        trim(db, n)
    db.commit()
    assert not db.execute("pragma foreign_key_check").fetchall()
    assert db.execute("pragma integrity_check").fetchone()[0] == "ok"
    assert db.execute("select count(*) from characters").fetchone()[0] == 2 * n
    assert db.execute("select count(*) from accounts").fetchone()[0] == n
    db.close()
    (p / "accounts.json").write_text(
        json.dumps([dict(acc[i % 80], LoginId="benchuser%03d" % i) for i in range(n)])
    )
    print(n, flush=True)
