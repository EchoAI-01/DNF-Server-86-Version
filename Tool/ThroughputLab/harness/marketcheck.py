"""Reconcile spurious refunds even when a sale had succeeded before the sweep."""

import json
import re
import sys
from collections import Counter
from pathlib import Path

from factcheck import db, load


def audit(d):
    cfg = load(d / "run-config.json")
    p = load(d / "case.json")["case"]
    f = load(d / "summary.json")
    h = 1 if cfg.get("LAB_ONE_FILE") == "1" else int(cfg.get("LAB_HOSTS", 1))
    active = f["n"]
    fail = {int(i) for i in re.findall(r"^ERROR (\d+) market ", (d / "client.log").read_text(), re.M)}
    sent = Counter()
    outsiders = 0
    matches = 0
    debt = 0
    missing = 0
    for k in range(h):
        c = db(d / (f"server{k}" if "LAB_HOSTS" in cfg else "server") / "Data/test.db")
        for a, count in c.execute(
            """SELECT c.account_id,item_count FROM mailbox_messages m JOIN mailbox_attachments USING(message_id) JOIN characters c ON c.character_id=m.receiver_character_id WHERE m.body LIKE '个人商店已关闭%' """
        ):
            sent[count] += 1
            if a - 1 in fail:
                matches += 1
            if (a - 1) // 20 % h != k:
                outsiders += 1
        debt += c.execute("select count(*) from private_store_custody").fetchone()[0]
        if p.get("home"):
            mapping = dict(c.execute("select account_id,home from lab_accounts"))
            assert mapping == {i + 1: i // 20 % int(cfg["LAB_HOSTS"]) for i in range(active)}
            missing += c.execute(
                "select count(*) from domain_event_deliveries d join domain_events e using(event_id) where d.state!=1 and e.origin_instance_id not in (select origin from lab_origins)"
            ).fetchone()[0]
            assert c.execute("select count(*) from lab_origins").fetchone()[0] >= int(cfg["LAB_HOSTS"])
        c.close()
    counts = (
        [
            int(n)
            for n in re.findall(
                r"^Lab store return observation (\d+)$", (d / "host.log").read_text(), re.M
            )
        ]
        if p.get("opt", {}).get("LAB_SWEEP")
        else []
    )
    if p.get("opt", {}).get("LAB_SWEEP"):
        assert len(counts) >= 2 * int(cfg.get("LAB_HOSTS", 1)), counts
    info = dict(
        failures=len(fail),
        returned=sum(sent.values()),
        returnedQuantities=dict(sent),
        failWithRefund=matches,
        custody=debt,
        wrongHost=outsiders,
        orphan=missing,
        scans=len(counts),
        scheduledReturns=sum(counts),
    )
    (d / "refund-audit.json").write_text(json.dumps(info, indent=1))
    print(d.name, info)
    return not (fail or sent or debt or outsiders or missing or sum(counts))


if __name__ == "__main__":
    sys.exit(int(not all([audit(Path(s)) for s in sys.argv[1:]])))
