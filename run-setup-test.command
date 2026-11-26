#!/bin/bash
# RimCoop: QA of the guest's copy of the new-colony setup (qa/run.sh --setup). Output: ~/RimCoopQA/setup-test.txt
cd "$(dirname "$0")"
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
echo "Started $(date)" | tee "$HOME/RimCoopQA/setup-test.txt"
which dotnet >> "$HOME/RimCoopQA/setup-test.txt" 2>&1
bash qa/run.sh --setup 2>&1 | tee -a "$HOME/RimCoopQA/setup-test.txt"
cp "$HOME/RimCoopQA.build.log" "$HOME/RimCoopQA/build.log" 2>/dev/null
echo "Finished $(date)" | tee -a "$HOME/RimCoopQA/setup-test.txt"
