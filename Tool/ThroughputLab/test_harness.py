"""Host-free regression tests for grouping, seed ownership and plan restrictions."""

import csv
import json
import sqlite3
import tempfile
import unittest
from contextlib import closing
from pathlib import Path

import chart
import report
from harness.series import inspect
from harness.worldbench.distinct import split
from replay import read_plan
from report import ARM, FIXED, RATES, summarize


class PlanTests(unittest.TestCase):
    def plan(self, *rows):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "p.json"
            path.write_text(json.dumps(rows))
            return read_plan(path)

    def test_market_audit_and_boss_order_are_required(self):
        raw = {"label": "RawA", "tag": "Raw"}
        self.assertTrue(self.plan(raw)[0]["audit"])
        for field in ("audit", "market", "bossLast"):
            with self.subTest(field=field), self.assertRaises(ValueError):
                self.plan({**raw, field: 0})

    def test_plain_builds_run_unpatched_on_one_host(self):
        main = {"label": "MainA", "tag": "Main", "n": 1280, "channels": 8, "gc": 0}
        self.assertTrue(self.plan(main)[0]["plain"])
        self.assertNotIn("plain", self.plan({**main, "tag": "Raw"})[0])
        for changed in (
            {"opt": {"LAB_DUE": 1}},
            {"width": 8},
            {"kind": "packed", "hosts": 2, "distinct": 1},
        ):
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                self.plan({**main, **changed})

    def test_small_counts_fill_whole_cohorts_of_the_plain_seed(self):
        for n, channels in ((20, 1), (40, 2), (60, 3), (80, 4), (120, 6), (240, 6)):
            with self.subTest(n=n):
                self.plan({"label": f"S{n}", "tag": "Main", "n": n, "channels": channels})
        for bad in (
            {"n": 20, "channels": 2},
            {"n": 110, "channels": 1},
            {"n": 240, "channels": 8},
            {"n": 40, "channels": 2, "fixture": "rich"},
            {"n": 120, "channels": 6, "fixture": "rich"},
        ):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                self.plan({"label": "Bad", "tag": "Main", **bad})

    def test_isolation_and_unique_labels(self):
        split_plan = {
            "tag": "Island",
            "label": "PlayerOne",
            "kind": "packed",
            "hosts": 2,
            "distinct": 1,
        }
        self.assertEqual(self.plan(split_plan)[0]["hosts"], 2)
        with self.assertRaises(ValueError):
            self.plan(split_plan, {**split_plan, "label": "playerone"})
        with self.assertRaises(ValueError):
            self.plan({**split_plan, "distinct": 0})
        with self.assertRaises(ValueError):
            self.plan({**split_plan, "tag": "Home", "home": 1, "file": 1, "common": 0, "distinct": 0})
        with self.assertRaises(ValueError):
            self.plan({**split_plan, "opt": {"Database__Path": "elsewhere"}})

    def test_subscription_rollups_match_both_audits(self):
        policy = {"quest.inventory": "Reliable"}
        row = dict(n=8, atEnd=3, peak=5, over1s=1, over2s=0, tailMs=12, areaMean=3.1)
        clocks = {"quest.inventory": [8, 200, 204, 3], "_Reliable": [8, 200, 204, 3]}
        groups = {"quest.inventory": row, "Reliable": row, "All": row}
        self.assertEqual(report.deliveries(policy, clocks, groups)[0]["atEnd"], 3)
        for k, v in (("atEnd", 4), ("n", 9)):
            with self.assertRaises(ValueError):
                report.deliveries(policy, clocks, {**groups, "quest.inventory": {**row, k: v}})
        with self.assertRaises(ValueError):
            report.deliveries({}, clocks, groups)

    def test_process_wide_sqlite_setting_requires_a_capable_host_and_a_real_probe(self):
        raw = dict(label="StockA", tag="Raw", opt={"LAB_MEMSTATUS": 0})
        with self.assertRaises(ValueError):
            self.plan(raw)
        self.assertTrue(self.plan({**raw, "tag": "Stock"}))
        with self.assertRaises(ValueError):
            self.plan({**raw, "tag": "Stock", "opt": {"LAB_MEMSTATUS": 2}})
        for mode, reported in [(0, 0), (1, 66816)]:
            line = f"SQLite memory reporting {mode} result 0 reported {reported}\n"
            self.assertEqual(report.confirm_native(str(mode), line), reported)
            for invalid in [
                line + line,
                "",
                line.replace("result 0", "result 1"),
                line.replace(f"reporting {mode}", f"reporting {1 - mode}"),
            ]:
                with self.assertRaises(ValueError):
                    report.confirm_native(str(mode), invalid)

    def test_catalog_and_report_must_agree(self):
        measured = dict(label="Pilot3", tag="Raw", channels=4, readbuffer=8192, opt={})
        report.verify_request(measured, dict(label="Pilot3", tag="Raw", series="control"))
        for f, v in [
            ("readbuffer", 0),
            ("opt", {"LAB_PANEL": 1}),
            ("label", "Pilot2"),
            ("channels", 2),
        ]:
            with self.subTest(field=f), self.assertRaises(ValueError):
                report.verify_request(measured, {**measured, f: v})

    def test_sampler_classifies_wait_samples_once_per_stack(self):
        from harness.worldbench.native_counts import parse

        data = parse(
            [
                "Call graph:",
                "    10 Thread_1",
                "    + 8 sqlite3_step  (in libe_sqlite3.dylib)",
                "    +   6 sqlite3Malloc  (in libe_sqlite3.dylib)",
                "    +     5 _pthread_mutex_firstfit_lock_wait  (in libsystem_pthread.dylib)",
                "    +       5 __psynch_mutexwait  (in libsystem_kernel.dylib)",
                "    + 2 __psynch_mutexwait  (in libsystem_kernel.dylib)",
                "Total number in stack",
            ]
        )
        self.assertEqual(data["samples"]["sql"], 8)
        self.assertEqual(data["samples"]["sqliteWait"], 5)
        self.assertEqual(data["samples"]["mutexWait"], 7)
        self.assertEqual(data["mutex"], [("sqlite3Malloc", 5)])

    def test_sampling_is_explicit_diagnostic_only(self):
        with self.assertRaises(ValueError):
            self.plan(dict(label="NativeCpp", tag="Raw", sample=True))
        candidate = dict(label="Probe", tag="Budget", sample=True, kind="packed", hosts=2, distinct=1)
        self.assertTrue(self.plan(candidate)[0]["sample"])
        with self.assertRaises(ValueError):
            self.plan({**candidate, "sec": 20})

    def test_delay_buckets_include_crossings_only_in_latency(self):
        # Three successful in-window starts. The 90 ms call crossed the deadline.
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            for k, v in (
                ("summary", {"n": 40}),
                ("stats", {"reps": 5, "channels": 2}),
                ("score", {"core": 2, "clears": 2}),
            ):
                (root / (k + ".json")).write_text(json.dumps(v))
            (root / "ticks").write_text("0 1000")
            events = [
                dict(
                    type="action",
                    i=0 if start == 0 else 20,
                    phase="measure",
                    kind="Network",
                    outcome="success",
                    action="pickup",
                    start=start,
                    end=start + duration,
                    ms=duration,
                )
                for start, duration in [(0, 100), (120, 250), (4940, 90), (5500, 5)]
            ]
            events.append(dict(type="cycle", t=5, i=0, action="party144"))
            events.append(dict(type="cycle", t=5.001, i=20, action="tower"))
            (root / "events.jsonl").write_text("".join(json.dumps(e) + "\n" for e in events))
            data = inspect(root)
            self.assertEqual([r["clears"] for r in data["byChannel"]], [2, 0])
            self.assertEqual(data["byTime"][0]["clears"], 2)
            self.assertEqual(data["coreAfter"], 1)
            self.assertEqual(data["p95"], 250)
            self.assertEqual(data["within"], {"50": 0, "100": 1, "250": 2, "1000": 2})
            self.assertEqual(data["byTime"][0]["within100"], 1)
            self.assertEqual([r["completed"] for r in data["byChannel"]], [1, 1])
            self.assertEqual([r["p95"] for r in data["byChannel"]], [100, 250])
            self.assertEqual([r["started"] for r in data["byChannel"]], [1, 2])

            latency = {"pickup": [3, 100, 250, 250, 0, 0], "_all": [3, 100, 250, 250, 0, 0]}
            counts = data["byAction"]
            expected = dict(startedCore=3, critical=2, crossed=1, coreOver250=0)
            action = report.actions(latency, counts, expected, data["within"])[0]
            self.assertEqual((action["started"], action["completed"], action["within100"]), (3, 2, 1))
            with self.assertRaises(ValueError):
                report.actions(latency, counts, {**expected, "critical": 3}, data["within"])
            with self.assertRaises(ValueError):
                report.actions(latency, counts, expected, {**data["within"], "100": 2})
            with self.assertRaises(ValueError):
                report.actions({**latency, "buy": [1, 1, 1, 1, 0, 0]}, counts, expected, data["within"])

    def test_no_pooling_across_driver_seed_or_build(self):
        row = dict.fromkeys(FIXED + ARM + RATES, 0)
        row.update(series="burst", arm="home", name="a", core95=3, pressure=0)
        later = {**row, "name": "b", "core95": 9, "pressure": 12}
        stats = summarize([row, later])[0]
        self.assertEqual((stats["n"], stats["core95"], stats["swapoutRuns"]), (2, 6, 1))
        for field in (
            "seedFiles",
            "driver",
            "buildHash",
            "channels",
            "tempo",
            "seconds",
            "optionsHash",
        ):
            with self.subTest(field=field), self.assertRaises(ValueError):
                summarize([row, {**later, field: 1}])


class ChartTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.first = Path(folder.name) / "one.csv"
        self.second = Path(folder.name) / "two.csv"

    def entry(self, name, series, players):
        row = {k: "1" for k in chart.UNITS}
        row.update({m[0]: "10" for m in chart.METRICS})
        row.update(
            name=name,
            series=series,
            arm="Field",
            sample="0",
            fault="ok",
            postPending="0",
            refunds="0",
            failure="0",
            channels="8",
            hosts="8",
            players=str(players),
            distinct="1",
            seconds="45",
            fixture="seed",
            tempo="100",
            clears="1",
            model="C",
            F1="True",
            gc="4",
            native="0",
            optionsHash="x",
            buildHash="y",
            pressure="0",
            seedFiles=name,
        )
        return row

    def save(self, path, *rows):
        with path.open("w", newline="") as f:
            writer = csv.DictWriter(f, list(rows[0]))
            writer.writeheader()
            writer.writerows(rows)
        return path

    def test_supplement_is_never_used_in_the_primary_capacity_curve(self):
        self.save(self.first, self.entry("a", "Main", 1280), self.entry("b", "Scale", 2560))
        self.save(self.second, self.entry("c", "Limit", 2560))
        html = chart.build(self.first, self.second)
        data = json.loads(html.split('type="application/json">', 1)[1].split("</script>", 1)[0])
        self.assertEqual(len(data["series"]), 4)
        self.assertEqual([x["label"] for x in data["series"][1]["rows"]], ["1280 人", "2560 人"])
        self.assertIn("补测", data["series"][3]["info"])

    def test_supplement_requires_distinct_groups_and_audited_units(self):
        self.save(self.first, self.entry("a", "Main", 1280))
        for changed in [
            dict(series="Main"),
            dict(name="a"),
            dict(failure="1"),
            dict(postPending="1"),
            dict(clears="2"),
        ]:
            with self.subTest(changed=changed), self.assertRaises(ValueError):
                self.save(self.second, {**self.entry("b", "Limit", 1280), **changed})
                chart.build(self.first, self.second)


