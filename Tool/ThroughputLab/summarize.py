# Usage: summarize.py <lab dir> [label prefix]. Prints one line per run, valid or not.
import json, os, sys
from pathlib import Path
lab = Path(sys.argv[1]); prefix = sys.argv[2] if len(sys.argv) > 2 else ""
os.chdir(lab); sys.path.insert(0, str(lab))
from gather import one
load = lambda p: json.loads(p.read_text()) if p.exists() else {}
out = []
for d in sorted([*lab.glob("N*jp"), *lab.glob("worldbench/N*jp")], key=lambda p: p.stat().st_mtime):
    s, pr = load(d / "score.json"), load(d / "proof.json")
    if not s or not s["name"].startswith(prefix): continue
    try: g = one(d); full = True
    except Exception: g = {}; full = False
    bad = [k for k, v in (pr.get("checks") or {}).items() if not v]
    dem = (pr.get("demand") or {}).get("clears", {})
    out.append(dict(label=s["name"], n=s["players"], ops=s["ops"], p95=s["p95"], core95=g.get("core95"),
        rel95=g.get("rel95"), cpu=s["cpu"], msop=round(s["cpu"] * 10 / s["ops"], 1) if s["ops"] else None,
        pending=s["pending"], clears=f'{dem.get("completed")}/{dem.get("started")}', fail=s["failure"],
        rss=s["rss"], valid=full and not bad, bad=",".join(bad)))
cols = "label n ops p95 core95 rel95 cpu msop pending clears fail rss valid bad".split()
print("\t".join(cols))
for r in out: print("\t".join(str(r[c]) for c in cols))
json.dump(out, open(Path(os.environ.get("OUT", "/dev/null")), "w"), indent=1) if os.environ.get("OUT") else None
