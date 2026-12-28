# Dive 9 (tier 2): The Unity object model as used here

Documentation register from here on: consolidation, not pedagogy.

## GameObjects and components

Unity's scene unit is the GameObject — an empty named node with a transform — and everything else is a component attached to it. The mod creates few of them on purpose: one per settled batch (`RollBatcher.Merge`) and one per plaque or nameplate (`GoRoller`). The latter:

```
go = new GameObject(STANDIN);
go.transform.SetParent(owner.transform, false);
go.AddComponent<MeshFilter>().sharedMesh = shape.Mesh;
go.AddComponent<MeshRenderer>();
```

`MeshFilter` holds the mesh reference, `MeshRenderer` holds the materials — the mesh/material marriage happens per renderer, which is what lets one shared mesh asset appear under vanilla materials (the game's own renderers) and ours simultaneously. `sharedMesh`/`sharedMaterials` vs `mesh`/`materials` matters: the `shared` accessors reference the common asset; the non-shared ones silently *clone per object* on first touch — a leak generator the mod never uses.

## The submesh/materials contract

`mr.sharedMaterials = mats` must have **length exactly equal to subMeshCount**: Unity re-renders the *last* submesh once per surplus material, painting over the texture (the comment in Roller records this). And ordering matters against MaterialPropertyBlocks: `SetPropertyBlock(block, i)` validates `i` against the renderer's *current* materials array, so materials are assigned first — blocks assigned before the array grows log "index out of range," which also arms the game's disable-your-mods boot warning.

## Materials and MaterialPropertyBlocks

A Material = shader reference + one set of parameter values, and is a *shared asset*: change it and every renderer using it changes. Per-object variation without per-object materials is the MPB's job: a `MaterialPropertyBlock` is a lightweight bag of overrides attached to one renderer (optionally one submesh slot) that rides the draw without breaking batching. The mod's usage is the composite parts: one `_masked` material clone per *texture* (lazy, in `RollCodes.Entry.MaskedMat`), while each part's vanilla atlas, tint mask, and spec data ride in a per-submesh MPB (`Shapes.ShapeInfo.BlockFor`). One material serves every shape; the MPB carries what differs.

## Many objects, few draws

Every renderer costs CPU time each frame to cull, sort and submit, however small its mesh. At 50,000 one-block renderers that was about 20 ms. Three ways out, all relevant here:

- **Automatic instancing** (`enableInstancing` on a material used by ordinary renderers) merges identical draws, but still culls every renderer, and an MPB holding textures disqualifies a renderer.
- **Explicit instancing** (`Graphics.RenderMeshInstanced`) needs no GameObjects and takes one MPB per call, so textures in it are fine. The matrices are sent again every frame: about 7 ms at 50,000 blocks.
- **Merged static meshes** (`Mesh.CombineMeshes`) cost nothing to resubmit, but any change means a rebuild.

`RollBatcher` uses explicit instancing for batches being edited and merging for the rest. Both forms of instancing need `INSTANCING_ON` variants compiled into the bundle; Unity strips them silently when no bundled material uses instancing.

## Prefabs

A prefab is a serialized GameObject hierarchy asset. The mod reads, never instantiates, one: `bot.prefabOnDisk`, walked by `Shapes.ResolveParts` with `GetComponentsInChildren<MeshRenderer>(true)` to find each part's source material by GameObject name + material slot — the vanilla atlas/mask/spec data funnel. The `true` argument includes inactive children.

## AssetBundles

Compiled Unity assets (including shaders) travel in AssetBundles. The mod ships one micro-bundle (`peter.textureroller_bundle`) whose sole cargo is the convergence-shader donor material (dive 6). The game's `AssetManager` ingests mod bundles on `initialize()`; `Materials.GatherDonor` then finds the donor by name in `getAllLoadedAssetBundles()`. Bundle assets are process-lifetime — they survive world reloads, which is why BrushPreview's captured brush assets need no world reset.

## Texture2D lifecycle

The load paths in `Materials.LoadMapFile`:

- **DDS path**: `new Texture2D(w, h, format, mipChain, linear)` declares dimensions, compressed format, and (critically) the sRGB-vs-linear flag — dive 3's classifier applied at construction. `LoadRawTextureData(payload)` uploads pre-encoded blocks verbatim; `Apply(false, true)` pushes to GPU with `makeNoLongerReadable = true`, **freeing the CPU copy** — halving memory but making the texture permanently unreadable from C#.
- **PNG path**: `LoadImage` decodes and sizes automatically (the constructor dimensions are placeholders); the engine generates mips (mipChain: true).
- **Temporaries** (`TextureCache.LoadPng`/`SavePng`): created, bulk-read via `GetPixels32()` (the performance invariant: never per-pixel `GetPixel`, which crosses the interop boundary per call), then `DestroyImmediate` — Unity objects are not garbage-collected; undestroyed temporaries accumulate for the process lifetime.

Sampling state lives on the texture: `filterMode = Trilinear`, `anisoLevel = 8` (dive 2's machinery, configured here).

## Runtime Mesh construction

`Meshes.LoadObjMesh` builds meshes from code: `SetVertices/SetNormals/SetUVs`, `subMeshCount` + `SetTriangles(indices, submeshIndex)` per part, `indexFormat = UInt32` (the 16-bit default caps at 65k vertices — post-subdivision shapes exceed it), `RecalculateBounds` (culling volume), `RecalculateTangents` (the mesh tangent frame Unity's surface-shader codegen requires — dive 5's toll needs the rows to exist). The OBJ import undoes UnityPy export conventions: X negated on positions and normals, triangle winding reversed.

## Object lifetime discipline

Unity objects die by `Destroy`, not GC, and references outlive their targets as fake-null. The mod's rules: a merged batch's GameObject *and* its mesh are destroyed the moment the batch changes (roll, unroll, stream-out, demolition) and on world reset; world-scoped state resets on *both* sides of the world boundary (GameRoot Awake and OnDestroy) so a crashed teardown can't leak between worlds; process-correct state (codes, brush capture, picker probe) deliberately survives.
