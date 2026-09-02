# Dive 1: How a pixel gets its color

## The one-sentence version

The GPU takes triangles, figures out which screen pixels each triangle covers, runs a small program *per pixel* to decide its color, and writes the results into a grid of memory that becomes the frame you see. Everything else is elaboration.

## Start from what exists in memory

When FOUNDRY has a rolled block on screen, the GPU is holding three kinds of things for it:

- **A mesh**: a list of vertices (positions in 3D space, plus per-vertex extras like normals and UV coordinates) and a list of triangles (each just three indices into the vertex list). Our extracted decor meshes are exactly this — `_base_decor_base_slope.obj` is ~80 triangles of positions, normals, and UVs.
- **Textures**: 2D grids of color values, sitting in VRAM in the compressed formats our cache baked.
- **A material**: a bundle of settings that says "when drawing this mesh, use *this shader program* with *these textures and numbers* plugged into it." When the roller rolls Panel 002 onto a slope, it's swapping which material the mesh renders with — same triangles, different program-plus-inputs.

Each frame, the engine walks everything visible and issues **draw calls**: "GPU, draw this mesh with this material." What follows is the pipeline, and it has two programmable stops.

## Stop 1: the vertex shader — where do the corners land on screen?

For every vertex of the mesh, a small program runs whose one mandatory job is answering: *where is this point on the screen?* It takes the vertex's 3D position, applies the object's placement in the world (position, rotation — this is how the same slope mesh renders at a thousand places), then the camera's position and perspective, and outputs a 2D screen coordinate plus a depth.

It also passes along the per-vertex extras — the normal, the UVs, the *world position* — because the next stage will want them. Remember that: the vertex shader computes things **only at the triangle's three corners**.

## The fixed-function middle: rasterization

The GPU now takes each triangle's three screen-space corners and determines which pixels of the screen fall inside that triangle. This step isn't programmable; it's etched into silicon, and it's why GPUs are fast — millions of triangles become pixel lists at a rate no general-purpose code could match.

For every covered pixel, the rasterizer produces a **fragment**: a little work order saying "this pixel, this triangle." And it does something crucial: every per-vertex value gets **interpolated** across the triangle's surface. A pixel a third of the way between corners gets a blend that's a third of the way between their values. This is where "world position at this pixel" and "normal at this pixel" come from — nobody computed them there; they're weighted averages of the three corners.

Two consequences you've already met in the wild:

- Interpolated *normals* are why the 45° axis-tie was a problem: mesh smoothing makes corner normals differ slightly, so the interpolated normal *wanders* across a face that's geometrically flat. That wander crossing a decision threshold was the whole banding saga.
- Interpolated *world positions* are stored in float32 at world magnitude — the precision ceiling we hit when derivatives of them turned out to be noise.

## Stop 2: the fragment shader — what color is this pixel?

Now the second programmable stage runs, once per fragment. **This is where our entire shader lives.** Its inputs are the interpolated values; its job is to output a color.

For a vanilla untextured game this can be trivial: sample one texture at the interpolated UV, multiply by a light factor, done. Ours does the full journey — worth previewing as a map of the dives ahead:

1. Take the interpolated **world position** and turn it into texture coordinates (the box projection — you know this part already).
2. **March the height field** to find where the surface *visually* is under relief (dive 7).
3. **Sample textures** at those coordinates — albedo, normal map, metal-gloss (dive 2 covers what "sample" actually involves; it's much more than reading an array).
4. Reconstruct the **surface orientation** from the normal map (dive 5).
5. Hand everything to the **lighting calculation** — surface color, orientation, shininess, plus the sun direction and ambient light — which computes how much light of what color reaches the camera from this pixel (dive 4).
6. Output the resulting color.

A detail specific to us: we write a *surface shader*, Unity's convention where you only author step 3–5's "describe the surface" part (the `surf` function filling in Albedo, Normal, Smoothness…) and Unity auto-generates the lighting code and all the vertex-shader plumbing around it. That's why `TrollerConvergence.shader` contains no lighting math for the sun — Unity splices in its Standard lighting when compiling. Dive 6 covers that machinery.

## The finish line: depth testing and the framebuffer

The fragment's color doesn't just get written — first it must win its pixel. The GPU keeps a **depth buffer**: for every pixel, the distance of the nearest surface drawn so far. If our fragment is farther than what's already there, it's discarded — that's how a wall correctly hides the block behind it without anyone sorting triangles. If it's nearer, its color goes into the **framebuffer** (the actual image) and its depth replaces the record.

("Z-fighting," which we once suspected during the noise hunt, is what happens when two surfaces have *nearly identical* depths and the winner flickers per pixel per frame.)

When every draw call has run, the framebuffer holds the finished frame. Post-processing may run over it (bloom, tone mapping — whole-image effects, the reason in-game screenshots look sun-blown), and it goes to the display.

## The mental model to keep

Three things worth engraving, because every later dive stands on them:

1. **The fragment shader runs *per pixel*, millions of times per frame, with no memory between pixels.** Each invocation is a pure function: interpolated inputs → color out. It can't ask "what did my neighbor decide" — with one weird exception (adjacent pixels' in-flight values via `ddx`/`ddy`, which you already know from the axis-pick saga, and which dive 2 explains properly, because mip selection is built on it).
2. **Everything a fragment knows about geometry arrived by interpolation from three vertices.** Smooth, cheap, and occasionally lying — the source of half the artifacts we fixed this week.
3. **Cost is measured in fragments × work-per-fragment.** A full-screen wall at 4K is 8 million fragment-shader runs per frame. That's why POM's 12–48 texture reads per fragment is the expensive thing in our mod, why the distance fade exists, and why "it's just one more texture sample" is never free.

That's the skeleton.
