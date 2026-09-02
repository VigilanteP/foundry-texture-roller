# Item 20 (tier 3): Roll-code registry and objectColor encoding — self-review guide

## The encoding

A texture's entire in-game identity is a color. The game persists one RGB per painted entity (`objectColor`, applied through `BuildableObjectProxy.setColor`) — the mod claims a 16×16×16 corner of that color space, the **murk band**: R ∈ [40,56), G ∈ [32,48), B ∈ [16,32) — 4096 near-identical dark browns a user is vanishingly unlikely to pick by hand. Encode/decode is pure band math:

```
color = (40 + hi4, 32 + mid4, 16 + lo4)      // EncodeColor(code)
code  = ((r-40) << 8) | ((g-32) << 4) | (b-16)   // CodeFrom — band-check FIRST
```

`CodeFrom` is arithmetic only and mangles out-of-band input into valid-looking codes — every caller must band-check first (`MURK_BAND.Contains`; integer `BoundsInt`, exclusive max, chosen precisely so r=56 is excluded). Decode succeeds only when the color is in band AND the index is registered — an unregistered band color paints as a normal (ugly) tint.

Because the code rides the game's own persisted color, rolled textures need zero save-format changes, survive world reloads via vanilla streaming (StreamIn replays the color through setColor), and spend zero of the game's 512 native template slots. Library size is unbounded by anything but the 4096-code band.

## The registry

`Library~/roll-codes.txt` (`slug = HEX` lines) is the permanent slug↔code ledger. Codes are **assigned** — next free index at first registration — never derived from names: collisions are impossible by construction, and a rename migrates by editing one line (same code, new slug) instead of orphaning every painted block. An early hash-derived design was rejected for exactly this: such a scheme would have been simpler and wrong (collisions, rename breakage).

Failure modes handled: hand-edited out-of-band colors warn and skip (silent mangling would repaint someone's build); duplicate codes warn and skip; missing file regenerates from scratch (codes then reassign by scan order — the one scenario that renumbers, which is why the file lives beside the library it describes and ships with it).

## The gates between color and mesh

Decoding is necessary but not sufficient to roll. In order (Roller.OnSetColor): the **identifier gate** (StreamIn-recorded BOT identifiers; known non-decor entities never roll even if their visualSM matches a decor shape's; neons painted with codes swallow the tint entirely — vanilla would push murk into the light color) and the **shape gate** (no prepared mesh in the shape map = normal paint; the mod never lies about geometry it can't render).

## The orientation-bits design (shelved, agreed)

Directional textures want placement-time rotation. The agreed design: reserve the **top two bits of the code space** as orientation (0–3 = 0°/90°/180°/270°); the remaining bits stay the texture index. Existing registry codes are small integers, i.e. already valid orientation-0 encodings — **zero migration**. Decode becomes `texture = code & mask; orientation = code >> shift`; the registry file format is unchanged (orientation is a paint-time property, not a texture identity). Costs the band 4× its texture capacity (4096 → 1024 distinct textures), comfortably above any curated library. Implementation rides the palette/roller UI shelf.
