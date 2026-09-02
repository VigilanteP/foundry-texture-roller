# Capstone sitting 3: TrollerConvergence.shader — the compositing half (lines 373–436, 456–483)

The first two sittings built a fully-shaded painted surface. Sitting 3 is where it negotiates with vanilla: the per-pixel tint mask decides *which* surface each pixel belongs to, the dark gate enforces the game's own paint law, the vanilla-spec replica reproduces what the game would have rendered, and the final marshaling converts everything into the one workflow the lighting understands. This is the half of the shader that exists because the mod must be a good citizen of someone else's art direction.

## The tint mask: one shader, two surfaces (373–394)

The `_TINTMASK` block replaces the offline triangle-classification/subdivision pipeline entirely: instead of cutting meshes into "paintable" and "trim" geometry, the *pixel* decides. The mask is the game's own per-template tint texture — white where vanilla allows paint, black on trim — sampled at the mesh's **original atlas UVs** (387): undisplaced, because mask boundaries are geometric features of the model, and letting POM swim them would slide the paint line off the trim edge.

Two defensive moves before the mask is trusted:

**Mip 0 only** (389): `tex2Dlod(_TintMask, float4(maskUV, 0, 0))` pins the sample to the top mip. The mip chain averages paintable-white into trim-edge texels — dive 2's box filter doing its job on data that must not be filtered — and once white leaks into a trim texel at mip 3, no amount of downstream thresholding can recover the boundary. `tex2Dlod` is the tool dive 2 introduced for exactly this: overriding the mip selector when the *data* demands it.

**One-texel erosion** (390–393): four extra `tex2Dlod` taps — left, right, up, down — folded in with `min`. A white pixel survives only if its whole neighborhood is white, shrinking the paintable region by one texel. The reason is an art-side fact: the vanilla masks genuinely lap white onto trim chamfers, because vanilla *tint* on a dark bevel is invisible while our *texture* on the same bevel glares. The erosion applies the same bias the offline pipeline used: vanilla showing at a texture edge beats texture spilling onto trim.

Line 394 turns the eroded value into a decision: `smoothstep(0.45, 0.55, rawMask)` — a threshold with a one-texel-wide soft edge instead of a hard step, so the boundary antialiases with bilinear filtering rather than shimmering.

## The dark gate: the game's law, replicated (395–405)

```
half atlasValue = max(atlasColor.r, max(atlasColor.g, atlasColor.b));
maskAmount *= smoothstep(0.05, 0.2, atlasValue);
```

The comment cites chapter and verse — the game's own `TintTexture`, line 91: vanilla tint **multiplies** the atlas albedo's value (`hsv.b = lerp(hsv.b, hsv.b * tint_hsv.b, …)`). Multiplication can darken but never brighten, so in vanilla, paint on a near-black texel does *nothing* — dark pixels are constitutionally unpaintable, regardless of what the mask claims. The I-beam chamfers are masked white and still render clean in vanilla precisely because of this law.

Our compositing is a replacement, not a multiply — it *could* brighten dark texels — so the law must be re-enacted deliberately: fade `maskAmount` to zero where the atlas albedo's value is near black. This is the per-texel generalization of the old DARK_MATERIALS rule, and it's the resolution of the I-beam arc: the black beam stays black not because we detect beams, but because we obey the same multiplicative constitution the game does. No darkness heuristics — the same input produces the same verdict.

## The vanilla-spec replica: both branches of someone else's shader (406–432)

A masked-out pixel must render *as vanilla would have rendered it* — and vanilla's specular has two branches, so ours does too, switched by `_AtlasSpecOn` (bound per part by Shapes.cs from the source material):

**The map branch** (418–423): the material shipped a real specular map — sample it at atlas UVs, multiply by `_SpecColor`, take smoothness from its alpha. Direct reproduction of the game's `USE_SPECULAR_MAP` path with the material's actual bound assets.

**The params branch** (424–432): no spec map — the game *derives* specular from albedo via `ComputeFoundrySpecular`, and this is a line-faithful replica of that function, quirks preserved on purpose:

- `desat` is the albedo's mean; `chroma` is max-minus-min — which the game's code calls *saturation* but is mathematically chroma. The misnomer changes behavior on dark saturated colors, and the replica reads **chroma where it says saturation** because parity means reproducing the author's code, not their intent.
- `fit` bell-curves around a target chroma (`_AtlasSpecParams.z`) with spread `w` — the "how much does this pixel's colorfulness match what this material considers speculative" heuristic.
- The smoothness line replicates a genuine bug kept as law: the game assigns a **float3 lerp into a half smoothness**, silently truncating to `.x` — so `lerp(desat, atlasColor.r, 0.8)` uses the *red channel*, not luminance, exactly as the original's implicit truncation does.

