#!/bin/bash
# Builds RimCoop (Release) and fully replaces the mod in the game's Mods folder and in ~/Downloads/RimCoop.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${RIMWORLD_DIR:-$HOME/Library/Application Support/Steam/steamapps/common/RimWorld}"
DOWNLOADS="$HOME/Downloads/RimCoop"

dotnet build "$ROOT/src/RimCoop.Mod/RimCoop.Mod.csproj" -c Release

# Game Mods folder: Steam on Mac keeps it inside the app bundle.
if [ -d "$GAME/RimWorldMac.app/Mods" ]; then MODS="$GAME/RimWorldMac.app/Mods"; else MODS="$GAME/Mods"; fi
[ -d "$MODS" ] || { echo "Mods folder not found: $MODS (set RIMWORLD_DIR)"; exit 1; }

# Replace every existing copy of this mod (whatever its folder is called), otherwise create Mods/RimCoop.
TARGETS=()
for d in "$MODS"/*/; do
  grep -qs "<packageId>stickeers.rimcoop</packageId>" "$d/About/About.xml" && TARGETS+=("${d%/}")
done
[ ${#TARGETS[@]} -eq 0 ] && TARGETS=("$MODS/RimCoop")
TARGETS+=("$DOWNLOADS")

for t in "${TARGETS[@]}"; do
  case "$t" in */Mods/*|"$DOWNLOADS") ;; *) echo "Refusing to touch $t"; exit 1;; esac
  mkdir -p "$t"
  # The Workshop id the game writes after the first upload: keep it, and remember it in the project.
  if [ -f "$t/About/PublishedFileId.txt" ] && [ ! -f "$ROOT/Mod/About/PublishedFileId.txt" ]; then
    cp "$t/About/PublishedFileId.txt" "$ROOT/Mod/About/PublishedFileId.txt"
  fi
  rsync -a --delete --exclude '.DS_Store' --exclude 'About/PublishedFileId.txt' "$ROOT/Mod/" "$t/"
  [ -f "$ROOT/Mod/About/PublishedFileId.txt" ] && cp "$ROOT/Mod/About/PublishedFileId.txt" "$t/About/PublishedFileId.txt"
  echo "Installed -> $t"
done
