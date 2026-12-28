# Palette, favorites, and settings

## The palette

Open the paint roller's color window: the "Preset Colors" header row is
replaced by tabs — the untouched vanilla colors, **Favorites**, then one
tab per library category. Click a swatch and the equipped roller paints
that texture; right-click a painted block with the roller to copy its
material (works for vanilla colors too). The palette remembers your tab
and scroll position, and jumps to the selected material's tab when the
selection changed since the last open. The selected texture's cell wears
a highlighted border.

Each swatch has a star: starred textures appear in the Favorites tab, in
the order you starred them.

## Mod settings (main menu)

Mods -> Settings -> Texture Roller:

- **Parallax depth** — the simulated surface relief (grooves, plates,
  bricks). It costs GPU time near textured builds. `Full` is the default;
  `Near` halves the effect distance for weaker GPUs; `Off` disables it.
  Applies on the next world load.

The game's own **texture resolution** setting scales vanilla textures; how
far it also scales rolled textures is not something the mod controls, so
lower it for the general graphics effect, not as a Texture-Roller knob.

## Files (hand-editable, applied on next palette open / launch)

All live next to the Library folder (see building-a-library.md for the
path):

- `Library/favorites.txt` — one texture name per line, starred order.
- `Library/roll-codes.txt` — texture -> paint color registry. Codes are
  permanent; only edit to migrate a rename (keep the code, change the
  name).
- `palette-ui.ini` — every layout number in the palette (cell sizes,
  columns, spacing). Edits apply the next time the color window opens, no
  relaunch needed.

## Inside vs outside

A block carries one texture on every face, so a wall one block thick shows
the same finish inside and out. For a different interior finish (plaster
inside, brick out), build the wall two blocks thick and roll each layer
separately. The plasters in the Concrete & Plaster tab are matte renders
that read as stucco outdoors, so a single-thick plaster wall still looks
intentional from the street.
