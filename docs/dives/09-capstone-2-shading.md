# Capstone sitting 2: TrollerConvergence.shader — the shading half (lines 313–371, 438–454)

Sitting 1 ended with the export of the sampling half: one trustworthy `uv` and the `TROLLER_SAMPLE` macro that reads through it with honest gradients. The shading half spends that trust: it fills the surface struct — albedo, smoothness, normal, emission — and then applies one last piece of theory (specular anti-aliasing) that no earlier dive owned. Compositing and marshaling are deliberately skipped here; they're sitting 3.

## Albedo, and a struct that isn't what it claims (313–315)

```
fixed4 albedo = TROLLER_SAMPLE(_MainTex);
o.Albedo = albedo.rgb;
o.Alpha = 1.0;
```

Three innocent lines with one secret: `o.Albedo` at this point is **not** the final albedo. This shader treats the struct fields as *working registers* during surf and only commits their true meanings in the final marshaling (sitting 3), where `o.Albedo` gets rewritten into the pre-divided diffuse. Reading the middle of surf as if each assignment were final is the main way to misread this file. The hardware sRGB decode from dive 3 already happened inside the sample — `albedo.rgb` is linear-light energy here, ready for math.

`o.Alpha = 1.0` is honesty about an opaque shader: the SubShader is tagged `RenderType = Opaque`, alpha is ignored by the lighting path, and writing the constant documents that nothing downstream should expect transparency.

## Metallic is a local, and that's the plot (317–329)

```
half metallic;
#ifdef _METALLICGLOSSMAP
fixed4 mg = TROLLER_SAMPLE(_MetallicGlossMap);
metallic = min(mg.r, _MetallicCap);
o.Smoothness = mg.a;
#else
metallic = min(_Metallic, _MetallicCap);
o.Smoothness = _Glossiness;
#endif
```

The comment above this block is the thesis of the whole shading half: *metallic is a LOCAL here*. `SurfaceOutputStandardSpecular` has no `Metallic` field — the specular workflow doesn't know the concept. Our maps are authored metallic (dive 4's safe parameterization), the lighting is specular (the game's dialect), and `metallic` lives in a local variable for the ~150 lines between being read and being converted. The cache packing is one line of contract: metallic in R, smoothness in A — the same layout `TextureCache.WriteMap` bakes and dive 3 classified as a data map (BC3, linear, no sRGB decode).

`min(…, _MetallicCap)` is the artistic ceiling from dive 4's metals section applied at the cheapest possible point: a per-pixel `min` against a uniform, tunable per relaunch from config with no cache rebake, leaving subtle metals untouched and pulling down only the "more metal than not" zone that turns into skybox mush without local reflection probes.

Note which branch the `#else` is: not an error path but the *unmapped* path — a texture that ships no MG map still gets uniform metallic/smoothness from material floats. Every feature block in this shader has this shape: the mapped read and the scalar fallback, both real.

## The normal block (331–367) — dive 5, now with line numbers

Line 331's comment fences a leak covered in sitting 1: **o.Normal is written on both paths** — even the no-normal-map path writes `fixed3(0,0,1)` (366) — because a written Normal is what makes `Input.viewDir` arrive in tangent space, which the parallax march consumed *earlier* in the function. The dependency points backwards in source order: a line near the bottom of surf preserves the meaning of an input read near the top. Delete line 366 as "pointless flat normal" and mesh-UV parallax breaks for height-only textures, with no error message.

The `#ifdef _NORMALMAP` body is dive 5 made concrete:

- **335–337**: `UnpackNormal` on a `TROLLER_SAMPLE` — the DXT5nm A/G swizzle decoded by Unity's own routine (the reason the cache's swizzle needed no shader change), then `_BumpScale` on xy only and a renormalize, because z is reconstructed, not stored.
- **351–354**: the Gram-Schmidt re-anchor. `shadeN` is the smooth surface normal; `shadeT`/`shadeB` are the box frame's tangents with their shadows on `shadeN` (and each other) subtracted. The comment carries the two proofs worth re-reading: why the *raw* box frame flattens curved surfaces into faceted 45°-seamed lighting, and why `frameT` can't degenerate (it's perpendicular to the picked axis, `wn` is within 45° of the picked axis, so the residual is ≥ 0.7 — the axis pick's own geometry is the NaN guard).
- **355**: `normalTS.y *= handedness` — the one-line cure for the left-handed Y-face frames, dive 5's handedness section in executable form.
- **356**: the sampled tangent-space normal assembled into world space through the shading frame — a change of basis written as three scaled axis vectors summed.
- **357–361**: the surface-shader toll. `WorldNormalVector(IN, basis)` called three times extracts the rows of the mesh's tangent-to-world matrix, and dotting the world normal against rows instead of columns applies the transpose — the inverse, for a rotation. The finished world normal is re-expressed in *mesh* tangent space purely because Unity's generated lighting code demands that currency and will convert it straight back.

