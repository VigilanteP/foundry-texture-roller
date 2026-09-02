// The cache half of the cache/image split: paths, staleness, IO — never
// loops over pixels (ImageOps transforms, Bcn compresses). Map suffixes,
// formats, fallbacks, and the format-version sweep: docs/dives/15-bcn-dds.md.

using System;
using System.IO;
using UnityEngine;

namespace TextureRoller
{
    public static class TextureCache
    {
        // bumped when the on-disk layout changes incompatibly; boot sweeps
        // old-format files once instead of trusting their mtimes forever
        // v5: BCnEncoder encode, linear-space sRGB mips, BC1 albedo
        // (docs/dives/15). Value lives in Manifest.FORMAT so the offline
        // prebake generator and the runtime can never disagree.
        const int FORMAT_VERSION = Manifest.FORMAT;

        static bool? bcnSupported;
        static bool BcnSupported
        {
            get
            {
                if (bcnSupported == null)
                    bcnSupported = SystemInfo.SupportsTextureFormat(TextureFormat.DXT1)
                                   && SystemInfo.SupportsTextureFormat(TextureFormat.DXT5)
                                   && SystemInfo.SupportsTextureFormat(TextureFormat.BC4);
                return bcnSupported.Value;
            }
        }

        // Returns true if anything was (re)written. key: slug = cache filename +
        // registry identity (globally unique). CacheRes scales the bake cap with
        // span so density holds (docs/dives/14); ceiling 4096.
        static int CacheRes(Library.Settings settings) =>
            settings.resolution <= 0 ? 0
            : Mathf.Min(4096, Mathf.RoundToInt(settings.resolution * Mathf.Max(1f, settings.span)));

        public static bool Process(Library.Texture texture, string key, string textureFolder)
        {
            if (texture.dialect == Library.Dialect.Standard) return ProcessStandard(texture, key, textureFolder);

            bool wrote = false;
            DateTime stamp = texture.sourceStamp;
            int maxRes = CacheRes(texture.settings);

            if (!UpToDate(textureFolder, key, "B", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.albedoPath);
                if (w != h)
                    Debug.LogWarning($"[TextureRoller] {key}: albedo is {w}x{h} — non-square textures render stretched on square block faces");
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, true);
                WriteMap(px, w, h, textureFolder, key, "B", Bcn.Format.Bc1);
                wrote = true;
            }

            if (texture.normalPath != null && !UpToDate(textureFolder, key, "N", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.normalPath);
                ImageOps.PrepareNormal(px, false);
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
                WriteMap(px, w, h, textureFolder, key, "N", Bcn.Format.Bc3Normal);
                wrote = true;
            }

            byte metalDefault = (byte)Mathf.Clamp(Mathf.RoundToInt(texture.settings.metallic * 255f), 0, 255);
            if (texture.specPath != null)
            {
                if (!UpToDate(textureFolder, key, "MG", stamp))
                {
                    (Color32[] px, int w, int h) = LoadPng(texture.specPath);
                    ImageOps.MetalGlossFromMinecraftSpec(px, metalDefault);
                    ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
                    WriteMap(px, w, h, textureFolder, key, "MG", Bcn.Format.Bc3,
                             LoadToksvigNormal(texture.normalPath, false, maxRes, px.Length));
                    wrote = true;
                }
            }
            else if (texture.settings.metallic > 0.01f)
            {
                if (!UpToDate(textureFolder, key, "MG", stamp))
                {
                    byte metal = (byte)Mathf.RoundToInt(texture.settings.metallic * 255f);
                    WriteMap(ImageOps.Fill(4, 4, new Color32(metal, metal, metal, 60)), 4, 4,
                             textureFolder, key, "MG", Bcn.Format.Bc3);
                    wrote = true;
                }
            }

            if (texture.normalPath != null && texture.settings.parallax > 0f && !UpToDate(textureFolder, key, "H", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.normalPath);
                float[] height = ImageOps.ChannelA(px);
                if (ImageOps.NormalizeHeight(height, w, h))   // constant alpha = no height data packed in this normal map
                {
                    Color32[] gray = ImageOps.GrayFromField(height);
                    ImageOps.Downscale(ref gray, ref w, ref h, maxRes, false);
                    WriteMap(gray, w, h, textureFolder, key, "H", Bcn.Format.Bc4);
                    wrote = true;
                }
            }

            if (texture.settings.emissive > 0f && !UpToDate(textureFolder, key, "E", stamp))
            {
                (Color32[] albedo, int w, int h) = LoadPng(texture.albedoPath);
                float[] mask = null;

                // authored labpbr emission: _s alpha, 255 = none, 0-254 = strength
                if (texture.specPath != null)
                {
                    (Color32[] spec, int sw, int sh) = LoadPng(texture.specPath);
                    if (sw == w && sh == h) mask = ImageOps.EmissionMaskFromSpecAlpha(spec);
                }
                if (mask == null) mask = ImageOps.EmissionMaskFromLuminance(albedo);

                ImageOps.ApplyEmissionMask(albedo, mask);
                ImageOps.Downscale(ref albedo, ref w, ref h, maxRes, true);
                WriteMap(albedo, w, h, textureFolder, key, "E", Bcn.Format.Bc1);
                wrote = true;
            }

