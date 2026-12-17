import asyncio as a
import hashlib
import json
import os
import secrets
import shutil
import statistics as st
import struct
import sys
import time
from pathlib import Path

import psutil

os.environ["LauncherAuth__GateToken"] = secrets.token_hex(32)
clock = time.perf_counter
root = Path.cwd()
pvf = Path(os.environ["PVF_ARCHIVE_PATH"]).resolve(strict=True)
assert pvf.stat().st_size == 74904030
sha = hashlib.sha256(pvf.read_bytes()).hexdigest()


async def exchange(r, w, m):
    w.write(struct.pack("<BBIIB", 124, m, 11, 0, 0))
    await w.drain()
    c, k, l, s, b = struct.unpack("<BBIIB", await r.readexactly(11))
    assert c == 124 and k == m + 1 and b == 1 and 11 < l < 2000000, (m, c, k, l, b)
    data = await r.readexactly(l - 11)
    if m == 11:
        assert len(data) == 36 and data[4:12].isdigit()
    return l


async def connect():
    r, w = await a.open_connection("127.0.0.1", 7001)
    try:
        return r, w, await exchange(r, w, 11)
    except BaseException:
        w.close()
        raise


async def run(kind, name):
    folder = root / name
    folder.mkdir(mode=0o700)
    if int(sys.argv[3]) != 0:
        shutil.copyfile(
            root / (os.environ["FIXTURE"] + sys.argv[2]) / "accounts.json", folder / "accounts.json"
        )
    work = folder / "server"
    shutil.copytree(os.getenv("PUB", "pub"), work)
    # The upstream comparison server (rewio ServerS4A21) ships as a self-contained single file,
    # has no launcher HTTP and creates accounts on first game login, so the client logs in by mId.
    upstream = os.getenv("LAB_FLAVOR") == "upstream"
    args = [str(work / "DfoServer"), "--server-ip", "127.0.0.1"] if upstream else [
        "dotnet",
        "Dfo.Server.Host.dll",
        "--LauncherAuth:Enabled=true",
        "--LauncherAuth:ListenUrl=http://127.0.0.1:18785",
        "--Networking:Enabled=true",
        "--Networking:TcpBindAddress=127.0.0.1",
        "--Networking:UdpDiscoveryEnabled=false",
        "--Pvf:ArchivePath=" + str(pvf),
        "--Database:Path=" + str(work / "Data/test.db"),
        "--Logging:LogLevel:Default=Warning",
        "--Logging:LogLevel:Dfo.Server.Application.Execution.GameplayExecutor=Information",
    ]
    if int(sys.argv[3]) != 0:
        shutil.copytree(
            root / (os.environ["FIXTURE"] + sys.argv[2]) / "Data", work / "Data", dirs_exist_ok=True
        )
    if upstream:
        (work / "Data").mkdir(exist_ok=True)
    import socket

    with socket.socket() as check:
        assert check.connect_ex(("127.0.0.1", 7001)) != 0
    (folder / "run-config.json").write_text(
        json.dumps(
            {
                k: v
                for k, v in os.environ.items()
                if k == "FIXTURE"
                or k.startswith(("Gameplay__", "Database__"))
                or k
                in (
                    "LAB_FLAVOR",
                    "PUB",
                    "MARKET",
                    "TWO_CHANNELS",
                    "SERVER_ENV",
                    "TRACE",
                    "SECONDS_GAME",
                    "CLIENT",
                    "SPREAD",
                    "KILL_MS",
                    "LAB_TEMPO",
                    "CHANNELS",
                )
            },
            indent=2,
        )
    )
    log = (folder / "host.log").open("wb")
    start = clock()
    p = await a.create_subprocess_exec(
        *args,
        cwd=work,
        stdin=a.subprocess.DEVNULL,
        stdout=log,
        stderr=log,
        env=dict(
            os.environ,
            PVF_ARCHIVE_PATH=str(pvf),
            **({"INVENTORY_DATABASE_PATH": str(work / "Data/inventory.db")} if upstream else {}),
            **json.loads(os.getenv("SERVER_ENV", "{}")),
            # Diagnostics (profiling/ExceptionCensus): a startup hook for our server only, never the client.
            **({"DOTNET_STARTUP_HOOKS": os.environ["LAB_SERVER_HOOK"]} if os.getenv("LAB_SERVER_HOOK") and not upstream else {}),
        ),
        start_new_session=True,
    )
    (folder / "pid").write_text(str(p.pid))
    ps = psutil.Process(p.pid)
    samples = []
    phase = "start"
    cps = None

    async def monitor():
        while p.returncode is None:
            try:
                cs = [cps.memory_info().rss / 1048576, sum(cps.cpu_times()[:2])] if cps else [0, 0]
            except psutil.NoSuchProcess:
                cs = [0, 0]
            try:
                samples.append(
                    [
                        round(clock() - start, 4),
                        phase,
                        ps.memory_info().rss / 1048576,
                        sum(ps.cpu_times()[:2]),
                        *cs,
                    ]
                )
            except psutil.NoSuchProcess:
                return
            await a.sleep(0.25)

    task = a.create_task(monitor())
    try:
        while True:
            if p.returncode != None or clock() - start > 90:
                raise RuntimeError(name + " startup failed")
            try:
                r, w, l = await a.wait_for(connect(), 3)
                break
            except ConnectionRefusedError:
                await a.sleep(0.025)
        ready = clock() - start
        print(name, "ready", ready, flush=True)
        sizes = [l]
        for m in [5, 17, 9]:
            sizes.append(await a.wait_for(exchange(r, w, m), 4))
        print("sizes", sizes, flush=True)
        w.close()
        await w.wait_closed()
        results = dict(server=kind, sha256=sha, ready=ready, sizes=sizes, loads={})
        phase = "setup"
        count = int(sys.argv[2])
        n = int(sys.argv[3])
        client = await a.create_subprocess_exec(
            "dotnet",
            str(root / os.getenv("CLIENT", "src") / "bin/Release/net10.0/JP86.GameplayBench.dll"),
            "up" if upstream else kind,
            str(count),
            str(n),
            cwd=folder,
            stdout=a.subprocess.PIPE,
            stderr=a.subprocess.STDOUT,
        )
        cps = psutil.Process(client.pid)
        try:
            # Provisioning logs accounts in one by one; thousands of them outlast the measured run's bound.
            async with a.timeout(300 if n else 1800):
                with (folder / "client.log").open("wb") as f:
                    async for line in client.stdout:
                        f.write(line)
                        f.flush()
                        if line.strip() == b"measuring":
                            phase = "measure"
                            (folder / "origin").write_text(str(time.monotonic_ns()))
                        if line.strip() == b"done":
                            phase = "logout"
                if await client.wait():
                    raise RuntimeError("game failed " + name)
        finally:
            if client.returncode is None:
                client.kill()
                await client.wait()
        phase = "post"
        await a.sleep(2)
        results["rss"] = {
            s: st.median(x[2] for x in samples if x[1] == s) for s in set(x[1] for x in samples)
        }
        results["peak"] = max(x[2] for x in samples)
        (folder / "result.json").write_text(json.dumps(results, indent=2))
        print(results["rss"], results["peak"], flush=True)
    finally:
        (folder / "samples.json").write_text(json.dumps(samples))
        if p.returncode is None:
            # Upstream saves its in-memory inventory only on Ctrl+C; SIGTERM would skip the save.
            p.send_signal(2) if upstream else p.terminate()
            try:
                await a.wait_for(p.wait(), 120 if upstream else 20)
            except TimeoutError:
                p.kill()
                await p.wait()
        await task
        log.close()
    assert p.returncode == 0, (name, p.returncode)


assert sys.argv[4:] == ["jp"]
a.run(run("jp", sys.argv[1] + "0jp"))
