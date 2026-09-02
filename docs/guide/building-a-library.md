# Building a texture library

Texture Roller ships with a curated library, prebaked and ready. This guide
is for adding your own textures — or re-tuning the shipped ones.

## Where the library lives

| Install | Library folder |
|---|---|
| Windows | `%USERPROFILE%\AppData\LocalLow\Channel 3 Entertainment\Foundry\TextureRoller\Library` |
| Linux (Proton) | `.../steamapps/compatdata/983870/pfx/drive_c/users/steamuser/AppData/LocalLow/Channel 3 Entertainment/Foundry/TextureRoller/Library` |

The mod creates the folder (with a README) on first run. The exact path is
also printed in `Player.log` on the `[TextureRoller] paths:` line.

## Adding textures

One subdirectory per palette tab, PNG files inside:

```
Library/
  My Walls/               <- becomes the "My Walls" palette tab
    config.ini            <- optional settings (see below)
    RedBrick_Color.png    <- standard PBR family (ambientCG-style naming)
    RedBrick_NormalGL.png
    RedBrick_Roughness.png
    RedBrick_Displacement.png
    cool_plate.png        <- OR Minecraft resource-pack layout
    cool_plate_n.png
    cool_plate_s.png
```

Two naming dialects are auto-detected:

- **Standard PBR families** (ambientCG, Poliigon, Substance exports): a
  `_Color` map plus optional `_NormalGL`/`_NormalDX`/`_Normal`,
  `_Roughness`, `_Metalness`, `_Displacement`, `_Emission`,
  `_AmbientOcclusion` siblings. The naming is the declaration — no config
  needed. (A `_NormalDX` map is flipped to GL automatically.)
- **Minecraft resource packs**: `name.png` albedo plus optional `name_n.png`
  / `name_s.png` sidecars in the labpbr channel layout.

New textures bake on the next game launch — one log line per texture, a
couple of seconds each. They get a permanent roll code (a paint color) and
appear in the palette under their category tab.

Practical notes:

- Use square, power-of-two images (512/1024/2048). Below 128px nothing
  reads; above 2K matters only for large `span` values.
- A texture's name comes from its filename (`RedBrick` -> "Redbrick");
  numeric prefixes like `01 ` order files and are stripped from names.
- Names must be unique across the whole library — a collision is reported
  in the log and the second texture is skipped.

## config.ini

Settings cascade: `Library/config.ini` (defaults) -> the category's
`config.ini` -> a `[texture-name]` section in it. Later layers win.

| key | default | meaning |
|---|---|---|
| `span` | 0 | **World-anchored size in meters per repeat.** 0 = one repeat per block. Set 2-4 for large photoscans so the pattern runs continuously across blocks. Limited by source resolution (a warning tells you when). |
| `bump` | 1.0 | normal-map strength |
| `parallax` | 0.05 | relief depth in meters; `off` disables |
| `metallic` | 0 | constant metalness when no metalness map exists |
| `metallic_cap` | 1 | ceiling over final metalness — player builds get no reflection probes, so near-full metals mirror only sky; try 0.6-0.8 if a metal looks like sky mush |
| `emissive` | 0 | glow intensity; auto-enabled when an `_Emission` map exists |
| `ao` | 1 | how strongly the AO map darkens the albedo; `off` ignores it |
| `resolution` | 512 | bake density in pixels per meter (the cap scales with `span`) |
| `name` | — | category display-name override (top of a category config) |

Config edits apply on the next launch (they invalidate the affected bakes,
which then rebuild automatically).

## Re-tuning the shipped textures

The shipped library is prebaked without sources to keep the download small.
To re-tune one (change its span, resolution, AO...):

1. Download the texture sources from the GitHub releases page.
2. Drop the texture's source files into your Library under any category,
   keeping the file names.
3. Add your config overrides and launch.

A source-backed texture **replaces** its shipped twin — same palette slot,
same roll code, so everything already painted with it updates in place.
Your rebakes are stored in your own cache folder and never touch the mod
install; deleting `TextureRoller/cache` is always a safe factory reset.

## Troubleshooting

- **Painted a texture but got a murky brown tint**: that color has no
  registered texture (usually a texture was removed from the library).
- **A texture looks blurry**: check the in-game texture quality setting
  (it governs modded textures too), then your `resolution`/`span` config.
- **`span` seems ignored**: the log warns when a span is clamped because
  the source image is too small for it — reimport at higher resolution or
  lower the span.
- **Rebake didn't trigger after editing files**: staleness is tracked by
  file modification time; re-save (touch) the source file.
