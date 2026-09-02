#!/bin/sh
# Mount textureroller's FMK content into the Unity project (run with Unity closed).
FMK="/games/SteamLibrary/steamapps/common/FOUNDRY Mod Kit"
REPO="$(cd "$(dirname "$0")" && pwd)"
dest="$FMK/Assets/peter.textureroller"
target="$REPO/peter.textureroller"
if [ -L "$dest" ]; then
    [ "$(readlink "$dest")" = "$target" ] && { echo "ok: peter.textureroller"; exit 0; }
    rm "$dest"
elif [ -d "$dest" ]; then
    echo "ERROR: $dest is a real directory — merge manually" >&2; exit 1
fi
ln -s "$target" "$dest" && echo "linked: Assets/peter.textureroller -> $target"
