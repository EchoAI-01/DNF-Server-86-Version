"""Build disjoint worlds from an *isolated copy* of the benchmark fixture.
Keep the original account and wire ID assignments. No production import path.
"""

import hashlib
import json
import sqlite3
import struct
from pathlib import Path


def split(directory: Path, k: int, hosts: int, n: int):
    assert (directory / "lab-only.flag").is_file() and not (directory / "all-ready").exists()
    assert 0 <= k < hosts <= 8 and n % (20 * hosts) == 0
    path = directory / f"server{k}" / "Data/test.db"
    assert path.is_file() and path.resolve().is_relative_to(directory.resolve())
    c = sqlite3.connect(path.resolve().as_uri() + "?mode=rw", uri=True)
    q = c.execute
    assert q("SELECT COUNT(*) FROM accounts WHERE m_id LIKE 'benchuser%'").fetchone() == (n,)
    assert q("SELECT COUNT(*) FROM accounts").fetchone() == (n,)
    assert q("SELECT COUNT(*) FROM characters").fetchone() == (n * 2,)
    # Only the exact, pre-seeded account material for quest 1880 is allowed.
    # Its owner id is an account. A character can have the same numeric id.
    seen = set()
    for scope, owner, kind, slot, item_kind, code, amount, data, account in q(
        "SELECT s.owner_scope,s.owner_id,s.list_type,s.slot_index,s.kind,s.id,s.count,i.item_core,a.account_id "
        "FROM item_slots s LEFT JOIN items i ON i.item_uid=s.core_uid "
        "LEFT JOIN accounts a ON a.account_id=s.owner_id WHERE owner_scope!='character'"
    ):
        assert (scope, kind, slot, item_kind, code, amount) == (
            "account",
            240,
            3,
            "template",
            3036,
            100,
        )
        assert owner == account and owner not in seen
        assert data and len(data) == 82 and struct.unpack_from("<Bii", data) == (11, 3036, 100)
        seen.add(owner)
    assert not q("SELECT 1 FROM domain_event_deliveries WHERE state!=1").fetchone()
    assert not q(
        "SELECT 1 FROM domain_events WHERE event_type!='inventory.contents-changed'"
    ).fetchone()
    # A character can have an inventory fact without an achievement delivery.
    # Attribute every initial fact from its own payload. Unknown formats must
    # fail before altering the disposable database.
    all_characters = {v for (v,) in q("SELECT character_id FROM characters")}
    events = {}
    for event_id, payload in q("SELECT event_id,payload_json FROM domain_events"):
        scope, owner, space = json.loads(payload)["Container"]["Value"].split(":")
        assert scope == "character" and space in ("Main", "Equipment")
        assert int(owner) in all_characters
        events[event_id] = int(owner)
    for event_id, cid in q(
        "SELECT replace(event_id,'-',''),character_id FROM achievement_consumed_facts"
    ):
        assert events[event_id] == cid
    q("PRAGMA foreign_keys=ON")
    q("BEGIN IMMEDIATE")
    q("CREATE TEMP TABLE active(account_id INTEGER PRIMARY KEY)")
    q(
        "INSERT INTO active SELECT account_id FROM accounts WHERE CAST((account_id-1)/20 AS INTEGER)%?=?",
        (hosts, k),
    )
    q("CREATE TEMP TABLE local(character_id INTEGER PRIMARY KEY)")
    q("INSERT INTO local SELECT character_id FROM characters JOIN active USING(account_id)")
    q("DELETE FROM item_slots WHERE owner_scope='character' AND owner_id NOT IN local")
    q("DELETE FROM item_slots WHERE owner_scope='account' AND owner_id NOT IN active")
    remaining = {o for (o,) in q("SELECT owner_id FROM item_slots WHERE owner_scope='account'")}
    assert remaining == {o for o in seen if ((o - 1) // 20) % hosts == k}
    q("DELETE FROM items WHERE item_uid NOT IN(SELECT core_uid FROM item_slots)")
    q("DELETE FROM achievement_consumed_facts WHERE character_id NOT IN local")
    q("CREATE TEMP TABLE local_events(event_id TEXT PRIMARY KEY)")
    local_ids = {v for (v,) in q("SELECT character_id FROM local")}
    c.executemany(
        "INSERT INTO local_events VALUES (?)",
        ((event_id,) for event_id, owner in events.items() if owner in local_ids),
    )
    q("DELETE FROM domain_event_deliveries WHERE event_id NOT IN local_events")
    q("DELETE FROM domain_events WHERE event_id NOT IN local_events")
    assert (
        q("SELECT count(*) FROM domain_events").fetchone()
        == q("SELECT count(*) FROM local_events").fetchone()
    )
    for name in (
        "quest_acceptance_times",
        "active_quests",
        "invisible_flags",
        "container_state",
        "pvp_skill_state",
        "pvp_record",
        "expert_job",
        "skills",
        "settings",
        "stats",
        "condition",
        "skill_revisions",
    ):
        q("DELETE FROM character_" + name + " WHERE character_id NOT IN local")
    q("DELETE FROM account_premiums WHERE account_id NOT IN active")
    q("DELETE FROM characters WHERE account_id NOT IN active")
    q("DELETE FROM accounts WHERE account_id NOT IN active")
    assert q("SELECT count(*) FROM accounts").fetchone() == (n // hosts,)
    assert q("SELECT count(*) FROM characters").fetchone() == (2 * n // hosts,)
    assert not q("PRAGMA foreign_key_check").fetchone()
    assert q("PRAGMA integrity_check").fetchall() == [("ok",)]
    c.commit()
    assert q("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0] == 0
    c.close()
    (path.parent / "distinct.flag").write_text(f"{k}/{hosts}")
    return hashlib.sha256(path.read_bytes()).hexdigest()


def check(directory: Path):
    cfg = json.loads((directory / "run-config.json").read_text())
    if cfg.get("LAB_DISTINCT") != "1":
        return
    assert cfg["LAB_ONE_FILE"] == "0"
    n = json.loads((directory / "summary.json").read_text())["n"]
    hosts = int(cfg["LAB_HOSTS"])
    hashes = json.loads((directory / "input-hashes.json").read_text())
    assert len(hashes) == hosts
    accounts = set()
    characters = set()
    sizes = []
    for i in range(hosts):
        path = directory / f"server{i}/Data/test.db"
        c = sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True)
        owned = {a for (a,) in c.execute("select account_id from accounts")}
        assert owned == {a + 1 for a in range(n) if (a // 20) % hosts == i}
        assert not owned.intersection(accounts)
        accounts.update(owned)
        local = {a for (a,) in c.execute("select character_id from characters")}
        assert len(local) == len(owned) * 2 and not local.intersection(characters)
        characters.update(local)
        assert c.execute(
            "SELECT count(*) FROM item_slots WHERE owner_scope='character' AND owner_id NOT IN(select character_id from characters)"
        ).fetchone() == (0,)
        assert c.execute(
            "SELECT count(*) FROM item_slots WHERE owner_scope='account' AND owner_id NOT IN(select account_id from accounts)"
        ).fetchone() == (0,)
        assert not c.execute(
            "SELECT 1 FROM achievement_consumed_facts WHERE character_id NOT IN(select character_id from characters)"
        ).fetchone()
        sizes.append(len(owned))
        c.close()
    assert len(accounts) == n and len(characters) == n * 2
    (directory / "distinct-audit.json").write_text(
        json.dumps(dict(accounts=n, characters=n * 2, distribution=sizes, seedSHA=hashes), indent=1)
    )


if __name__ == "__main__":
    import sys

    for d in sys.argv[1:]:
        check(Path(d))