class SeedTests(unittest.TestCase):
    def setUp(self):
        t = tempfile.TemporaryDirectory()
        self.addCleanup(t.cleanup)
        self.root = Path(t.name)
        (self.root / "lab-only.flag").touch()
        self.database = self.root / "server0/Data/test.db"
        self.database.parent.mkdir(parents=True)
        with closing(sqlite3.connect(self.database)) as c:
            c.executescript("""
            CREATE TABLE accounts(account_id INTEGER PRIMARY KEY, m_id TEXT);
            CREATE TABLE characters(character_id INTEGER PRIMARY KEY, account_id INTEGER);
            CREATE TABLE account_premiums(account_id INTEGER);
            CREATE TABLE items(item_uid INTEGER, item_core BLOB);
            CREATE TABLE item_slots(owner_id INTEGER, owner_scope TEXT, core_uid INTEGER,
              list_type INTEGER, slot_index INTEGER, kind TEXT, id INTEGER, count INTEGER);
            CREATE TABLE domain_events(event_id TEXT PRIMARY KEY, event_type TEXT, payload_json TEXT);
            CREATE TABLE domain_event_deliveries(event_id TEXT, state INTEGER);
            CREATE TABLE achievement_consumed_facts(event_id TEXT, character_id INTEGER);
            """)
            for suffix in (
                "quest_acceptance_times active_quests invisible_flags container_state pvp_skill_state "
                "pvp_record expert_job skills settings stats condition skill_revisions"
            ).split():
                c.execute("CREATE TABLE character_" + suffix + "(character_id INTEGER)")
            for i in range(40):
                c.execute("INSERT INTO accounts VALUES(?,?)", (i + 1, f"benchuser{i}"))
                for j in range(2):
                    c.execute("INSERT INTO characters VALUES(?,?)", (2 * i + j + 1, i + 1))
            for owner in (1, 41):
                for group in ("Main", "Equipment"):
                    event_id = f"e{owner}{group}"
                    payload = json.dumps({"Container": {"Value": f"character:{owner}:{group}"}})
                    c.execute(
                        "INSERT INTO domain_events VALUES(?, 'inventory.contents-changed',?)",
                        (event_id, payload),
                    )
                    if group == "Equipment":
                        c.execute(
                            "INSERT INTO achievement_consumed_facts VALUES(?,?)", (event_id, owner)
                        )
                        c.execute("INSERT INTO domain_event_deliveries VALUES(?,1)", (event_id,))
            c.commit()

    def test_inventory_event_without_subscriber_is_still_owned(self):
        split(self.root, 0, 2, 40)
        with closing(sqlite3.connect(self.database)) as c:
            self.assertEqual(
                sorted(v for (v,) in c.execute("SELECT event_id FROM domain_events")),
                ["e1Equipment", "e1Main"],
            )
            self.assertEqual(c.execute("SELECT count(*) FROM accounts").fetchone()[0], 20)

    def shared_material(self, item=3036):
        import struct

        with closing(sqlite3.connect(self.database)) as c:
            for account in (1, 21):
                core = struct.pack("<Bii", 11, item, 100) + bytes(73)
                c.execute("INSERT INTO items VALUES(?,?)", (account, core))
                c.execute(
                    "INSERT INTO item_slots VALUES(?, 'account', ?, 240, 3, 'template', ?, 100)",
                    (account, account, item),
                )
            c.commit()

    def test_account_21_is_removed_even_when_character_21_is_local(self):
        self.shared_material()
        split(self.root, 0, 2, 40)
        with closing(sqlite3.connect(self.database)) as c:
            self.assertEqual(c.execute("SELECT owner_id FROM item_slots").fetchall(), [(1,)])
            self.assertEqual(c.execute("SELECT item_uid FROM items").fetchall(), [(1,)])

    def test_unknown_account_material_fails_before_pruning(self):
        self.shared_material(3037)
        with self.assertRaises(AssertionError):
            split(self.root, 0, 2, 40)
        with closing(sqlite3.connect(self.database)) as c:
            self.assertEqual(c.execute("SELECT count(*) FROM item_slots").fetchone()[0], 2)
            self.assertEqual(c.execute("SELECT count(*) FROM accounts").fetchone()[0], 40)

    def test_mismatched_owner_blocks_before_removal(self):
        with closing(sqlite3.connect(self.database)) as c:
            c.execute("UPDATE achievement_consumed_facts SET character_id=41 WHERE character_id=1")
            c.commit()
        with self.assertRaises(AssertionError):
            split(self.root, 0, 2, 40)
        with closing(sqlite3.connect(self.database)) as c:
            self.assertEqual(c.execute("SELECT count(*) FROM accounts").fetchone()[0], 40)


if __name__ == "__main__":
    unittest.main()
