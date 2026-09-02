# Dive 13 (tier 2): BCn compression and the DDS container

Consolidates the earlier walkthrough plus the library integration and DX10 header. Companion to dive 3's addendum (color-space side) and dive 2 (why mips are baked at all).

## Division of labor

`Bcn.cs` owns everything *around* the block math — the format menu, the DDS container, the CPU-side mip chain, and the swizzles mapping our map kinds onto encoder inputs. **BCnEncoder.NET** (vendored — dive 11) does the block encoding itself. `TextureCache` owns paths/staleness/file IO; `Materials` uploads the result; `ImageOps` owns pixel transformations. The litmus test: Bcn never touches the filesystem, TextureCache never loops over pixels.

## The format menu and its reasoning

| Map | Format | Why |
|---|---|---|
| albedo, emission | BC1 (DXT1) | opaque RGB at 8:1, sRGB; the VRAM floor for desktop color |
| normal | BC3 as DXT5nm | X→alpha (BC3's best channel: 8 interpolants), Y→green (the 6-bit middle of the color endpoints), Z reconstructed in-shader; desktop `UnpackNormal` already reads A/G — no shader change |
| metal-gloss | BC3 (DXT5) | metallic RGB + smoothness in alpha |
| height | BC4 (ATI1) | single channel with 8 interpolants per block — DXT1-gray would band under POM |

BC1's quality history matters: the old hand-rolled encoder measured 11.5/255 mean error on busy albedo — **the encoder's fault, not BC1's**. Library BC1 measures 37.5dB on the worst texture; BC7's +5.5dB was indistinguishable in the A/B at 2× the bytes and ~9× the encode time, so BC7 is retained as machinery (`Format.Bc7`) for the packaging-prebake option only, not the default. FORMAT_VERSION 5 records this verdict.

## Mip chains: CPU-side, on purpose

Compressed textures cannot grow mips at load — chains are baked into the file. `BuildMipChain` halves each level with a 2×2 box average, with the `srgbColor` flag choosing the domain (linear-light averaging via ImageOps LUTs for albedo/emission; raw byte averaging for data maps — dive 3). The chain is built on the CPU *before* encoding specifically so `TextureCache.WriteMap` can rewrite MG levels between build and encode: RMS-roughness downsampling of the alpha channel plus Toksvig widening from the companion normal's per-level variance (dive 2's mini-dive). `EncodeDdsFromMips` accepts the adjusted chain; the plain `EncodeDds` wraps it for the simple maps.

Per-level encoding calls `encoder.EncodeToRawBytes(rgba, w, h, PixelFormat.Rgba32)` with `IsParallel` (all cores), `GenerateMipMaps = false` (ours are authoritative), quality `Balanced` (~2s/texture; a full library bake ≈ 6min, subscriber-scale adds ≈ 2s/texture). The DXT5nm and BC4 swizzles happen in `EncodeMipLevel` before the encoder sees the pixels.

## The DDS container

- **Classic header, 128 bytes**: `"DDS "` magic (0x20534444 at offset 0), height at 12, width at 16, mip count at 28, FourCC at 84 (`DXT1`/`DXT5`/`ATI1`). These pre-sRGB-era headers carry **no color-space tag** — sRGB-ness is declared at `Texture2D` construction from `LoadMapFile`'s `linear` flag (the classifier at the load end).
- **DX10 extension, +20 bytes (total 148)**: FourCC `DX10`, then a DXGI format dword at offset 128 — `98` = `DXGI_FORMAT_BC7_UNORM`. Payload starts at `dataOffset` 148 instead of 128.
- `ParseDds` is deliberately a *minimal reader for our own files*: dimensions, mip count, Unity `TextureFormat`, and `dataOffset` — enough for `Materials` to construct the Texture2D and `LoadRawTextureData` the payload verbatim. It is not a general DDS loader and validates only what it consumes.

## Fallbacks and invariants

- **PNG fallback** (`TextureCache.WriteMap`): BCn requires power-of-two dimensions — a non-POT mip chain hits levels that aren't multiples of 4, which `LoadRawTextureData` rejects. Non-POT user content bakes to `.png` instead (engine-generated mips, no Toksvig) rather than failing. `FindMap` accepts either extension; which format a map bakes to is a property of its dimensions, never re-litigated.
- **GPU support gate**: `BcnSupported` checks DXT1/DXT5/BC4 support once; unsupported GPUs ride the PNG path wholesale.
- **Format sweeps**: `EnsureFormatVersion` compares `cache~/format.txt` against `FORMAT_VERSION` and retires every `tr_*` file on mismatch — stale-format files are valid-looking with fresh mtimes, so staleness alone would keep them forever.
- **Performance invariant** (shared with TextureCache): bulk `GetPixels32`/`SetPixels32` only; the per-pixel API crosses the interop boundary per call.
