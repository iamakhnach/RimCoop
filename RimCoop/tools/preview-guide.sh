#!/bin/bash
# Starts RimWorld (the QA copy in ../../QA/games/RimWorld17) with the current RimCoop build and a fresh profile, so the
# welcome guide opens as it does for a new player. Nothing of the real game, its saves or its settings is touched.
#   tools/preview-guide.sh            build, install into the QA copy, start (one game, 1280x800, Russian)
#   tools/preview-guide.sh --no-build install what Mod/Assemblies already holds
#   tools/preview-guide.sh --keep     keep the profile (the guide opens once; set "welcomeEveryStart" to see it again)
# Output (log, profile): ../../QA/guide-preview/. Stops with: kill $(cat ../../QA/guide-preview/game.pid)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
QAROOT="$(cd "$ROOT/../.." && pwd)/QA"
GAME="$QAROOT/games/RimWorld17"
APP="$GAME/RimWorld.app"
OUT="$QAROOT/guide-preview"
BUILD=1; KEEP=0
for arg in "$@"; do
  [ "$arg" = "--no-build" ] && BUILD=0
  [ "$arg" = "--keep" ] && KEEP=1
done
export PATH="$HOME/.dotnet:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
[ -x "$APP/Contents/MacOS/RimWorld" ] || { echo "QA copy of the game not found: $GAME"; exit 1; }
HARMONY="$HOME/Library/Application Support/Steam/steamapps/workshop/content/294100/2009463077"
[ -d "$HARMONY" ] || { echo "Harmony mod 2009463077 not found in the Steam workshop folder"; exit 1; }

mkdir -p "$OUT"
if [ "$BUILD" = 1 ]; then
  echo "Building RimCoop (Release)..."
  RW="$APP/Contents/MacOS"
  dotnet build "$ROOT/src/RimCoop.Mod/RimCoop.Mod.csproj" -c Release "-p:RimWorldManaged=$RW" -v q --nologo > "$OUT/build.log" 2>&1 \
    || { tail -20 "$OUT/build.log"; echo "Build failed, see $OUT/build.log"; exit 1; }
fi

MOD="$GAME/Mods/RimCoop"
rm -rf "$MOD"; mkdir -p "$MOD/Assemblies"
cp -R "$ROOT/Mod/About" "$MOD/"
for d in Languages Defs Textures Backgrounds Cheats Compat; do [ -d "$ROOT/Mod/$d" ] && cp -R "$ROOT/Mod/$d" "$MOD/"; done
cp "$ROOT/Mod/Assemblies/"*.dll "$MOD/Assemblies/"
rm -rf "$GAME/Mods/Harmony"; cp -R "$HARMONY" "$GAME/Mods/Harmony"

PROFILE="$OUT/profile"
[ "$KEEP" = 1 ] || rm -rf "$PROFILE"
mkdir -p "$PROFILE/Config"
if [ ! -f "$PROFILE/Config/ModsConfig.xml" ]; then
  cat > "$PROFILE/Config/ModsConfig.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <version>$(head -1 "$GAME/Version.txt")</version>
  <activeMods>
    <li>brrainz.harmony</li>
    <li>ludeon.rimworld</li>
    <li>stickeers.rimcoop</li>
  </activeMods>
  <knownExpansions>
    <li>ludeon.rimworld.royalty</li>
    <li>ludeon.rimworld.ideology</li>
    <li>ludeon.rimworld.biotech</li>
    <li>ludeon.rimworld.anomaly</li>
    <li>ludeon.rimworld.odyssey</li>
  </knownExpansions>
</ModsConfigData>
XML
  cat > "$PROFILE/Config/Prefs.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <langFolderName>Russian (Русский)</langFolderName>
  <adaptiveTrainingEnabled>False</adaptiveTrainingEnabled>
</PrefsData>
XML
fi

# The Waylith engine logs to the console: the wrapper sends it to the log file.
cd "$APP/Contents/MacOS"
nohup ./RimWorld -screen-fullscreen 0 -screen-width 1280 -screen-height 800 -savedatafolder="$PROFILE" \
  > "$OUT/game.log" 2>&1 &
echo $! > "$OUT/game.pid"
echo "RimWorld started (pid $(cat "$OUT/game.pid")). The guide opens on the main menu after ~1 s of idle."
echo "Log: $OUT/game.log   Stop: kill \$(cat \"$OUT/game.pid\")"
