"""Synthetic fitted PvE characters. Change only the 8 active dungeon characters per 20 accounts."""

import hashlib
import shutil
import sqlite3
import struct
import sys
from pathlib import Path

templates = [10006621, 10149508, 3156, 3151, 3142, 3027, 3028, 3030]
for raw in sys.argv[1:]:
    n = int(raw)
    base = Path(f"seed{n}")
    seed = Path(f"rich{n}")
    (seed / "Data").mkdir(mode=0o700, parents=True)
    shutil.copyfile(base / "accounts.json", seed / "accounts.json")
    src = sqlite3.connect(
        (base / "Data/test.db").resolve().as_uri()
        + ("?mode=ro" if (base / "Data/test.db-wal").exists() else "?mode=ro&immutable=1"),
        uri=True,
    )
    db = sqlite3.connect(seed / "Data/test.db")
    src.backup(db)
    src.close()
    db.execute("pragma foreign_keys=on")
    original = db.execute(
        "select i.item_core from items i join item_slots s on i.item_uid=s.core_uid where s.id=3151 and s.kind='template' and s.list_type=0 limit 1"
    ).fetchone()[0]
    assert original[0] == 3 and len(original) == 82
    rows = db.execute(
        "select account_id,character_id from characters where (account_id-1)%20<8 and slot_index=0"
    ).fetchall()
    assert len(rows) == n * 8 // 20
    for acc, ch in rows:
        active = [1780 if (acc - 1) % 20 in (4, 5) else 1776, 181]
        for slot, q in enumerate(active):
            db.execute(
                "insert into character_active_quests(character_id,slot,quest_id,trigger_value) values(?,?,?,1)",
                (ch, slot, q),
            )
            db.execute(
                "insert into character_quest_acceptance_times(character_id,slot,accepted_at_ticks) values(?,?,?)",
                (ch, slot, 638950000000000000),
            )
        for slot, item in enumerate(templates, 122):
            core = original[:1] + struct.pack("<II", item, 1) + original[9:]
            uid = db.execute("insert into items(item_core) values(?)", (core,)).lastrowid
            db.execute(
                "insert into item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count) values('character',?,0,?,'template',?,?,1)",
                (ch, slot, item, uid),
            )
    db.commit()
    assert not db.execute("pragma foreign_key_check").fetchall()
    assert db.execute("pragma integrity_check").fetchall() == [("ok",)]
    db.close()
    print(seed, n, len(rows), hashlib.sha256((seed / "Data/test.db").read_bytes()).hexdigest())
