"""Closed laboratory routing map, created only on disposable benchmark copies."""

import hashlib
import json
import sqlite3
import uuid


def owner_file(d):
    p = d / "server0/Data/test.db"
    assert (d / "lab-only.flag").is_file() and p.resolve().is_relative_to(d.resolve()) and p.is_file()
    return p


def prepare(d, hosts, n):
    p = owner_file(d)
    c = sqlite3.connect(p.resolve().as_uri() + "?mode=rw", uri=True)
    q = c.execute
    assert q("SELECT COUNT(*) FROM accounts").fetchone() == (n,)
    assert q("SELECT COUNT(*) FROM accounts WHERE m_id LIKE 'benchuser%'").fetchone() == (n,)
    q("BEGIN IMMEDIATE")
    if not q("SELECT name FROM sqlite_schema WHERE type='table' AND name='lab_accounts'").fetchone():
        assert q("SELECT count(*) FROM domain_event_deliveries WHERE state!=1").fetchone() == (0,)
        q(
            "CREATE TABLE lab_accounts(account_id INTEGER PRIMARY KEY REFERENCES accounts(account_id), home INTEGER NOT NULL)"
        )
        q("CREATE INDEX ix_lab_accounts ON lab_accounts(home,account_id)")
        q("CREATE TABLE lab_origins(origin TEXT PRIMARY KEY,home INTEGER NOT NULL)")
        q("CREATE INDEX ix_lab_origins ON lab_origins(home,origin)")
        q(
            "INSERT INTO lab_accounts SELECT account_id,CAST((account_id-1)/20 AS INTEGER)%? FROM accounts",
            (hosts,),
        )
    actual = dict(q("SELECT account_id,home FROM lab_accounts"))
    if actual != {i + 1: i // 20 % hosts for i in range(n)}:
        raise RuntimeError("Change of account topology is not allowed")
    if q(
        "SELECT 1 FROM domain_event_deliveries d JOIN domain_events e USING(event_id) WHERE d.state!=1 AND e.origin_instance_id NOT IN (SELECT origin FROM lab_origins) LIMIT 1"
    ).fetchone():
        raise RuntimeError("Cannot attribute previous delivery to a host")
    ids = [uuid.uuid4().hex for i in range(hosts)]
    c.executemany(
        "INSERT INTO lab_origins(origin,home) VALUES(?,?)", [(v, i) for i, v in enumerate(ids)]
    )
    c.commit()
    assert q("PRAGMA wal_checkpoint(TRUNCATE)").fetchone()[0] == 0
    c.close()
    (d / "lab-ids.txt").write_text("\n".join(ids) + "\n")
    (d / "input-hashes.json").write_text(json.dumps([hashlib.sha256(p.read_bytes()).hexdigest()]))
