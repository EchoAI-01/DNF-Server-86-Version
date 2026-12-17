"""Build and measure isolated snapshots of two pinned Git commits.

Only run on a dedicated benchmark machine. All writable data, including the
test auth tokens, is created under one new private directory. No worktree is
checked out or modified and the PVF is read in place.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
SERVER = "d9aac9c354ec7691389d87522bc4cb1f3fa940b6"
BENCH = "832251a53f60b7f48b26df6ae42d5c27f67f2c6d"
PVF_SHA = "8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345"
# Unpatched builds of other commits, measured with their shipped configuration. Overlays and
# LAB_ options only exist for SERVER, so these rows run without them. More come from --build.
PLAIN = {"Main": "f8fb2550baff34413ca5edd65d5a98d3a7925b4f"}
SCHEMA = "Server/src/Dfo.Server.Persistence/Schema/CharacterDatabaseSchema.cs"
BASE = ("Link", "ReadPool", "JointBank")
PACKED = (*BASE, "Packed")
OWNER = (*BASE[:2], "DailyPanel", "NativeOne")
BUDGET = (*PACKED, "Island", "DailyPanel", "NativePacked")
LIGHT = ("OfferScan", "RunView")
STACKS = {
    "Stock": ("NativeOne",),
    "Owner": OWNER,
    "Pulse": (*OWNER, *LIGHT),
    "Budget": BUDGET,
    "Field": (*BUDGET, *LIGHT),
    "Grove": (*BUDGET, "OfferScan"),
    "Nook": (*BUDGET, "RunView"),
    "Harbor": (*PACKED, "Home", "DailyPanel", "NativePacked", *LIGHT),
    "Raw": (),
    "Link": BASE[:1],
    "Staff": BASE[:2],
    "Common": BASE,
    "Locker": (*BASE, "RoomLoot"),
    "Home": (*PACKED, "Home"),
    "Island": (*PACKED, "Island"),
    "Cabin": (*PACKED, "Island", "CabinLoot"),
    "Panel": (*BASE[:2], "DailyPanel"),
    "PanelGroup": (*PACKED, "Island", "DailyPanel"),
}
WORKERS = {tag for tag, layers in STACKS.items() if "Packed" in layers}
OPTIONS = {
    "LAB_MEMSTATUS",
    "LAB_READS",
    "LAB_RATIO",
    "LAB_ADMISSION",
    "LAB_DUE",
    "LAB_BULK",
    "LAB_MOTION_GAP",
    "LAB_ENTRY_GAP",
    "LAB_SAME_BANK",
    "LAB_SWEEP",
    "LAB_ROOM_LOOT",
    "LAB_PANEL",
    "LAB_FIGHT_FACTOR",
    "LAB_VISUAL_FACTOR",
    "LAB_ENTRY_FACTOR",
    "LAB_MAX_SKEW",
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(p):
    with p.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_plan(path):
    rows = json.loads(path.read_text())
    require(isinstance(rows, list) and rows, "Expected a non-empty array")
    labels = set()
    for row in rows:
        tag = row["tag"]
        label = row["label"]
        require(tag in STACKS or tag in PLAIN, f"Unknown build {tag}")
        if tag in PLAIN:
            # No overlay means no lab switch, admission window or shared host to configure.
            require(
                not row.get("opt")
                and "width" not in row
                and row.get("kind", "one") == "one"
                and row.get("hosts", 1) == 1
                and not row.get("sample"),
                f"{tag} is an unpatched build",
            )
            row["plain"] = True
        require(re.fullmatch(r"[a-zA-Z][a-zA-Z0-9]*", label), "Invalid label")
        require(label.lower() not in labels, "Duplicate label")
        labels.add(label.lower())
        row.setdefault("audit", True)
        row.setdefault("market", 1)
        row.setdefault("bossLast", 1)
        require(row["audit"] and row["market"] == row["bossLast"] == 1, "Evidence required")
        require(row.get("model", "C") in ("C", "B"), "Unknown owner model")
        n, ch, k = row.get("n", 1280), row.get("channels", 2), row.get("hosts", 1)
        # The seed grows in blocks of 80 bootstrap accounts and is trimmed to n; the richer
        # fixtures are built per whole block.
        require(
            20 <= n <= 6400 and n % 20 == 0,
            "Player count must be a multiple of 20",
        )
        require(
            n % 80 == 0 or row.get("fixture", "seed") == "seed",
            "Partial blocks use the plain seed",
        )
        require(1 <= k <= ch <= 8 and ch % k == n % (20 * ch) == 0, "Uneven cohorts")
        require(row.get("fixture", "seed") in ("seed", "rich", "goods"), "Unknown fixture")
        require(15 <= row.get("sec", 45) <= 180, "Unexpected duration")
        require(
            row.get("spread", 0) in (0, 1) and row.get("gc", 4) in (0, 1, 2, 3, 4, 5, 6, 8),
            "Unsupported profile",
        )
        require(
            all(type(row.get(key, 0)) is int for key in ("pace", "width", "ratio", "tempo")),
            "Non-integer rate",
        )
        require(k in (1, 2, 3, 4, 6, 8), "Unsupported host count")
        require(50 <= row.get("tempo", 100) <= 300, "Tempo outside driver range")
        require(
            row.get("readbuffer", 0) in (0, 2048, 8192, 16384)
            and (not row.get("readbuffer", 0) or "tempo" in row),
            "Bad read buffer",
        )
        packed = tag in WORKERS
        require(type(row.get("sample", False)) is bool, "Invalid diagnostic flag")
        if row.get("plain"):
            continue
        if row.get("sample"):
            require(
                packed and row.get("sec", 45) >= 45,
                "Native sampling needs a dedicated packed host and 45 s",
            )
        require(row.get("kind", "one") == ("packed" if packed else "one"), "Wrong launcher")
        require((k > 1) == packed, "Inconsistent host count")
        if packed:
            home = "Home" in STACKS[tag]
            require(row.get("home", 0) == row.get("file", 0) == int(home), "Wrong ownership")
            require(not home or row.get("common", 1) == 1, "Shared file needs shared writer")
            require(row.get("distinct", 0) == int(not home), "Required disjoint accounts")
        else:
            require(
                not any(row.get(k, 0) for k in ("home", "common", "distinct", "file")),
                "Unexpected host settings",
            )
        if "LAB_MEMSTATUS" in row.get("opt", {}):
            require(set(STACKS[tag]) & {"NativePacked", "NativeOne"}, "Native setting would be ignored")
            require(str(row["opt"]["LAB_MEMSTATUS"]) in ("0", "1"), "Invalid accounting option")
        for name, value in row.get("opt", {}).items():
            require(name in OPTIONS and str(value).isdigit(), f"Unsupported option {name}")
    return rows


class Lab:
    def __init__(self, args):
        os.umask(0o077)
        self.base = Path(tempfile.mkdtemp(prefix="throughput-", dir=args.parent))
        print(f"Private results in {self.base}", flush=True)
        self.args = args
        self.root = self.base / "lab"
        self.pvf = args.pvf.resolve(strict=True)
        shutil.copytree(HERE / "harness", self.root, ignore=shutil.ignore_patterns("__pycache__"))
        self.multi = self.root / "worldbench"
        self.dotnet = Path(shutil.which("dotnet") or Path.home() / ".dotnet/dotnet").resolve(
            strict=True
        )
        # Clear inherited application settings, tokens and benchmark flags.
        self.env = {
            key: os.environ[key]
            for key in ("HOME", "USER", "TMPDIR", "LANG", "TZ", "LC_ALL")
            if key in os.environ
        }
        self.env.update(
            PATH=os.pathsep.join(
                [str(Path(sys.executable).parent), str(self.dotnet.parent), os.environ["PATH"]]
            ),
            DOTNET_ROOT=str(self.dotnet.parent),
            DOTNET_CLI_TELEMETRY_OPTOUT="1",
            GIT_CEILING_DIRECTORIES=str(self.base),
            GmWeb__Enabled="false",
            PYTHONNOUSERSITE="1",
            PVF_ARCHIVE_PATH=str(self.pvf),
        )
        self.manifest = dict(
            server=SERVER,
            plain=dict(PLAIN),
            seedBuild=args.seed,
            benchmark=BENCH,
            pvf=PVF_SHA,
            python=sys.version.split()[0],
            overlays={},
            assemblies={},
        )

    def run(self, *args, cwd=None, log=None, env=None):
        command = [str(s) for s in args]
        where = cwd or self.root
        environment = {**self.env, **(env or {})}
        if not log:
            return subprocess.run(command, cwd=where, env=environment, check=True)
        path = self.root / log
        with path.open("xb") as out:
            res = subprocess.run(
                command, cwd=where, env=environment, stdout=out, stderr=subprocess.STDOUT
            )
        if res.returncode:
            raise RuntimeError(f"{command[0]} returned {res.returncode}, see {path}")

    def export(self, repo, rev, folder, *paths):
        folder.mkdir()
        # A plain source snapshot, independent of either working tree and its untracked files.
        with tempfile.TemporaryFile(dir=self.base) as stream:
            subprocess.run(
                ["git", "-C", repo, "archive", rev, *paths], env=self.env, stdout=stream, check=True
            )
            stream.seek(0)
            subprocess.run(["tar", "-xf", "-", "-C", folder], env=self.env, stdin=stream, check=True)

    def apply(self, folder, layers):
        require(folder.resolve().is_relative_to(self.root), "Patch outside scratch")
        for name in layers:
            patch = HERE / "overlays" / (name + ".patch")
            self.manifest["overlays"][name] = sha(patch)
            self.run("git", "apply", "--whitespace=nowarn", patch, cwd=folder)

    def link(self, *names):
        for name in names:
            require((self.root / name).exists(), f"Missing {name}")
            (self.multi / name).symlink_to(Path("..") / name)

    def net(self, folder, verb, project, name, *args):
        self.run(
            self.dotnet,
            verb,
            project,
            "-m:4",
            "-nr:false",
            "-c",
            "Release",
            "-p:NuGetAudit=false",
            *args,
            cwd=folder,
            log=f"build-{name}.log",
        )

    def clients(self, pace, crash):
        original = self.root / "driver"
        self.export(
            self.args.benchmark, BENCH, original, "src", "configs", "scripts", "Directory.Build.props"
        )
        for name, layers in (
            ("auditclient", ("Client",)),
            ("paceclient", ("Client", "Tempo")),
            ("crashclient", ("Client", "StopClient")),
        ):
            if name == "paceclient" and not pace or name == "crashclient" and not crash:
                continue
            work = self.root / name
            shutil.copytree(original, work)
            self.apply(work, layers)
            self.net(work, "build", "src", name)
            self.link(name)
        if not crash:
            self.net(self.root, "build", "targets/targets.csproj", "targets")
            self.link(
                "targets",
                "subscriber-policies.json",
                "stats.py",
                "score.py",
                "ages.py",
                "proof.py",
                "economy.py",
                "due.py",
                "visibility.py",
                "backlog.py",
            )

    def revision(self, tag):
        return PLAIN.get(tag, SERVER)

    def schema(self, tag):
        source = subprocess.run(
            ["git", "-C", self.args.server, "show", f"{self.revision(tag)}:{SCHEMA}"],
            env=self.env,
            capture_output=True,
            text=True,
            check=True,
        ).stdout
        found = re.search(r"public const int Version = (\d+);", source)
        require(found, f"No schema version in {tag}")
        return int(found[1])

    def build(self, tag):
        self.server(tag, () if tag in PLAIN else STACKS[tag])

    def server(self, tag, stack):
        print("Building", tag, flush=True)
        work = self.root / ("build" + tag)
        self.export(
            self.args.server,
            self.revision(tag),
            work,
            "Server/src",
            "Server/Directory.Build.props",
            "Server/Directory.Packages.props",
        )
        self.apply(work, stack)
        out = self.root / ("pub" + tag)
        self.net(work, "publish", "Server/src/Dfo.Server.Host", tag, "-o", out)
        info = sorted((sha(f), f) for f in out.glob("Dfo*.dll"))
        require(info and (out / "Dfo.Server.Host.dll").is_file(), "Missing published host")
        hashes = {f.name: h for h, f in info}
        self.manifest["assemblies"][tag] = hashes
        self.manifest.setdefault("revisions", {})[tag] = self.revision(tag)
        (self.root / ("hash" + tag)).write_text(
            "".join(f"{hashes[name]}  pub{tag}/{name}\n" for name in sorted(hashes))
        )
        self.link("pub" + tag)

    def data(self, plans):
        # Authentication and character creation go through the actual local protocol.
        self.run(
            sys.executable,
            "run.py",
            "Bootstrap",
            "80",
            "0",
            "jp",
            env=dict(
                D=str(self.base),
                PUB="pub" + self.args.seed,
                CLIENT="auditclient/src",
                MARKET="1",
                CHANNELS="2",
                TWO_CHANNELS="1",
            ),
            log="bootstrap.log",
        )
        self.run(sys.executable, "bootstrap.py")
        sizes = sorted({x.get("n", 1280) for x in plans})
        self.run(sys.executable, "make-seeds.py", *sizes)
        for prefix in ("seed", "rich", "goods"):
            selected = [
                n
                for n in sizes
                if prefix == "seed"
                or any(
                    x.get("n", 1280) == n
                    and x.get("fixture", "seed")
                    in (("rich", "goods") if prefix == "rich" else ("goods",))
                    for x in plans
                )
            ]
            if prefix != "seed" and selected:
                self.run(sys.executable, prefix + ".py", *selected)
            self.link(*(prefix + str(n) for n in selected))

    def persist(self):
        (self.base / "manifest.json").write_text(json.dumps(self.manifest, indent=2))

    def measure(self, plans, crash=False):
        self.clients(any("tempo" in row for row in plans), crash)
        seed = self.args.seed
        tags = {row["tag"] for row in plans} if not crash else {seed}
        # The server refuses a database stamped with another schema version, so every build in
        # one plan must read the shape the seed build registered the fixtures in.
        version = self.schema(seed)
        for tag in sorted(tags):
            found = self.schema(tag)
            require(found == version, f"{tag} needs schema {found}, seed {seed} has {version}")
        self.manifest["schema"] = version
        self.build(seed)
        self.data(plans)
        if crash:
            for tag in ("Home", "Island", "Harbor", "Field"):
                self.server("Pause" + tag, (*STACKS[tag], "Withheld"))
                self.run(sys.executable, "restart-test.py", tag, tag)
            self.persist()
            return
        for tag in sorted(tags - {seed}):
            self.build(tag)
        self.persist()
        (self.root / "plan.json").write_text(json.dumps(plans, indent=2))
        if self.args.prepare:
            print("Prepared", self.root, flush=True)
            return
        self.run(sys.executable, "matrix.py", "plan.json")
        self.run(sys.executable, "portfolio.py", env={"OUT": "results.csv"})
        with (self.root / "results.csv").open() as f:
            seen = {row["name"] for row in csv.DictReader(f)}
        require(seen == {row["label"] for row in plans}, "A result failed final audit")

    def checks(self, tag):
        work = self.root / "checks"
        self.export(
            self.args.server,
            SERVER,
            work,
            "global.json",
            "Server",
            "Tool",
            "Web/gm-admin/src/events/managed-event-types.json",
        )
        included = ["Category=Unit"]
        if "Link" in STACKS[tag]:
            self.apply(work, (*STACKS[tag], "EntryTable"))
            if "DailyPanel" in STACKS[tag]:
                self.apply(work, ("DailyTest",))
                included.append("FullyQualifiedName~Daily_notification_projects_the_same_fields")
            for group in ("base", "ReadPool", "JointBank", "RoomLoot", "OfferScan", "Packed"):
                if group == "base" or group in STACKS[tag] or (group == "RoomLoot" and tag == "Cabin"):
                    tests = HERE / "checks" / group
                    shutil.copytree(tests, work / "Server/tests", dirs_exist_ok=True)
                    # Supplement the repository filter. Most lab-only classes have no suite trait.
                    for f in sorted(tests.rglob("*.cs")):
                        for name in re.findall(
                            r"^public sealed (?:partial )?class (\w+)", f.read_text(), re.M
                        ):
                            included.append("FullyQualifiedName~." + name + ".")
            if "Packed" in STACKS[tag]:
                self.apply(work, ("ScopeTests",))
                if tag == "Cabin":
                    self.apply(work, ("CabinScopeTests",))
        elif STACKS[tag]:
            self.apply(work, STACKS[tag])
        self.persist()
        config = dict(
            LAB_ADMISSION="8",
            LAB_RATIO="2",
            LAB_DUE="1",
            LAB_READS="2",
            LAB_SAME_BANK="1",
            LAB_BULK="1",
            LAB_ROOM_LOOT="1",
            LAB_PANEL="1",
        )
        self.net(work, "build", "Server/86JP.Server.slnx", "solution")
        self.run(
            self.dotnet,
            "test",
            "Server/86JP.Server.slnx",
            "-c",
            "Release",
            "--no-build",
            "--no-restore",
            "-m:1",
            "-nr:false",
            "--filter",
            "|".join(dict.fromkeys(included)),
            "--results-directory",
            self.base / "tests",
            "--logger",
            "trx;LogFilePrefix=units",
            cwd=work,
            env=config,
            log="unit.log",
        )


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--server", type=Path, default=HERE.parents[1], help="Server Git object source")
    cli.add_argument("--benchmark", type=Path, required=True, help="JP86-Benchmark Git repository")
    cli.add_argument("--pvf", type=Path, required=True, help="Existing immutable Script.pvf")
    cli.add_argument("--parent", type=Path, help="Existing directory for a new private sandbox")
    mode = cli.add_mutually_exclusive_group()
    mode.add_argument("--plan", type=Path, help="JSON measurement plan (default smoke)")
    mode.add_argument(
        "--restart", action="store_true", help="Interrupt disposable hosts after a committed purchase"
    )
    mode.add_argument("--test", choices=STACKS, help="Unit suite, including pre-existing failures")
    cli.add_argument(
        "--build",
        action="append",
        default=[],
        metavar="TAG=REV",
        help="Add an unpatched build of another commit (repeatable)",
    )
    cli.add_argument("--seed", default="Raw", help="Build that registers the fixtures (default Raw)")
    cli.add_argument(
        "--prepare",
        action="store_true",
        help="Build the plan's servers and fixtures for upstream.py --borrow, without measuring",
    )
    args = cli.parse_args()
    for spec in args.build:
        tag, _, rev = spec.partition("=")
        require(re.fullmatch(r"[A-Z][a-zA-Z0-9]*", tag) and rev, f"Bad --build {spec}")
        require(tag not in STACKS, f"{tag} names an overlay stack")
        PLAIN[tag] = subprocess.run(
            ["git", "-C", args.server, "rev-parse", "--verify", rev + "^{commit}"],
            capture_output=True,
            text=True,
            check=True,
        ).stdout.strip()
    require(args.seed in STACKS or args.seed in PLAIN, f"Unknown seed build {args.seed}")
    require(not args.restart or args.seed == "Raw", "The restart check registers with Raw")
    require(not args.prepare or not (args.test or args.restart), "--prepare goes with a plan")
    require(sys.version_info >= (3, 11) and __debug__, "Use Python 3.11+ with assertions enabled")
    require(sha(args.pvf) == PVF_SHA, "Wrong PVF archive")
    args.server = args.server.resolve(strict=True)
    args.benchmark = args.benchmark.resolve(strict=True)
    args.parent = (args.parent or args.benchmark / "testoutput").resolve()
    args.parent.mkdir(parents=True, exist_ok=True)
    if not args.test:
        import resource
        from importlib.metadata import version

        version("psutil")

        soft, hard = resource.getrlimit(resource.RLIMIT_NOFILE)
        if soft < 8192:
            resource.setrlimit(resource.RLIMIT_NOFILE, (min(hard, 8192) if hard >= 0 else 8192, hard))
        for port in [base + i for base in (7001, 10010, 18785) for i in range(8)]:
            with socket.socket() as s:
                require(s.connect_ex(("127.0.0.1", port)) != 0, f"Port {port} in use")
    lab = Lab(args)
    if args.test:
        lab.checks(args.test)
    elif args.restart:
        lab.measure([{"n": 160}], crash=True)
    else:
        lab.measure(read_plan(args.plan or HERE / "plans/smoke.json"))


if __name__ == "__main__":
    main()
