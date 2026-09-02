# The dive documents

Texture Roller ended up touching most of the real-time rendering stack —
GPU pipeline, texture sampling, color management, PBR theory, tangent
spaces, shader authoring, parallax occlusion mapping — plus a tour of
Unity internals (asset bundles, shader variants, mip streaming, assembly
loading in Mono) that any Unity modder will eventually meet in a dark
alley. These documents were written during development to build that
knowledge from the ground up, using this mod's actual code as the worked
example throughout.

They're published here because the material generalizes: if you want to
understand how a pixel gets its color, why mipmaps exist, what a tangent
frame is, or why `EnableKeyword` silently does nothing in a built game,
the answers are the same in any project — this one just provides the
receipts.

## Tier 1 — ground-up graphics (each builds on the previous)

| # | Doc | Subject |
|---|---|---|
| 1 | [01-gpu-pipeline](01-gpu-pipeline.md) | How a pixel gets its color: vertices, rasterization, fragments, depth |
| 2 | [02-texture-sampling](02-texture-sampling.md) | Mipmaps, filtering, screen-space derivatives (+ Toksvig) |
| 3 | [03-color-management](03-color-management.md) | sRGB vs linear light; color maps vs data maps (+ BCn addendum) |
| 4 | [04-pbr-lighting](04-pbr-lighting.md) | Diffuse/specular, F0 and Fresnel, metals, the two PBR workflows |
| 5 | [05-tangent-spaces](05-tangent-spaces.md) | Normal mapping, TBN frames, GL/DX conventions, handedness |
| 6 | [06-shader-authoring](06-shader-authoring.md) | ShaderLab/HLSL, surface shaders, keywords and variants |
| 7 | [07-parallax-occlusion](07-parallax-occlusion.md) | POM: height-field ray marching, secant refinement, failure modes |
| 8-10 | [08](08-capstone-1-sampling.md) / [09](09-capstone-2-shading.md) / [10](10-capstone-3-compositing.md) | Capstone: the mod's shader line by line, in three sittings |

## Tier 2 — the systems around the shader

| # | Doc | Subject |
|---|---|---|
| 11 | [11-unity-object-model](11-unity-object-model.md) | GameObjects, materials, MPBs, Texture2D lifecycle |
| 12 | [12-harmony-modloading](12-harmony-modloading.md) | Harmony patching and the game's mod loader |
| 13 | [13-assembly-loading](13-assembly-loading.md) | .NET assembly loading in Mono/Unity; vendoring a NuGet dependency |
| 14 | [14-streaming-vram](14-streaming-vram.md) | Unity mip streaming and VRAM budgeting |
| 15 | [15-bcn-dds](15-bcn-dds.md) | BCn block compression and the DDS container |
| 16 | [16-vanilla-parity](16-vanilla-parity.md) | Matching the game's own rendering where the texture isn't |
| 17 | [17-architecture](17-architecture.md) | The mod end to end |

## Tier 3 — reference guides

| # | Doc | Subject |
|---|---|---|
| 18 | [18-csharp-usage](18-csharp-usage.md) | C# feature inventory |
| 19 | [19-python-tooling](19-python-tooling.md) | The offline tool census |
| 20 | [20-config-formats](20-config-formats.md) | Every config file's semantics |
| 21 | [21-build-deploy](21-build-deploy.md) | Build scripts and deployment |
| 22 | [22-roll-codes](22-roll-codes.md) | The roll-code registry and color encoding |
