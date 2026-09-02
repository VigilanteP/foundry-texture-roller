using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Roller-head preview: composites the texture onto the brush sleeve via the
    // brush's own tint mask; stateless by design — docs/dives/16-vanilla-parity.md.
    public class BrushPreview
    {
        const float TILE = 4f;   // texture repeats across the brush atlas

        readonly RollCodes codes;

        public BrushPreview(RollCodes codes)
        {
            this.codes = codes;
        }

        // the tool's current tint, refreshed every frame the roller is
        // equipped — the palette reads this to highlight the selected
        // material (null until the roller has been held once)
        public Color32? LastTint { get; private set; }

        // captured once from the live brush material (see OnUpdateTint):
        // the untouched vanilla albedo ASSET (restores must point at the
        // real asset), plus CPU pixel copies of albedo + tint mask for
        // compositing
        Texture2D vanillaAlbedo;
        Color32[] albedoPixels;
        Color32[] maskPixels;
        int albedoWidth;
        int albedoHeight;
        int maskWidth;
        int maskHeight;
        readonly Dictionary<string, Texture2D> composites = new Dictionary<string, Texture2D>();

        // Blit+ReadPixels makes ANY texture readable (GPU-only included).
        // RenderTexture.active is process-global — save and restore it.
        static Texture2D Readable(Texture2D source)
        {
            RenderTexture gpuCopy = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, gpuCopy);
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = gpuCopy;
            Texture2D cpuCopy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            cpuCopy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(gpuCopy);
            return cpuCopy;
        }

        // entry: the selected texture's registry entry; its albedo is tiled
        // TILE times across the brush atlas and blended in wherever the
        // brush tint-mask is white (sleeve + spatters). Composites are
        // cached per slug — the pixel loop runs once per texture ever.
        Texture2D CompositeFor(RollCodes.Entry entry)
        {
            Texture2D composite;
            if (composites.TryGetValue(entry.slug, out composite) && composite != null) return composite;

            Texture2D tex = entry.mat != null ? entry.mat.GetTexture("_MainTex") as Texture2D : null;
            if (tex == null || albedoPixels == null) return null;
            // library albedos are compressed GPU-only uploads (BCn cache,
            // Apply(makeNoLongerReadable)) — GetPixels32 would throw. The
            // same Readable round-trip that captures the vanilla bundle
            // assets decodes them: Blit decompresses on the GPU.
            Texture2D readableTex = Readable(tex);
            Color32[] texPixels = readableTex.GetPixels32();
            int texWidth = readableTex.width;
            int texHeight = readableTex.height;
            UnityEngine.Object.Destroy(readableTex);

            var outPixels = new Color32[albedoPixels.Length];
            for (int y = 0; y < albedoHeight; y++)
            {
                int maskY = y * maskHeight / albedoHeight;
                int texY = (int)(y * TILE) % texHeight;
                for (int x = 0; x < albedoWidth; x++)
                {
                    int i = y * albedoWidth + x;
                    float maskAmount = maskPixels[maskY * maskWidth + x * maskWidth / albedoWidth].r / 255f;
                    // blend-skip epsilons: mask ~0 = pure vanilla pixel,
                    // ~1 = pure texture pixel; only the thin anti-aliased
                    // mask EDGES pay for an actual lerp
                    if (maskAmount <= 0.02f) { outPixels[i] = albedoPixels[i]; continue; }
                    Color32 texColor = texPixels[texY * texWidth + (int)(x * TILE) % texWidth];
                    if (maskAmount >= 0.98f) { outPixels[i] = texColor; continue; }
                    Color32 baseColor = albedoPixels[i];
                    outPixels[i] = new Color32(
                        (byte)(baseColor.r + (texColor.r - baseColor.r) * maskAmount),
                        (byte)(baseColor.g + (texColor.g - baseColor.g) * maskAmount),
                        (byte)(baseColor.b + (texColor.b - baseColor.b) * maskAmount), 255);
                }
            }

            composite = new Texture2D(albedoWidth, albedoHeight, TextureFormat.RGBA32, true);
            composite.name = "troller_brush_" + entry.slug;
            composite.SetPixels32(outPixels);
            composite.Apply(true);
            // Runtime-Compress the preview (quality fine for a brush); uncompressed
            // 2K chains are unbudgeted VRAM — docs/dives/14. False = keep RGBA32.
            composite.Compress(false);
            composite.Apply(false, true);
            Materials.NoteRuntimeTexture(composite);
            composites[entry.slug] = composite;
            return composite;
        }

        // Runs every frame the roller is equipped; the per-frame re-stamp is
        // what keeps the stateless design correct under FixedFovRenderer rebuilds.
        public void OnUpdateTint(ColorToolHH tool, Color lastTintColor)
        {
            try
            {
                Renderer renderer = tool.renderer_paintRoller;
                if (renderer == null) return;
                Color32 color = (Color32)lastTintColor;
                LastTint = color;
                RollCodes.Entry entry;
                bool textured = codes.TryDecode(color.r, color.g, color.b, out entry);

                // renderer.materials PLUS the FixedFovRenderer bucket copies —
                // first-person rendering clones materials and draws separately
                List<Material> materials = renderer.materials.ToList();
                FixedFovRenderer fixedFov = renderer.GetComponent<FixedFovRenderer>();
                if (fixedFov != null && fixedFov.GetRenderBuckets() != null)
                    materials.AddRange(fixedFov.GetRenderBuckets().Select(bucket => bucket.material));
                materials.RemoveAll(m => m == null);

                // one-time lazy capture: the first material seen with a
                // tint mask AND a factory (non-troller) albedo is the brush
                // body — stash the asset for restores and CPU copies of
                // albedo + mask for compositing
                if (vanillaAlbedo == null)
                    foreach (Material material in materials)
                    {
                        if (!material.HasProperty("_TintMask")) continue;
                        Texture2D mask = material.GetTexture("_TintMask") as Texture2D;
                        Texture2D albedo = material.GetTexture("_MainTex") as Texture2D;
                        if (mask == null || albedo == null || albedo.name.StartsWith("troller_")) continue;

                        vanillaAlbedo = albedo;
                        Texture2D readableAlbedo = Readable(albedo);
                        albedoPixels = readableAlbedo.GetPixels32();
                        albedoWidth = readableAlbedo.width;
                        albedoHeight = readableAlbedo.height;
                        Texture2D readableMask = Readable(mask);
                        maskPixels = readableMask.GetPixels32();
                        maskWidth = readableMask.width;
                        maskHeight = readableMask.height;
                        // Texture2D is an engine object, not GC-managed:
                        // the temporary readable copies leak unless
                        // explicitly destroyed
                        UnityEngine.Object.Destroy(readableAlbedo);
                        UnityEngine.Object.Destroy(readableMask);
                        break;
                    }
                if (vanillaAlbedo == null) return;

                Texture2D target = textured ? CompositeFor(entry) : null;
                foreach (Material material in materials)
                {
                    if (!material.HasProperty("_TintMask") || material.GetTexture("_TintMask") == null)
                        continue;   // HighlightMask etc: not the brush body
                    if (target != null)
                    {
                        material.SetTexture("_MainTex", target);
                        // clear keyword AND color as a pair, mirroring vanilla's TintRenderer
                        material.DisableKeyword("TINT_MASK");
                        material.SetColor("_TintColor", Color.clear);
                    }
                    else
                    {
                        material.SetTexture("_MainTex", vanillaAlbedo);
                        // vanilla tint was applied by the original method;
                        // leave it exactly as-is
                    }
                }
            }
            catch (Exception ex) { LogOnce.Error("roller preview", ex); }
        }
    }

    // ___lastTintColor: Harmony field injection — binds ColorToolHH's
    // private field by name at patch time (typed, no per-call reflection,
    // and a renamed field fails loudly at PatchAll instead of silently at
    // runtime)
    [HarmonyPatch(typeof(ColorToolHH), "updateSelectedColorTint")]
    static class Patch_SelectedColorTint
    {
        static void Postfix(ColorToolHH __instance, Color ___lastTintColor)
            => Mod.Instance?.Preview.OnUpdateTint(__instance, ___lastTintColor);
    }
}
