#!/bin/bash
# Builds RimCoop (Release) and fully replaces the mod in the game's Mods folder and in ~/Downloads/RimCoop.
# Mod Window Redux (the redesigned Mods page, a separate mod) is installed with --window, to Mods/ModWindowRedux and
# ~/Downloads/ModWindowRedux; once installed it is updated on every run.
# RimCoop Connector (support of third-party mods) is installed with --connector, to Mods/RimCoopConnector and
# ~/Downloads/RimCoopConnector; once installed it is updated on every run, since both mods must have one version.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOWNLOADS="$HOME/Downloads/RimCoop"
CONNECTOR=0
WINDOW=0
for arg in "$@"; do
  [ "$arg" = "--connector" ] && CONNECTOR=1
  [ "$arg" = "--window" ] && WINDOW=1
done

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
# On macOS the game may keep Data, Version.txt and Mods inside RimWorld.app: that is then the game folder, and a Mods
# folder next to the app is not read. RIMWORLD_DIR may name either one.
GAME="${GAME%/}"
[ -f "$GAME/RimWorld.app/Version.txt" ] && GAME="$GAME/RimWorld.app"
case "$GAME" in */RimWorld.app) STEAMAPPS="$GAME/../../..";; *) STEAMAPPS="$GAME/../..";; esac
echo "Game: $GAME"
MODS="$GAME/Mods"
[ -d "$MODS" ] || { echo "Mods folder not found: $MODS (set RIMWORLD_DIR)"; exit 1; }

# The mod compiles against the libraries of RimWorld 1.7 itself.
find_managed() {
  local dir
  for dir in "${RimWorldManaged:-}" "$GAME/Contents/MacOS" "$GAME/RimWorld.app/Contents/MacOS" "$GAME" \
      "$ROOT/../../QA/games/RimWorld17/RimWorld.app/Contents/MacOS"; do
    [ -n "$dir" ] && [ -f "$dir/Waylith.UnityCompat.dll" ] && [ -f "$dir/Assembly-CSharp.dll" ] && { echo "$dir"; return 0; }
  done
  return 1
}
MANAGED="$(find_managed || true)"
[ -n "$MANAGED" ] || { echo "RimWorld 1.7 libraries not found: set RimWorldManaged to the folder with Assembly-CSharp.dll"; exit 1; }
echo "Libraries: $MANAGED"

dotnet build "$ROOT/src/RimCoop.Mod/RimCoop.Mod.csproj" -c Release "-p:RimWorldManaged=$MANAGED"

# Whether this About.xml belongs to the mod with that id. A <packageId> inside modDependencies names another mod:
# RimCoop Connector lists RimCoop there and must not be taken for a copy of it.
is_mod() {
  awk -v tag="<packageId>$2</packageId>" '/<modDependencies/{dep=1} !dep && index($0,tag){found=1} /<\/modDependencies/{dep=0} END{exit !found}' "$1" 2>/dev/null
}

# Copies in the Steam Workshop folder break joining next to the one installed here: say so, never delete them.
for about in "$STEAMAPPS"/workshop/content/294100/*/About/About.xml; do
  is_mod "$about" stickeers.rimcoop && echo "WARNING: a Workshop copy of RimCoop is also installed ($(dirname "$(dirname "$about")")). Unsubscribe from it in Steam."
done

# Replace every existing copy of this mod (whatever its folder is called), otherwise create Mods/RimCoop.
TARGETS=()
for d in "$MODS"/*/; do
  is_mod "$d/About/About.xml" stickeers.rimcoop && TARGETS+=("${d%/}")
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
  is_mod "$d/About/About.xml" stickeers.rimcoop.connector && CONNECTOR=1
done
if [ "$CONNECTOR" = 1 ]; then
  dotnet build "$ROOT/../RimCoopConnector/src/RimCoop.Connector/RimCoop.Connector.csproj" -c Release "-p:RimWorldManaged=$MANAGED"
  TARGETS=()
  for d in "$MODS"/*/; do
    is_mod "$d/About/About.xml" stickeers.rimcoop.connector && TARGETS+=("${d%/}")
  done
  [ ${#TARGETS[@]} -eq 0 ] && TARGETS=("$MODS/RimCoopConnector")
  TARGETS+=("$HOME/Downloads/RimCoopConnector")
  for t in "${TARGETS[@]}"; do
    case "$t" in */Mods/*|"$HOME/Downloads/RimCoopConnector") ;; *) echo "Refusing to touch $t"; exit 1;; esac
    mkdir -p "$t"
    # The connector is a Workshop item of its own: it keeps its own id, never RimCoop's.
    if [ -f "$t/About/PublishedFileId.txt" ] && [ ! -f "$ROOT/../RimCoopConnector/Mod/About/PublishedFileId.txt" ]; then
      cp "$t/About/PublishedFileId.txt" "$ROOT/../RimCoopConnector/Mod/About/PublishedFileId.txt"
    fi
    rsync -a --delete --exclude '.DS_Store' --exclude 'About/PublishedFileId.txt' "$ROOT/../RimCoopConnector/Mod/" "$t/"
    [ -f "$ROOT/../RimCoopConnector/Mod/About/PublishedFileId.txt" ] && cp "$ROOT/../RimCoopConnector/Mod/About/PublishedFileId.txt" "$t/About/PublishedFileId.txt"
    echo "Installed -> $t"
  done
fi

# Mod Window Redux: when asked for, or when a copy is already installed. It does not run together with RimCoop.
for d in "$MODS"/*/; do
  is_mod "$d/About/About.xml" stickeers.modwindowredux && WINDOW=1
done
if [ "$WINDOW" = 1 ]; then
  dotnet build "$ROOT/../ModWindowRedux/src/ModWindowRedux/ModWindowRedux.csproj" -c Release "-p:RimWorldManaged=$MANAGED"
  TARGETS=()
  for d in "$MODS"/*/; do
    is_mod "$d/About/About.xml" stickeers.modwindowredux && TARGETS+=("${d%/}")
  done
  [ ${#TARGETS[@]} -eq 0 ] && TARGETS=("$MODS/ModWindowRedux")
  TARGETS+=("$HOME/Downloads/ModWindowRedux")
  for t in "${TARGETS[@]}"; do
    case "$t" in */Mods/*|"$HOME/Downloads/ModWindowRedux") ;; *) echo "Refusing to touch $t"; exit 1;; esac
    mkdir -p "$t"
    if [ -f "$t/About/PublishedFileId.txt" ] && [ ! -f "$ROOT/../ModWindowRedux/Mod/About/PublishedFileId.txt" ]; then
      cp "$t/About/PublishedFileId.txt" "$ROOT/../ModWindowRedux/Mod/About/PublishedFileId.txt"
    fi
    rsync -a --delete --exclude '.DS_Store' --exclude 'About/PublishedFileId.txt' "$ROOT/../ModWindowRedux/Mod/" "$t/"
    [ -f "$ROOT/../ModWindowRedux/Mod/About/PublishedFileId.txt" ] && cp "$ROOT/../ModWindowRedux/Mod/About/PublishedFileId.txt" "$t/About/PublishedFileId.txt"
    echo "Installed -> $t"
  done
  echo "NOTE: Mod Window Redux does nothing while RimCoop is active (the window is the same): turn one of them off."
fi
