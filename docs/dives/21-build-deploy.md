# Item 19 (tier 3): Build and deploy — self-review guide

Four scripts, one csproj, one modInfo. What each does and the traps.

- **build.sh** — the daily loop: `dotnet build` of src/TextureRoller.csproj, then deploys `TextureRoller.dll`, `libs/BCnEncoder.dll`, and `libs/System.Numerics.Vectors.dll` to the game's `Mods/textureroller/` and refreshes the modInfo assemblies list (`["BCnEncoder.dll", "TextureRoller.dll"]` — dependency order matters). Runs in ~1s; safe while the game is closed.
- **fmk-build.sh** — the shader/bundle loop (rare; only when TrollerConvergence.shader or the donor setup changes): headless Unity batch (`-batchmode -executeMethod TrollerShaderBatch.RunAll`) against the FOUNDRY Mod Kit project, verified by grepping the log for `TROLLER-BATCH] SUCCESS`, then copies the bundle triplet (bundle/.abdb/.manifest) into the game's Mods dir. **Unity editor must be closed.** Copying over a *running* game is safe only on first creation — the bundle is memory-mapped once listed in modInfo; for rebuilds, quit first. Ends with "rerun ./build.sh".
- **setup-links.sh** — symlinks the repo's `peter.textureroller/` into the FMK project's Assets so the Unity project edits the repo's files in place; fmk-build runs it first (a broken link is the batch script's first checked failure).
- **TrollerShaderBatch.cs** (`peter.textureroller/Editor/`) — the in-Unity half of fmk-build: generates the dummy textures + convergence donor material, sets bundle output settings, builds via ModBuilder. Runs only in the editor; never ships.
- **src/TextureRoller.csproj** — references game-managed DLLs by absolute path from the Steam install; the persistent PDX.SDK MSB3277 warning is a game-side version mismatch, pre-existing and benign. Target framework matches the game's Mono profile.
- **peter.textureroller_ModInfo.asset** — mod identity (id `peter.textureroller`), the assemblies list, and the bundle registration. The loader byte-loads the assemblies in listed order (dive 12) — BCnEncoder must precede TextureRoller.

Deploy target: `/games/SteamLibrary/steamapps/common/FOUNDRY/Mods/textureroller/` (the game sees Wine `Z:\` paths; scripts use native paths). Dev-only absolute paths in code (LIB_DIR, CACHE_DIR, MESH_DIR, INI, VECTORS_DLL) are the packaging phase's main to-do.
