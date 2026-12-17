"""One local observer client for N independent worlds. Only the explicit one-file control shares a test database."""

import asyncio as a
import hashlib
import json
import os
import secrets
import shutil
import socket
import statistics as st
import struct
import sys
import time
from pathlib import Path

import psutil

clock = time.perf_counter
root = Path.cwd()
pvf = Path(os.environ["PVF_ARCHIVE_PATH"]).resolve(strict=True)
sha = hashlib.sha256(pvf.read_bytes()).hexdigest()
assert sha == "8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345"
os.environ["LauncherAuth__GateToken"] = secrets.token_hex(32)
n, sec = map(int, sys.argv[2:4])
hosts = int(os.environ["LAB_HOSTS"])
channels = int(os.environ["CHANNELS"])
single = os.getenv("LAB_ONE_FILE") == "1"
assert 1 <= hosts <= channels <= 8 and channels % hosts == 0 and n % (20 * channels) == 0
seed = root / f"{os.environ.get('FIXTURE', 'seed')}{n}"
name = sys.argv[1]
folder = root / name
env = json.loads(os.getenv("SERVER_ENV", "{}"))
assert all(k.startswith(("LAB_", "DOTNET_", "Database__")) for k in env)


async def exchange(r, w, m):
    w.write(struct.pack("<BBIIB", 124, m, 11, 0, 0))
    await w.drain()
    c, k, l, s, b = struct.unpack("<BBIIB", await r.readexactly(11))
    assert c == 124 and k == m + 1 and b == 1 and 11 < l < 2000000, (m, c, k, l, b)
    data = await r.readexactly(l - 11)
    if m == 11:
        assert len(data) == 36 and data[4:12].isdigit()
    return l


async def ready(i, p, start):
    while p.returncode is None and clock() - start < 160:
        try:
            r, w = await a.wait_for(a.open_connection("127.0.0.1", 7001 + i), 4)
        except ConnectionRefusedError:
            await a.sleep(0.05)
            continue
        try:
            sizes = [await a.wait_for(exchange(r, w, m), 8) for m in [11, 5, 17, 9]]
            return dict(i=i, ready=clock() - start, sizes=sizes)
        finally:
            w.close()
            await w.wait_closed()
    raise RuntimeError(f"host {i} did not start, exit={p.returncode}")


def usage(proc):
    try:
        return [proc.memory_info().rss / 1048576, sum(proc.cpu_times()[:2])] if proc else [0, 0]
    except psutil.NoSuchProcess:
        return [0, 0]


async def stop(p):
    if p.returncode is None:
        try:
            p.terminate()
        except ProcessLookupError:
            pass
        try:
            await a.wait_for(p.wait(), 40)
        except TimeoutError:
            p.kill()
            await p.wait()
    return p.returncode


