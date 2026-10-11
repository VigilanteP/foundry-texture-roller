#!/bin/sh
# Undo stage-packaged-test.sh: drop the packaged-mode marker and the
# shipped-only files, then redeploy the dev build so the next launch is
# back on the repo's library and cache.
set -e
DIR="$(cd "$(dirname "$0")/.." && pwd)"
DEPLOY="/games/SteamLibrary/steamapps/common/FOUNDRY/Mods/textureroller"
rm -f "$DEPLOY/force-packaged.txt"
rm -rf "$DEPLOY/bake" "$DEPLOY/meshes" "$DEPLOY/docs"
rm -f "$DEPLOY/README.md" "$DEPLOY/mask.ini" "$DEPLOY/palette-ui.ini" \
      "$DEPLOY/CREDITS.txt" "$DEPLOY/thumbnail.png"
"$DIR/build.sh"
echo "back to the dev layout"
