# Dive 7: Parallax occlusion mapping — drilling fake holes in flat triangles

## The problem normal maps can't solve

Dive 5's normal map lies to the *lighting* about orientation, and the lie is excellent — grooves shade like grooves. But it can't lie about **position**. Look straight down at a normal-mapped steel grate and it's fine; walk toward it at a shallow angle and the illusion collapses, because a real groove's far wall should *hide behind* its near edge, the pattern should visibly shift as your viewpoint moves — and a normal map paints everything onto a geometrically flat plane where nothing occludes anything. The surface reads as printed, not carved. Parallax — the apparent shift of near-vs-far things as the viewer moves — is exactly what's missing, hence the name.

We already bake the ingredient needed to fix it: the **height map**, a single channel (BC4, dive 3's data-map rules — linear, no sRGB) saying how deep the surface sits below its own top plane at every texel. POM's job is to use it.

## The idea: sample where the eye ray actually lands

The whole trick in one thought. The fragment shader is coloring the point where your eye ray hits the *flat triangle*. But if the surface really had relief, that ray would have kept going — grazing over the plateau, diving into a groove — and hit the *relief surface* somewhere **else**: deeper, and displaced along the view direction. POM computes where, then samples all the textures at *that* UV instead of the original one. The geometry stays flat; the depth test, the silhouette, the shadows all still see a plane — but every texel you're shown is the texel a carved surface would have shown you, and as you move, near features slide over far ones correctly. It's the same species of lie as the whole family — vertex normals fake curvature, normal maps fake micro-orientation, POM fakes micro-*position* — each stage lying about what the next stage consumes.

The cheap version ("parallax mapping," singular tap) reads the height once and shifts the UV proportionally. It's wrong whenever the height varies along the ray — which is always, on interesting textures — and its per-pixel UV shear smears detail into mush; the shader's comment records replacing it for exactly that. Doing it *right* requires answering "where does this ray first pass below the height field?" — and there's no closed-form answer to that for an arbitrary texture. So we hunt for it numerically.

## The march

The shader walks the ray in steps — a **ray march**. Two running quantities: how deep the *ray* has descended below the top plane (`rayDepth`, growing linearly with distance traveled), and how deep the *surface* is at the UV under the ray's current position (`surfDepth`, read from the height map). Start at the entry point; step; at each step compare. While the ray is still above the surface, keep going. The first step where `rayDepth >= surfDepth`, the ray has punched through — the hit lies somewhere between this step and the last one.

```
for (int i = 0; i < 48 && rayDepth < surfDepth; i++) {
    t += dt;
    marchUV = uv + duvdt * t;
    rayDepth = t * rayZ;
    surfDepth = (1.0 - tex2Dgrad(_ParallaxMap, marchUV, gradX, gradY).r) * reliefDepth;
}
```

That's the entire algorithm; everything else in the block is negotiating three enemies: cost, undersampling, and geometry.

**Cost and the step budget.** Each step is a texture fetch, per fragment, inside a loop — POM is the most expensive thing our shader does by a mile. The classic recipe scales step count with view angle (grazing rays travel farther, need more). Ours counts something more honest: **texels crossed**. An oblique ray over a span-4 texture might traverse dozens of height-field texels; take fewer steps than texels and the march *skips over* narrow grooves — neighboring pixels exit on different groove walls and the seams fill with salt-and-pepper sparkle. So: one step per texel crossed, floored at 12, capped at 48. The cap is the honesty ceiling — past it we accept skipping rather than pay more.

**The mip trap** — a direct callback to dive 2. The mip selector picks levels from screen-space UV derivatives, and marched UVs jump *discontinuously* between neighboring pixels (one pixel's ray fell in a pit, its neighbor's didn't). Hardware derivatives of displaced UVs are garbage, and garbage derivatives thrash the mip selector into sparkle. The cure is the tool dive 2 introduced for exactly this: `tex2Dgrad`, with gradients captured **before** the march from the undisplaced UV — every sample in the loop, and every final material sample after it (the `TROLLER_SAMPLE` macro's whole reason to exist), filters as if the surface were flat, which for footprint purposes it is.

**The distance fade** is the economics: full relief inside 12 m, zero past 24 m — *the POM cost lives at distance, the POM look lives up close*. Relief shift beyond 24 m is subpixel; a field of rolled blocks spends most of its pixels out there; so the fade sets `layers` toward zero exactly where the effect couldn't be seen anyway. (A POM toggle would just gate this whole `#ifdef` via the config overlay; the machinery is one keyword deep.)

## The secant refinement: one algebra step instead of ten more fetches

The loop ends knowing only that the hit lies *between* two steps — quantized to the step size, which at 12 layers is visibly chunky (contour "staircasing" on slopes). The classic fix is more steps; the smart fix is noticing that within one step, both the ray and (approximately) the surface are just lines. Two lines, one crossing — solve it:

```
blend = depthAfter / (depthAfter - depthBefore);
uv = lerp(marchUV, prevUV, blend);
```

`depthBefore` and `depthAfter` are the signed ray-vs-surface gaps at the straddling steps — one negative, one positive. Where a line crosses zero between two known values is a ratio, and that ratio interpolates the UV. This is the **secant method** from numerical analysis, one iteration of it, and it buys sub-step precision for two extra fetches instead of doubling the march. The same trade Toksvig made and the bias audit made: replace brute sampling with one exact-enough piece of algebra at the boundary.

## Our heresy again: marching the world ray

Textbook POM marches in *tangent space* — the projection-frame view direction dive 5 built is the standard input, and our mesh-UV path uses it classically (`duvdt = -vP.xy`). But world-anchored mode hides a landmine the textbooks don't cover: the projection frame is only *aligned with the actual surface* on axis-parallel faces. A 45° face is tilted 45° out of its projection plane. March in the plane there and the real surface's reference depth slides *underneath* the ray as it advances — the comparison is against a moving target, and rays exit bimodally: some at zero displacement, some at full, ghosting the pattern twice.

The escape uses a gift the box mapping happens to give: it's **linear** — UV is literally `dot(worldPos, frameT) / span`. A linear map turns straight lines into straight lines, so a straight world-space eye ray is *also* a straight line in UV space, with an exact, constant UV-per-meter (`duvdt` from two dot products). So the shader marches the honest-to-god world ray — `t` is in **meters** — measuring descent against the real smooth surface normal instead of the projection axis. Axis-aligned faces reduce to the classic algorithm identically; tilted and curved faces are handled *exactly* rather than approximately. Dive 5's Gram-Schmidt story with the same moral: the box frame is the sampling fiction, the smooth normal is the geometric truth, and correctness lives in knowing which job belongs to which.

(The `max(…, 0.1)` clamp on `rayZ` is the grazing-angle armistice: as the view goes edge-on, the true march distance diverges toward infinity — the clamp caps it, trading a bit of flattening at extreme grazing for a bounded loop. Every POM implementation has this knob somewhere; grazing angles are where the technique is fundamentally fighting its budget.)

## Where it breaks — and where it broke for us

POM's limits aren't abstract for this project; textures were rejected on all three:

- **Deep, steep pits are the hostile terrain.** Narrow deep holes need many samples to resolve, their walls are near-vertical (one step spans the whole wall), and the sampled "walls" are just stretched rim texels since the texture has no actual side-wall data. That's the **cheesegrater** — Tile1006 and Holeskin's jagged swiss-cheese chunks were deep derived-height pits meeting an undersampled march; the shallow-crisp-pit rework was making the terrain POM-friendly, and dropping them was declining the war.
- **Height maps derived from luminance** feed the march garbage with confidence — dive 3's halo problem (baked shadows read as pits) becomes *geometry* under POM. Tile1015's immovable bump was a derived-height artifact promoted to a physical lip by exactly this machinery.
- **The silhouette stays flat, and contact shadows don't exist.** POM relocates texels within the triangle; edges are still ruler-straight, and fake pits cast no real shadows. It's an interior illusion — which is why the distance fade costs nothing perceptually: at range, the interior *is* the whole story.

## The mental model to keep

1. POM answers "where would the eye ray have hit the *carved* surface?" by marching the height field and sampling there — faking position the way normal maps fake orientation, one stage deeper in the lie stack.
2. The march's quality knobs are all sampling theory: steps-per-texel against skipped grooves, `tex2Dgrad` with pre-march gradients against mip thrash, secant refinement against step quantization, distance fade against paying for the invisible.
3. Our version marches the **world ray**, legal because box projection is linear — exact on the tilted faces where projection-frame marching ghosts.
4. Its failure modes are the curation history: deep pits, dishonest heights, flat silhouettes.
