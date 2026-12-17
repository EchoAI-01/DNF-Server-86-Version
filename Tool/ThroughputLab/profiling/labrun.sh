#!/bin/zsh
# Usage: labrun.sh <Build> <rev> <label>
# One 1280-player, 8-channel, 45-second mixed run of <rev> published as <Build>, without a sampler. Needs a lab
# directory prepared once by `replay.py --prepare` (LAB_PREPARED). Client results go to the compare-* directory that
# upstream.py prints in run.log; a build from labsnap.sh also writes executor.tsv, executor-types.tsv, ledger.tsv and
# cache-statements.tsv to $LAB_RUNS/<label>.
set -euo pipefail
build=$1 rev=$2 label=$3
lab=${0:A:h:h}
bench=${LAB_BENCH:-$HOME/project/JP86-Benchmark}
prepared=${LAB_PREPARED:-$bench/testoutput/throughput-d52cspww/lab}
python=${LAB_PYTHON:-$bench/testoutput/setup/venv/bin/python}
out=${LAB_RUNS:-$bench/testoutput/lab-runs}/$label
mkdir -p $out
rm -f $out/*.tsv(N)
cat > $out/plan.json <<J
[{"label": "$label", "flavor": "ours", "build": "$build", "n": 1280, "channels": 8, "sec": 45, "tempo": 100, "pace": 60, "spread": 0}]
J
export LAB_STATS_DIR=$out
cd $lab
$python -B upstream.py --benchmark $bench --pvf $bench/testoutput/dec14/Script.pvf --borrow $prepared \
  --build $build=$rev --plan $out/plan.json > $out/run.log 2>&1
grep "ops=" $out/run.log
