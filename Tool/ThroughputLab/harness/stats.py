import json
import math
import statistics as st
import sys
from collections import Counter, defaultdict
from pathlib import Path

from worlddb import open_world


def read(path):
    return json.loads(path.read_text())


def rd(x):
    return round(x, 4)


def pct(v, p):
    return rd(v[math.ceil(len(v) * p / 100) - 1]) if v else None


def desc(v):
    v = sorted(v)
    return dict(
        n=len(v),
        mean=rd(st.mean(v)) if v else None,
        **{"p" + str(p): pct(v, p) for p in (50, 95, 99, 100)},
    )


def stats(name):
    d = Path(name)
    r = read(d / "summary.json")
    r["n"]
    secs = r["reps"]
    r.update(name=name, channels=int(name.split("C")[1][0]), partition="On" in name)
    origin, freq = map(int, (d / "ticks").read_text().split())
    events = list(map(json.loads, open(d / "events.jsonl")))
    cycles = [x for x in events if x["type"] == "cycle"]
    r["cycles"] = dict(Counter(x["action"] for x in cycles if x["t"] <= secs))
    r["drained"] = dict(Counter(x["action"] for x in cycles))
    r["lag"] = desc([1000 * (e["start"] - e["planned"]) for e in cycles])
    r["lateCycles"] = sum(x["t"] > secs for x in cycles)
    ops = [x for x in events if x.get("phase") == "measure" and x.get("kind") == "Network"]
    r["failedOps"] = dict(Counter(x["outcome"] for x in ops if x["outcome"] != "success"))
    ops = [
        x for x in ops if x["outcome"] == "success" and x["action"] != "card-layout" and x["t"] <= secs
    ]
    r["actions"] = {
        k: desc(x["ms"] for x in ops if x["action"] == k) for k in sorted(set(x["action"] for x in ops))
    }
    r["all"] = desc(x["ms"] for x in ops)
    r["ops"] = rd(len(ops) / secs)
    r["slow"] = {str(k): rd(sum(e["ms"] > k for e in ops) * 100 / len(ops)) for k in (10, 20, 50, 100)}
    samples = [x for x in read(d / "samples.json") if x[1] == "measure"]
    for prefix, b in [("server", 2), ("client", 4)]:
        r[prefix] = dict(
            cpu=rd((samples[-1][b + 1] - samples[0][b + 1]) * 100 / (samples[-1][0] - samples[0][0])),
            rss=rd(st.median(x[b] for x in samples)),
            peak=rd(max(x[b] for x in samples)),
        )
    db = open_world(d)
    sql = lambda q: db.execute(q).fetchone()[0]
    r["audit"] = dict(
        integrity=sql("pragma integrity_check"),
        fk=len(db.execute("pragma foreign_key_check").fetchall()),
        quests=sql(
            "select count(*) from character_invisible_flags where slot_index in (101,1016) and flag_value=1"
        ),
        floors=sql("select sum(highest_cleared_floor) from character_despair_tower"),
        settled=sql("select count(*) from domain_events where event_type='dungeon.clear-settled'"),
        pending=sql("select count(*) from domain_event_deliveries where state!=1"),
        exits=sum(x.get("action") == "exit" and x.get("outcome") == "success" for x in events),
    )
    db.close()
    r["sha"] = read(d / "result.json")["sha256"]
    if not (d / "server/queue.tsv").exists():
        (d / "stats.json").write_text(json.dumps(r, indent=2))
        print(name, r["all"], r["server"], r["audit"], flush=True)
        return r
    f = open(d / "server/queue.tsv")
    fr, num, size = map(int, next(f).split())
    assert fr == freq and num <= 262144
    r["traceMiB"] = rd(num * size / 2**20)
    q = []
    timeline = []
    depth = []
    groups = defaultdict(list)
    lanes = defaultdict(list)
    for idx, line in enumerate(f):
        row = line.strip().split("\t")
        en, ad, ds, sta, end, lane, exc = map(int, row[:7])
        if not origin <= en < origin + secs * fr:
            continue
        assert en <= sta <= end
        if ad:
            assert en <= ad <= ds <= sta
        u = fr / 1000
        item = (
            (sta - en) / u,
            (end - sta) / u,
            (ad - en) / u if ad else 0,
            (ds - ad) / u if ad else 0,
            (sta - ds) / u if ad else 0,
            exc,
            (en - origin) / fr,
        )
        q.append(item)
        groups[row[7]].append(item)
        lanes[lane].append(item)
        timeline.extend([(sta, 1), (end, -1)])
        depth.extend([(en, 1), (sta, -1)])
    assert idx + 1 == num and q

    def integrate(t):
        a = 0
        last = origin
        dur = Counter()
        peak = 0
        for ts, delta in sorted(t):
            dur[a] += ts - last
            last = ts
            a += delta
            peak = max(a, peak)
        dur[0] += max(0, origin + secs * fr - last)
        tot = sum(dur.values())
        return dict(
            peak=peak,
            busy=rd(100 * (1 - dur[0] / tot)),
            multi=rd(100 * (1 - (dur[0] + dur[1]) / tot)),
            mean=rd(sum(i * v for i, v in dur.items()) / tot),
            p95=next(i for i in sorted(dur) if sum(v for k, v in dur.items() if k <= i) >= tot * 0.95),
        )

    def profile(xs):
        return dict(
            wait=desc(x[0] for x in xs),
            body=desc(x[1] for x in xs),
            sumMs=rd(sum(x[1] for x in xs)),
            exclusiveMs=rd(sum(x[1] for x in xs if x[5])),
            exclusiveCount=sum(x[5] for x in xs),
        )

    r["queue"] = dict(
        **profile(q),
        active=integrate(timeline),
        depth=integrate(depth),
        stages=[desc(x[k] for x in q) for k in (2, 3, 4)],
    )
    r["commands"] = {k: profile(xs) for k, xs in groups.items()}
    r["lanes"] = {k: profile(xs) for k, xs in lanes.items()}
    r["windows"] = []
    for i in range(0, secs, 5):
        w = [x for x in q if i <= x[6] < i + 5]
        r["windows"].append(
            dict(
                t=i,
                work=rd(sum(x[1] for x in w) / 50),
                wait=desc(x[0] for x in w),
                net=desc(x["ms"] for x in ops if i <= x["t"] < i + 5),
            )
        )
    (d / "stats.json").write_text(json.dumps(r, indent=2))
    print(name, r["all"], r["queue"]["wait"], r["queue"]["active"], r["server"], r["audit"], flush=True)
    return r


if __name__ == "__main__":
    for name in sys.argv[1:]:
        stats(name)
