"""Generate item-positive quests on top of the active and unrelated monster quests."""

import shutil
import sqlite3
import struct
import sys
from pathlib import Path

from factcheck import db

for arg in sys.argv[1:]:
    n = int(arg)
    src = Path("rich" + str(n))
    dest = Path("goods" + str(n))
    assert not dest.exists()
    (dest / "Data").mkdir(mode=0o700, parents=True)
    shutil.copyfile(src / "accounts.json", dest / "accounts.json")
    c = sqlite3.connect(dest / "Data/test.db")
    base = db(src / "Data/test.db")
    base.backup(c)
    base.close()
    c.execute("pragma foreign_keys=on")
    people = [
        i for (i,) in c.execute("select character_id from character_active_quests where quest_id=181")
    ]
    assert len(people) == n * 8 // 20
    # PVF #1880 requires 100 × 3036, 5 × 3027 and 5 × 3151. Each starts two units short.
    c.execute("UPDATE character_active_quests SET quest_id=1880,trigger_value=2 WHERE quest_id=181")
    for ch in people:
        slots = list(
            c.execute(
                "select s.id,core_uid,item_core from item_slots s join items on core_uid=item_uid where s.owner_scope='character' and s.owner_id=? and list_type=0 and kind='template' and id in(3027,3151)",
                (ch,),
            )
        )
        assert len(slots) == 2
        for item, uid, core in slots:
            c.execute(
                "update items set item_core=? where item_uid=?",
                (core[:5] + struct.pack("<i", 4) + core[9:], uid),
            )
            c.execute("update item_slots set count=4 where core_uid=?", (uid,))
        # Blue cube fragments use the account's SharedMaterial list, not the
        # virtual client slot 357. The persisted slot index is the catalog index 3.
        (account,) = c.execute(
            "SELECT account_id FROM characters WHERE character_id=?", (ch,)
        ).fetchone()
        b = slots[0][2]
        uid = c.execute(
            "INSERT INTO items(item_core) VALUES(?)", (struct.pack("<Bii", 11, 3036, 100) + b[9:],)
        ).lastrowid
        c.execute(
            "insert into item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count) values('account',?,240,3,'template',3036,?,100)",
            (account, uid),
        )
    c.commit()
    assert not c.execute("PRAGMA foreign_key_check").fetchall()
    assert c.execute("PRAGMA integrity_check").fetchone() == ("ok",)
    c.execute("PRAGMA wal_checkpoint(truncate)")
    c.close()
    print(n, len(people))
