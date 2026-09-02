# Dive 2: Texture sampling machinery

## The lie in `tex2D(_MainTex, uv)`

It reads like an array lookup: here's a coordinate, give me the color. But consider what's actually being asked. Your fragment is one screen pixel showing a piece of wall. If you're nose-to-wall, your pixel covers a *fraction* of one texel (a texture's pixel — dive 1 vocabulary). If the wall is forty meters away, your one screen pixel covers a region of maybe **10,000 texels**. The correct color for that pixel isn't any single texel — it's the *average of all ten thousand*. Reading just one would pick an effectively random member of that region, and as the camera moves the chosen member changes every frame: the result is the shimmering, crawling noise every early-90s game had on distant floors. Texture sampling is the machinery that answers "what's the average of the region my pixel covers" without ever actually averaging ten thousand values per fragment per frame.

## Mipmaps: precompute every answer

The trick is beautiful: precompute the averages *at every scale*, once. A mip chain is the texture plus a half-size version, plus a quarter-size, down to 1×1 — each level's texel being the average of 4 texels below it. A 1024² texture gets levels 1024, 512, 256 … 1; total cost only +33% memory (the geometric series). Now "average of a 10,000-texel region" becomes "read one texel from the level where regions of that size already got averaged" — level 6 or so, where one texel *is* a ~100×100 summary of the original.

