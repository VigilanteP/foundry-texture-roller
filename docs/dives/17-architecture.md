# Dive 15 (tier 2): The mod's architecture end to end

The whole machine in one pass. Read with the file tree open; every section names its file.

## The shape of the thing

```
boot:    StreamingPatch → Boot.Register → [assemblies, donor, WriteGuard roots]
                        → Library.Scan → TextureCache.Process → Materials.RegisterLibrary
                        → Mod.Instance = new Mod(codes)          ← the commit point
runtime: setColor tap → RollCodes.TryDecode → gates (Roller) → batch (RollBatcher)
         stream in/out → VisualTracker bookkeeping → added to / removed from batches
         every frame: RollBatcher.Draw (GameRoot.LateUpdate)
         UI: PaletteUI (frame takeover) / BrushPreview (roller head) / MaterialPicker (X = copy)
```

Two statics rule everything: `Mod.Instance` (the ONE mutable static; null = mod inert) and the pure-static utility classes (Materials, TextureCache, Bcn, ImageOps, WriteGuard, Boot). Everything stateful is an instance owned by `Mod`, wired by constructor.

## Boot (Boot.cs, Mod.cs)

Trigger: a prefix on `TextureStreamingProcessor.OnAddedToManager` — self-ordering, immediately before the game's streaming gather (dive 10). Sequence: `EnsureNumericsVectors` (assembly insurance, dive 11) → `AssetManager.initialize` + `GatherDonor` (the bundle's convergence-shader donor; missing donor = loud fail, register nothing) → `WriteGuard.DeclareRoot` × 3 (before anything writes) → `RegisterLibrary` → publish `Mod.Instance` → `MaterialPickerBadge`, `CameraFix`, `FloodFill`, each installed on its own so one failing leaves the rest working. Every Harmony patch is a null-guarded one-line trampoline through `Instance` with try/catch + `LogOnce` — the mod is inert before boot, after a failed boot, and around any thrown exception.

World lifecycle: `GameRoot.Awake` (postfix) and `OnDestroy` (prefix) both call `ResetWorldState` — batches destroyed, tracker cleared, shape map invalidated, palette torn down — so no world-scoped state survives into the next world even across a crashed teardown. Codes/preview/picker are process-lifetime by design.

## The library pipeline (Library.cs → TextureCache.cs → Materials.cs)

