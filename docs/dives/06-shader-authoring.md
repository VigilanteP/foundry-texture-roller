# Dive 6: Shader authoring mechanics — what a .shader file actually is

## The container and the language

Open `TrollerConvergence.shader` and you'll find it's two languages nested. The outer one is **ShaderLab**, Unity's declarative wrapper: a `Properties` block (the material-facing knobs — every `_WorldSpan`, `_BumpScale`, `_MetallicCap` set from C#), then `SubShader`/`Pass` structure, tags, and render state. It's configuration, not computation.

The inner language — inside `CGPROGRAM…ENDCG` — is **HLSL** (Unity's "CG" is historical branding; it's HLSL). Think C with the pointers, allocation, and standard library amputated, and vector math grafted in as native types: `float3` position, `half4` color, `fixed3` where precision is cheap, with **swizzling** (`normalTS.xy`, `worldPos.zyx`) and intrinsics (`dot`, `cross`, `lerp`, `saturate`) as first-class citizens. No heap, no recursion, no I/O — because this code compiles down to GPU instructions that must run identically and independently across thousands of threads, everything is values in, values out. The restrictions aren't a young language's growing pains; they're the contract that makes the massive parallelism legal.

## Two authoring levels, and why we're on the higher one

The raw form is a **vert/frag shader**: you write the vertex program and the fragment program yourself, `#pragma vertex vert` / `#pragma fragment frag`, and you own *everything* — including all lighting, shadow reception, and per-light passes.

A **surface shader** is Unity's code generator sitting on top: you write one function, `surf()`, whose only job is to fill a struct — Albedo, Normal, Smoothness, Specular, Emission — and Unity *generates* the vert/frag shaders around it. Not one pair, several: a ForwardBase pass (main directional light + ambient), ForwardAdd passes (each additional light), a ShadowCaster pass (renders the mesh into shadow maps — a separate render of every object from the light's viewpoint), and a Meta pass for lightmap baking. Each generated pass embeds Unity's Standard lighting code around your struct.

This is the "shared contracts" idea made concrete, and it's why ours is a surface shader: **we wanted to change the material half and inherit the lighting half.** Vanilla FOUNDRY blocks are lit by Unity's StandardSpecular pipeline; by writing `surf()` and declaring the specular lighting model, our rolled surfaces get the *same generated lighting code* — parity by construction rather than by imitation. The price is the abstraction's rigidity — the mesh-tangent-space `o.Normal` toll from dive 5 is the contract's fine print.

## Getting data in: uniforms and samplers

A shader's inputs come in exactly three shapes:

- **Per-vertex attributes**: the baked mesh records (position, normal, UV).
- **Uniforms**: per-draw constants. `float _WorldSpan; half _BumpScale;` in HLSL, mirrored by `Properties` entries, set from C# with `material.SetFloat` — or per-instance via MaterialPropertyBlock without breaking the batch. "Uniform" means what it says: the same value for every vertex and fragment in the draw.
- **Samplers**: `sampler2D _MainTex` — a texture plus its sampling state (the filtering and aniso settings from dive 2). `mat.SetTexture` in `BuildTextureMaterial` binds our baked DDS uploads to these names.

The `Properties` block is the interface declaration — what makes a knob visible to materials, serialization, and MPBs; the matching HLSL uniform is the implementation; the C# is the caller. One interface seen from three sides.

## Keywords: `#if` for a language with no branches to spare

GPUs hate divergent branching, and shader authors hate shipping one bloated program where every feature is a runtime `if`. So the ecosystem settled on preprocessor specialization: wrap features in `#ifdef _NORMALMAP … #endif`, and compile the shader **multiple times** — once per keyword combination. Each compiled specialization is called a **variant**. When a draw call binds a material, Unity looks at which keywords that material has enabled and selects *the matching pre-compiled variant* as the pipeline configuration. `EnableKeyword`/`DisableKeyword` from C# is variant *selection*, not code patching — nothing recompiles at runtime; you're choosing from a menu printed in advance.

This has a combinatorial dark side — every independent keyword doubles the menu ("variant explosion") — and Unity offers two pragmas that manage the cost in opposite ways:

- **`#pragma multi_compile`**: compile and ship *every* combination, unconditionally. Fat bundle, total freedom — any keyword set you enable at runtime exists.
- **`#pragma shader_feature`**: compile only the combinations that some material *in the build* actually uses; strip the rest. Lean bundle — and a trap for anyone doing what we do, because the stripping happens at build time based on materials the build knows about, and **we create our materials at runtime**, which the build could never have known about.

## The trap, sprung and monumentized

Unity's Standard shader uses `shader_feature`. Replay the mod's early history with that fact in hand: clone some material, call `EnableKeyword("_NORMALMAP")`, and… nothing. No error, no warning — **enabling a keyword whose variant was never compiled silently selects nothing better**, and the feature just doesn't render. That was the round-13 lesson, and the 16-donor system was its workaround: since we couldn't compile variants at runtime, we made the *build* compile them for us — sixteen dummy materials in the bundle project, each with a different keyword combination enabled, each forcing Unity to compile and include exactly that Standard variant. The runtime then had to clone the donor whose combo *exactly* matched the texture's needs, because a near-miss clone plus `EnableKeyword` would silently no-op.

When TrollerConvergence shipped, it declared its features `multi_compile`: every combo ships in the bundle, so *one* donor material covers everything and runtime keyword toggles always land on a real variant. The 16-donor apparatus became a fallback for a bundle version that never shipped to anyone, and was removed 2026-08-28.

## Why a "donor bundle" at all

Last piece, and it's the deepest constraint in the whole authoring story: **player builds cannot compile shaders.** The HLSL-to-GPU-code compiler is editor-only machinery; `.shader` source is useless to a running game. A compiled shader can only arrive inside an **AssetBundle**, built by the Unity editor against a compatible engine version. And bundles don't take orders — they contain whatever the *assets in them reference*. You can't put a bare shader in and trust the right variants come along; you put in a **material** using that shader with the right keywords, and the material's needs drag the compiled shader and its variants into the bundle.

That's the donor's whole identity: `troller_donor_conv` is not really a material anyone wanted — it's a *shipping manifest*. Its texture slots hold 4×4 dummy pixels because samplers need *something* bound at build time; its true cargo is the compiled TrollerConvergence variants riding along in its reference graph. At runtime, `GatherDonor` fishes it out of the loaded bundle, Boot fails loudly if it's missing, and every library material is `new Material(donor)` — a clone that inherits the shader and then gets its real textures and uniforms installed. The `fmk-build.sh` pipeline — headless Unity, batch method, staging copy — exists solely to manufacture that one bundle whenever the shader source changes.

## The mental model to keep

1. A `.shader` file is ShaderLab configuration wrapping HLSL computation; ours is a **surface shader**, meaning Unity generates the vert/frag programs and all lighting passes around `surf()` — that codegen is how we inherit vanilla's exact lighting.
2. Data reaches a shader as vertex attributes, uniforms, or samplers — `Properties`/HLSL/C# are the same interface seen from three sides.
3. Features are **variants**: pre-compiled specializations selected by keywords. `EnableKeyword` picks from a menu; `shader_feature` prints only the menu pages the build saw used, `multi_compile` prints them all. Runtime-created materials must live on a `multi_compile` menu or pre-order every page via donor materials — the mod has done both, in that order.
4. Player builds can't compile shaders, bundles carry only what their assets reference — so one dummy-textured material smuggles our compiled shader into the game. The donor is a Trojan horse whose soldiers are variants.
