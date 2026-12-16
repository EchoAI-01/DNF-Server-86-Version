"""Read the rows actually assigned to each world. Rich fixture only."""

import json
import sys
from collections import Counter
from pathlib import Path

from factcheck import db, load


def audit(d):
    cfg = load(d / "run-config.json")
    n = load(d / "summary.json")["n"]
    assert cfg.get("FIXTURE") in ("goods", "rich")
    total = 1 if cfg.get("LAB_ONE_FILE") == "1" else int(cfg.get("LAB_HOSTS", 1))
    targets = set()
    kills = set()
    credited = set()
    by = Counter()
    questBad = 0
    for idx in range(total):
        c = db(d / (f"server{idx}" if "LAB_HOSTS" in cfg else "server") / "Data/test.db")
        active = {
            ch: a - 1
            for ch, a in c.execute(
                "select character_id,account_id from characters where slot_index=0 and (account_id-1)%20<8"
            )
            if ((a - 1) // 20) % total == idx
        }
        targets.update(ch for ch, i in active.items() if i % 20 in (4, 5))
        for (
            ch,
            mob,
            dun,
        ) in c.execute("""select distinct json_extract(payload_json,'$.CharacterId.Value'),json_extract(payload_json,'$.MonsterId'),json_extract(payload_json,'$.DungeonId')
             from domain_events where event_type='character.monster-defeated'"""):
            if dun == 145 and mob == 65303:
                kills.add(ch)
        for ch, q, v in c.execute(
            "select character_id,quest_id,trigger_value from character_active_quests where quest_id in (1776,1780,181,1880)"
        ):
            if ch not in active:
                continue
            by[q, v] += 1
            if q == 1780 and v == 0:
                credited.add(ch)
            if q == 1776 and v != 1:
                questBad += 1
        c.close()
    r = dict(
        actors=len(targets),
        succeeded=len(kills),
        progress=len(credited),
        mismatch=len(kills ^ credited),
        wrongTarget=questBad,
        triggers=sorted((q, v, count) for (q, v), count in by.items()),
    )
    (d / "rich-audit.json").write_text(json.dumps(r, indent=1))
    print(d.name, r)
    return (
        kills <= targets
        and not r["mismatch"]
        and not questBad
        and sum(by.values()) == n * 16 // 20
        and len(targets) == n // 10
    )


if __name__ == "__main__":
    sys.exit(int(not all(audit(Path(arg)) for arg in sys.argv[1:])))
