#!/bin/sh
# Fast dev loop: compile mod assembly straight against the game's Managed dir
# (no Unity involved), deploy to the game's Mods folder. ~seconds per cycle.
set -e
DIR="$(cd "$(dirname "$0")" && pwd)"
# MANAGED=<dir> overrides which game version to compile against
MANAGED="${MANAGED:-/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/Managed}"
DEPLOY="/games/SteamLibrary/steamapps/common/FOUNDRY/Mods/textureroller"
dotnet build "$DIR/src/TextureRoller.csproj" -c Release -p:FoundryManaged="$MANAGED" -v quiet -nologo
mkdir -p "$DEPLOY"
cp "$DIR/src/bin/Release/TextureRoller.dll" "$DEPLOY/"
# vendored dependency: BCnEncoder.NET with CommunityToolkit +
# Unsafe ILRepack-internalized (the game ships an OLD Unsafe and
# first-load wins by simple name — merging is the only deterministic
# fix; see libs/upstream/ for the unmerged originals)
cp "$DIR/libs/BCnEncoder.dll" "$DEPLOY/"
# System.Numerics.Vectors facade: the game does not ship it, and the
# netstandard forward for Vector4 (BCnEncoder SIMD) dies without it;
# this facade re-forwards to System.Numerics.dll, which the game HAS
cp "$DIR/libs/System.Numerics.Vectors.dll" "$DEPLOY/"
# shader micro-bundle (fmk-build.sh) rides along when present
if [ -f "$DEPLOY/peter.textureroller_bundle" ]; then
    BUNDLES='["peter.textureroller_bundle"]'
else
    BUNDLES='[]'
fi
cat > "$DEPLOY/modInfo.json" <<JSON
{
  "identifier": "peter.textureroller",
  "displayName": "Texture Roller",
  "description": "Roll textures onto your builds like paint.",
  "modType": "Both",
  "assetBundles": $BUNDLES,
  "assemblies": ["BCnEncoder.dll", "TextureRoller.dll"],
  "dependsOn": []
}
JSON
echo "deployed -> $DEPLOY"