            return wrote;
        }

        // Standard dialect: self-describing maps in, same cache out (continuous
        // metalness, inverted roughness, DX->GL flip at bake).
        static bool ProcessStandard(Library.Texture texture, string key, string textureFolder)
        {
            bool wrote = false;
            DateTime stamp = texture.sourceStamp;
            int maxRes = CacheRes(texture.settings);

            if (!UpToDate(textureFolder, key, "B", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.albedoPath);
                if (w != h)
                    Debug.LogWarning($"[TextureRoller] {key}: albedo is {w}x{h} — non-square textures render stretched on square block faces");
                if (texture.aoPath != null && texture.settings.ao > 0f)
                {
                    (Color32[] ao, int aw, int ah) = LoadPng(texture.aoPath);
                    ImageOps.ApplyAO(px, w, h, ao, aw, ah, texture.settings.ao);
                }
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, true);
                WriteMap(px, w, h, textureFolder, key, "B", Bcn.Format.Bc1);
                wrote = true;
            }

            if (texture.normalPath != null && !UpToDate(textureFolder, key, "N", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.normalPath);
                ImageOps.PrepareNormal(px, texture.normalIsDX);   // DX -> GL green flip
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
                WriteMap(px, w, h, textureFolder, key, "N", Bcn.Format.Bc3Normal);
                wrote = true;
            }

            bool wantMG = texture.roughnessPath != null || texture.metalnessPath != null || texture.settings.metallic > 0.01f;
            if (wantMG && !UpToDate(textureFolder, key, "MG", stamp))
            {
                Color32[] rough = null; int rw = 0, rh = 0;
                if (texture.roughnessPath != null) (rough, rw, rh) = LoadPng(texture.roughnessPath);
                Color32[] metal = null; int mw = 0, mh = 0;
                if (texture.metalnessPath != null) (metal, mw, mh) = LoadPng(texture.metalnessPath);
                int w = rough != null ? rw : mw, h = rough != null ? rh : mh;
                if (w == 0) { w = 4; h = 4; }
                byte metalDefault = (byte)Mathf.Clamp(Mathf.RoundToInt(texture.settings.metallic * 255f), 0, 255);
                Color32[] px = ImageOps.ComposeMetalGloss(rough, metal, w, h, mw, mh, metalDefault);
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
                WriteMap(px, w, h, textureFolder, key, "MG", Bcn.Format.Bc3,
                         LoadToksvigNormal(texture.normalPath, texture.normalIsDX, maxRes, px.Length));
                wrote = true;
            }

            if (texture.displacementPath != null && texture.settings.parallax > 0f && !UpToDate(textureFolder, key, "H", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.displacementPath);
                float[] height = ImageOps.ChannelR(px);
                if (ImageOps.NormalizeHeight(height, w, h))
                {
                    Color32[] gray = ImageOps.GrayFromField(height);
                    ImageOps.Downscale(ref gray, ref w, ref h, maxRes, false);
                    WriteMap(gray, w, h, textureFolder, key, "H", Bcn.Format.Bc4);
                    wrote = true;
                }
            }

            if (texture.emissionPath != null && texture.settings.emissive > 0f && !UpToDate(textureFolder, key, "E", stamp))
            {
                (Color32[] px, int w, int h) = LoadPng(texture.emissionPath);
                ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
                WriteMap(px, w, h, textureFolder, key, "E", Bcn.Format.Bc1);
                wrote = true;
            }

