#!/bin/bash
# Builds Minimap & Map Preview (Release); with --install replaces the mod in the game's Mods folder.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
GAME="${RIMWORLD_DIR:-$HOME/Library/Application Support/Steam/steamapps/common/RimWorld/RimWorld.app}"
MANAGED="${RimWorldManaged:-$GAME/Contents/MacOS}"
[ -f "$MANAGED/Assembly-CSharp.dll" ] || MANAGED="$ROOT/../../QA/games/RimWorld17/RimWorld.app/Contents/MacOS"
dotnet build "$ROOT/src/MinimapAndPreview/MinimapAndPreview.csproj" -c Release "-p:RimWorldManaged=$MANAGED"
if [ "${1:-}" = "--install" ]; then
  [ -d "$GAME/Mods" ] || { echo "Mods folder not found: $GAME/Mods (set RIMWORLD_DIR)"; exit 1; }
  rsync -a --delete --exclude .DS_Store --exclude About/PublishedFileId.txt "$ROOT/Mod/" "$GAME/Mods/MinimapAndPreview/"
  echo "Installed -> $GAME/Mods/MinimapAndPreview"
fi