async def run():
    for port in [x + i for x in [18785, 7001] for i in range(hosts)] + list(
        range(10010, 10010 + channels)
    ):
        with socket.socket() as check:
            assert check.connect_ex(("127.0.0.1", port)) != 0, port
    folder.mkdir(mode=0o700)
    shutil.copyfile(seed / "accounts.json", folder / "accounts.json")
    (folder / "run-config.json").write_text(
        json.dumps(
            {
                k: v
                for k, v in os.environ.items()
                if k.startswith(("Gameplay__", "Database__"))
                or k
                in (
                    "PUB",
                    "MARKET",
                    "TWO_CHANNELS",
                    "SERVER_ENV",
                    "SECONDS_GAME",
                    "CLIENT",
                    "SPREAD",
                    "KILL_MS",
                    "LAB_TEMPO",
                    "CHANNELS",
                    "LAB_HOSTS",
                    "LAB_ONE_FILE",
                    "LAB_COMMON_WRITE",
                    "LAB_PVF",
                    "LAB_FUSED",
                    "FIXTURE",
                    "LAB_DISTINCT",
                    "LAB_HOME",
                )
            },
            indent=2,
        )
    )
    trace = None
    jobs = []
    ps = []
    logs = []
    samples = []
    phase = "start"
    cps = None
    task = None
    for i in range(hosts):
        work = folder / f"server{i}"
        if i > 0 and single:
            continue
        if i == 0:
            shutil.copytree(os.environ["PUB"], work)
        shutil.copytree(seed / "Data", work / "Data", dirs_exist_ok=True)
    if os.getenv("LAB_DISTINCT") == "1":
        assert not single
        from distinct import split

        (folder / "lab-only.flag").touch()
        hashes = [split(folder, j, hosts, n) for j in range(hosts)]
        (folder / "input-hashes.json").write_text(json.dumps(hashes))
    if os.getenv("LAB_HOME") == "1":
        assert single
        from home import prepare

        (folder / "lab-only.flag").touch()
        prepare(folder, hosts, n)
    start = clock()

    async def monitor():
        while all(p.returncode is None for p in jobs):
            per = [usage(pr) for pr in ps]
            samples.append([round(clock() - start, 4), phase, *map(sum, zip(*per)), *usage(cps), per])
            await a.sleep(0.25)

    try:
        (folder / "lab-only.flag").touch()
        for i in range(1):
            work = folder / f"server{i}"
            args = [
                "dotnet",
                "Dfo.Server.Host.dll",
                "--LauncherAuth:Enabled=true",
                "--Networking:Enabled=true",
                "--Networking:TcpBindAddress=127.0.0.1",
                "--Networking:UdpDiscoveryEnabled=false",
                "--Pvf:ArchivePath=" + str(pvf),
                "--Logging:LogLevel:Default=Warning",
                "--Logging:LogLevel:Dfo.Server.Application.Execution.GameplayExecutor=Information",
            ]
            logs.append((folder / f"host-{i}.log").open("wb"))
            process_env = {
                **os.environ,
                **env,
                "LAB_INDEX": str(i),
                "LAB_CHANNELS": str(channels),
                "PVF_ARCHIVE_PATH": str(pvf),
            }
            p = await a.create_subprocess_exec(
                *args,
                cwd=work,
                stdin=a.subprocess.DEVNULL,
                stdout=logs[-1],
                stderr=logs[-1],
                env=process_env,
                start_new_session=True,
            )
            jobs.append(p)
            ps.append(psutil.Process(p.pid))
        (folder / "pid").write_text(" ".join(str(p.pid) for p in jobs))
        task = a.create_task(monitor())
        while not (folder / "all-ready").exists():
            if clock() - start > 150 or jobs[0].returncode is not None:
                raise RuntimeError("co-host did not start")
            await a.sleep(0.05)
        statuses = await a.gather(*(ready(i, jobs[0], start) for i in range(hosts)))
        results = dict(server="jp", sha256=sha, ready=clock() - start, hosts=hosts, statuses=statuses)
        print(name, statuses, flush=True)
        phase = "setup"
        client = await a.create_subprocess_exec(
            "dotnet",
            str(root / os.environ["CLIENT"] / "bin/Release/net10.0/JP86.GameplayBench.dll"),
            "jp",
            str(n),
            str(sec),
            cwd=folder,
            stdout=a.subprocess.PIPE,
            stderr=a.subprocess.STDOUT,
        )
        cps = psutil.Process(client.pid)
        try:
            async with a.timeout(max(420, n // 10 + sec + 180)):
                with (folder / "client.log").open("wb") as f:
                    async for line in client.stdout:
                        f.write(line)
                        f.flush()
                        if line.strip() == b"measuring":
                            phase = "measure"
                            (folder / "origin").write_text(str(time.monotonic_ns()))
                            if os.environ.get("LAB_NATIVE_SAMPLE") == "1":
                                assert trace is None and len(jobs) == 1 and jobs[0].returncode is None
                                child = ps[0]
                                assert child.ppid() == os.getpid() and child.pid == jobs[0].pid
                                assert Path(child.cwd()).samefile(folder / "server0")
                                with (folder / "profile.log").open("xb") as detail:
                                    trace = await a.create_subprocess_exec(
                                        "/usr/bin/sample",
                                        str(child.pid),
                                        "25",
                                        "8",
                                        "-file",
                                        str(folder / "native.sample"),
                                        stdin=a.subprocess.DEVNULL,
                                        stdout=detail,
                                        stderr=detail,
                                    )
                        if line.strip() == b"done":
                            phase = "logout"
                        if not all(p.returncode is None for p in jobs):
                            raise RuntimeError("premature host exit")
                if await client.wait():
                    raise RuntimeError("client failed " + name)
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
    finally:
        if trace is not None and trace.returncode is None:
            try:
                await a.wait_for(trace.wait(), 15)
            except TimeoutError:
                if trace.returncode is None:
                    try:
                        trace.kill()
                    except ProcessLookupError:
                        pass
                await trace.wait()
        codes = await a.gather(*(stop(p) for p in jobs))
        if task:
            await task
        (folder / "samples.json").write_text(json.dumps(samples))
        for f in logs:
            f.close()
        (folder / "host.log").write_bytes(
            b"\n".join((folder / f"host-{i}.log").read_bytes() for i in range(len(logs)))
        )
    if os.environ.get("LAB_NATIVE_SAMPLE") == "1":
        from native_counts import parse

        assert trace is not None and trace.returncode == 0
        with (folder / "native.sample").open() as stream:
            counters = parse(stream)
        assert counters["samples"]["sql"] > 0 and counters["unparsed"] == 0
        (folder / "native-counts.json").write_text(json.dumps(counters, indent=2))
    results["exitCodes"] = codes
    print(results["rss"], results["peak"], codes, flush=True)
    assert all(c == 0 for c in codes), codes
    (folder / "result.json").write_text(json.dumps(results, indent=2))


a.run(run())
