# Texture Roller

A FOUNDRY mod that turns the paint roller into a texture roller: pick a
material from a palette in the paint tool and roll full PBR textures —
normal-mapped, specular-correct, parallax-deep — onto decor blocks like
paint. 257 curated textures ship prebaked; your own PNGs drop into a
library folder and bake in automatically.

**Install**: subscribe on the [Steam Workshop](WORKSHOP-LINK), launch,
equip the paint roller, open its color window. Roll a texture on; roll a
normal color to take it off. Aim at a painted block and press X to copy
its material. Ctrl+click flood-fills a texture across a connected region
of same-colored blocks; Ctrl+Z undoes the last fill.

## Highlights

- **World-anchored tiling** — multi-meter materials run continuously
  across block boundaries instead of wallpapering per block.
- **Parallax occlusion mapping** — real depth in grooves and plate lines
  up close, with an Off/Near/Full setting in the mod menu.
- **Vanilla parity** — trim and dark accents on textured blocks keep the
  game's exact look; texture choices ride the game's own paint colors, so
  they save, sync, and blueprint like paint (multiplayer-safe: unmodded
  players see a dark paint color).
- **Your textures** — ambientCG-style PBR families or Minecraft
  resource-pack PNGs, auto-detected, baked and compressed at launch.
- **Flood fill** — Ctrl+click fills a connected region of same-colored
  blocks in one click, stopping at any block of a different color, and
  reaching across ramps into the floor they climb to. Ctrl+Z reverts the
  last fill, leaving anything you re-painted since untouched.
- **Per-family mask control** — `mask.ini` (next to the mod, or under
  `LocalLow` on an installed copy) sets, per decor family, whether a
  texture replaces the surface outright or composites with the vanilla
  trim. Edit it and reload the save.
- **Spherical fly-camera fix** (bonus, opt-in) — the game's Spherical
  camera mode culls the world against the wrong frustum, so trees and
  terrain vanish as you orbit. An off-by-default mod-menu setting draws
  everything so you can capture clean 360° shots of your builds.

## Documentation

- [Building a texture library](docs/guide/building-a-library.md) — adding
  textures, the config cascade, re-tuning shipped textures.
- [Palette, favorites, and settings](docs/guide/palette-and-settings.md)
- [The dive documents](docs/dives/README.md) — a ground-up tour of the
  rendering and Unity internals this mod is built on (GPU pipeline to
  BCn compression), written against this codebase as the worked example.

**Texture sources**: the shipped library is prebaked; original PNG
sources for re-tuning are on the
[Releases page](RELEASES-LINK) with attribution in
[CREDITS.txt](CREDITS.txt).

## Building from source

Requirements: the game installed (assemblies are referenced from its
`Managed` folder), the .NET SDK, and for shader changes the FOUNDRY Mod
Kit + matching Unity editor.

- `build.sh` — compile and deploy the mod assembly to the game's `Mods`
  folder (edit the paths at the top for your machine).
- `fmk-build.sh` — headless rebuild of the shader asset bundle (only
  needed after editing the shader).
- `tools/package.sh` — assemble the shippable package: verifies the baked
  cache, generates the manifest, and lays out the Workshop folder.
- Rollable-shape meshes are extracted from the game's own assets and are
  not redistributed here; `tools/extract_meshes.py` and
  `tools/merge_shapes.py` regenerate them from your installed copy.

The mod detects a dev checkout and runs against the repo's library and
cache directly; installed copies keep user state under the game's
`LocalLow` folder.

## License

Code: [LICENSE](LICENSE). Texture attribution: [CREDITS.txt](CREDITS.txt).
