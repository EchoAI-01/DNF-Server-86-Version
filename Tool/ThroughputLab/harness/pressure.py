"""Machine counters at test boundaries, no background collection."""

import platform
import re
import subprocess
import sys
import time


def snapshot():
    result = {"ts": time.time(), "os": platform.system()}
    if sys.platform == "darwin":
        notes = subprocess.check_output(["vm_stat"], text=True)
        for line in notes.splitlines():
            if ":" not in line:
                continue
            k, raw = line.split(":", 1)
            if k in [
                "Swapins",
                "Swapouts",
                "Compressions",
                "Decompressions",
                "Pages occupied by compressor",
                "Pages free",
                "File-backed pages",
                "Pages wired down",
            ]:
                result[k] = int(raw.strip().rstrip("."))
        result["page"] = int(re.search("page size of (\\d+) bytes", notes)[1])
    return result


def brief(start, end):
    return {
        k + "MiB": round((end[k] - start[k]) * end["page"] / 1048576, 2)
        for k in ["Swapins", "Swapouts", "Compressions", "Decompressions"]
        if k in start and k in end
    }


if __name__ == "__main__":
    print(snapshot())
