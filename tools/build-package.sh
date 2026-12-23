#!/usr/bin/env bash
# Builds the mod and assembles dist/PolyBridgeCoop/: BepInEx 5 (x86) + the plugin, ready to unzip
# into the Poly Bridge folder (next to polybridge.exe). Also writes dist/PolyBridgeCoop.zip.
set -euo pipefail

BEPINEX_VERSION="5.4.23.6"
BEPINEX_URL="https://github.com/BepInEx/BepInEx/releases/download/v${BEPINEX_VERSION}/BepInEx_win_x86_${BEPINEX_VERSION}.zip"

root="$(cd "$(dirname "$0")/.." && pwd)"
cache="$root/.cache"
out="$root/dist/PolyBridgeCoop"

dotnet build "$root/src/PolyBridgeCoop/PolyBridgeCoop.csproj" -c Release --nologo -v quiet

mkdir -p "$cache"
zip="$cache/BepInEx_win_x86_${BEPINEX_VERSION}.zip"
[ -f "$zip" ] || curl -fsSL -o "$zip" "$BEPINEX_URL"

rm -rf "$out" && mkdir -p "$out"
unzip -q "$zip" -d "$out"
mkdir -p "$out/BepInEx/plugins/PolyBridgeCoop"
cp "$root/src/PolyBridgeCoop/bin/Release/PolyBridgeCoop.dll" "$out/BepInEx/plugins/PolyBridgeCoop/"
# Extra files (BepInEx config, third-party licenses).
cp -r "$root/package/." "$out/"
cp "$root/LICENSE" "$out/BepInEx/plugins/PolyBridgeCoop/"

(cd "$out" && rm -f ../PolyBridgeCoop.zip && python3 -c "
import shutil; shutil.make_archive('../PolyBridgeCoop', 'zip', '.')")
echo "Package: $out"
echo "Zip:     $root/dist/PolyBridgeCoop.zip"