            return wrote;
        }

        // The MG bake's normal companion: prepared exactly like the N map
        // (alpha strip, DX flip, same downscale), returned only when its
        // pixel count matches the MG map — mismatched sources skip Toksvig
        // rather than misalign it.
        static Color32[] LoadToksvigNormal(string normalPath, bool flipGreen, int maxRes, int expectedLength)
        {
            if (normalPath == null) return null;
            (Color32[] px, int w, int h) = LoadPng(normalPath);
            ImageOps.PrepareNormal(px, flipGreen);
            ImageOps.Downscale(ref px, ref w, ref h, maxRes, false);
            return px.Length == expectedLength ? px : null;
        }

        // ---------------- cache file plumbing ----------------

        static string DdsPath(string folder, string key, string suffix) => $"{folder}/tr_{key}_{suffix}.dds";
        static string PngPath(string folder, string key, string suffix) => $"{folder}/tr_{key}_{suffix}.png";

        // The existing cache file for a map, whichever format it was baked
        // in (.dds preferred), or null. Materials keys its shader-feature
        // decisions off this.
        public static string FindMap(string folder, string key, string suffix)
        {
            string own = FindMapIn(folder, key, suffix);
            if (own != null) return own;
            // shipped-bake overlay (packaged installs): the user cache
            // shadows the read-only prebake, so rebakes from user-added
            // sources win without ever touching the install folder
            return Paths.ShippedBakeDir != null
                ? FindMapIn(Paths.ShippedBakeDir, key, suffix) : null;
        }

        static string FindMapIn(string folder, string key, string suffix)
        {
            string dds = DdsPath(folder, key, suffix);
            if (File.Exists(dds)) return dds;
            string png = PngPath(folder, key, suffix);
            if (File.Exists(png)) return png;
            return null;
        }

        // sourceStamp: newest mtime among the variant's source maps and every
        // config.ini in its cascade — the cache invalidation clock. Either
        // format satisfies freshness: which one a map bakes to is a property
        // of its dimensions (see WriteMap), not something to re-litigate
        // every boot.
        static bool UpToDate(string folder, string key, string suffix, DateTime sourceStamp)
        {
            string existing = FindMap(folder, key, suffix);
            return existing != null && File.GetLastWriteTimeUtc(existing) >= sourceStamp;
        }

        // BCn wants power-of-two dims: a non-POT mip chain hits levels that
        // are not multiples of 4, which Unity's LoadRawTextureData rejects.
        // Library content is effectively always POT; the stray exception
        // falls back to the uncompressed PNG path rather than failing.
        static void WriteMap(Color32[] px, int w, int h, string folder, string key, string suffix, Bcn.Format format)
        {
            WriteMap(px, w, h, folder, key, suffix, format, null);
        }

        // toksvigNormals: same-resolution prepared normal — each mip's smoothness
        // widens by the variance that mip's averaging collapsed (docs/dives/02).
        // PNG-fallback maps skip this (engine mips).
        static void WriteMap(Color32[] px, int w, int h, string folder, string key, string suffix, Bcn.Format format, Color32[] toksvigNormals)
        {
            string dds = DdsPath(folder, key, suffix);
            string png = PngPath(folder, key, suffix);
            if (BcnSupported && Mathf.IsPowerOfTwo(w) && Mathf.IsPowerOfTwo(h))
            {
                var mips = Bcn.BuildMipChain(px, w, h, suffix == "B" || suffix == "E");
                if (toksvigNormals != null && toksvigNormals.Length == px.Length)
                {
                    // alpha channel rebuilt level-by-level as RMS roughness
                    // (variance-preserving), then Toksvig on top
                    for (int level = 1; level < mips.Count; level++)
                        ImageOps.RmsRoughnessDownsample(
                            mips[level - 1].px, mips[level - 1].w, mips[level - 1].h,
                            mips[level].px, mips[level].w, mips[level].h);
                    var normalMips = Bcn.BuildMipChain(toksvigNormals, w, h, false);
                    for (int level = 1; level < mips.Count && level < normalMips.Count; level++)
                        if (mips[level].px.Length == normalMips[level].px.Length)
                            ImageOps.ApplyToksvig(mips[level].px, normalMips[level].px, mips[level].px.Length);
                }
                WriteGuard.WriteAllBytes(dds, Bcn.EncodeDdsFromMips(mips, format));
                WriteGuard.Delete(png);
            }
            else
            {
                SavePng(px, w, h, png);
                WriteGuard.Delete(dds);
            }
        }

        // One-time sweep on format bumps: outputs from an older cache layout
        // are valid-looking files with fresh-enough mtimes, so staleness
        // alone would keep them forever. The marker records which layout the
        // folder holds; a mismatch retires every tr_* file and rebakes.
        public static void EnsureFormatVersion(string folder)
        {
            string markerPath = Path.Combine(folder, "format.txt");
            string wanted = FORMAT_VERSION.ToString();
            if (File.Exists(markerPath) && File.ReadAllText(markerPath).Trim() == wanted) return;
            int swept = 0;
            foreach (string stale in Directory.GetFiles(folder, "tr_*"))
            {
                WriteGuard.Delete(stale);
                swept++;
            }
            WriteGuard.WriteAllText(markerPath, wanted);
            if (swept > 0)
                Debug.Log($"[TextureRoller] cache format v{wanted}: swept {swept} old-format files for rebake");
        }

        static (Color32[] px, int w, int h) LoadPng(string path)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            tex.LoadImage(File.ReadAllBytes(path), false);
            Color32[] px = tex.GetPixels32();
            int w = tex.width; int h = tex.height;
            UnityEngine.Object.DestroyImmediate(tex);
            return (px, w, h);
        }

        static void SavePng(Color32[] px, int w, int h, string path)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            tex.SetPixels32(px);
            tex.Apply(false);
            WriteGuard.WriteAllBytes(path, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }
    }
}
