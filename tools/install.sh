#!/usr/bin/env bash
# Copies the package into the local Poly Bridge install. Re-run after every build.
# Uninstall: delete winhttp.dll, doorstop_config.ini, .doorstop_version and the BepInEx folder from the game folder.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
game="${POLYBRIDGE_DIR:-/mnt/c/Program Files (x86)/Steam/steamapps/common/Poly Bridge}"

[ -f "$game/polybridge.exe" ] || { echo "polybridge.exe not found in: $game (set POLYBRIDGE_DIR)"; exit 1; }
"$root/tools/build-package.sh"
cp -r "$root/dist/PolyBridgeCoop/." "$game/"
echo "Installed into: $game"
