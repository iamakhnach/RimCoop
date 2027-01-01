#!/bin/bash
# Builds the helper for every system and the mod into Mod/. --install also copies RimCoop Link into the game;
# --zip packs it into dist/ to send to a friend.
# Needs Go and .NET; on the owner's Mac both are taken from _Shared.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
S="$HOME/Projects/_Shared"
if [ -x "$S/Toolchains/Go/default/bin/go" ]; then
  export GOROOT="$S/Toolchains/Go/default" GOPATH="$S/Dependencies/Go/gopath" PATH="$S/Toolchains/Go/default/bin:$PATH"
fi
[ -f "$S/Scripts/dotnet-env.sh" ] && source "$S/Scripts/dotnet-env.sh"

rm -rf "$ROOT/Mod/Helper" "$ROOT/Mod/Licenses"
(
  cd "$ROOT/helper"
  go test ./...
  for t in windows/amd64/win-x64/.exe darwin/arm64/mac-arm64/ darwin/amd64/mac-x64/ linux/amd64/linux-x64/; do
    IFS=/ read -r os arch dir ext <<<"$t"
    CGO_ENABLED=0 GOOS=$os GOARCH=$arch go build -trimpath -ldflags="-s -w" -o "$ROOT/Mod/Helper/$dir/rimcoop-link$ext" .
  done
  # The licence of every module that is inside the program, for any of the systems.
  for os in windows darwin linux; do
    GOOS=$os go list -deps -f '{{with .Module}}{{if not .Main}}{{.Path}}|{{.Dir}}{{end}}{{end}}' .
  done | sort -u | while IFS='|' read -r module dir; do
    out="$ROOT/Mod/Licenses/${module//\//_}"
    mkdir -p "$out"
    found=0
    for f in "$dir"/LICENSE* "$dir"/COPYING* "$dir"/NOTICE* "$dir"/PATENTS*; do
      [ -f "$f" ] && { cp -f "$f" "$out/"; chmod u+w "$out/$(basename "$f")"; found=1; }
    done
    [ "$found" = 1 ] || { echo "No licence file: $module" >&2; exit 1; }
  done
  mkdir -p "$ROOT/Mod/Licenses/go"
  cp -f "$(go env GOROOT)/LICENSE" "$ROOT/Mod/Licenses/go/"
)
cp "$ROOT/../LICENSE" "$ROOT/Mod/LICENSE.txt"
dotnet build "$ROOT/src/RimCoopLink.csproj" -c Release

if [ "${1:-}" = "--zip" ]; then
  rm -rf "$ROOT/dist" && mkdir -p "$ROOT/dist/RimCoopLink"
  rsync -a --exclude .DS_Store "$ROOT/Mod/" "$ROOT/dist/RimCoopLink/"
  # zip keeps the permission to run.
  (cd "$ROOT/dist" && zip -qry RimCoopLink.zip RimCoopLink && rm -rf RimCoopLink)
  echo "Packed -> $ROOT/dist/RimCoopLink.zip"
fi

if [ "${1:-}" = "--install" ]; then
  GAME="${RIMWORLD_DIR:-$HOME/Library/Application Support/Steam/steamapps/common/RimWorld}"
  MODS="$GAME/RimWorld.app/Mods"
  [ -d "$MODS" ] || MODS="$GAME/Mods"
  [ -d "$MODS" ] || { echo "No Mods folder in $GAME" >&2; exit 1; }
  # The Workshop id the game writes after the first upload: keep it in both places, or the next upload makes a new item.
  ID="About/PublishedFileId.txt"
  if [ -f "$MODS/RimCoopLink/$ID" ] && [ ! -f "$ROOT/Mod/$ID" ]; then cp "$MODS/RimCoopLink/$ID" "$ROOT/Mod/$ID"; fi
  rsync -a --delete --exclude .DS_Store --exclude "$ID" "$ROOT/Mod/" "$MODS/RimCoopLink/"
  if [ -f "$ROOT/Mod/$ID" ]; then cp "$ROOT/Mod/$ID" "$MODS/RimCoopLink/$ID"; fi
  echo "Installed -> $MODS/RimCoopLink"
fi
