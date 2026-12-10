#!/bin/bash
# Builds RimCoop (Release) and fully replaces the mod in the game's Mods folder and in ~/Downloads/RimCoop.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOWNLOADS="$HOME/Downloads/RimCoop"

# The game: RIMWORLD_DIR, else the first Steam library (macOS, Linux, Steam Deck) that has RimWorld.
find_game() {
  local steam lib
  for steam in "$HOME/Library/Application Support/Steam" "$HOME/.steam/steam" "$HOME/.local/share/Steam" \
      "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"; do
    [ -d "$steam/steamapps" ] || continue
    while IFS= read -r lib; do
      [ -d "$lib/steamapps/common/RimWorld" ] && { echo "$lib/steamapps/common/RimWorld"; return 0; }
    done < <(echo "$steam"; sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$steam/steamapps/libraryfolders.vdf" 2>/dev/null)
  done
  return 1
}
GAME="${RIMWORLD_DIR:-$(find_game || true)}"
[ -n "$GAME" ] && [ -d "$GAME" ] || { echo "RimWorld not found in the Steam libraries: set RIMWORLD_DIR to the game folder"; exit 1; }
echo "Game: $GAME"
# Game Mods folder: some Mac installs keep it inside the app bundle.
if [ -d "$GAME/RimWorldMac.app/Mods" ]; then MODS="$GAME/RimWorldMac.app/Mods"; else MODS="$GAME/Mods"; fi
[ -d "$MODS" ] || { echo "Mods folder not found: $MODS (set RIMWORLD_DIR)"; exit 1; }

# The mod compiles against the 1.6 (Unity) assemblies. A 1.7 install has none, so the test copy in QA is used.
find_managed() {
  local dir
  for dir in "${RimWorldManaged:-}" "$GAME/RimWorldMac.app/Contents/Resources/Data/Managed" \
      "$GAME/RimWorldLinux_Data/Managed" "$GAME/RimWorldWin64_Data/Managed" \
      "$ROOT/../../QA/games/RimWorldMac.app/Contents/Resources/Data/Managed"; do
    [ -n "$dir" ] && [ -f "$dir/UnityEngine.CoreModule.dll" ] && [ -f "$dir/Assembly-CSharp.dll" ] && { echo "$dir"; return 0; }
  done
  return 1
}
MANAGED="$(find_managed || true)"
[ -n "$MANAGED" ] || { echo "RimWorld 1.6 assemblies not found: set RimWorldManaged to a 1.6 .../Managed folder"; exit 1; }
echo "Assemblies: $MANAGED"

dotnet build "$ROOT/src/RimCoop.Mod/RimCoop.Mod.csproj" -c Release "-p:RimWorldManaged=$MANAGED"

# Copies in the Steam Workshop folder break joining next to the one installed here: say so, never delete them.
for about in "$GAME"/../../workshop/content/294100/*/About/About.xml; do
  grep -qs "<packageId>stickeers.rimcoop</packageId>" "$about" && echo "WARNING: a Workshop copy of RimCoop is also installed ($(dirname "$(dirname "$about")")). Unsubscribe from it in Steam."
done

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
