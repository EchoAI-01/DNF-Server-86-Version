#!/bin/zsh
# Usage: labsnap.sh <name> [repo]
# Snapshots the repo's worktree (tracked and untracked files, .gitignore respected) as refs/lab/<name>-src without
# touching HEAD or the index, then commits LabStats.patch on top as refs/lab/<name>. Measure refs/lab/<name> with
# labrun.sh. Lab refs carry instrumentation: never merge or push them.
set -euo pipefail
name=$1
repo=${2:-$(git rev-parse --show-toplevel)}
patch=${0:A:h}/LabStats.patch
tmp=$(mktemp -d)
trap 'rm -rf $tmp' EXIT
cd $repo
export GIT_INDEX_FILE=$tmp/index
git read-tree HEAD
git add -A
src=$(git -c user.name=lab -c user.email=lab@local commit-tree $(git write-tree) -p HEAD -m "lab: $name snapshot")
git update-ref refs/lab/$name-src $src
git apply --cached $patch
lab=$(git -c user.name=lab -c user.email=lab@local commit-tree $(git write-tree) -p $src -m "lab: $name with executor and ledger stats")
unset GIT_INDEX_FILE
git update-ref refs/lab/$name $lab
echo "refs/lab/$name $lab (source refs/lab/$name-src $src)"
