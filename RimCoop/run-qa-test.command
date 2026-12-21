#!/bin/bash
# RimCoop: the main two-game QA (tests/Integration/run.sh). Output: ../../QA/results/qa-test.txt (logs of each run: ../../QA/results/runs/)
cd "$(dirname "$0")"
QA="$(cd ../.. && pwd)/QA/results"; mkdir -p "$QA"
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
echo "Started $(date)" | tee "$QA/qa-test.txt"
bash tests/Integration/run.sh ${RIMCOOP_QA_ARGS:-} 2>&1 | tee -a "$QA/qa-test.txt"
echo "Finished $(date)" | tee -a "$QA/qa-test.txt"
