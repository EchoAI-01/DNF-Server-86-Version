"""Protocol sale -> ungraceful loss of only this temporary host -> two independent cold restarts.
No test against a development listener. No path or PID is accepted as input.
"""

import contextlib
import hashlib
import json
import os
import re
import secrets
import shutil
import signal
import socket
import subprocess as sp
import sys
import time
from pathlib import Path

from factcheck import db
from worldbench.distinct import split
from worldbench.home import prepare

root = Path(__file__).resolve().parent
assert (
    Path.cwd() == root and len(sys.argv) == 3 and sys.argv[1] in ("Home", "Island", "Harbor", "Field")
)
assert re.fullmatch("[a-zA-Z0-9]+", sys.argv[2])
pvf = Path(os.environ["PVF_ARCHIVE_PATH"]).resolve(strict=True)
assert (
    hashlib.sha256(pvf.read_bytes()).hexdigest()
    == "8b77c5688b92df31c46942b59ed9d6d5dbb545476960bf8e27f3566aa3a17345"
)
tag = sys.argv[1]
one = tag in ("Home", "Harbor")
hosts = 4
n = 160
d = root / ("interrupt-" + sys.argv[2])
for port in [t + i for t in (7001, 10010, 18785) for i in range(hosts)]:
    with socket.socket() as sock:
        assert sock.connect_ex(("127.0.0.1", port)) != 0, port
d.mkdir(mode=0o700)
(d / "lab-only.flag").touch()
shutil.copyfile(root / "seed160/accounts.json", d / "accounts.json")
work = d / "server0"
shutil.copytree(root / ("pubPause" + tag), work)
paths = []
for i in range(1 if one else hosts):
    path = d / f"server{i}/Data"
    shutil.copytree(root / "seed160/Data", path, dirs_exist_ok=True)
    if not one:
        split(d, i, hosts, n)
    paths.append(path / "test.db")
base = {
    k: v
    for k, v in os.environ.items()
    if not k.startswith(
        ("LAB_", "Database__", "Gameplay__", "LauncherAuth__", "Networking__", "DOTNET_GC", "GmWeb__")
    )
}
base.update(
    LAB_HOSTS="4",
    LAB_MEMSTATUS="0" if tag in ("Field", "Harbor") else "1",
    LAB_PANEL="1" if tag in ("Field", "Harbor") else "0",
    CHANNELS="4",
    LAB_CHANNELS="4",
    LAB_ONE_FILE=str(int(one)),
    LAB_COMMON_WRITE=str(int(one)),
    LAB_HOME=str(int(one)),
    LAB_DISTINCT=str(int(not one)),
    LAB_PVF="1",
    LAB_ADMISSION="8",
    LAB_RATIO="2",
    LAB_SWEEP="1",
    LAB_READS="2",
    LAB_DUE="1",
    LAB_SAME_BANK=str(int(one)),
    LAB_BULK="1",
    DOTNET_gcServer="1",
    DOTNET_GCHeapCount="4",
    Gameplay__FixedWorkers="true",
    Gameplay__Partitioned="true",
    Gameplay__OwnerWorkers="C",
    Gameplay__SelectionPreparation="true",
    Database__PreparedCommands="true",
    Database__RoomWrites="true",
    Database__MemoryKills="true",
    Database__BufferedWrites="false",
    PVF_ARCHIVE_PATH=str(pvf),
    GmWeb__Enabled="false",
    LauncherAuth__GateToken=secrets.token_hex(32),
)


def wait_for(predicate, procs, timeout=60):
    stop = time.monotonic() + timeout
    while time.monotonic() < stop:
        if any(p.poll() is not None for p in procs):
            raise RuntimeError("test child exited before checkpoint")
        if predicate():
            return
        time.sleep(0.08)
    raise TimeoutError(predicate)


def stop(p, terminate=False):
    if p is None or p.poll() is not None:
        return
    if terminate:
        p.kill()
    else:
        p.terminate()
    try:
        p.wait(35)
    except sp.TimeoutExpired:
        p.kill()
        p.wait(5)
        raise


@contextlib.contextmanager
def boot(i):
    if one:
        prepare(d, hosts, n)
    (d / "all-ready").unlink(missing_ok=True)
    env = {**base, "LAB_HALT_INVENTORY": str(int(i == 0))}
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
    with (d / f"host-{i}.log").open("xb") as log:
        h = sp.Popen(
            args,
            cwd=work,
            env=env,
            stdout=log,
            stderr=sp.STDOUT,
            stdin=sp.DEVNULL,
            start_new_session=True,
        )
        try:
            wait_for(lambda: (d / "all-ready").exists(), [h], 115)
            if tag in ("Field", "Harbor"):
                assert (d / f"host-{i}.log").read_text().count(
                    "SQLite memory reporting 0 result 0 reported 0"
                ) == 1
            yield h
        finally:
            stop(h)
    if i > 0:
        assert h.returncode == 0, h.returncode


