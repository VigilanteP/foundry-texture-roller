#!/bin/sh
# Headless build of the shader micro-bundle (the convergence-shader donor
# material the runtime clones per texture). Unity editor must be
# CLOSED. Output goes to staging, then the bundle files are copied next to
# the DLL in the game's Mods/textureroller — safe while the game runs ONLY
# on first creation; for REbuilds while the game is running, skip the copy
# (bundle is memory-mapped once listed in modInfo) and rerun after quit.
UNITY="$HOME/Unity/Hub/Editor/2022.3.51f1/Editor/Unity"
PROJECT="/games/SteamLibrary/steamapps/common/FOUNDRY Mod Kit"
REPO="$(cd "$(dirname "$0")" && pwd)"
STAGING="/home/peter/projects/foundry/out/troller-staging"
DEPLOY="/games/SteamLibrary/steamapps/common/FOUNDRY/Mods/textureroller"
LOG="/tmp/troller-batch.log"
set -e
"$REPO/setup-links.sh"
"$UNITY" -batchmode -projectPath "$PROJECT" \
    -executeMethod TrollerShaderBatch.RunAll -quit -logFile "$LOG"
if ! grep -q "TROLLER-BATCH\] SUCCESS" "$LOG"; then
    echo "== FAILED — relevant log lines:"
    grep -E "\[TROLLER|error CS|Exception|FAILED" "$LOG" | grep -v Licensing | tail -20
    exit 1
fi
# instanced variants or nothing: Unity strips them silently
"$HOME/.pyenv/versions/home/bin/python" "$REPO/tools/check_bundle.py" \
    "$STAGING/peter.textureroller/peter.textureroller_bundle"
cp "$STAGING/peter.textureroller/peter.textureroller_bundle" \
   "$STAGING/peter.textureroller/peter.textureroller_bundle.abdb" \
   "$STAGING/peter.textureroller/peter.textureroller_bundle.manifest" "$DEPLOY/"
echo "== bundle deployed -> $DEPLOY (rerun ./build.sh to refresh modInfo)"
