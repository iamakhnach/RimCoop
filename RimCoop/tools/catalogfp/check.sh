#!/bin/sh
# Run after the mods were updated: check.sh <workshop content/294100 dir> <RimWorld dll dir> [--write]
here=$(cd "$(dirname "$0")" && pwd)
list=$(mktemp)
python3 -I "$here/../modscan/resolve.py" "$here/../modscan/vanilla-expanded.txt" "$1" 2>/dev/null |
 python3 -I -c 'import sys
for l in sys.stdin:
    p = l.rstrip("\n").split("\t")
    for d in (p[4].split(";") if len(p) > 4 else []):
        # Fishing has its fish list only without Odyssey; the catalogue lists that build.
        if d: print(d.replace("1914064942/1.6Odyssey/", "1914064942/1.6NotOdyssey/"))' > "$list"
harmony=$(ls "$1"/2009463077/1.7/Assemblies/0Harmony.dll 2>/dev/null)
set -- "$2" $3
game=$1
write=$2
old=$IFS; IFS='
'
set -- $(cat "$list") $harmony
IFS=$old
dotnet run -c Release --project "$here" -- $write "$here/../../../RimCoopConnector/src/RimCoop.Connector.Support/MpApi/sync-catalog.txt" "$game" "$@"
rm -f "$list"
