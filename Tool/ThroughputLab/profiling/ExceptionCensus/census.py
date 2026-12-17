#!/usr/bin/env python3
"""Tally exception-census.txt files by exception type and first application frame, one column per file.

Rows thrown after the server got its stop signal keep the hook's "[stop] " prefix.

usage: census.py <exception-census.txt>...   (column names come from the run directory)
"""
import collections
import re
import sys


def entries(path):
    found, current = [], None
    for line in open(path, encoding="utf-8").read().split("\n"):
        if re.match(r"^\d+\t", line):
            count, head = line.split("\t", 1)
            current = [int(count), head, []]
            found.append(current)
        elif line.startswith("    ") and current:
            current[2].append(line.strip())
    return found


def key(head, frames):
    phase = "[stop] " if head.startswith("[stop] ") else ""
    return phase + describe(head[len(phase):], frames)


def describe(head, frames):
    kind, _, message = head.partition(" | ")
    kind = kind.split(".")[-1]
    ours = [f for f in frames if f.startswith("Dfo.")]
    other = [f for f in frames if not f.startswith(("System.", "Microsoft."))]
    where = (ours or other or frames or ["?"])[0]
    if kind == "InventorySlotMappingException":
        # Who walked the list: the first domain frame above the container plumbing.
        caller = next((f for f in ours if not re.search(r"LegacyInventoryStorageCoordinates|BusinessItemContainer|ItemContainerOperations", f)), "?")
        return f"{kind} [{message[:48]}] <- {caller}"
    if kind in ("IOException", "SocketException", "InvalidDataException"):
        return f"{kind} [{message[:60]}] {where}"
    return f"{kind} {where}"


def main(paths):
    columns = []
    for path in paths:
        name = next((part for part in reversed(path.split("/")) if part.startswith("N")), path)
        tally = collections.Counter()
        for count, head, frames in entries(path):
            tally[key(head, frames)] += count
        columns.append((name, tally))
    total = collections.Counter()
    for _, tally in columns:
        total.update(tally)
    print("\t".join(name for name, _ in columns))
    for row, _ in total.most_common():
        print("\t".join(str(tally.get(row, 0)) for _, tally in columns), "\t", row)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    main(sys.argv[1:])
