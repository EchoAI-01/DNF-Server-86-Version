import json
import re
import sqlite3
from pathlib import Path


def load(p):
    return json.loads(p.read_text())


def ids(d):
    config = load(d / "run-config.json")
    n = int(config["LAB_HOSTS"])
    log = (d / "host.log").read_text()
    assert log.count("gameplay executor stopped after draining") == n and not re.search(
        r" (fail|crit): ", log
    )
    scopes = {int(i): a for i, a in re.findall(r"^Lab started (\d+) ([a-f0-9]{32})$", log, re.M)}
    assert len(scopes) == len(set(scopes.values())) == n
    assert set(scopes) == set(range(n))
    return scopes


def packed_open(d):
    cfg = load(d / "run-config.json")
    common = cfg["LAB_ONE_FILE"] == "1"
    total = 1 if common else int(cfg["LAB_HOSTS"])
    c = sqlite3.connect(":memory:", uri=True)
    keys = ids(d)
    for i in range(total):
        db = (d / f"server{i}/Data/test.db").resolve()
        c.execute("attach database ? as h" + str(i), (db.as_uri() + "?mode=ro",))

    def view(name, stmt):
        terms = []
        for i in range(total):
            origins = ",".join("'" + x + "'" for x in (keys.values() if common else [keys[i]]))
            terms.append(stmt.format(i=i, t=name, keys=origins, n=total))
        c.execute("create temp view " + name + " as " + " union all ".join(terms))

    view("domain_events", "select * from h{i}.domain_events where origin_instance_id in ({keys})")
    view(
        "domain_event_deliveries",
        "select * from h{i}.domain_event_deliveries where event_id in (select event_id from h{i}.domain_events where origin_instance_id in ({keys}))",
    )
    view("private_store_custody", "select * from h{i}.private_store_custody")
    for name in ["character_invisible_flags", "character_despair_tower"]:
        view(
            name,
            "select a.* from h{i}.{t} a join h{i}.characters b using(character_id) where cast((b.account_id-1)/20 as integer)%{n}={i}",
        )
    return c


def audit_packed(d):
    cfg = load(d / "run-config.json")
    n = int(cfg["LAB_HOSTS"])
    channels = int(cfg["CHANNELS"])
    c = packed_open(d)
    keys = ids(d)
    count = load(d / "summary.json")["n"]
    log = (d / "host.log").read_text()
    single = cfg["LAB_ONE_FILE"] == "1"
    out = []
    expected = 0
    for i in range(1 if single else n):
        prefix = f"h{i}."
        assert c.execute(f"pragma h{i}.integrity_check").fetchall() == [("ok",)]
        assert not c.execute(f"pragma h{i}.foreign_key_check").fetchall()
        assert c.execute(
            "select count(*) from "
            + prefix
            + "domain_event_deliveries where state!=1 or processed_at is null or attempt_count!=1 or coalesce(last_error,'') not in ('','Coalesced live hint.')"
        ).fetchone() == (0,)
        assert c.execute("select count(*) from " + prefix + "private_store_custody").fetchone() == (0,)
        expected += c.execute(
            "select count(*) from " + prefix + "domain_events where event_type='dungeon.clear-settled'"
        ).fetchone()[0]
    assert (
        c.execute(
            "select count(*) from domain_events where event_type='dungeon.clear-settled'"
        ).fetchone()[0]
        == expected
    )
    assert c.execute("select count(*)-count(distinct event_id) from domain_events").fetchone() == (0,)
    for i, origin in keys.items():
        db = 0 if single else i
        assert (
            f"Lab host {i} listening on " + ",".join(str(10010 + x) for x in range(i, channels, n))
            in log
        )
        owner = dict(c.execute(f"select character_id,account_id from h{db}.characters"))

        def verify(ch):
            a = owner[ch]
            assert 1 <= a <= count and ((a - 1) // 20) % n == i, (ch, i, a)
            return a

        pairs = set()
        left = set()
        maps = set()
        qs = 0
        people = set()
        for name, payload in c.execute(
            f"select event_type,payload_json from h{db}.domain_events where origin_instance_id=? and event_type in ('dungeon.clear-settled','dungeon.participant-left','dungeon.map-cleared','character.quest-completed')",
            (origin,),
        ):
            v = json.loads(payload)
            if name == "character.quest-completed":
                qs += 1
                continue
            r = v["RunId"]["Value"]
            if name == "dungeon.clear-settled":
                ch = v["Character"]["Value"]
                actor = verify(ch)
                people.add(actor)
                assert actor == v["Account"]["Value"] and (r, ch) not in pairs
                pairs.add((r, ch))
            if name == "dungeon.participant-left":
                ch = v["CharacterId"]["Value"]
                verify(ch)
                assert (r, ch) not in left
                left.add((r, ch))
            if name == "dungeon.map-cleared":
                for p in v["Participants"]:
                    assert verify(p["CharacterId"]["Value"]) == p["AccountId"]["Value"]
                assert (r, v["RoomVersion"]) not in maps
                maps.add((r, v["RoomVersion"]))
        assert left == pairs and left
        out.append(
            dict(
                core=i,
                users=count // n,
                db=db,
                clears=len(pairs),
                uniqueClearingAccounts=len(people),
                maps=len(maps),
                quests=qs,
                integrity="ok",
                foreignKeyErrors=0,
                deliveryErrors=0,
            )
        )
    c.close()
    (d / "host-audit.json").write_text(json.dumps(out, indent=1))
    print(out)


def open_world(d):
    primary = d / "server/Data/test.db"
    if primary.is_file():
        return sqlite3.connect(primary.resolve().as_uri() + "?mode=ro", uri=True)
    return packed_open(d)


def latest(d):
    # In a packed run the views are already restricted to this boot's origins.
    if (d / "server").is_dir():
        return "origin_instance_id=(select origin_instance_id from domain_events order by sequence desc limit 1)"
    return "1=1"


if __name__ == "__main__":
    import sys

    audit_packed(Path(sys.argv[1]))
