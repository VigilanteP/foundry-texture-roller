// Troller/Convergence — the mod's own surface shader, v0: Standard-shader
// parity. Uses the SAME property and keyword names as Unity Standard
// (_MainTex/_BumpMap/_MetallicGlossMap/_ParallaxMap/_EmissionMap,
// _NORMALMAP/_METALLICGLOSSMAP/_PARALLAXMAP/_EMISSION) so the runtime's
// material construction works unchanged against either shader.
//
// The load-bearing difference from Standard: features are
// multi_compile_local, not shader_feature — EVERY keyword combination is
// compiled into the bundle unconditionally, so one donor material serves
// all combos and runtime EnableKeyword always finds its variant. (The
// 16-donor Standard set existed only because shader_feature strips
// variants no build-time material used.)
//
// Convergence features landed: world-anchored box-projected sampling
// (_WORLDUV/_WorldSpan) and parallax occlusion mapping (_PARALLAXMAP).
// Remaining roadmap slots: per-pixel tint-mask compositing, instancing
// support.
Shader "Troller/Convergence"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1.0
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _Metallic ("Metallic", Range(0,1)) = 0.0
        // artistic ceiling on metalness (config: metallic_cap). The game
        // gives player structures no local reflection probes, so a fully
        // metallic surface takes its whole color from the skybox cubemap
        // — the sky/ground mush. min() preserves subtle metals verbatim
        // and only pulls down the "more metal than not" zone that breaks.
        _MetallicCap ("Metallic Cap", Range(0,1)) = 1.0
        _Glossiness ("Smoothness", Range(0,1)) = 0.2
        _ParallaxMap ("Height Map", 2D) = "black" {}
        _Parallax ("Relief Depth (meters)", Range(0.005, 0.08)) = 0.02
        _EmissionMap ("Emission Map", 2D) = "black" {}
        _EmissionColor ("Emission Color", Color) = (0,0,0,1)
        _WorldSpan ("World UV Span (meters per repeat)", Float) = 1.0
        // per-pixel tint-mask compositing (set per submesh via
        // MaterialPropertyBlock): vanilla atlas albedo where the mask is
        // black, our texture where white
        _AtlasTex ("Vanilla Atlas Albedo", 2D) = "black" {}
        _TintMask ("Tint Mask", 2D) = "white" {}
        // vanilla specular truth for un-painted zones (bound per part
        // from the source material's USE_SPECULAR_MAP branch)
        _AtlasSpec ("Vanilla Spec Map", 2D) = "white" {}
        _AtlasSpecColor ("Vanilla Spec Color", Color) = (0.22, 0.22, 0.22, 1)
        _AtlasSpecOn ("Vanilla Spec Map Bound", Float) = 0
        _AtlasSpecParams ("Vanilla Spec Params", Vector) = (0.5, 0.5, 0.5, 0.5)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf StandardSpecular fullforwardshadows addshadow
        #pragma target 3.5
        #pragma multi_compile_instancing
        #pragma multi_compile_local __ _NORMALMAP
        #pragma multi_compile_local __ _METALLICGLOSSMAP
        #pragma multi_compile_local __ _PARALLAXMAP
        #pragma multi_compile_local __ _EMISSION
        #pragma multi_compile_local __ _WORLDUV
        #pragma multi_compile_local __ _TINTMASK

        sampler2D _AtlasTex;
        sampler2D _TintMask;
        sampler2D _AtlasSpec;
        fixed4 _AtlasSpecColor;
        float _AtlasSpecOn;
        float4 _AtlasSpecParams;   // specularFactor, smoothnessFactor,
                                   // targetSaturation, spread
        float4 _TintMask_TexelSize;   // (1/w, 1/h, w, h)
        sampler2D _MainTex;
        sampler2D _BumpMap;
        sampler2D _MetallicGlossMap;
        sampler2D _ParallaxMap;
        sampler2D _EmissionMap;
        half _BumpScale;
        half _Metallic;
        half _MetallicCap;
        half _Glossiness;
        half _Parallax; float _TrollerPomFadeStart, _TrollerPomFadeEnd;   // globals: Mod.ApplyParallaxSetting
        fixed4 _EmissionColor;
        float _WorldSpan;
        float4 _MainTex_TexelSize;   // (1/w, 1/h, w, h)

        struct Input
        {
            float2 uv_MainTex;
            float3 viewDir;      // tangent space (o.Normal is always written)
            float3 worldPos;
            float3 worldNormal;
            INTERNAL_DATA
        };

        // WORLD-ANCHORED box projection: UVs from world position on the
        // dominant world-normal axis, so the pattern runs CONTINUOUSLY
        // across adjacent blocks instead of restarting per block — kills
        // per-block wallpaper repetition on multi-meter photoscans.
        // _WorldSpan = meters per texture repeat. At span 1 on grid-aligned
        // geometry this is phase-identical to the mesh's per-block UVs, so
        // world mode subsumes the parity behavior. Hard axis select (no
        // triplanar blending): crisp 90-degree edges matching the mesh
        // pipeline's style, and a single well-defined projection frame per
        // fragment (which POM will need). Axis orientations mirror
        // box_project.py so both UV modes read the same way.
        //
        // frameT/frameB/frameN: the projection plane's world-space tangent
        // frame, needed to (a) re-express the sampled normal map in world
        // space and (b) build a projection-space view dir for parallax.
        // frameN is always the OUTWARD face axis. The Y faces keep
        // box_project.py's uv orientation, which makes their frames
        // LEFT-handed (cross(T,B) = -N) — handedness = -1 there, and the
        // caller flips the sampled normal's green to compensate. Without
        // the flip, top/bottom lighting reads inverted ("normals don't
        // line up").
        void WorldBoxUV(float3 worldPos, float3 axisNormal,
                        out float2 uv, out float3 frameT, out float3 frameB,
                        out float3 frameN, out float handedness)
        {
            // deterministic tie-break: exact-45 faces put two components
            // PRECISELY equal, and the winner then falls to the smoothed
            // vertex normal's mesh wander (+-2.7 degrees around the true
            // face normal on this game's meshes) — bands of flipped
            // projection wherever the wander crosses a decision boundary.
            // This bias is AUDITED, not estimated: tools/audit_axis_pick.py
            // checks every flat triangle of every extracted mesh for
            // corner normals that disagree on the pick (interpolation
            // can't leave the corner hull, so zero disagreement = zero
            // mid-face banding). (1.28, 1.08) puts the boundaries at
            // 49.8/47.2/52.0 degrees — the exact-45 family clears by ~5
            // degrees and every oblique decor face (41.2, 46.6, 47.9,
            // 50.2...) lands strictly on one side. Keep bias and audit
            // script in sync; rerun the audit after game updates.
            float3 a = abs(axisNormal) * float3(1.28, 1.08, 1.0);
            handedness = 1;
            if (a.x >= a.y && a.x >= a.z)
            {
                float s = axisNormal.x >= 0 ? 1 : -1;
                uv = float2(-s * worldPos.z, worldPos.y);
                frameT = float3(0, 0, -s);
                frameB = float3(0, 1, 0);
                frameN = float3(s, 0, 0);
            }
            else if (a.y >= a.z)
            {
                float s = axisNormal.y >= 0 ? 1 : -1;
                uv = float2(worldPos.x, s * worldPos.z);
                frameT = float3(1, 0, 0);
                frameB = float3(0, 0, s);
                frameN = float3(0, s, 0);
                handedness = -1;
            }
            else
            {
                float s = axisNormal.z >= 0 ? 1 : -1;
                uv = float2(s * worldPos.x, worldPos.y);
                frameT = float3(s, 0, 0);
                frameB = float3(0, 1, 0);
                frameN = float3(0, 0, s);
            }
            // _WorldSpan is the HORIZONTAL (u) real-world size; the
            // vertical span derives from the texture's own aspect ratio
            // (ambientCG pixel aspect mirrors physical aspect), so one
            // knob stays correct for non-square scans (2m x 1m brick
            // walls) instead of stretching them
            float spanU = max(_WorldSpan, 0.01);
            float spanV = spanU * (_MainTex_TexelSize.w / _MainTex_TexelSize.z);
            uv /= float2(spanU, spanV);
        }

        void surf(Input IN, inout SurfaceOutputStandardSpecular o)
        {
            float2 uv;
            float3 viewDirP;     // view dir in the sampling space (for parallax)
            float3 frameT = 0, frameB = 0, frameN = 0;
            float handedness = 1;

            #ifdef _WORLDUV
            // smooth surface normal: WorldNormalVector with the tangent-
            // space up vector, read BEFORE o.Normal is written
            float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
            // AXIS PICK from the SMOOTH vertex normal. A derivative-based
            // geometric normal is NOT usable here: worldPos interpolates
            // in float32 at world magnitude (~0.03mm ULP a few hundred
            // meters out, ~0.1mm after interpolation slop), while up-close
            // 4K pixels sit 1-2mm apart on the face — so ddx/ddy carry a
            // few PERCENT of noise, the same size as any affordable tie
            // margin, and at the exact-45 tie the pick flipped per-quad:
            // the 45-degree sparkle. Subtracting the camera first recovers
            // nothing (the rounding already happened during
            // interpolation). The smooth normal has zero derivative noise;
            // its only defect is bounded mesh wander (measured p90 = 5.3
            // degrees TOTAL spread on flat faces), which the tie bias in
            // WorldBoxUV is sized to swamp with room to spare.
            float3 relPos = IN.worldPos - _WorldSpaceCameraPos;
            WorldBoxUV(IN.worldPos, wn, uv, frameT, frameB, frameN, handedness);
            // POM marches in the PROJECTION frame, not the surface frame:
            // the world-anchored uv mapping is only isotropic in the
            // projection plane (a meter along a 45-degree slope advances v
            // by 0.707 under the Y projection), so a surface-frame march
            // desyncs step size from texels — diagonal layer-stepping
            // hatch on tilted faces. Projection-frame relief carves along
            // the box axis, which is also metrically consistent with how
            // the uv grid lies on the surface. The surface-anchored frame
            // exists too — but only for LIGHTING (see the normal block).
            float3 worldView = normalize(_WorldSpaceCameraPos - IN.worldPos);
            viewDirP = float3(dot(worldView, frameT), dot(worldView, frameB), dot(worldView, frameN));
            // cancellation-safe uv twin for DERIVATIVES: ddx/ddy of the
            // real uv (magnitude ~hundreds at base coordinates) loses the
            // sub-texel gradients to float cancellation up close, and the
            // mip selector then rolls dice per quad — the second limb of
            // the world-scale precision disease (the axis pick was the
            // first). Same gradients mathematically (camera constant per
            // quad), computed at meter scale.
            float sU = max(_WorldSpan, 0.01);
            float sV = sU * (_MainTex_TexelSize.w / _MainTex_TexelSize.z);
            float2 uvGradRef = float2(dot(relPos, frameT) / sU, dot(relPos, frameB) / sV);
            #else
            uv = IN.uv_MainTex;
            viewDirP = IN.viewDir;
            float2 uvGradRef = uv;
            #endif

            // PARALLAX OCCLUSION MAPPING: ray-march the height field to the
            // visible surface point. Replaces the single-tap offset, whose
            // per-pixel UV shear smears detail into blur. _Parallax is
            // METERS of relief depth (mesh UVs are 1 repeat/meter, so the
            // legacy value reads identically; world mode converts via span).
            // tex2Dgrad with pre-march gradients keeps mip filtering honest
            // inside the dynamic loop. Layer count adapts to view angle —
            // grazing rays need the extra samples, head-on ones don't.
            // Height reads .r: the cache bakes height as single-channel
            // BC4 (only R survives); grayscale PNG fallbacks have r=g=b,
            // so .r is the channel both paths agree on.
            #ifdef _PARALLAXMAP
            // pre-march UV footprint, reused for EVERY sample below:
            // marched UVs jump discontinuously between neighboring pixels,
            // and hardware derivatives of the displaced uv thrash the mip
            // selector into sparkle. tex2Dgrad with these keeps the
            // undisplaced footprint everywhere.
            float2 gradX = ddx(uvGradRef);
            float2 gradY = ddy(uvGradRef);
            // distance fade: full relief inside FadeStart, gone by FadeEnd
            // (12/24m at Full, 6/12 at Near — globals set by the settings
            // apply). Beyond the fade the effect is subpixel anyway; the
            // POM cost lives at distance, the POM look lives up close.
            float pomDist = distance(_WorldSpaceCameraPos, IN.worldPos);
            float pomFade = saturate((_TrollerPomFadeEnd - pomDist) / max(_TrollerPomFadeEnd - _TrollerPomFadeStart, 0.01));
            if (pomFade > 0.001)
            {
                // WORLD-RAY MARCH: the projection mapping only matches the
                // surface when the face lies in the projection plane — a
                // 45-degree face is tilted 45 degrees out of it, and a
                // projection-plane march sees the surface's own reference
                // depth slide underneath the ray (bimodal exits: pattern
                // ghosted at zero AND full displacement). So march the
                // actual world ray: the box mapping is LINEAR
                // (uv = dot(p, frameT|B) / span), so uv-per-meter along
                // the ray is exact, and ray depth is measured against the
                // real surface normal. Axis-aligned faces reduce to the
                // classic march; tilted and curved faces are handled
                // exactly. t is METERS along the ray.
                float rayZ;
                float2 duvdt;
                float reliefDepth = _Parallax * pomFade;
                #ifdef _WORLDUV
                float3 rayDir = -worldView;
                rayZ = max(dot(worldView, normalize(wn)), 0.1);
                duvdt = float2(dot(rayDir, frameT) / sU, dot(rayDir, frameB) / sV);
                #else
                float3 vP = normalize(viewDirP);
                rayZ = max(vP.z, 0.1);
                duvdt = -vP.xy;   // mesh UVs: 1 repeat per meter
                #endif
                float tMax = reliefDepth / rayZ;
                // layer count tracks TEXELS CROSSED: an oblique ray over a
                // span texture crosses dozens of height-field texels, and
                // undersampling makes neighboring pixels exit on different
                // groove texels (salt-and-pepper in the seams). One step
                // per texel, floor 12, cap 48.
                float travelTexels = length(duvdt) * tMax * _MainTex_TexelSize.z;
                float layers = max(1.0, clamp(travelTexels, 12.0, 48.0) * pomFade);
                float dt = tMax / layers;
                float t = 0.0;
                float2 marchUV = uv;
                float rayDepth = 0.0;
                float surfDepth = (1.0 - tex2Dgrad(_ParallaxMap, marchUV, gradX, gradY).r) * reliefDepth;
                [loop]
                for (int i = 0; i < 48 && rayDepth < surfDepth; i++)
                {
                    t += dt;
                    marchUV = uv + duvdt * t;
                    rayDepth = t * rayZ;
                    surfDepth = (1.0 - tex2Dgrad(_ParallaxMap, marchUV, gradX, gradY).r) * reliefDepth;
                }
                // secant refinement between the straddling steps
                float2 prevUV = uv + duvdt * (t - dt);
                float depthAfter = surfDepth - rayDepth;
                float depthBefore = (1.0 - tex2Dgrad(_ParallaxMap, prevUV, gradX, gradY).r) * reliefDepth
                                    - (rayDepth - dt * rayZ);
                float blend = depthAfter / (depthAfter - depthBefore - 1e-6);
                uv = lerp(marchUV, prevUV, saturate(blend));
            }
                #define TROLLER_SAMPLE(tex) tex2Dgrad(tex, uv, gradX, gradY)
            #else
                #define TROLLER_SAMPLE(tex) tex2D(tex, uv)
            #endif

            fixed4 albedo = TROLLER_SAMPLE(_MainTex);
            o.Albedo = albedo.rgb;
            o.Alpha = 1.0;

            // cache MG packing: metallic in R, smoothness in A. Metallic
            // is a LOCAL here — this shader lights via the SPECULAR
            // workflow (like the game's own shader) and converts at the
            // end of surf; see FINAL MARSHALING.
            half metallic;
            #ifdef _METALLICGLOSSMAP
            fixed4 mg = TROLLER_SAMPLE(_MetallicGlossMap);
            metallic = min(mg.r, _MetallicCap);
            o.Smoothness = mg.a;
            #else
            metallic = min(_Metallic, _MetallicCap);
            o.Smoothness = _Glossiness;
            #endif

            // o.Normal is written on BOTH paths: a written Normal is what
            // makes Input.viewDir tangent-space, which the parallax above
            // requires even for textures that ship height without a normal
            #ifdef _NORMALMAP
            fixed3 normalTS = UnpackNormal(TROLLER_SAMPLE(_BumpMap));
            normalTS.xy *= _BumpScale;
            normalTS = normalize(normalTS);
                #ifdef _WORLDUV
                // the sampled normal lives in the projection-plane frame;
                // express it in world space via the SHADING frame: the
                // projection tangents Gram-Schmidt re-anchored on the
                // smooth surface normal. Using the raw box frame here
                // flattens curved surfaces into per-axis lighting facets
                // with hard 45-degree seams (faceted round-corner dome,
                // round-edge shiny cutoff); the re-anchored frame keeps
                // the curvature. Flat axis-aligned faces are unchanged
                // (wn == frameN). frameT can't degenerate: it is
                // perpendicular to the axis and wn is within 45 degrees
                // of the axis, so the projection residual is >= 0.7.
                // Green flip on left-handed Y faces as always.
                float3 shadeN = normalize(wn);
                float3 shadeT = normalize(frameT - shadeN * dot(frameT, shadeN));
                float3 shadeB = frameB - shadeN * dot(frameB, shadeN);
                shadeB = normalize(shadeB - shadeT * dot(shadeB, shadeT));
                normalTS.y *= handedness;
                float3 normalWS = normalTS.x * shadeT + normalTS.y * shadeB + normalTS.z * shadeN;
                float3 row0 = WorldNormalVector(IN, float3(1, 0, 0));
                float3 row1 = WorldNormalVector(IN, float3(0, 1, 0));
                float3 row2 = WorldNormalVector(IN, float3(0, 0, 1));
                o.Normal = normalize(float3(
                    dot(normalWS, row0), dot(normalWS, row1), dot(normalWS, row2)));
                #else
                o.Normal = normalTS;
                #endif
            #else
            o.Normal = fixed3(0, 0, 1);
            #endif

            #ifdef _EMISSION
            o.Emission = TROLLER_SAMPLE(_EmissionMap).rgb * _EmissionColor.rgb;
            #endif

            // PER-PIXEL TINT MASK: composite against the vanilla atlas at
            // the mesh's ORIGINAL atlas UVs (undisplaced — mask boundaries
            // are geometric features, POM must not swim them). Where the
            // mask is black the pixel is pure vanilla: atlas albedo, flat
            // normal, vanilla-ish sheen. This replaces the offline
            // triangle-classification/subdivision pipeline entirely.
            #ifdef _TINTMASK
            // Mask at MIP 0 (the mip chain averages paintable-white into
            // trim-edge texels — unrecoverable downstream), ERODED one
            // texel by a 5-tap min: the vanilla masks genuinely lap white
            // onto trim chamfers (vanilla tints those bevels too — it's
            // just invisible as tint-on-dark, and glaring as texture-on-
            // trim). Same bias the offline pipeline used: vanilla showing
            // at a texture edge beats texture spilling onto vanilla.
            float2 maskUV = IN.uv_MainTex;
            float2 texel = _TintMask_TexelSize.xy;
            half rawMask = tex2Dlod(_TintMask, float4(maskUV, 0, 0)).r;
            rawMask = min(rawMask, tex2Dlod(_TintMask, float4(maskUV + float2(texel.x, 0), 0, 0)).r);
            rawMask = min(rawMask, tex2Dlod(_TintMask, float4(maskUV - float2(texel.x, 0), 0, 0)).r);
            rawMask = min(rawMask, tex2Dlod(_TintMask, float4(maskUV + float2(0, texel.y), 0, 0)).r);
            rawMask = min(rawMask, tex2Dlod(_TintMask, float4(maskUV - float2(0, texel.y), 0, 0)).r);
            half maskAmount = smoothstep(0.45, 0.55, rawMask);
            fixed3 atlasColor = tex2D(_AtlasTex, IN.uv_MainTex).rgb;
            // THE DARK GATE (from the game's own TintTexture, line 91:
            // hsv.b = lerp(hsv.b, hsv.b * tint_hsv.b, ...)): vanilla tint
            // MULTIPLIES the atlas albedo's value, so paint can never
            // brighten a pixel — dark texels are unpaintable regardless of
            // what the mask says (the I-beam chamfers are masked white and
            // still render clean in vanilla). Replicate the law: fade the
            // composite out where the atlas is near-black. This is the
            // per-texel generalization of the DARK_MATERIALS rule.
            half atlasValue = max(atlasColor.r, max(atlasColor.g, atlasColor.b));
            maskAmount *= smoothstep(0.05, 0.2, atlasValue);
            // vanilla parity for the masked-OUT zone: reproduce BOTH
            // branches of the game shader's specular from the source
            // material's REAL data (bound per part by the roller). Map
            // branch: spec map * _SpecColor. Params branch:
            // ComputeFoundrySpecular replica — the game's own code
            // assigns a float3 lerp into a half smoothness (implicit .x
            // truncation) and reads CHROMA where it says saturation;
            // both quirks reproduced faithfully. The composite itself
            // happens in FINAL MARSHALING, where painted metallic and
            // vanilla specular meet in the same (specular) workflow.
            half3 vanillaSpec;
            half vanillaSmooth;
            if (_AtlasSpecOn > 0.5)
            {
                half4 atlasSpecSample = tex2D(_AtlasSpec, IN.uv_MainTex);
                vanillaSpec = atlasSpecSample.rgb * _AtlasSpecColor.rgb;
                vanillaSmooth = atlasSpecSample.a * _AtlasSpecColor.a;
            }
            else
            {
                half desat = 0.33 * (atlasColor.r + atlasColor.g + atlasColor.b);
                half chroma = atlasValue - min(atlasColor.r, min(atlasColor.g, atlasColor.b));
                half deltaSat = saturate(distance(chroma, _AtlasSpecParams.z)) / max(_AtlasSpecParams.w, 1e-3);
                half fit = 1.0 - smoothstep(0.0, 1.0, deltaSat);
                vanillaSpec = _AtlasSpecParams.x * lerp(desat.xxx, atlasColor, 0.65) * fit;
                vanillaSmooth = _AtlasSpecParams.y * lerp(desat, atlasColor.r, 0.8);
            }
            o.Smoothness = lerp(vanillaSmooth, o.Smoothness, maskAmount);
            o.Normal = normalize(lerp(fixed3(0, 0, 1), o.Normal, maskAmount));
            o.Emission *= maskAmount;
            #endif

            // SPECULAR ANTI-ALIASING (Kaplanyan-style): widen roughness by
            // the pixel-footprint normal variance so per-texel highlight
            // detail can't flicker between pixels. This is the mip-0
            // counterpart of the bake-time Toksvig/RMS mips: derivatives
            // measure how fast the shading normal turns per pixel, and
            // that rotation IS unresolvable specular frequency — absorb it
            // into roughness instead of letting it sparkle. Neutral where
            // normals are locally flat (vanilla-smooth content unchanged).
            {
                float3 duNorm = ddx(o.Normal);
                float3 dvNorm = ddy(o.Normal);
                float variance = 2.0 * (dot(duNorm, duNorm) + dot(dvNorm, dvNorm));
                float kernelRough = min(variance, 0.18);
                float rough = 1.0 - o.Smoothness;
                rough = sqrt(saturate(rough * rough + kernelRough));
                o.Smoothness = 1.0 - rough;
            }

            // FINAL MARSHALING — metallic -> specular workflow, exactly.
            // Unity's specular lighting path applies monochrome energy
            // conservation (albedo *= 1 - max(spec)), so the painted
            // diffuse is PRE-DIVIDED by that factor: after conservation
            // the lit diffuse equals the metallic workflow's
            // albedo * dielectricScale * (1 - metallic) bit-for-bit, and
            // reflections use F0 = lerp(dielectric, albedo, metallic) —
            // the same F0 the metallic path derives. Masked-out vanilla
            // zones instead pass RAW atlas albedo + the vanilla spec,
            // which is precisely what the game's own shader feeds the
            // identical lighting path: parity at every brightness, no
            // darkness heuristics.
            half3 paintSpec = lerp(unity_ColorSpaceDielectricSpec.rgb, o.Albedo, metallic);
            half3 diffusePost = o.Albedo * unity_ColorSpaceDielectricSpec.a * (1.0 - metallic);
            #ifdef _TINTMASK
            half vanStrength = max(vanillaSpec.r, max(vanillaSpec.g, vanillaSpec.b));
            diffusePost = lerp(atlasColor * (1.0 - vanStrength), diffusePost, maskAmount);
            paintSpec = lerp(vanillaSpec, paintSpec, maskAmount);
            #endif
            half specStrength = max(paintSpec.r, max(paintSpec.g, paintSpec.b));
            o.Albedo = diffusePost / max(1.0 - specStrength, 0.02);
            o.Specular = paintSpec;
        }
        ENDCG
    }

    FallBack "Standard"
}
