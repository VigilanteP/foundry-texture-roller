# Dive 5: Tangent spaces and normal mapping — how a flat picture bends light

## The problem being solved

Dive 4 established that lighting is mostly a conversation between the light direction and the **surface orientation** — the normal. And dive 1 established that orientation comes from vertices: three normals per triangle, interpolated smoothly across it. Which means a triangle can never light like anything more detailed than a gently curving sheet. Every mortar groove, hammered dent, and wood grain would need actual vertices — millions of them — to catch light.

Normal mapping is the cheat that built the modern game industry: keep the geometry flat and **lie to the lighting about orientation, per pixel**. The lighting equation never sees the mesh's normal directly; it sees whatever normal the shader hands it. So we store a *picture of orientations* — each texel a direction — and hand the lighting a different lie at every pixel. Bricks stay six vertices of flat quad; the light shades every groove as if the geometry were there. (The silhouette stays flat — that's the tell, and it's what POM in dive 7 attacks.)

## A direction relative to *what*?

Here is the entire subject of this dive hiding in one question. "Tilted 10° to the left" is meaningless until you say what "left" means — and that decision is a coordinate frame. You could store normals in **world space** ("points at the sky"), but then the map is welded to one orientation: put that texture on a wall and every stored direction is wrong. **Object space** survives rotation but still welds the map to one specific mesh.

The answer that won: store directions relative to **the surface itself** — *tangent space*. Three axes, defined at every point of a surface:

- **T (tangent)**: the direction the texture's *u* axis runs along the surface
- **B (bitangent)**: the direction *v* runs
- **N (normal)**: straight out of the surface

Think of the texture as a sticker, and TBN as the sticker's own private compass: "rightward along the sticker, upward along the sticker, out of the sticker." A normal stored as "tilted a bit toward sticker-right" is now correct on a floor, a wall, a ceiling, a curved pipe — anywhere the sticker lands. That's why one brick normal map serves every brick wall in the world, and it's what makes our whole business possible: the same texture rolled onto any face of any shape.

The flat "nothing here" normal in this frame is (0, 0, 1) — straight out. Encoded into RGB bytes by the same [-1,1] → [0,255] mapping from the color dive, that's (128, 128, 255): the uniform lavender in every `_NormalGL` file. A normal map is mostly lavender because most of any surface is mostly flat.

## Unpacking, and where our swizzle pays off

`UnpackNormal` is the decode: bytes back to [-1,1]. But notice the shader right after it:

```
fixed3 normalTS = UnpackNormal(TROLLER_SAMPLE(_BumpMap));
normalTS.xy *= _BumpScale;
normalTS = normalize(normalTS);
```

Only **xy** get scaled, then the whole thing renormalizes. That's because a normal carries only two real numbers of information — it's unit length, so z is determined: z = √(1 − x² − y²). This is the fact the DXT5nm format from the Bcn dive exploits: don't store z at all. Put x in the **alpha** block (BC3's alpha is its highest-quality channel — 8 interpolants) and y in **green** (the 6-bit middle of the color endpoints, the best RGB channel), throw the rest away, and reconstruct z in the shader. Unity's desktop `UnpackNormal` already reads the A/G channels and does the reconstruction — that's the "no shader change needed" note in Bcn.cs's header. Two hard-to-compress data channels stored in the two best slots of the format: that's the whole trick.

## GL vs DX: which way is "up the sticker"

The industry never agreed on one thing: does green increase mean the normal tilts toward +v or −v? OpenGL convention says a bump's *top edge* is bright green; DirectX says its *bottom* edge is. Same map, opposite meaning — use the wrong one and **every dent becomes a bump** under any light with a vertical component. It's subtle in screenshots and blatant in motion, and it's why ambientCG ships both `_NormalGL` and `_NormalDX` files. Our importer standardizes on GL, and any future source that only ships DX needs one green-channel inversion at import — a byte flip, `255 − g` — not a shader change.

## Handedness: when the compass is mirror-image

T, B, N should form a right-handed set: cross(T, B) = N, like your right hand's thumb-finger-finger. But nothing *forces* a UV layout to comply — mirror the texture orientation on some face and you get cross(T, B) = **−N**, a left-handed frame, and every sampled normal is flipped across one axis: lighting reads inverted on exactly those faces.

This isn't hypothetical — we ship the bug's cure in `WorldBoxUV`. The top/bottom faces keep `box_project.py`'s uv orientation (so textures read the same way in both UV modes), and that orientation happens to make the Y-face frames left-handed. The shader's comment says it plainly: `handedness = -1` there, and the sampler compensates with `normalTS.y *= handedness` — one green flip, and top-face lighting matches the walls. Before that flip existed, the symptom was the classic "normals don't line up on the floor."

## Our heresy: we don't use the mesh's tangent frame

Normally the *mesh* supplies tangent space: artists' UV layout determines T and B per vertex, they interpolate, done. We can't — our UVs don't come from the mesh at all. World-anchored mode invents them from world position. So we invent the frame from the same place: each of `WorldBoxUV`'s six cases writes `frameT`/`frameB`/`frameN` as **literal world axes** — for an east-facing wall, T = world −z, B = world up, N = world +x. The frame is the projection plane's own compass, exact by construction, no interpolation involved.

