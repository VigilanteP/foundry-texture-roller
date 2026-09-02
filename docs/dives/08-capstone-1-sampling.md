# Capstone sitting 1: TrollerConvergence.shader — the sampling half (lines 1–311)

The capstone's job is different from the dives — not teaching the ideas but attaching them to line numbers, and covering the connective tissue no dive owned. Sitting 1: from the header through the point where `uv` is final.

## The header contract (1–50)

Lines 2–5 state the shader's founding constraint: it uses **Unity Standard's exact property and keyword names**. That's why C# like `SetTexture("_BumpMap", …)` and `EnableKeyword("_NORMALMAP")` worked unchanged across the donor transition — the shader swap was invisible to `BuildTextureMaterial` by design. Lines 7–12 are the variant lesson from dive 6 in the author's own words.

In `Properties`, note the *defaults*: `"white" {}`, `"bump" {}`, `"black" {}` are Unity's built-in placeholder textures — `"bump"` is the flat-normal lavender from dive 5, so an unbound `_BumpMap` decodes to (0,0,1), a no-op. Each default is chosen as the identity element for its slot: white multiplies to nothing for the mask, black adds nothing for emission and height. A freshly cloned material is a working material before a single texture lands. The rest of the block is a census of the whole project: cache maps (`_MainTex`…`_EmissionMap`), the metallic-cap ruling (28–31), and the tint-mask/vanilla-spec cluster (42–49) whose values Shapes.cs resolves per part — sitting 3's cast list.

## Nine lines of configuration that define everything (57–66)

Line 58 is the densest line in the file:

```
#pragma surface surf StandardSpecular fullforwardshadows addshadow
```

Four declarations: this is a *surface shader* whose function is `surf`; light it with the **StandardSpecular** model (this one word is the workflow war's treaty — it's why `o.Specular` exists and why final marshaling can be exact); `fullforwardshadows` = receive shadows from all light types in forward rendering, not just the main directional; `addshadow` = generate the ShadowCaster pass from *this* shader — which matters because POM-displaced surfaces still cast their flat-plane shadow, and the flag at least guarantees the caster matches our geometry rather than some inherited one.

`#pragma target 3.5` sets the minimum GPU feature level — needed for the dynamic `[loop]` in POM and instancing. Then the keyword menu: six `multi_compile_local` lines, each `__ _X` pair meaning "compile with and without." The `_local` suffix is a practical detail dive 6 skipped: Unity has a *global* keyword budget (256, shared across every shader in the game — including FOUNDRY's own); `_local` keywords live in a per-shader namespace instead, so our six don't spend the game's budget. Six binary switches = 64 keyword combos, times pass types — that's the "every combo ships" promise, priced. One donor, no stripping, `EnableKeyword` always lands.

## Declarations and the Input struct (68–97)

The uniform block is dive 6's three-layer interface, implementation side. Two conventions worth pinning: the **precision tiers** (`float` where range matters — world positions, spans; `half` for material scalars; `fixed4` for colors — a size-speed dial declared honestly even where desktop hardware flattens it), and **`_TexelSize`**: declare `float4 X_TexelSize` and Unity auto-fills `(1/w, 1/h, w, h)` for texture X — that's where the POM texel counting and the mask erosion get their dimensions without C# passing them.

The `Input` struct is our *order form* to Unity's generated vertex shader: whatever fields you name — with magic naming like `uv_MainTex` meaning "the mesh UV, transformed by `_MainTex`'s tiling settings" — Unity computes per vertex and interpolates to fragments. `INTERNAL_DATA` is the codegen keyword that smuggles in the tangent-to-world matrix behind `WorldNormalVector` — the rows extracted in the normal block. And line 93's comment records a genuine trap: `viewDir` arrives in *tangent* space **only if the shader writes `o.Normal`** — Unity inspects your code and changes the meaning of your inputs accordingly. That's why line 366 writes a flat normal even when there's no normal map: not for lighting, but to hold `viewDir`'s coordinate system steady for the parallax path. Codegen abstractions are leaky in exactly this way; the comment is a fence around the leak.

## WorldBoxUV (99–173) — one detail beyond dives 5 and 7

Dives 5 and 7 covered the frames, the handedness, and the audited bias (124–137 is the 45°-saga plaque; note it ends with the operational rule — rerun the audit after game updates). The one uncovered piece is 165–172: **`_WorldSpan` is only the horizontal size**. The vertical span derives from the texture's own pixel aspect ratio via `_TexelSize` — resting on the empirical fact that ambientCG's pixel aspect mirrors physical aspect — so a 2m×1m brick scan needs one config number, not two, and can't be accidentally stretched. Every span tuned in config.ini flows through line 172.

## surf's opening moves (175–226)

Line 185 reads the smooth normal via `WorldNormalVector(IN, float3(0,0,1))` — the tangent-space "straight out" vector pushed to world space — and the comment says *before o.Normal is written*, because (per the leaky contract above) writing `o.Normal` changes what that function computes. Order dependence, documented at the point of danger.

Lines 186–198 are the full 45°-hunt verdict in permanent form: float32 ULP at world magnitude vs millimeter pixel spacing, derivative noise vs tie margin, why camera-relative subtraction can't retroactively help (the rounding already happened during interpolation), and the measured mesh wander the bias swamps.

Lines 212–221 are the *second limb* of the precision disease, owned by no dive: the mip selector needs UV derivatives, but the real `uv` has magnitude in the hundreds (world coordinates over span), and ddx of "300.0001 minus 300.0000" is cancellation soup — the mip selector then rolls dice per quad. `uvGradRef` is a **mathematical twin computed at meter scale**: camera-relative position dotted into the same frame, divided by the same spans. Same derivatives *exactly* (the camera is constant within a quad, so subtracting it changes nothing about ddx), but computed where float32 has digits to spare. One quantity, two representations, chosen per consumer — the sampling uses `uv` (absolute phase matters), the derivatives use `uvGradRef` (only differences matter). That pattern — *move the origin close before differentiating* — is the entire cure for world-scale float disease.

The `#else` branch (222–226) is the whole mesh-UV mode: three assignments. World mode subsumed it; it survives as the parity fallback.

## The POM block (228–311) — dive 7's terrain, three residues

Details the dive skipped: `reliefDepth = _Parallax * pomFade` (269) means the fade shrinks the *depth* while line 286 also shrinks the *layer count* — the effect melts into the surface and cheapens simultaneously, so there's no pop at 24 m, just a smooth arrival at zero. The `[loop]` attribute (292) forbids the compiler from unrolling — with a data-dependent exit and a 48 cap, unrolling would inline 48 copies of the body. The `1e-6` on line 305 guards against dividing by zero when the straddling depths tie. Line 308 then locks in the macro: from here down, *every* material sample goes through `TROLLER_SAMPLE`, meaning displaced UV + honest pre-march gradients.

The macro is the sampling half's export: one `float2 uv`, correctly displaced, correctly filtered. Everything above line 311 exists to produce a trustworthy `uv`.
