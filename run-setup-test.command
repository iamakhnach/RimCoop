#!/bin/bash
# RimCoop: QA of the guest's copy of the new-colony setup (tests/Integration/run.sh --setup). Output: ../../QA/results/setup-test.txt (logs of each run: ../../QA/results/runs/)
cd "$(dirname "$0")"
QA="$(cd ../.. && pwd)/QA/results"; mkdir -p "$QA"
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
echo "Started $(date)" | tee "$QA/setup-test.txt"
which dotnet >> "$QA/setup-test.txt" 2>&1
bash tests/Integration/run.sh --setup 2>&1 | tee -a "$QA/setup-test.txt"
echo "Finished $(date)" | tee -a "$QA/setup-test.txt"
