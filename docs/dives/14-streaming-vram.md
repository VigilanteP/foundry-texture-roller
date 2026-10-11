# Dive 12 (tier 2): Texture streaming and VRAM budgeting

## Unity's mip streaming in one paragraph

Textures marked streamable upload only the mip levels their on-screen size justifies (dive 2's pyramid, managed dynamically): distant objects hold only deep mips, and levels stream in as you approach. The system works against a **memory budget** (`QualitySettings.streamingMipmapsMemoryBudget`); when demand exceeds it, the streamer sheds high-resolution mips — visible as textures that stay blurry no matter how close you stand.

The trap that bit us: **the budget counts ALL texture memory, non-streaming included.** Our library textures aren't streamed (full mip chains, resident), but their bytes still debit the game's allowance — so a big enough library starves *vanilla* textures down to their streamed-out mips. Symptom: random world blur with no proximity response (bisected 2026-08-21).

## The mod's three-part answer

**1. Shrink the debt: cache compression.** The structural fix. Uncompressed RGBA library textures were 6–8× the VRAM of their BC-compressed forms; FORMAT_VERSION 5's BC1/BC3/BC4 cache (dive 13) cut the library to ~625MB resident. Compression happens at *cache* time with our own encoder — Unity's runtime `Texture2D.Compress` is the fast/low-quality path (pixelated specular, chunky normals) and is not used.

**2. Grow the allowance: the boot bump.** `Materials.RegisterLibrary` tallies every uploaded byte (`loadedTextureBytes`, mips included) and grows the budget by our actual footprint plus headroom:

```
wanted = oldBudget + ourMB * 1.2
budget = max(oldBudget, min(wanted, graphicsMemorySize * 0.5))
```

The VRAM/2 cap keeps small GPUs from being promised memory that would thrash. The log line records old → new plus the library's MB and total VRAM.

**3. Keep the ledger live: NoteRuntimeTexture.** Textures created *after* boot (brush-preview composites) still debit the budget sized at boot — the second vanilla-blur incident. `Materials.NoteRuntimeTexture` grows the budget on each such creation, same headroom factor and cap, using `Profiler.GetRuntimeMemorySizeLong` for the true cost. Anything that creates persistent textures at runtime must call it.

## The game's side of the contract

FOUNDRY's `TextureStreamingProcessor` implements a per-template distance policy over its own assets — the reason `Boot` hooks its `OnAddedToManager` is registration ordering (dive 10), but it's also the machinery our budget bump is protecting: vanilla templates stream their mips by camera distance, and they're the first casualties of an exhausted budget.

## Diagnostics

- `globalTextureMipmapLimit` (logged at registration): a nonzero value means *something* has raised Unity's global mipmap limit, which drops the top mip of every runtime texture — worth checking when textures look blurrier than their pixels. Note it is NOT how the game's own texture-resolution setting scales vanilla textures: that setting leaves this at 0 (measured Half and Full both read 0), so it drives some other path that the mod does not observe. Logged alongside `anisotropicFiltering`.
- `PaletteUI.LogStreamingMipLevels`: dumps live streaming state per texture plus the current budget — the instrument that closed the blur trilogy.
- The blur trilogy's three distinct causes, for pattern-matching future reports: budget starvation (fixed by compression), uncounted runtime composites (fixed by NoteRuntimeTexture), and vanilla's own native density (237 px/m measured vs the library's 512 — not a bug; the mod out-dressing the game).

## Density economics (the VRAM side of span)

`TextureCache.CacheRes` scales the bake cap with span (`resolution × max(1, span)`, ceiling 4096): a span-4 texture covers 16× the area, so constant *density* means 16× the pixels — span textures are the VRAM budget's biggest line items. The pre-shrink shipping plan (sources pre-scaled to cache caps) keeps disk in the same economy: ~700MB shipped vs 2.8GB raw sources.
