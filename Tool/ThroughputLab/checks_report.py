"""Check TRX regressions and restart audits using only locally produced replay directories."""

import argparse
import hashlib
import json
from collections import Counter
from pathlib import Path
from xml.etree import ElementTree as ET

from replay import BENCH, HERE, PVF_SHA, SERVER, STACKS, require, sha


def inputs(directory, layers):
    info = json.loads((directory / "manifest.json").read_text())
    require(
        (info["server"], info["benchmark"], info["pvf"]) == (SERVER, BENCH, PVF_SHA),
        "Different source, benchmark or archive",
    )
    files = info["overlays"]
    require(set(layers) <= files.keys(), "Missing required overlay")
    for key, digest in files.items():
        require(key.isalnum(), "Unexpected overlay name")
        require(sha(HERE / "overlays" / (key + ".patch")) == digest, "Modified " + key + " patch")
    return files


def read_tests(directory):
    counts = Counter()
    failed, skipped = Counter(), Counter()
    groups = Counter()
    for path in sorted((directory / "tests").glob("*.trx")):
        tree = ET.parse(path)
        cases = {
            it.attrib["id"]: it.find("{*}TestMethod").attrib["className"]
            for it in tree.findall(".//{*}UnitTest")
        }
        for outcome in tree.findall(".//{*}UnitTestResult"):
            attrs = outcome.attrib
            owner = cases[attrs["testId"]]
            key = owner, attrs["testName"]
            counts[key] += 1
            groups[owner.split(".")[-1]] += 1
            if attrs["outcome"] == "NotExecuted":
                skipped[key] += 1
            elif attrs["outcome"] != "Passed":
                # Keep full diagnostics only in the original local .trx.
                message = outcome.findtext(".//{*}Message") or ""
                digest = hashlib.sha256(message.encode()).hexdigest()
                failed[key, attrs["outcome"], digest] += 1
    require(counts.total() > 0, "No test results")
    return counts, failed, skipped, groups


def suite(directory, tag, baseline):
    files = inputs(directory, STACKS[tag])
    tests, errors, skipped, groups = read_tests(directory)
    previous, known, ignored, _ = baseline
    missing = previous - tests
    new = errors - known
    result = dict(
        total=tests.total(),
        passed=tests.total() - errors.total() - skipped.total(),
        failed=errors.total(),
        skipped=skipped.total(),
        added=(tests - previous).total(),
        missing=missing.total(),
        newErrors=new.total(),
        newSkips=(skipped - ignored).total(),
        failureDigests=sorted(k[2] for k in errors.elements()),
        labClasses={k: v for k, v in sorted(groups.items()) if k not in baseline[3]},
        overlays=sorted(files),
    )
    return result


def restarts(directory):
    tags = ("Home", "Island", "Harbor", "Field")
    inputs(directory, {"Withheld"}.union(*(STACKS[k] for k in tags)))
    audits = {}
    for tag in tags:
        path = directory / "lab" / ("interrupt-" + tag) / "restart-audit.json"
        data = json.loads(path.read_text())
        require(data["hosts"] == 4 and data["mode"] == tag, "Wrong crash scenario")
        before, first, second = data["checks"]
        require(
            before["boot"] == 0
            and before["sales"] == 4
            and before["custody"] == 196
            and before["heldFacts"] >= 4
            and before["mailCount"] == 0,
            "Pre-crash facts missing",
        )
        for n, boot in enumerate([first, second], start=1):
            require(
                boot["boot"] == n
                and boot["mailCount"] == 4
                and boot["mailItems"] == 196
                and boot["custody"] == 0
                and boot["credited"] == 4
                and boot["stocks"] == 204
                and boot["priorProcessedOnce"] == before["heldFacts"]
                and boot["returned"] == (4 if n == 1 else 0),
                "Restart audit failed",
            )
        audits[tag] = data["checks"]
    return audits


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--raw", type=Path, required=True)
    cli.add_argument("--suite", action="append", metavar="TAG=DIR", required=True)
    cli.add_argument("--restart", type=Path, required=True)
    cli.add_argument("--out", type=Path, required=True)
    args = cli.parse_args()
    baseline = read_tests(args.raw)
    suites = {"Raw": suite(args.raw, "Raw", baseline)}
    for candidate in args.suite:
        name, folder = candidate.split("=", 1)
        require(name in STACKS and name not in suites, "Unknown or duplicate candidate")
        suites[name] = suite(Path(folder), name, baseline)
    with args.out.open("x") as f:
        json.dump(dict(suites=suites, restarts=restarts(args.restart)), f, indent=2)
        f.write("\n")
    require(
        all(not any(s[k] for k in ("missing", "newErrors", "newSkips")) for s in suites.values()),
        "Regression versus Raw, see the output for counts",
    )
    print("No new failing, skipped or missing tests. Original failures:", suites["Raw"]["failed"])


if __name__ == "__main__":
    main()