You've handled these all week: `BuildMipChain` in Bcn.cs builds exactly this pyramid, and the reason our cache *bakes* it into the DDS file — rather than letting the engine generate it — is twofold. Compressed textures can't be mip-generated at load (the GPU-format blocks aren't averageable pixels anymore), and more importantly we *edit* the levels before encoding: the linear-space averaging from the gamma fix, and Toksvig widening the metal-gloss roughness per level. The mip chain isn't just smaller copies; for us it's per-scale *content*.

## Choosing the level: your friend `ddx` again

So the GPU has ten pre-averaged versions. Which one does a given fragment read? It needs to know the pixel's **footprint** — how much UV space one screen pixel spans — and you already know the only tool that can measure that: **screen-space derivatives**. The hardware computes `ddx(uv)` and `ddy(uv)` (how much the UV changes to the pixel right and below), takes the larger magnitude, and the mip level is essentially `log2(footprint_in_texels)`. Footprint of 1 texel → level 0. Footprint of 64 texels → level 6. This happens implicitly inside every plain `tex2D` call — which is *why* fragments execute in those 2×2 quads from the axis-pick saga: the quad exists so that every texture sample can be differentiated. Mip selection is the customer the whole derivative mechanism was built for; our axis-pick was piggybacking on it.

Two artifacts this project shipped fixes for live right here:

- **The mask samples `tex2Dlod(..., 0)`** — lod = explicit level override. The tint mask's mip levels average paintable-white into trim-edge texels (averaging is exactly what mips do — here it destroys a *boundary* that must stay exact), so the shader forces level 0: ground truth at any distance, accepting the aliasing because a mask boundary needs truth more than smoothness.
- **POM uses `tex2Dgrad`** — the third variant, where *you supply* the derivatives. Inside the POM loop, the marched UV jumps discontinuously between neighboring pixels, so its hardware derivatives are garbage, and garbage footprints make the mip selector strobe between levels: sparkle. `tex2Dgrad` says "use these pre-march gradients I computed from the *undisplaced* UV instead." Our camera-relative `uvGradRef` exists to make those supplied gradients cancellation-safe — dive 1's float lesson, applied to this machinery.

## Filtering: between texels, and between levels

Within a level, your UV almost never lands dead-center on a texel. **Bilinear filtering** reads the 4 surrounding texels and blends by position — that's the smooth look versus the blocky "nearest" look of retro games. Between levels, your footprint almost never lands on an exact power of two — a footprint of 3 texels sits between level 1 (2-texel summaries) and level 2 (4-texel summaries). **Trilinear filtering** samples both levels bilinearly (8 texels total) and blends. Without it you see literal *lines on the ground* where the mip level switches — banding at the transition distances. Our loader sets every texture to trilinear.

## Anisotropic filtering: the footprint isn't square

Everything above quietly assumed the pixel's footprint on the texture is roughly square. Look down a long floor at a grazing angle and it isn't — it's a stretched ellipse, maybe 2 texels wide and 40 texels long. Standard mip selection must pick one level for the whole footprint, and it chooses by the *long* axis (choosing by the short one would alias badly), which means the floor ahead of you blurs far more than necessary — classic mushy-road syndrome. **Anisotropic filtering** fixes it by taking up to N separate trilinear samples *along* the ellipse's long axis and averaging: sharp in the short direction, correctly averaged in the long one. Our loader sets `anisoLevel = 8` — up to 8 taps. It's the single biggest "why do floors look good now" setting in existence, and its cost is why it's a quality slider in every game's options menu.

## The other job of mips: memory management

One more role, and it's the one that produced the blur trilogy. Because each mip level is a self-sufficient version of the texture, an engine doesn't have to keep level 0 in VRAM at all — a texture only ever seen from far away can be *resident* only from level 3 down, at a sixteenth of the memory. That's **texture streaming**: the game continuously decides, per texture, which levels deserve VRAM, under a global budget. Every mechanic of the blur saga falls out of this machinery: "stuck at L3" means the streamer refused to load the top three levels; the budget crisis meant it refused *everywhere*; and our runtime textures sit outside the system entirely (streaming requires import-time setup), which is why we bump the budget by our footprint instead of participating.

## The mental model to keep

1. A texture sample is a **filtered area query**, not a read — "average of my pixel's footprint," answered from precomputed pyramids in a handful of taps.
2. The footprint comes from **derivatives**, so anything that corrupts UV derivatives (displaced UVs, cancellation-prone math) corrupts mip selection, and the escape hatches are `tex2Dlod` (I know the level) and `tex2Dgrad` (I know the footprint).
3. Mips serve **three masters**: anti-aliasing (their purpose), memory (streaming's unit of granularity), and — in this mod — per-scale content (Toksvig). When you see a mip-related bug, first ask which master it belongs to.

# Toksvig: normal-map variance and roughness

Toksvig is the best example of the per-scale-content idea, and explaining it properly needs one small advance loan from dive 4 — so here's the mini-dive.

## The loan from PBR: what roughness is

Every surface in the lighting model has a **roughness** (we store its inverse, smoothness, in the metal-gloss alpha). Physically it means: how much do the microscopic facets of this surface disagree about which way they point? Aligned facets = mirror-tight highlights = smooth. Scattered facets = wide dull highlights = rough. Hold that: *roughness is orientation disagreement, at a scale too small to see*.

## The problem: normal maps and roughness store the same thing at two scales

A normal map *also* stores orientation disagreement — just at a scale big enough to draw: the visible bumps, grooves, and hammer marks. So a surface's total "orientation spread" is split across two containers: the coarse part drawn in the normal map, the microscopic part summarized as roughness.

Now walk away from the wall. Mipping shrinks the normal map, and averaging normals does to bumps exactly what averaging colors does to detail: a mip texel that covers a bumpy region ends up with the *average* direction — which is flat. The bumps genuinely vanish from the data. But the orientation spread they represented was real; the surface at that distance still scatters light that much. After naive mipping, that spread is stored *nowhere*: the normal mip says "flat" and the roughness mip still says "smooth." The renderer concludes: flat *and* smooth — a mirror. That's why the un-fixed version of this bug looks like **distant surfaces getting shinier than they are up close**: sparkling metal floors, highlights that pop and crawl as bump detail slides between mip levels. (It was a prime suspect in the 45° noise hunt — this fix was built as a weapon for that war, acquitted of that particular crime, and kept because it's simply correct.)

## Toksvig's trick: the average normal's *length* remembers what was lost

Here's the elegant part. Normals are unit-length vectors. Average a bunch of unit vectors that all agree, and the result has length ≈ 1. Average ones that *disagree*, and they partially cancel — the result is shorter. Point four normals 30° apart and their average might have length 0.9; wildly scattered ones might average to 0.5.

So after mipping a normal map, each texel's averaged normal carries a built-in receipt for the destruction: **its shortfall from length 1 is a direct measurement of the orientation spread that averaging just erased.** Toksvig's method (Michael Toksvig, NVIDIA, mid-2000s) reads that receipt and deposits the lost spread into the roughness channel of the *same mip level*: roughness widened by a term proportional to `(1 − |n̄|) / |n̄|`. The bumps leave the normal container and re-enter the roughness container, and total orientation spread — the thing lighting actually responds to — is conserved across every scale. Up close you see drawn bumps with tight highlights; far away you see a flat normal with correspondingly duller shading; both scatter light the same amount, so nothing pops when the mip level changes.

## The companion fix: RMS roughness downsampling

Same conservation logic applies to mipping the roughness channel itself. Roughness behaves like a *width* of a distribution, and widths don't average linearly — mixing a smooth region and a rough region isn't "medium"; the correct combined width comes from averaging the *squares* (root-mean-square). Our `RmsRoughnessDownsample` rebuilds each MG mip's alpha that way before Toksvig adds the normal-map deposit on top.

## Where it lives, and why it forced an architecture

In `TextureCache.WriteMap` for metal-gloss maps: build the MG mip chain *and* the normal map's chain side by side; per level, RMS-downsample the roughness, then measure that level's normal shortening and Toksvig-widen. This is precisely why the mip chain is built on the CPU and baked into the DDS rather than letting anything generate mips later — levels 1 through N of our MG maps *aren't smaller copies of level 0*. Each is bespoke content for its viewing scale. That's the "per-scale content" line from dive 2, unpacked.

## The principle underneath, worth keeping

Mips must preserve **appearance**, not data. Naively averaging data assumes appearance is linear in that data — true almost nowhere: colors need averaging in linear light (the gamma fix), roughness needs averaging in variance (RMS), and normal maps need their lost variance *re-homed* entirely (Toksvig). Every mip bug you'll ever meet is some quantity being averaged in the wrong domain. This project has now hit all three variants, which makes the cache's bake path a fairly complete museum of the failure class.
