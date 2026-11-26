#!/bin/bash
# RimCoop: the main two-game QA (qa/run.sh). Output: ~/RimCoopQA/qa-test.txt
cd "$(dirname "$0")"
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
echo "Started $(date)" | tee "$HOME/RimCoopQA/qa-test.txt"
bash qa/run.sh ${RIMCOOP_QA_ARGS:-} 2>&1 | tee -a "$HOME/RimCoopQA/qa-test.txt"
cp "$HOME/RimCoopQA.build.log" "$HOME/RimCoopQA/build.log" 2>/dev/null
echo "Finished $(date)" | tee -a "$HOME/RimCoopQA/qa-test.txt"