These two branches are why "painted supports look wrong" died as a bug class: the un-painted zones aren't approximated with plausible constants, they're computed from the same inputs by the same math the game uses, fed per part from the real source material.

Lines 433–435 then composite the *non-color* channels by `maskAmount`: smoothness lerps toward the vanilla value, the normal lerps toward flat (vanilla blocks have no normal maps — and this lerp is what the spec-AA block later reads as boundary rotation, softening the seam), and emission zeroes out. Color deliberately waits — it composites inside the marshaling, where both sides can meet in the same workflow.

## Final marshaling: the workflow treaty, executed (456–477)

The end of the workflow war, in eight lines. The goal: painted pixels must light *bit-for-bit* as Unity's metallic workflow would have lit them, vanilla pixels must light bit-for-bit as the game's specular shader would have — both through the single StandardSpecular lighting path this shader declared.

**The painted conversion** (468–469):

```
half3 paintSpec = lerp(unity_ColorSpaceDielectricSpec.rgb, o.Albedo, metallic);
half3 diffusePost = o.Albedo * unity_ColorSpaceDielectricSpec.a * (1.0 - metallic);
```

Line 468 is dive 4's decoder ring as one lerp: F0 slides from the dielectric constant (~0.04, the `unity_ColorSpaceDielectricSpec` builtin) to the albedo itself as metallic rises — the exact F0 the metallic workflow derives. Line 469 is the diffuse side: albedo times the dielectric scale (the builtin's alpha, ≈ 1 − 0.04) times one-minus-metallic — metals lose their diffuse, dielectrics keep almost all of it.

**The pre-divide** (475–476) is the subtle half. Unity's specular lighting path applies its own energy conservation before lighting: `albedo *= 1 − max(spec)`, monochrome. We didn't ask for it and can't turn it off — so the shader *pre-divides* the diffuse by that same factor, and the two operations cancel exactly, leaving the lit diffuse equal to the metallic workflow's answer. The `max(1.0 - specStrength, 0.02)` floor guards the division where spec approaches 1 (a pure mirror has no diffuse for the conservation to matter anyway). Feeding a value through a hostile fixed function by pre-applying its inverse is the marshaling's signature move.

**The vanilla passthrough** (470–474): where the mask says vanilla, `diffusePost` lerps to `atlasColor * (1 − vanStrength)` and `paintSpec` lerps to the replica's `vanillaSpec`. The atlas albedo times one-minus-spec-strength is *precisely* what the game's own shader feeds the identical lighting path — after the pre-divide upstream cancels, the vanilla pixel's diffuse arrives raw, untouched by any of our conversion. Both dialects, one lighting path, no translation loss — parity at every brightness with no darkness heuristics.

Line 477 commits `o.Specular`, and with the `o.Albedo` overwrite at 476, the struct's fields finally mean what their names say.

## The closing brace's neighbors (479–483)

`ENDCG` closes the program; `FallBack "Standard"` is the safety net with one real job: any pass this shader doesn't provide gets borrowed from Standard. With `addshadow` generating our own ShadowCaster, the fallback mostly covers exotic pipeline passes — but it also means a catastrophically failed compile degrades to Standard's rendering instead of the magenta error shader. On a mod whose shader loads from a bundle built against a specific engine version, a graceful floor is not decoration.

## The mental model to keep

1. The mask block decides pixel citizenship: atlas-UV sampled (POM must not swim boundaries), mip-0 pinned (filtering destroys boundaries), one-texel eroded (vanilla's own masks over-claim chamfers), soft-thresholded (boundaries must antialias).
2. The dark gate re-enacts the game's multiplicative tint law — dark texels are unpaintable by constitution, which is why the black beam stays black with zero special-casing.
3. Vanilla zones get vanilla's *actual* specular: both branches of the game's shader replicated from real per-part data, misnomer and truncation bug included, because parity means the code, not the intent.
4. The marshaling converts metallic → specular through the exact identity (F0 lerp + energy-conservation pre-divide) and passes vanilla through raw — two dialects meeting in one lighting path, bit-for-bit on both sides.
