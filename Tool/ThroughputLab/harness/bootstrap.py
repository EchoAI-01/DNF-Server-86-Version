"""Local disposable fixtures only. Generate items from fields, never copy a player's database."""

import json
import shutil
import sqlite3
import struct
from pathlib import Path

base = Path("Bootstrap0jp")
assert (base / "result.json").exists()
assert len(json.loads((base / "accounts.json").read_text())) == 80
dest = Path("Pool")
assert not dest.exists()
(dest / "Data").mkdir(mode=0o700, parents=True)
shutil.copyfile(base / "accounts.json", dest / "accounts.json")
db = sqlite3.connect(dest / "Data/test.db")
with sqlite3.connect((base / "server/Data/test.db").resolve().as_uri() + "?mode=ro", uri=True) as orig:
    orig.backup(db)
db.execute("pragma foreign_keys=on")
chars = db.execute(
    "select character_id,account_id,name from characters order by character_id"
).fetchall()
assert len(chars) == 160
for cid, aid, name in chars:
    assert name.startswith("Ct%03dz" % (aid - 1))
    role = (aid - 1) % 20
    lv, xp = (86, 1046561640) if role in (8, 9) else (6, 10000) if role < 8 or role >= 16 else (1, 0)
    db.execute(
        "update characters set exp=?,level=?,highest_level=?,tutorial_completed=1 where character_id=?",
        (xp, lv, lv, cid),
    )
    if role < 8:
        db.executemany(
            "insert or replace into character_invisible_flags values(?,?,1)",
            [(cid, j) for j in range(1770, 1782)],
        )
    if role in (16, 17):
        core = bytearray(82)
        struct.pack_into("<Bii", core, 0, 3, 3151, 100)
        core[21:25] = bytes([255]) * 4
        core[66] = 255
        uid = db.execute("insert into items(item_core) values(?)", (core,)).lastrowid
        db.execute(
            "insert into item_slots values('character',?,0,121,'template',3151,?,100)", (cid, uid)
        )
        db.execute(
            "insert or replace into account_premiums(account_id,premium_type,end_time)values(?,8,2000000000)",
            (aid,),
        )
    if role >= 16:
        db.execute("update character_stats set carried_gold=900000 where character_id=?", (cid,))
if db.execute(
    "select 1 from sqlite_master where type='table' and name='character_skill_revisions'"
).fetchone():
    # Schema 109 counts skill edits; the role setup above is not a player's edit.
    db.execute("delete from character_skill_revisions")
db.commit()
expected = {
    "accounts": 80,
    "characters": 160,
    "items": 648,
    "item_slots": 648,
    "character_active_quests": 0,
    "character_skills": 1920,
    "character_invisible_flags": 384,
}
for table, count in expected.items():
    actual = db.execute("select count(*) from " + table).fetchone()[0]
    print(table, actual)
    assert actual == count, (table, actual, count)
assert not db.execute("pragma foreign_key_check").fetchall()
assert db.execute("pragma integrity_check").fetchall() == [("ok",)]
db.execute("pragma wal_checkpoint(truncate)")
db.close()
