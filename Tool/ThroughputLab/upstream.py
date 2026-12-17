"""Client-scored comparison between our server and rewio's ServerS4A21 on one machine.

Both servers are driven by the same pace client with MARKET=0, because upstream has no private store, and both
are scored by harness/clientscore.py, which reads only what the client saw. Our server reuses the published
build, seeds, client and schedule generator of a finished replay lab (--borrow), so its rows run exactly the
build that lab measured. Upstream is published from its repository as its publish.sh does (self-contained
single file) and seeded through the game protocol by the same client, then given the role levels and quest
flags harness/bootstrap.py gives ours (harness/upseed.py).

Plan rows: {"label", "flavor": "upstream" | "ours", "build" (ours only, default Main), "n", "channels", "sec",
"tempo", "pace", "spread"}. An ours build is published here from --build TAG=REV (as replay.py publishes a plain
build, and only if it reads the borrowed seeds' schema), or else must exist as pub<build> in the borrowed lab.
"""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
PVF_SHA = "8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345"
SCRIPTS = ("run.py", "clientscore.py", "due.py", "upseed.py")
SCHEMA = "Server/src/Dfo.Server.Persistence/Schema/CharacterDatabaseSchema.cs"


def fail(message):
    raise SystemExit(message)


def read_plan(path):
    rows = json.loads(path.read_text())
    labels = set()
    for row in rows:
        label, n, ch = row["label"], row["n"], row["channels"]
        if not re.fullmatch(r"[A-Za-z][A-Za-z0-9]*", label) or label.lower() in labels:
            fail(f"Bad or repeated label {label}")
        labels.add(label.lower())
        if row["flavor"] not in ("upstream", "ours"):
            fail(f"{label}: unknown flavor")
        if not (20 <= n <= 6400 and 1 <= ch <= 8 and n % (20 * ch) == 0):
            fail(f"{label}: uneven cohorts")
        if not (15 <= row.get("sec", 45) <= 180 and 50 <= row.get("tempo", 100) <= 300):
            fail(f"{label}: unexpected duration or tempo")
        if row.get("spread", 0) not in (0, 1):
            fail(f"{label}: spread must be 0 or 1")
        if row["flavor"] == "ours" and not re.fullmatch(r"[A-Z][A-Za-z0-9]*", row.setdefault("build", "Main")):
            fail(f"{label}: bad build tag")
    return rows


