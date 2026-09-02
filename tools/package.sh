#!/bin/sh
# Assemble the shippable mod package (Workshop upload layout) into
# out/release/textureroller: assemblies, shader bundle, meshes, the
# prebaked bake/ (dds cache + manifest — see PLAN RELEASE CHECKLIST,
# option B), palette-ui template, credits. The bake is the DEV cache~
# verbatim: tools/prebake verifies it is complete and current against
# the library before anything is copied.
set -e
DIR="$(cd "$(dirname "$0")/.." && pwd)"
MANAGED="/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/Managed"
STAGING="/home/peter/projects/foundry/out/troller-staging/peter.textureroller"
OUT="/home/peter/projects/foundry/out/release/textureroller"

echo "== build assembly"
dotnet build "$DIR/src/TextureRoller.csproj" -c Release -p:FoundryManaged="$MANAGED" -v quiet -nologo

echo "== generate + verify manifest"
dotnet run --project "$DIR/tools/prebake" -- "$DIR/Library~" "$DIR/cache~" "$DIR/cache~/manifest.staged.ini"

echo "== assemble $OUT"
rm -rf "$OUT"
mkdir -p "$OUT/bake" "$OUT/meshes"
cp "$DIR/src/bin/Release/TextureRoller.dll" "$OUT/"
cp "$DIR/libs/BCnEncoder.dll" "$OUT/"
cp "$DIR/libs/System.Numerics.Vectors.dll" "$OUT/"
for f in peter.textureroller_bundle peter.textureroller_bundle.abdb peter.textureroller_bundle.manifest; do
    cp "$STAGING/$f" "$OUT/"
done
cp "$DIR"/meshes/*.obj "$OUT/meshes/"
# manifest slugs only — the cache accumulates bakes for dropped textures
# and those must not ship. Missing companions are fine (not every texture
# has every map; prebake already verified the mandatory albedo).
grep '^\[' "$DIR/cache~/manifest.staged.ini" | tr -d '[]' | while read -r slug; do
    cp "$DIR/cache~/tr_${slug}_"*.dds "$OUT/bake/" 2>/dev/null || true
    cp "$DIR/cache~/tr_${slug}_"*.png "$OUT/bake/" 2>/dev/null || true
done
mv "$DIR/cache~/manifest.staged.ini" "$OUT/bake/manifest.ini"
cp "$DIR/palette-ui.ini" "$OUT/"
cp "$DIR/Library~/CREDITS.txt" "$OUT/"
cat > "$OUT/modInfo.json" <<JSON
{
  "identifier": "peter.textureroller",
  "displayName": "Texture Roller",
  "description": "Roll textures onto your builds like paint.",
  "modType": "Both",
  "assetBundles": ["peter.textureroller_bundle"],
  "assemblies": ["BCnEncoder.dll", "TextureRoller.dll"],
  "dependsOn": []
}
JSON

DDS_COUNT=$(ls "$OUT/bake" | grep -c '\.dds$')
MANIFEST_COUNT=$(grep -c '^\[' "$OUT/bake/manifest.ini")
SIZE=$(du -sh "$OUT" | cut -f1)
echo "== package: $DDS_COUNT dds maps, $MANIFEST_COUNT manifest entries, $SIZE total"
echo "== ready: $OUT"
