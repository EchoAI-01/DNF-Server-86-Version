"""Turns an upstream provisioning run into a seed: the same role levels and quest flags bootstrap.py gives ours.

Usage: upseed.py <provisioning run dir> <n>. Writes upseed<n>/Data/inventory.db and upseed<n>/accounts.json.
The client logged account i in as mId 10051+i, so roles follow i % 20 as in the driver. One provisioning run of
the largest size serves every size: accounts past n are deleted, and upstream's foreign keys cascade.
Private-store fixtures are left out: the upstream server has no private store, so runs use MARKET=0.
"""

import json
import shutil
import sqlite3
import sys
from pathlib import Path

src, n = Path(sys.argv[1]), int(sys.argv[2])
dest = Path("upseed" + str(n))
assert not dest.exists()
(dest / "Data").mkdir(parents=True)
with sqlite3.connect((src / "server/Data/inventory.db").resolve().as_uri() + "?mode=ro", uri=True) as orig:
    db = sqlite3.connect(dest / "Data/inventory.db")
    orig.backup(db)
db.execute("pragma foreign_keys=on")
keep = {str(10051 + i) for i in range(n)}
accounts = dict(db.execute("select m_id, account_id from accounts"))
assert keep <= set(accounts), (len(accounts), n)
db.executemany("delete from accounts where m_id=?", [(m,) for m in accounts if m not in keep])
accounts = {m: a for m, a in accounts.items() if m in keep}
made = 0
for i in range(n):
    role = i % 20
    chars = [
        cid
        for cid, name in db.execute(
            "select character_id, name from characters where account_id=? order by character_id",
            (accounts[str(10051 + i)],),
        )
    ]
    assert len(chars) == (6 if 8 <= role < 12 else 1), (i, chars)
    lv, xp = (86, 1046561640) if role in (8, 9) else (6, 10000) if role < 8 or role >= 16 else (1, 0)
    for cid in chars:
        db.execute("update characters set level=?, exp=? where character_id=?", (lv, xp, cid))
        if role < 8:
            # bootstrap.py marks quests 1770–1781 complete for the dungeon roles.
            db.executemany(
                "insert or replace into character_quest_completions(character_id, quest_id, completion_value)"
                " values(?,?,1)",
                [(cid, q) for q in range(1770, 1782)],
            )
        made += 1
db.commit()
assert made == db.execute("select count(*) from characters").fetchone()[0] == 2 * n
assert not db.execute("pragma foreign_key_check").fetchall()
assert db.execute("pragma integrity_check").fetchone()[0] == "ok"
db.execute("pragma wal_checkpoint(truncate)")
db.close()
provisioned = json.loads((src / "accounts.json").read_text())
(dest / "accounts.json").write_text(json.dumps(provisioned[:n]))
print(n, made, flush=True)