For flat faces that's the end of the story. Curved surfaces are where it broke — and where the Gram-Schmidt comes in.

## The Gram-Schmidt: bending the frame to follow the surface

On a rounded block corner, the *smooth* surface normal swings gradually from "up" to "sideways," but the box frame is quantized: it snaps between six fixed orientations at axis boundaries. Light the sampled normals through the raw box frame and the curvature vanishes — the dome shades as flat per-axis facets with hard seams at 45°, which is exactly the "faceted round-corner dome" artifact in the comment.

The fix: keep the box frame's T and B *directions* as the intent ("texture-right runs roughly this way"), but re-seat the whole frame on the **smooth surface normal** so N follows the actual curvature. The tool for "make these vectors perpendicular again" is Gram-Schmidt, and it's disarmingly simple — it's the shadow trick:

```
float3 shadeT = normalize(frameT - shadeN * dot(frameT, shadeN));
```

`dot(frameT, shadeN)` measures how much of T leans along the new normal; subtracting that component off leaves only the part perpendicular to it. Take a vector, subtract its shadow on the axis you're orthogonalizing against, renormalize. B gets the same treatment twice — once against N, once against the new T — and now T, B, N are mutually perpendicular again, with N tracking the curve and T still meaning "texture-right." Flat axis-aligned faces are untouched (there the smooth normal *equals* the frame normal, so the subtraction removes zero).

One line of the comment is worth respecting as a proof, because it's the kind of thing that silently NaNs otherwise: `normalize()` of a near-zero vector explodes, and `frameT` shrinks toward zero as it aligns with `shadeN`. It can't get there: frameT is perpendicular to the picked axis, and the smooth normal is within 45° of the picked axis (that's what *picking* the axis means), so at worst frameT keeps cos(45°) ≈ 0.7 of its length. The geometry of the axis pick is itself the safety guarantee.

## The last hop: paying the surface-shader toll

After all that we hold a finished **world-space** normal — and can't use it, because Unity's surface-shader contract says `o.Normal` must be in *the mesh's* tangent space (a frame we never used!). So the final three lines change basis backwards:

```
float3 row0 = WorldNormalVector(IN, float3(1, 0, 0));
...
o.Normal = float3(dot(normalWS, row0), dot(normalWS, row1), dot(normalWS, row2));
```

`WorldNormalVector(IN, v)` maps mesh-tangent-space v to world space — so feeding it the three basis vectors (1,0,0), (0,1,0), (0,0,1) extracts the three **rows** of that transform's matrix. And here's the one linear-algebra gift the whole dive leans on: for a pure rotation, the inverse is the transpose — going *backwards* through the matrix is just dotting against its rows instead of its columns. Three dots, and the world normal is re-expressed in mesh tangent space, purely so Unity's generated code can convert it *back* to world space for lighting. A round trip we pay because the surface-shader abstraction owns the lighting pass.

## The mental model to keep

1. A normal map is per-pixel orientation lies for the lighting, stored in the surface's own sticker-compass (tangent space) so one map fits every surface.
2. Only x and y are stored (z reconstructs from unit length) — which the DXT5nm A/G swizzle exploits.
3. Two conventions can silently mirror a channel: **GL vs DX** flips green's meaning, **handedness** flips a whole axis when the UV layout is mirror-image. Both are single-sign-flip bugs with "lighting reads inverted" symptoms; we standardize GL and compensate Y-face handedness in-shader.
4. Our tangent frames come from the *projection*, not the mesh; Gram-Schmidt re-anchors them on the smooth normal so curvature survives; and the transpose-rotation trick pays the fare back into Unity's required space.

## Follow-up: why three points on one triangle have different normals

Geometrically a triangle has exactly one true plane normal. But the normals stored at vertices aren't derived from the triangle at all. They're **authored data**, deliberately set to describe the *surface the mesh is pretending to be*, not the triangles it's actually made of.

A cylinder mesh is maybe 24 flat rectangles. If each vertex carried its triangle's true normal, lighting would honestly report "24 flat facets." Instead the modeling tool gives each vertex the normal of the *ideal curved cylinder* at that point. The three corners of one triangle genuinely disagree, the rasterizer interpolates between them, and the lighting is smoothly lied to at every pixel: a curved highlight glides across geometry that is actually flat. Same trick as normal mapping, one level down — vertex normals fake the smooth macro-shape, the normal map fakes the micro-detail on top of it.

For a surface that really is flat and should look it — a cube face — the tool stores one shared normal, by duplicating vertices along the hard edge (the corner vertex exists three times, once per face, each copy with that face's normal). Flat faces shade flat; the disagreement only exists where an artist wanted curvature.

Vertex normals are baked fields in the vertex record (position, normal, UV, side by side in the vertex buffer). Smoothness is an authoring decision, not a property of the shape — "shade smooth / shade flat" just rewrites the baked normals, usually with an angle threshold. When normals are missing, tools fake them by averaging adjacent face normals — plausible, but a guess about intent. That's the likely pedigree of FOUNDRY's ±2.7° wander on nominally flat faces, and why the audit script reads the exact bytes the game shipped rather than computing normals itself: those baked values, wander and all, are the ones the shader is handed.