**Library.Scan** (pure C# + System.IO, Unity-free, offline-testable; diagnostics collected on the model, not logged in place): walks `Library~/<Category>/`, splits PNGs by dialect (standard families auto-detected by suffix naming — the naming IS the declaration; Minecraft albedos with `_n`/`_s` labpbr sidecars; standard-set preview images recognized and dropped), and resolves the settings **cascade**: root config.ini → category config.ini → `[texture-slug]` section, each layer cloned-then-overridden so parents never mutate. Slug = slugified filename minus order prefix; slugs are the *global identity* (cache filenames, registry keys, favorites) — cross-category collisions are hard errors naming both offenders. `ClampSpanToDensity` caps span at sourceRes/resolution and **warns when it bites** (a silent clamp reads as "config didn't work" — the 97-texture lesson). `sourceStamp` = newest of all source maps and every config in the cascade.

**TextureCache.Process** (per texture, mtime-incremental): bakes `tr_<slug>_{B,N,MG,H,E}.dds` into `cache~` — one dialect-specific path each for Minecraft (packed labpbr channels) and Standard (self-describing maps; AO multiplied into albedo, DX→GL green flip, continuous metalness). `CacheRes` = resolution × max(1, span), ceiling 4096. Staleness: output mtime ≥ sourceStamp, either format. `EnsureFormatVersion` sweeps the cache on layout bumps. MG bakes get RMS-roughness + Toksvig mip treatment via the companion normal. Non-POT or no-BCn-GPU falls back to PNG. (Formats and container: dive 13.)

**Materials.RegisterLibrary**: scan → error gate (errors skip registration entirely; warnings log) → per texture: `Process`, `BuildTextureMaterial` (donor clone + cache-map binding + keywords + `_WorldSpan`/`_MetallicCap`), roll-code assignment (registry lookup or next-free), `codes.Register`. Then the streaming-budget bump (dive 12). Zero native template slots are spent — a texture's entire identity is its registry color, so library size is unbounded by the 512-template ceiling.

## Identity and codes (RollCodes.cs)

The codec is pure band math: 12-bit index ↔ murk-band color (R=40+hi4, G=32+mid4, B=16+lo4 — near-identical dark browns nobody picks by hand). `TryDecode` = band check (`MURK_BAND.Contains`, integer BoundsInt with exclusive max) then registry membership — a hand-picked band color with no entry paints normally. `RollCodeRegistry` persists slug=HEX lines in `Library~/roll-codes.txt`: codes are **assigned** (next free), never derived from names — collisions impossible, renames survive by editing the line. Out-of-band or duplicate hand-edits warn and skip rather than mangle. Entries carry palette metadata (display, category, scan order) and the lazy `MaskedMat` clone (dive 14).

## The roll path (Roller.cs, RollBatcher.cs, GoRoller.cs, VisualTracker.cs, Shapes.cs, Meshes.cs)

`BuildableObjectProxy.setColor` is the one seam every painted color flows through. `OnSetColor`: decode → record color by position key → **identifier gate** (StreamIn-recorded BOT identifiers: known non-decor never rolls; neons swallow texture codes entirely) → **shape gate** (`Shapes.TryGet`: no prepared mesh = normal paint, never geometry lies) → `RollBatcher.Set` at the SMI matrix position, disable the vanilla SMI, return false to swallow the tint. Any non-code color removes the block from its batch and re-enables vanilla. Roll logging is rate-limited (5s windows) against bulk paints.

`VisualTracker` is the join: position quantized to the half-meter lattice (`KeyFor`) is the shared key between setColor's matrix and StreamIn's placement event — float disagreement meets at identical keys. It maps entity→key, key→identifier, key→color (the client has no entity-color getter; the tap sees everything — the picker's data source). StreamOut forgets and destroys (fires on visibility loss AND demolition — no ghost meshes; stream-in recreates from the persisted color).

`RollBatcher` draws them. One batch = shape + texture + 32 m cube, with a material per submesh (plain or masked) and one MPB per composite part (atlas/mask/spec truth) shared by every block in it. A batch that changed recently is drawn with `Graphics.RenderMeshInstanced`; after 1.5 quiet seconds it is merged into one static mesh. Costs and traps are in the header of [RollBatcher.cs](../../src/RollBatcher.cs).

`GoRoller` covers the plaque and nameplate, which have no VisualSM and never reach `setColor`; it patches `ColorManager.updateColor` and hangs a textured child on the game's own object.

`Shapes` maps `visualSM → ShapeInfo` lazily from `_base_decor` templates with a prepared `meshes/<ident>.obj`; meshes parse on first roll (parsing all ~70 up front caused a first-paint hitch). Part tags resolve against the prefab (dive 14); unresolvable = dead shape. `Meshes.LoadObjMesh` builds submeshed Unity meshes, undoing UnityPy export conventions (X negation, winding).

## The UI layer (PaletteUI.cs, Favorites.cs, BrushPreview.cs, MaterialPicker.cs)

**PaletteUI** (the largest file): hooks `ColorToolFrame.showFrame`, replaces the "Preset Colors" header row with a tab bar — tab 0 = untouched vanilla sections, tab 1 = Favorites (starred order), then one tab per category — swapping content inside the vanilla frame so the game's canvas scaling applies. Swatches are cloned stock `ColorToolEntry`s whose ColorEntry carries the registry color: clicking runs the vanilla selection flow, so the equipped roller just works. Thumbnails swap in post-init (init tints murk). Position memory: tab + per-tab scroll (in-memory), overridden when the selected material changed since last open (jump to its tab, scroll into view, highlight border). Every layout number lives in `palette-ui.ini`, mtime-reloaded per frame open — live tuning without relaunch. Fitter-kill sweeps skip fitters inside ScrollRects (they size scroll content — the vanilla-swatch-scroll lesson).

**Favorites**: ordered slug list in `Library~/favorites.txt`, hand-editable, mtime-reloaded; the shipped-pack ballot. **BrushPreview**: composites the texture onto the roller sleeve via the brush's own tint mask; stateless against the first-person renderer's material rebuilds; its composites call `NoteRuntimeTexture`. **MaterialPicker**: X while aiming copies the target's color from the tracker (range: FarPainter's setting when present — reflection probe, cached — else 15m).

## The guard rails (WriteGuard.cs, LogOnce.cs)

WriteGuard is the write firewall: **every** System.IO write in src/ goes through it (greppable invariant); targets are checked against the three boot-declared roots (cache~, Library~, palette ini) and violations warn once per path — log-only, because the game's ErrorReporter arms the "didn't exit cleanly" nag on any logged *error*. Reads are unrestricted on purpose. LogOnce rate-limits per-site patch errors for the same reason.

## Where the seams for packaging are

The dev-only absolute paths (`Materials.LIB_DIR/CACHE_DIR`, `Meshes.MESH_DIR`, `PaletteUI.INI`, `Boot.VECTORS_DLL` — all Wine `Z:\` forms) become runtime-resolved LocalLow paths with a first-run bundle seed at packaging (PLAN.md "BUNDLE PACKAGING"). Everything else — registry, favorites, cache, config cascade — already lives beside the library and moves with it.
