#!/bin/bash
# RimCoop: the main two-game QA (qa/run.sh). Output: ../../QA/qa-test.txt (logs of each run: ../../QA/runs/)
cd "$(dirname "$0")"
QA="$(cd ../.. && pwd)/QA"; mkdir -p "$QA"
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
echo "Started $(date)" | tee "$QA/qa-test.txt"
bash qa/run.sh ${RIMCOOP_QA_ARGS:-} 2>&1 | tee -a "$QA/qa-test.txt"
echo "Finished $(date)" | tee -a "$QA/qa-test.txt"
