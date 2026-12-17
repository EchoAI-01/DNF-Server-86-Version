"""Offline macOS sample parser. One inclusive hit per category per thread sample."""

import re
from collections import Counter

entry = re.compile(r"^([ |+!:]*)(\d+)\s+(\S+)")


def parse(lines):
    stack = []
    unmatched = 0
    active = False
    samples = Counter()
    mutex = Counter()
    paths = Counter()
    for line in lines:
        if line.startswith("Call graph:"):
            active = True
            continue
        if line.startswith("Total number in stack"):
            break
        if not active or not line.strip():
            continue
        m = entry.match(line)
        if not m:
            unmatched += 1
            continue
        depth = len(m[1])
        n = int(m[2])
        symbol = m[3]
        while stack and stack[-1][0] >= depth:
            stack.pop()
        marks = stack[-1][1] if stack else frozenset()
        keys = set()
        if symbol.startswith("Thread_"):
            keys.add("thread")
        if "libe_sqlite3.dylib" in line:
            keys.add("sql")
        if symbol in (
            "__psynch_mutexwait",
            "_pthread_mutex_firstfit_lock_wait",
            "__ulock_wait",
            "__ulock_wait2",
            "__psynch_mutexdrop",
        ):
            if symbol != "__psynch_mutexdrop":
                keys.add("mutexWait")
                if "sql" in marks:
                    keys.add("sqliteWait")
                    if "sqliteWait" not in marks:
                        frames = [s[2] for s in stack if s[3]]
                        mutex[frames[-1] if frames else "?"] += n
                        paths["/".join(frames[-4:])] += n
        if "sql" in marks and (
            "Malloc" in symbol or "MemMalloc" in symbol or "Free" in symbol or "malloc" in symbol
        ):
            keys.add("sqliteMemory")
        if "sql" in marks and "sqlite3Reprepare" in symbol:
            keys.add("reprepare")
        if "sql" in marks and ("mutex" in symbol or "os_unfair" in symbol):
            keys.add("sqliteMutex")
        for k in keys - marks:
            samples[k] += n
        stack.append((depth, marks | keys, symbol, "libe_sqlite3.dylib" in line))
    data = dict(
        samples=samples, mutex=mutex.most_common(10), origins=paths.most_common(16), unparsed=unmatched
    )
    return data
