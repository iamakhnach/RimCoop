#!/bin/bash
# Builds RimCoop (Release) and fully replaces the mod in the game's Mods folder and in ~/Downloads/RimCoop.
# RimCoop Connector (support of third-party mods) is installed with --connector, to Mods/RimCoopConnector and
# ~/Downloads/RimCoopConnector; once installed it is updated on every run, since both mods must have one version.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOWNLOADS="$HOME/Downloads/RimCoop"
CONNECTOR=0
[ "${1:-}" = "--connector" ] && CONNECTOR=1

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
MODS="$GAME/Mods"
[ -d "$MODS" ] || { echo "Mods folder not found: $MODS (set RIMWORLD_DIR)"; exit 1; }

# The mod compiles against the libraries of RimWorld 1.7 itself.
find_managed() {
  local dir
  for dir in "${RimWorldManaged:-}" "$GAME/RimWorld.app/Contents/MacOS" "$GAME" \
      "$ROOT/../../QA/games/RimWorld17/RimWorld.app/Contents/MacOS"; do
    [ -n "$dir" ] && [ -f "$dir/Waylith.UnityCompat.dll" ] && [ -f "$dir/Assembly-CSharp.dll" ] && { echo "$dir"; return 0; }
  done
  return 1
}
MANAGED="$(find_managed || true)"
[ -n "$MANAGED" ] || { echo "RimWorld 1.7 libraries not found: set RimWorldManaged to the folder with Assembly-CSharp.dll"; exit 1; }
echo "Libraries: $MANAGED"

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

# RimCoop Connector: when asked for, or when a copy is already installed.
for d in "$MODS"/*/; do
  grep -qs "<packageId>stickeers.rimcoop.connector</packageId>" "$d/About/About.xml" && CONNECTOR=1
done
if [ "$CONNECTOR" = 1 ]; then
  dotnet build "$ROOT/src/RimCoop.Connector/RimCoop.Connector.csproj" -c Release "-p:RimWorldManaged=$MANAGED"
  TARGETS=()
  for d in "$MODS"/*/; do
    grep -qs "<packageId>stickeers.rimcoop.connector</packageId>" "$d/About/About.xml" && TARGETS+=("${d%/}")
  done
  [ ${#TARGETS[@]} -eq 0 ] && TARGETS=("$MODS/RimCoopConnector")
  TARGETS+=("$HOME/Downloads/RimCoopConnector")
  for t in "${TARGETS[@]}"; do
    case "$t" in */Mods/*|"$HOME/Downloads/RimCoopConnector") ;; *) echo "Refusing to touch $t"; exit 1;; esac
    mkdir -p "$t"
    rsync -a --delete --exclude '.DS_Store' --exclude 'About/PublishedFileId.txt' "$ROOT/Connector/" "$t/"
    echo "Installed -> $t"
  done
fi