def capture():
    result = {}
    ids = {}
    mails = set()
    for k, path in enumerate(paths):
        with contextlib.closing(db(path)) as c:
            assert not c.execute("PRAGMA foreign_key_check").fetchall()
            assert c.execute("PRAGMA integrity_check").fetchall() == [("ok",)]
            for i in range(hosts) if one else [k]:
                for role in (16, 18):
                    account = i * 20 + role + 1
                    cid, gold = c.execute(
                        "select character_id,carried_gold from characters join character_stats using(character_id) where account_id=? and slot_index=0",
                        (account,),
                    ).fetchone()
                    stock = c.execute(
                        "select coalesce(sum(count),0) from item_slots where owner_scope='character' and owner_id=? and id=3151 and list_type=0",
                        (cid,),
                    ).fetchone()[0]
                    custody = c.execute(
                        "select coalesce(sum(item_count),0) from private_store_custody where owner_id=? and item_id=3151",
                        (cid,),
                    ).fetchone()[0]
                    rows = c.execute(
                        """select m.message_id,a.item_count from mailbox_messages m join mailbox_attachments a using(message_id)
      where m.receiver_character_id=? and m.body like '个人商店已关闭%' and a.item_template_id=3151""",
                        (cid,),
                    ).fetchall()
                    result[i, role] = (gold, stock, custody, sum(q for _, q in rows))
                    mails.update((i, v) for v, _ in rows)
            ids.update(
                {
                    event: (state, attempts, processed is not None)
                    for event, state, attempts, processed in c.execute(
                        "select event_id,state,attempt_count,processed_at from domain_event_deliveries where subscriber_id='quest.inventory'"
                    )
                }
            )
    return result, ids, mails


def finished():
    for path in paths:
        with contextlib.closing(db(path)) as c:
            if c.execute("SELECT 1 FROM private_store_custody LIMIT 1").fetchone():
                return False
            if c.execute("SELECT 1 FROM domain_event_deliveries WHERE state!=1 LIMIT 1").fetchone():
                return False
    return True


status = []
with boot(0) as host:
    with (d / "client.log").open("xb") as log:
        client = sp.Popen(
            [
                "dotnet",
                str(root / "crashclient/src/bin/Release/net10.0/JP86.GameplayBench.dll"),
                "jp",
                "160",
                "1",
            ],
            cwd=d,
            env=base,
            stdout=log,
            stderr=sp.STDOUT,
            stdin=sp.DEVNULL,
            start_new_session=True,
        )
        try:
            wait_for(lambda: (d / "partial-sales-confirmed").exists(), [client, host])
            assert host.poll() is None and (d / "lab-only.flag").is_file()
            stop(host, terminate=True)
            assert host.returncode == -signal.SIGKILL
        finally:
            stop(client)
before, pending, no_mail = capture()
assert not no_mail
debt = {key for key, value in pending.items() if value == (0, 0, False)}
assert len(debt) >= hosts, len(debt)
for i in range(hosts):
    assert before[i, 16] == (900099, 50, 49, 0), before[i, 16]
    assert before[i, 18] == (899900, 1, 0, 0), before[i, 18]
status.append(dict(boot=0, sales=4, custody=196, mailCount=0, heldFacts=len(debt)))
print(d.name, status, flush=True)
last = None
for i in (1, 2):
    with boot(i) as host:
        wait_for(finished, [host], 40)
        wait_for(
            lambda: (
                (d / f"host-{i}.log").read_text().count("Lab store return observation") >= hosts * 2
            ),
            [host],
            20,
        )
    current, deliveries, mails = capture()
    for k in range(hosts):
        assert current[k, 16] == (900099, 50, 0, 49), current[k, 16]
        assert current[k, 18] == before[k, 18], current[k, 18]
    assert len(mails) == hosts and all(deliveries[key] == (1, 1, True) for key in debt)
    if last is not None:
        assert last == (current, mails)
    log = (d / f"host-{i}.log").read_text()
    assert not re.search(r" (fail|crit): ", log)
    returned = sum(int(n) for n in re.findall(r"^Lab store return observation (\d+)$", log, re.M))
    assert returned == (4 if i == 1 else 0), returned
    last = current, mails
    status.append(
        dict(
            boot=i,
            custody=0,
            stocks=204,
            returned=returned,
            mailCount=len(mails),
            mailItems=196,
            credited=4,
            priorProcessedOnce=len(debt),
        )
    )
    print(d.name, status[-1], flush=True)
(d / "restart-audit.json").write_text(json.dumps(dict(hosts=hosts, mode=tag, checks=status), indent=2))
