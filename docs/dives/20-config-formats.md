# Item 18 (tier 3): Config cascade and file formats — self-review guide

Every file the mod reads or writes, with semantics.

## config.ini (root and per-category)

Cascade: root `Library~/config.ini` → `<Category>/config.ini` → `[texture-slug]` section, each layer cloning its parent then overriding (`Settings.Clone` + `ApplyOverrides`). Keys, defaults, and their "off" forms:

| key | default | notes |
|---|---|---|
| `bump` | 1.0 | normal-map scale |
| `parallax` | 0.05 | `off` or ≤0 disables (no H bake) |
| `resolution` | 512 | px per meter; `off`/0 = uncapped; floor 128 (warned) |
| `metallic` | 0 | constant fallback when no metalness map |
| `metallic_cap` | 1 | `off` = 1; clamped 0–1 (dive 4's ceiling) |
| `emissive` | 0 | >0 enables E bake; auto-set to 1 when an emission map is authored |
| `ao` | 1 | AO-into-albedo strength; `off` = 0 |
| `span` | 0 | >0 = world-anchored, meters per repeat; clamped to source density (warned) |
| `name` | — | category display-name override (the Wine-colon workaround lives here) |

Unknown keys and unparseable values warn with a source label (`"Bricks/config.ini [bricks]"`) and are ignored — never fatal. Any config edit in a texture's cascade bumps its `sourceStamp` and invalidates its cache entries.

## roll-codes.txt (`Library~/`)

`slug = HEX` lines; codes are **assigned** (next free murk-band index), never name-derived — permanent unless hand-migrated on rename. Out-of-band colors and duplicate codes warn and skip (CodeFrom would silently mangle them). Written by the mod when new textures register; safe to hand-edit for rename migration only.

## favorites.txt (`Library~/`)

One slug per line, in starred order (the palette's Favorites tab shows it verbatim; it's also the shipped-pack ballot). Comments (#) and duplicates tolerated. Mtime-reloaded — hand edits apply on next palette open.

## palette-ui.ini (repo root, dev location)

Sectionless key=value (parsed by the same `Library.ParseIni`); ALL palette layout numbers. Mtime-checked per frame open — live layout tuning without relaunch.

## cache~/

`tr_<slug>_{B,N,MG,H,E}.{dds,png}` + `format.txt` (the FORMAT_VERSION marker; mismatch sweeps all `tr_*` for rebake). Never hand-edit; delete freely (rebakes).

## WriteGuard policy

The mod's complete write footprint is three roots declared at boot: `cache~`, `Library~` (registry + favorites live beside the textures they describe), and the palette ini. Every write in src/ goes through WriteGuard (the greppable invariant); out-of-root writes warn once per path and proceed (log-only — a violation is a bug report, not a gameplay failure; and logged *errors* would arm the game's boot nag). Reads are deliberately unrestricted.
