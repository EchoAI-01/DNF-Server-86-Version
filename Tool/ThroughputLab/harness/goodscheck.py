"""Compute expected seeking progress directly from per-owner inventory and initial requirements."""

import json
import sys
from collections import Counter
from pathlib import Path

from factcheck import db, load


def audit(d):
    cfg = load(d / "run-config.json")
    n = load(d / "summary.json")["n"]
    assert cfg["FIXTURE"] == "goods"
    total = 1 if cfg.get("LAB_ONE_FILE") == "1" else int(cfg.get("LAB_HOSTS", 1))
    hist = Counter()
    wrong = Counter()
    due = Counter()
    ages = []
    for idx in range(total):
        c = db(d / (f"server{idx}" if "LAB_HOSTS" in cfg else "server") / "Data/test.db")
        expected = {3036: 100, 3027: 5, 3151: 5}
        for a, cid, trigger in c.execute(
            "select account_id,character_id,trigger_value from character_active_quests join characters using(character_id) where quest_id=1880"
        ):
            if (a - 1) // 20 % total != idx:
                continue
            assert (a - 1) % 20 < 8
            qty = Counter()
            for item, num in c.execute(
                "select id,count from item_slots where owner_scope='character' and owner_id=? and list_type=0 and kind='template' and id in(3027,3151)",
                (cid,),
            ):
                qty[item] += num
            shared = c.execute(
                "SELECT count FROM item_slots WHERE owner_scope='account' AND owner_id=? "
                "AND list_type=240 AND slot_index=3 AND kind='template' AND id=3036",
                (a,),
            ).fetchall()
            assert len(shared) == 1 and shared[0][0] >= 100, "Account material seed missing"
            qty[3036] = shared[0][0]
            need = sum(max(0, v - qty[k]) for k, v in expected.items())
            hist[need] += 1
            if trigger != need:
                wrong[need, trigger] += 1
        for t, occur, done, payload in c.execute(
            "SELECT d.state,e.occurred_at,d.processed_at,e.payload_json FROM domain_events e JOIN domain_event_deliveries d USING(event_id) WHERE d.subscriber_id='quest.inventory'"
        ):
            if not {3027, 3151}.intersection(json.loads(payload)["ChangedItemIds"]):
                continue
            due[t] += 1
            if done is not None:
                ages.append(done - occur)
        c.close()
    ages.sort()
    print(d.name, hist, "wrong", wrong, "deliveries", due)
    result = dict(
        active=sum(hist.values()),
        eligible=hist[0],
        pending1=hist[1],
        pending2=hist[2],
        mismatch=sum(wrong.values()),
        deliveryCount=len(ages),
        delivery95=ages[(len(ages) * 95 - 1) // 100] if ages else None,
    )
    (d / "goods-audit.json").write_text(json.dumps(result, indent=1))
    return (
        not wrong
        and not (due.keys() - {1})
        and sum(hist.values()) == n * 8 // 20
        and hist[0] > 0
        and ages
    )


if __name__ == "__main__":
    sys.exit(int(not all(audit(Path(x)) for x in sys.argv[1:])))