class Compare:
    def __init__(self, args):
        self.args = args
        pvf = args.pvf.resolve(strict=True)
        if hashlib.sha256(pvf.read_bytes()).hexdigest() != PVF_SHA:
            fail("Unexpected PVF")
        self.pvf = pvf
        self.borrow = args.borrow.resolve(strict=True)
        out = args.benchmark.resolve(strict=True) / "testoutput"
        self.base = Path(tempfile.mkdtemp(prefix="compare-", dir=out))
        self.root = self.base / "lab"
        self.root.mkdir()
        self.manifest = dict(pvf=PVF_SHA, borrow=str(self.borrow), plan=str(args.plan.resolve()))

    def run(self, *command, log=None, env=None, check=True):
        environment = dict(os.environ, **(env or {}))
        if log is None:
            return subprocess.run(command, cwd=self.root, env=environment, check=check).returncode
        with (self.root / log).open("ab") as f:
            return subprocess.run(
                command, cwd=self.root, env=environment, stdout=f, stderr=subprocess.STDOUT, check=check
            ).returncode

    def prepare(self, rows):
        for name in SCRIPTS:
            shutil.copy2(HERE / "harness" / name, self.root / name)
        for name in ("paceclient", "targets"):
            shutil.copytree(self.borrow / name, self.root / name, symlinks=True)
        driver = self.root / "paceclient/src/bin/Release/net10.0/JP86.GameplayBench.dll"
        if not driver.is_file():
            fail("Borrowed lab has no built pace client")
        self.manifest["driver"] = hashlib.sha256(driver.read_bytes()).hexdigest()
        ours = sorted({r["n"] for r in rows if r["flavor"] == "ours"})
        if ours:
            borrowed = json.loads((self.borrow.parent / "manifest.json").read_text())
            self.manifest["ours"] = dict(revisions=borrowed.get("revisions"), seed=borrowed.get("seedBuild"))
            for tag in sorted({r["build"] for r in rows if r["flavor"] == "ours"}):
                if tag in self.args.builds:
                    self.publish_ours(tag, self.args.builds[tag], borrowed.get("schema"))
                else:
                    (self.root / f"pub{tag}").symlink_to((self.borrow / f"pub{tag}").resolve(strict=True))
            for n in ours:
                (self.root / f"seed{n}").symlink_to((self.borrow / f"seed{n}").resolve(strict=True))
        upstream = sorted({r["n"] for r in rows if r["flavor"] == "upstream"})
        if upstream:
            self.publish()
            self.provision(upstream[-1])
            for n in upstream:
                self.run(sys.executable, "upseed.py", f"UpBoot{upstream[-1]}0jp", str(n), log="provision.log")

    def publish_ours(self, tag, rev, schema):
        repo = self.args.server.resolve(strict=True)

        def git(*command, **kw):
            return subprocess.run(["git", "-C", str(repo), *command], capture_output=True, check=True, **kw).stdout

        rev = git("rev-parse", "--verify", rev + "^{commit}", text=True).strip()
        found = re.search(r"public const int Version = (\d+);", git("show", f"{rev}:{SCHEMA}", text=True))
        if not found or int(found[1]) != schema:
            fail(f"{tag} at {rev} does not read the borrowed seeds' schema {schema}")
        self.manifest.setdefault("builds", {})[tag] = rev
        work = self.root / f"build{tag}"
        work.mkdir()
        archive = subprocess.Popen(
            ["git", "-C", str(repo), "archive", rev, "Server/src", "Server/Directory.Build.props",
             "Server/Directory.Packages.props"],
            stdout=subprocess.PIPE,
        )
        subprocess.run(["tar", "-x", "-C", str(work)], stdin=archive.stdout, check=True)
        if archive.wait():
            fail("git archive failed")
        print("Publishing", tag, rev, flush=True)
        out = self.root / f"pub{tag}"
        self.run(
            "dotnet", "publish", str(work / "Server/src/Dfo.Server.Host"), "-m:4", "-nr:false", "-c", "Release",
            "-p:NuGetAudit=false", "-o", str(out), log=f"build-{tag}.log",
        )
        if not (out / "Dfo.Server.Host.dll").is_file():
            fail(f"Missing published host for {tag}")

    def publish(self):
        repo = self.args.upstream.resolve(strict=True)
        rev = subprocess.run(
            ["git", "-C", str(repo), "rev-parse", "--verify", self.args.rev + "^{commit}"],
            capture_output=True, text=True, check=True,
        ).stdout.strip()
        self.manifest["upstream"] = dict(repo=str(repo), rev=rev)
        work = self.root / "buildUpstream"
        work.mkdir()
        archive = subprocess.Popen(["git", "-C", str(repo), "archive", rev], stdout=subprocess.PIPE)
        subprocess.run(["tar", "-x", "-C", str(work)], stdin=archive.stdout, check=True)
        if archive.wait():
            fail("git archive failed")
        # The build sits under the benchmark checkout; stop MSBuild from importing its stricter props.
        for name in ("Directory.Build.props", "Directory.Build.targets"):
            if not (work / name).exists():
                (work / name).write_text("<Project />\n")
        print("Publishing upstream", rev, flush=True)
        self.run(
            "dotnet", "publish", str(work / "Server/DfoServer/DfoServer.csproj"),
            "-c", "Release", "-r", "osx-arm64", "--self-contained", "true",
            "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
            "-o", str(self.root / "pubUpstream"),
            log="build-Upstream.log",
        )
        if not (self.root / "pubUpstream/DfoServer").is_file():
            fail("Missing published upstream server")

    def env(self, flavor, extra, build="Main"):
        env = dict(
            PVF_ARCHIVE_PATH=str(self.pvf),
            CLIENT="paceclient/src",
            PUB="pubUpstream" if flavor == "upstream" else f"pub{build}",
            MARKET="0",
            SERVER_ENV="{}",
            LAB_DRIVER_BUFFER="8192",
            LAB_BOSS_LAST="1",
            **extra,
        )
        if flavor == "upstream":
            env["LAB_FLAVOR"] = "upstream"
        return env

    def provision(self, n):
        # Accounts are created on first login and characters through the game protocol, as for our bootstrap.
        print("Provisioning upstream", n, flush=True)
        self.run(
            sys.executable, "run.py", f"UpBoot{n}", str(n), "0", "jp",
            env=self.env("upstream", dict(CHANNELS="2", TWO_CHANNELS="1")),
            log="provision.log",
        )

    def measure(self, rows):
        (self.root / "gridlogs").mkdir()
        results, excluded = [], []
        for row in rows:
            n, ch, label = row["n"], row["channels"], row["label"]
            env = self.env(
                row["flavor"],
                dict(
                    FIXTURE="upseed" if row["flavor"] == "upstream" else "seed",
                    SECONDS_GAME=str(row.get("sec", 45)),
                    CHANNELS=str(ch),
                    TWO_CHANNELS="1" if ch >= 2 else "0",
                    KILL_MS=str(row.get("pace", 60)),
                    SPREAD=str(row.get("spread", 0)),
                    LAB_TEMPO=str(row.get("tempo", 100)),
                ),
                row.get("build", "Main"),
            )
            name = f"N{n}C{ch}On{label}"
            print("BEGIN", label, row["flavor"], row.get("build", ""), n, ch, flush=True)
            log = f"gridlogs/{label}.log"
            code = self.run(
                sys.executable, "run.py", name, str(n), str(row.get("sec", 45)), "jp",
                env=env, log=log, check=False,
            )
            if code:
                print("EXCLUDED", label, "see", log, flush=True)
                excluded.append(label)
                continue
            self.run(sys.executable, "clientscore.py", name + "0jp", log=log)
            score = json.loads((self.root / (name + "0jp") / "clientscore.json").read_text())
            c = score["clears"]
            print(
                label,
                f"ops={score['ops']} p95={score['p95']} core95={score['core95']}",
                f"clears={c['completed']}/{c['demand']} cpu={score['serverCpu']} check={score['check']}",
                flush=True,
            )
            results.append(score)
            (self.root / "compare.json").write_text(json.dumps(results, indent=1))
        if excluded:
            print("Needs review", excluded, flush=True)


def main():
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--benchmark", type=Path, required=True)
    p.add_argument("--pvf", type=Path, required=True)
    p.add_argument("--borrow", type=Path, required=True, help="lab directory of a finished replay run")
    p.add_argument("--upstream", type=Path, default=Path.home() / "project/ServerS4A21-rewio")
    p.add_argument("--rev", default="HEAD")
    p.add_argument("--plan", type=Path, required=True)
    p.add_argument("--server", type=Path, default=HERE.parents[1], help="Git object source for --build")
    p.add_argument("--build", action="append", default=[], metavar="TAG=REV", help="Publish an ours build here")
    args = p.parse_args()
    args.builds = {}
    for spec in args.build:
        tag, _, rev = spec.partition("=")
        if not re.fullmatch(r"[A-Z][A-Za-z0-9]*", tag) or not rev or tag in args.builds:
            fail(f"Bad --build {spec}")
        args.builds[tag] = rev
    rows = read_plan(args.plan)
    lab = Compare(args)
    print("Lab", lab.root, flush=True)
    lab.prepare(rows)
    (lab.base / "manifest.json").write_text(json.dumps(lab.manifest, indent=2))
    lab.measure(rows)


if __name__ == "__main__":
    main()
