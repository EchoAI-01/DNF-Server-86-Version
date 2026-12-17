#!/bin/zsh
# Usage: sat.sh <label>...
# Executor throughput over the saturated five-second windows (busy >= 95%) of labrun.sh runs, then the command types
# with the most executor time (count, total ms, us per job).
runs=${LAB_RUNS:-$HOME/project/JP86-Benchmark/testoutput/lab-runs}
for r in "$@"; do
  awk -F'\t' -v r=$r '{b=$3; sub("%","",b); if (b+0 >= 95) {j+=$5*5; t+=$5*5*$7; q+=$9; n++}}
    END {if (n) printf "%-12s windows %d  jobs/s %.0f  us/job %.0f  avgq %.0f\n", r, n, j/(n*5), t/j, q/n; else print r, "no saturated window"}' \
    $runs/$r/executor.tsv
  sort -t$'\t' -k3,3nr $runs/$r/executor-types.tsv | head -${TOP:-12} | awk -F'\t' '{printf "  %-44s %7d %8d ms %7d us\n", $1, $2, $3, $4}'
done
