#!/bin/sh
# Install the assembled release package as the game's local mod and FORCE
# the packaged code path, so one launch exercises exactly what a Workshop
# subscriber gets: textures from bake/, meshes from the mod folder, user
# state under LocalLow. The dev layout never touches any of that, so this
# is the only test that proves the shipped artifact works for a stranger.
#
# Run tools/package.sh first. Afterwards run tools/unstage-packaged-test.sh,
# or every subsequent launch stays in packaged mode (force-packaged.txt
# overrides dev detection; build.sh does not remove it).
set -e
PKG="/home/peter/projects/foundry/out/release/textureroller"
DEPLOY="/games/SteamLibrary/steamapps/common/FOUNDRY/Mods/textureroller"
[ -f "$PKG/modInfo.json" ] || { echo "no package at $PKG; run tools/package.sh first" >&2; exit 1; }
rm -rf "$DEPLOY"
cp -r "$PKG" "$DEPLOY"
touch "$DEPLOY/force-packaged.txt"
echo "staged packaged build -> $DEPLOY (force-packaged.txt set)"
echo "launch the game and check Player.log for: [TextureRoller] paths: packaged layout ... shipped bake present"
echo "then: palette shows textures, a roll works, Ctrl+click floods, Ctrl+Z undoes"
echo "when done: tools/unstage-packaged-test.sh"