The `#else` inside `_WORLDUV` (363) is worth a glance for what it *doesn't* do: mesh-UV mode assigns `normalTS` directly — the mesh's own tangent frame matches the mesh's own UVs by construction, so all the frame gymnastics exist only because world mode invents UVs the mesh never heard of.

## Emission (369–371)

```
o.Emission = TROLLER_SAMPLE(_EmissionMap).rgb * _EmissionColor.rgb;
```

One line, but three earlier decisions meet in it: the emission map is a *color* map (sRGB-tagged, dive 3's classifier — it represents light the surface emits), it samples through `TROLLER_SAMPLE` so emissive detail parallax-shifts with the rest of the relief, and `_EmissionColor` is where `texture.settings.emissive` scales intensity from config. Sitting 3's mask block later multiplies this by `maskAmount` — vanilla zones don't glow.

## Specular anti-aliasing (438–454) — the last piece of theory

This block sits *after* the compositing in file order, but it belongs to the shading story: it's the mip-0 sibling of the bake-time Toksvig pass, and the one idea in this shader no dive taught in full.

The problem: per-texel normal detail creates per-texel *highlight* detail — a bolt head one pixel wide can flip its glint on and off as the camera sub-pixel-shifts, because the highlight's true footprint is smaller than a pixel. Toksvig (dive 2's mini-dive) fixed this for *distant* content by widening roughness in the mips, where downsampling had already averaged normals into shorter, honest vectors. But at mip 0 — up close — there's no downsampling to measure disagreement from, and the flicker returns wherever the shading normal turns fast between adjacent pixels.

Kaplanyan-style specular AA measures that turning *directly with derivatives*:

```
float3 duNorm = ddx(o.Normal);
float3 dvNorm = ddy(o.Normal);
float variance = 2.0 * (dot(duNorm, duNorm) + dot(dvNorm, dvNorm));
```

`ddx/ddy` of the shading normal (dive 1's quad mechanism, pointed at a new target) say how much the normal rotates across one pixel — and that rotation *is* specular frequency the pixel grid cannot resolve. The dot-with-self turns each derivative into a squared magnitude; their sum is a variance estimate for the normal within this pixel's footprint. Then the same move Toksvig made:

```
float rough = 1.0 - o.Smoothness;
rough = sqrt(saturate(rough * rough + kernelRough));
```

Roughness *is* normal variance in the microfacet model (dive 4), and variances add — so convert smoothness to roughness, add the footprint variance in the squared domain, convert back. Unresolvable geometric detail is absorbed into the material as extra roughness: the flickering glint becomes a slightly duller, *stable* sheen, which is what the eye would have integrated anyway.

Two clamps keep it polite: `min(variance, 0.18)` caps the widening so a genuinely chaotic pixel can't be forced fully matte, and the whole effect is **neutral where normals are locally flat** — the derivatives of a constant normal are zero, so vanilla-smooth content and unmapped textures pass through arithmetically untouched. That neutrality is why the block can run unconditionally, outside every `#ifdef`: it's a no-op precisely where it has no business acting.

Placement *after* the mask compositing is deliberate, and it's the one forward-reference to sitting 3 worth making now: the mask lerps the normal toward flat at paint boundaries (434), and those lerped normals turn fast across the boundary pixels — the AA sees that rotation and softens the highlight seam between painted and vanilla zones too. Run it earlier and the seam sparkles.

## The mental model to keep

1. Mid-surf struct fields are working registers; their committed meanings arrive in the final marshaling. Metallic spends the whole function as a local because the lighting model has no seat for it.
2. Every feature block is a mapped read + scalar fallback pair, and the sampled reads all go through `TROLLER_SAMPLE` so relief, color, sheen, and glow displace together.
3. The normal path is dive 5 verbatim: unpack, scale-xy, re-anchor the projection frame on the smooth normal, flip for handedness, then pay the transpose toll back into mesh tangent space.
4. Specular AA is Toksvig at mip 0: derivatives measure the normal's per-pixel rotation, that rotation is unresolvable highlight frequency, and it gets deposited into roughness — variances adding in the squared domain — leaving flat content untouched.
