"""One explicit, serial measurement plan. Never changes the server/fixture in place."""

import datetime
import hashlib
import json
import os
import re
import subprocess
import sys
from pathlib import Path

from gather import export, one
from pressure import brief, snapshot

root = Path(__file__).resolve().parent
os.chdir(root)


def sha(p):
    h = hashlib.sha256()
    with p.open("rb") as file:
        for chunk in iter(lambda: file.read(1 << 18), b""):
            h.update(chunk)
    return h.hexdigest()


def measure(case):
    x = {
        **dict(
            n=1280,
            channels=2,
            hosts=1,
            sec=45,
            pace=60,
            spread=0,
            market=1,
            fixture="seed",
            gc=4,
            F1=True,
            model="C",
            kind="one",
            opt={},
        ),
        **case,
    }
    tag = x["tag"]
    label = x["label"]
    ch = x["channels"]
    n = x["n"]
    multi = x["kind"] != "one"
    packed = x["kind"] == "packed"
    assert re.fullmatch("[a-zA-Z][a-zA-Z0-9]*", label) and re.fullmatch("[a-zA-Z][a-zA-Z0-9]*", tag)
    assert (
        x["hosts"] in [1, 2, 3, 4, 6, 8]
        and 1 <= ch <= 8
        and ch % x["hosts"] == 0
        and n % (20 * ch) == 0
    )
    assert multi == packed and (not multi or ch >= 2)
    assert x["fixture"] in ["seed", "rich", "goods"]
    assert not (multi and not packed and x["fixture"] != "seed")
    dest = (root / "worldbench" if multi else root) / f"N{n}C{ch}On{label}0jp"
    if dest.exists():
        raise RuntimeError("path exists: " + str(dest))
    env = os.environ.copy()
    for k in list(env):
        if k.startswith(("Gameplay__", "Database__", "LAB_", "DOTNET_GC")) or k in [
            "MARKET",
            "SPREAD",
            "PUB",
            "TWO_CHANNELS",
            "SERVER_ENV",
            "SECONDS_GAME",
            "TRACE",
            "FIXTURE",
            "CLIENT",
            "F1",
            "MODEL",
            "CHANNELS",
            "KILL_MS",
        ]:
            env.pop(k)

    opt = {}
    if x["gc"]:
        opt.update(DOTNET_gcServer="1", DOTNET_GCHeapCount=str(x["gc"]))
    plain = x.get("plain", False)
    if x.get("bank", tag not in ("Raw", "Stock") and not plain):
        opt["Database__PreparedCommands"] = "true"
    if "width" in x:
        opt.update(LAB_ADMISSION=str(x["width"]), LAB_RATIO=str(x.get("ratio", 2)))
    opt.update({k: str(v) for k, v in x["opt"].items()})
    assert all(k.startswith(("LAB_", "Database__", "DOTNET_")) for k in opt)
    env.update(
        SERVER_ENV=json.dumps(opt),
        MARKET=str(x["market"]),
        KILL_MS=str(x["pace"]),
        SPREAD=str(x["spread"]),
        CHANNELS=str(ch),
        TWO_CHANNELS="1" if ch >= 2 else "0",
        SECONDS_GAME=str(x["sec"]),
        FIXTURE=x["fixture"],
    )
    if packed:
        if x.get("sample"):
            assert sys.platform == "darwin" and Path("/usr/bin/sample").is_file()
            env["LAB_NATIVE_SAMPLE"] = "1"
        env["LAB_HOME"] = str(x.get("home", 0))
        env["LAB_DISTINCT"] = str(x.get("distinct", 0))
        env.update(
            LAB_PVF=str(x.get("share", 1)),
            LAB_ONE_FILE=str(x.get("file", 0)),
            LAB_COMMON_WRITE=str(x.get("common", x.get("file", 0))),
        )
    env.update(D=str(root.parent), PUB="pub" + tag)
    if not plain:
        # Switches of the experimental SERVER commit. Other commits keep their shipped settings.
        env.update(
            Gameplay__FixedWorkers="true",
            Database__RoomWrites="true",
            Database__MemoryKills="true",
            Database__BufferedWrites="false",
            Gameplay__Partitioned="true",
            Gameplay__OwnerWorkers=x["model"],
            Gameplay__SelectionPreparation=str(x["F1"]).lower(),
        )
    if packed:
        env.update(LAB_HOSTS=str(x["hosts"]), LAB_FUSED="1")
        cmd = [sys.executable, "packedrun.py", dest.name, str(n), str(x["sec"])]
    else:
        cmd = [sys.executable, "run.py", dest.name[:-3], str(n), str(x["sec"]), "jp"]
    if x.get("audit"):
        if "tempo" in x:
            assert isinstance(x["tempo"], int) and 50 <= x["tempo"] <= 300
            env["CLIENT"] = "paceclient/src"
            env["LAB_TEMPO"] = str(x["tempo"])
            assert x.get("readbuffer", 0) in (0, 2048, 8192, 16384)
            env["LAB_DRIVER_BUFFER"] = str(x.get("readbuffer", 0))
        else:
            env["CLIENT"] = "auditclient/src"
        env["LAB_BOSS_LAST"] = str(x.get("bossLast", 1))
    for p in [
        root / (x["fixture"] + str(n)) / "Data/test.db",
        root / ("pub" + tag) / "Dfo.Server.Host.dll",
        root / env["CLIENT"] / "bin/Release/net10.0/JP86.GameplayBench.dll",
    ]:
        assert p.is_file(), p
    seed = root / (x["fixture"] + str(n)) / "Data"
    meta = {
        "case": x,
        "options": opt,
        "driver": sha(root / env["CLIENT"] / "bin/Release/net10.0/JP86.GameplayBench.dll"),
        "hashes": sha(root / ("hash" + tag)),
        "seed": {f.name: sha(f) for f in seed.glob("test.db*") if f.name in ("test.db", "test.db-wal")},
    }
    out = Path("gridlogs") / (label + ".log")
    out.parent.mkdir(exist_ok=True)
    print(
        "BEGIN",
        datetime.datetime.now().strftime("%H:%M:%S"),
        label,
        tag,
        n,
        ch,
        x["hosts"],
        x["sec"],
        flush=True,
    )
    with out.open("x") as f:
        meta["init"] = snapshot()
        code = subprocess.run(
            cmd, env=env, cwd=dest.parent, stdout=f, stderr=subprocess.STDOUT
        ).returncode
        meta["end"] = snapshot()
        meta["memoryChange"] = brief(meta["init"], meta["end"])
        meta["status"] = code
        if dest.is_dir():
            (dest / "case.json").write_text(json.dumps(meta, indent=1))
        if dest.is_dir() and (dest / "summary.json").exists() and x["market"] and x.get("audit"):
            refund = subprocess.run(
                [sys.executable, "marketcheck.py", str(dest)],
                env=env,
                stdout=f,
                stderr=subprocess.STDOUT,
            ).returncode
            if not code and refund:
                raise RuntimeError("unexpected private store return " + label)
        if code:
            raise RuntimeError("failed " + label + " see " + str(out))
        if x.get("distinct"):
            assert packed and not x.get("file")
            subprocess.run(
                [sys.executable, "worldbench/distinct.py", str(dest)],
                env=env,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )

        def check(script, *args):
            subprocess.run(
                [sys.executable, root / (script + ".py"), *args],
                env=env,
                cwd=dest.parent,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )

        if packed:
            check("worlddb", dest.name)
        check("stats", dest.name)
        for report in ("score", "proof", "backlog"):
            check(report, label)
        if x["fixture"] == "goods":
            subprocess.run(
                [sys.executable, "goodscheck.py", str(dest)],
                env=env,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )
        if x["fixture"] in ("goods", "rich"):
            subprocess.run(
                [sys.executable, "richer.py", str(dest)],
                env=env,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )
        if x.get("audit"):
            games = subprocess.run(
                [sys.executable, "factcheck.py", str(dest)], env=env, stdout=f, stderr=subprocess.STDOUT
            ).returncode
            parties = subprocess.run(
                [sys.executable, "partycheck.py", str(dest)],
                env=env,
                stdout=f,
                stderr=subprocess.STDOUT,
            ).returncode
            if games or (x.get("bossLast", 1) and parties):
                raise RuntimeError("action verification failed " + label)
            subprocess.run(
                [sys.executable, "series.py", str(dest)],
                env=env,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )
            subprocess.run(
                [sys.executable, "peerwait.py", str(dest)],
                env=env,
                check=True,
                stdout=f,
                stderr=subprocess.STDOUT,
            )
    row = one(dest)
    if x["market"] and row["sold"] is None or row["fault"] != "ok":
        raise ValueError(label + " proof " + str(row["fault"]))
    print(
        label,
        *(
            f"{k}={row[k]}"
            for k in [
                "ops",
                "core95",
                "reward95",
                "spike",
                "peer95",
                "rel95",
                "clears",
                "planned",
                "peak",
                "fault",
            ]
        ),
        "swapoutMiB=",
        meta["memoryChange"].get("SwapoutsMiB"),
        flush=True,
    )
    return row


if __name__ == "__main__":
    p = Path(sys.argv[1])
    grid = json.loads(p.read_text())
    assert len({r["label"] for r in grid}) == len(grid) > 0
    results = []
    errors = []
    for plan in grid:
        try:
            results.append(measure(plan))
            export(results, p.with_suffix(".csv"))
        except Exception as e:
            print("EXCLUDED", plan["label"], e, flush=True)
            errors.append(plan["label"])
            if len(errors) >= 2 and not plan.get("skip", False):
                break
    if errors:
        print("Needs review", errors)
        sys.exit(1)
