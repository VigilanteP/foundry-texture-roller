# Dive 14 (tier 2): The vanilla-parity systems

The shader-side mechanics — tint-mask compositing, the dark gate, the specular replica, final marshaling — are covered line-by-line in capstone sitting 3 (doc 10). This dive consolidates the *system*: where the data comes from and how the pieces cooperate across C# and shader.

## The parity thesis

A rolled block must be indistinguishable from vanilla everywhere the texture isn't: trim keeps its atlas albedo, dark zones keep their gloss, unpainted parts keep the exact specular response the game's shader would compute. The mod achieves this not by imitating vanilla's *look* but by feeding vanilla's *data* through replicas of vanilla's *code* — same inputs, same math, same verdicts.

## The data pipeline, per part

1. **merge_shapes.py** (offline) exports each rollable decor shape as an OBJ with original atlas UVs and one `p:<mode>:<GO>#<slot>` group per source part — mode `paint` (fully ours), `mask` (per-pixel composite), or `atlas` (pure vanilla albedo, for near-black materials with no paintable pixels).
2. **Shapes.ResolveParts** (lazy, on first roll) resolves each tag against the template's `prefabOnDisk`: finds the named GameObject's renderer, takes the indicated material slot, and harvests the vanilla truth — `_MainTex` (atlas), `_TintMask` (mask, `mask` mode only; the base building sets use a copy with the painted wear removed, `tools/clean_masks.py`), and the specular data: `USE_SPECULAR_MAP` keyword state, `_SpecGlossMap` + `_SpecColor` when on, else the four `ComputeFoundrySpecular` parameters (specularFactor, smoothnessFactor, targetSaturation, targetSaturationSpread). An unresolvable tag **kills the shape** rather than mis-texturing it.
3. **RollBatcher** (or `Roller.ApplyRoll` for the plaque and nameplate) binds it per submesh: composite parts get the texture's shared `_masked` material (the lazy `_TINTMASK`-enabled clone in `RollCodes.Entry.MaskedMat` — one per texture, serving every shape) plus a MaterialPropertyBlock carrying that part's atlas, mask (or `Materials.BlackTex` for mask-less parts: black mask = pure vanilla), and spec data.
4. **TrollerConvergence.shader** composites per pixel (capstone 3): eroded mip-0 mask → dark gate → vanilla spec replica for masked-out zones → final marshaling where painted (metallic-converted) and vanilla (raw passthrough) pixels meet in the same specular lighting path.

## The two laws being obeyed

- **The dark gate**: vanilla tint *multiplies* atlas value (`TintTexture` line 91), so paint can never brighten — dark texels are constitutionally unpaintable. The shader replicates the law (`maskAmount *= smoothstep(0.05, 0.2, atlasValue)`) instead of detecting beams. This closed the I-beam arc's first act.
- **The specular workflow**: the game lights via StandardSpecular with two branches; the mod's shader declares the same lighting model, replicates both branches from real per-part data, and converts our metallic-authored maps through the exact identity (F0 lerp + energy-conservation pre-divide). Preserved quirks are deliberate: the chroma-read-as-"saturation" and the float3-into-half `.x` truncation reproduce the game's code, not its intent — parity means bit-for-bit against what ships. This closed the I-beam coda.

## The same principle, elsewhere

- **BrushPreview** applies mask-compositing to the *tool*: the roller's single brush material can't isolate the sleeve, so a CPU composite (original albedo where the brush's tint mask is black, our texture where white) previews the texture on the sleeve — with vanilla parity on the paint spatters for free. Stateless by design: every pass sets `_MainTex` outright because the first-person renderer rebuilds its material copies at will, so any save/restore scheme goes stale.
- **The identifier gate** (Roller): visualSM assets can be shared across templates, so a non-decor entity matching a decor shape's visual would wrongly roll. StreamIn records real BOT identifiers by position key; known non-decor never rolls, and neons painted with texture codes swallow the tint entirely (vanilla would push murk into the light color — glitched near-black emissive). Parity includes *not* rolling where vanilla semantics would break.
- **Erosion bias**: vanilla masks lap white onto trim chamfers (invisible as tint-on-dark, glaring as texture-on-trim); the 5-tap min erosion applies the offline pipeline's old bias — vanilla showing at a texture edge beats texture spilling onto trim.
