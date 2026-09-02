using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using C3;
using HarmonyLib;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace TextureRoller
{
    public static class Materials
    {
        // resolved at boot: repo paths in the dev layout, persistentDataPath
        // user dirs when packaged (Paths.cs)
        public static string LIB_DIR => Paths.LibDir;
        public static string CACHE_DIR => Paths.CacheDir;

        // Compression happens at CACHE time (our encoder), never load time — the
        // fix for streaming-budget starvation (docs/dives/14). kind selects color
        // space only: albedo/emission sRGB, all else linear (docs/dives/03).
        // loadedTextureBytes feeds the budget bump below.
        static long loadedTextureBytes;

        static Texture2D LoadMapFile(string path, string kind)
        {
            bool linear = kind != "albedo" && kind != "emission";
            Texture2D tex;
            if (path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
            {
                byte[] data = File.ReadAllBytes(path);
                if (!Bcn.ParseDds(data, out int width, out int height, out int mipCount, out TextureFormat format, out int dataOffset))
                {
                    Debug.LogError("[TextureRoller] unreadable cache dds: " + path);
                    return null;
                }
                tex = new Texture2D(width, height, format, mipCount > 1, linear);
                var payload = new byte[data.Length - dataOffset];
                Array.Copy(data, dataOffset, payload, 0, payload.Length);
                tex.LoadRawTextureData(payload);
                tex.Apply(false, true);   // free the CPU copy — the GPU owns it now
                loadedTextureBytes += payload.Length;
            }
            else
            {
                tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
                tex.LoadImage(File.ReadAllBytes(path));
                loadedTextureBytes += (long)(tex.width * (long)tex.height * 4 * 4 / 3);   // RGBA32 + mip chain
            }
            tex.name = "troller_" + Path.GetFileName(path);
            tex.filterMode = FilterMode.Trilinear;
            tex.anisoLevel = 8;
            return tex;
        }

        // Post-boot texture creations must debit the streaming budget too —
        // docs/dives/14 (the second blur incident).
        public static void NoteRuntimeTexture(Texture2D tex)
        {
            if (tex == null) return;
            float mb = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(tex) / 1048576f;
            float oldBudget = QualitySettings.streamingMipmapsMemoryBudget;
            float vramCap = SystemInfo.graphicsMemorySize * 0.5f;
            QualitySettings.streamingMipmapsMemoryBudget =
                Mathf.Max(oldBudget, Mathf.Min(oldBudget + mb * 1.2f, vramCap));
        }

        // 4x4 black: the tint-mask binding for composite parts with no
        // paintable pixels (near-black vanilla materials) — black mask =
        // pure vanilla albedo in the shader
        static Texture2D blackTex;
        public static Texture2D BlackTex
        {
            get
            {
                if (blackTex == null)
                {
                    blackTex = new Texture2D(4, 4, TextureFormat.RGBA32, false, true);
                    var px = new Color32[16];
                    for (int i = 0; i < 16; i++) px[i] = new Color32(0, 0, 0, 255);
                    blackTex.SetPixels32(px);
                    blackTex.Apply(false);
                    blackTex.name = "troller_black";
                }
                return blackTex;
            }
        }

        // The bundle's one convergence-shader donor — the vehicle carrying the
        // compiled shader; every library material clones it (docs/dives/06).
        static Material bundleDonor;

        public static void GatherDonor()
        {
            foreach (KeyValuePair<AssetBundle, UnityEngine.Object[]> kv in AssetManager.getAllLoadedAssetBundles())
                foreach (UnityEngine.Object o in kv.Value)
                {
                    var m = o as Material;
                    if (m != null && m.name == "troller_donor_conv")
                    {
                        bundleDonor = m;
                        return;
                    }
                }
        }

        public static Material Donor()
        {
            return bundleDonor;
        }

        // Registers the whole Library~: scan, bake, one material + roll code per
        // texture; zero native template slots spent (docs/dives/17).
        public static void RegisterLibrary(Material donor, RollCodes codes)
        {
            Stopwatch sw = Stopwatch.StartNew();
            Library library = Library.Scan(LIB_DIR);

            // shipped-bake manifest (packaged installs): merge prebaked
            // textures in wherever no source-backed texture claims the
            // slug, and take its codes as authoritative — shipped codes
            // are painted colors in saved worlds and must be identical on
            // every install (docs/dives/22). A wrong-format manifest is
            // ignored loudly rather than half-loaded.
            var manifestCodes = new Dictionary<string, int>();
            if (Paths.ManifestPath != null)
            {
                int manifestFormat = Manifest.Merge(library, Paths.ManifestPath, manifestCodes);
                if (manifestFormat != Manifest.FORMAT)
                {
                    Debug.LogError("[TextureRoller] shipped bake is cache format v" + manifestFormat
                        + " but this build needs v" + Manifest.FORMAT
                        + " — shipped textures skipped. Update or reinstall the mod.");
                    library.textures.RemoveAll(t => t.prebaked);
                    manifestCodes.Clear();
                }
                else
                {
                    // the scanner's "no textures found" error is not an
                    // error when the manifest supplies the library
                    library.errors.RemoveAll(e => e.Contains("no textures found"));
                }
            }
            // shipped order first (stable: scan-order ties keep position)
            library.textures = library.textures.OrderBy(t => t.paletteOrder).ToList();

            foreach (string w in library.warnings) Debug.LogWarning("[TextureRoller] " + w);
            foreach (string e in library.errors) Debug.LogError("[TextureRoller] " + e);
            if (library.errors.Count > 0)
            { Debug.LogError("[TextureRoller] library has errors — skipping registration"); return; }

            WriteGuard.CreateDirectory(CACHE_DIR);
            TextureCache.EnsureFormatVersion(CACHE_DIR);

            // roll-code registry: see RollCodes.cs (assigned, never derived).
            // Manifest codes join the used set so user additions can never
            // collide with shipped textures.
            string registryPath = RollCodeRegistry.PathFor(LIB_DIR);
            Dictionary<string, int> slugToCode = RollCodeRegistry.Load(registryPath);
            var usedCodes = new HashSet<int>(slugToCode.Values);
            usedCodes.UnionWith(manifestCodes.Values);
            bool registryChanged = false;

            int textures = 0;
            int paletteOrder = 0;
            int baked = 0;
            foreach (Library.Texture texture in library.textures)
            {
                // progress: one line per texture actually baked, so a
                // first boot after adding sources reads as work, not a hang
                if (!texture.prebaked && TextureCache.Process(texture, texture.slug, CACHE_DIR))
                    Debug.Log("[TextureRoller] baked " + texture.slug + " (#" + ++baked + ")");
                Material textureMaterial = BuildTextureMaterial(donor, texture);
                int myCode;
                // manifest first (stable shipped codes; a superseding
                // source-backed texture keeps its shipped identity), then
                // the user registry, then next-free
                if (!manifestCodes.TryGetValue(texture.slug, out myCode)
                    && !slugToCode.TryGetValue(texture.slug, out myCode))
                {
                    myCode = 0;
                    while (usedCodes.Contains(myCode)) myCode++;
                    slugToCode[texture.slug] = myCode;
                    usedCodes.Add(myCode);
                    registryChanged = true;
                }
                codes.Register(myCode, new RollCodes.Entry
                {
                    slug = texture.slug,
                    mat = textureMaterial,
                    display = texture.displayName,
                    category = texture.category,
                    order = paletteOrder++,
                });
                textures++;
            }
            // Streaming budget bump: the budget counts ALL texture memory, ours
            // included — grow by our footprint, cap at VRAM/2 (docs/dives/14).
            float ourMB = loadedTextureBytes / 1048576f;
            float oldBudget = QualitySettings.streamingMipmapsMemoryBudget;
            float wanted = oldBudget + ourMB * 1.2f;
            float vramCap = SystemInfo.graphicsMemorySize * 0.5f;
            QualitySettings.streamingMipmapsMemoryBudget = Mathf.Max(oldBudget, Mathf.Min(wanted, vramCap));
            Debug.Log("[TextureRoller] streaming budget: " + oldBudget + "MB -> " +
                      QualitySettings.streamingMipmapsMemoryBudget + "MB (library " +
                      ourMB.ToString("F0") + "MB, VRAM " + SystemInfo.graphicsMemorySize + "MB)");

            Debug.Log("[TextureRoller] library registered: " + textures +
                      " textures (0 template slots) in " + sw.ElapsedMilliseconds + "ms" +
                      // diagnostic: a nonzero global mip limit means the game's
                      // texture-quality setting is silently halving every
                      // runtime texture — the first thing to check when
                      // textures look blurrier than their pixels
                      "; globalMipmapLimit=" + QualitySettings.globalTextureMipmapLimit +
                      " aniso=" + QualitySettings.anisotropicFiltering);
            if (registryChanged || !File.Exists(registryPath))
                RollCodeRegistry.Save(registryPath, codes);
        }

        // donor: the clone source (the bundle's convergence-shader donor);
        // texture: the scanned texture whose cache~ maps get loaded onto
        // the clone
        static Material BuildTextureMaterial(Material donor, Library.Texture texture)
        {
            string key = texture.slug;
            string mapN = TextureCache.FindMap(CACHE_DIR, key, "N");
            string mapMG = TextureCache.FindMap(CACHE_DIR, key, "MG");
            string mapH = TextureCache.FindMap(CACHE_DIR, key, "H");
            string mapE = TextureCache.FindMap(CACHE_DIR, key, "E");
            bool hasN = mapN != null;
            bool hasMG = mapMG != null;
            bool hasH = mapH != null && texture.settings.parallax > 0f;
            bool hasE = mapE != null && texture.settings.emissive > 0f;
            Material mat = new Material(donor);
            mat.name = "troller_" + texture.slug + "_mat";
            // instancing wins post tint-mask (~1k-vert shared-material meshes);
            // composite submeshes carry MPBs and won't batch — acceptable minority
            mat.enableInstancing = true;
            mat.DisableKeyword("_PARALLAXMAP");
            mat.SetTexture("_ParallaxMap", null);
            mat.DisableKeyword("_EMISSION");
            mat.SetTexture("_EmissionMap", null);

            mat.SetTexture("_MainTex", LoadMapFile(TextureCache.FindMap(CACHE_DIR, key, "B"), "albedo"));

            if (hasN)
            {
                mat.SetTexture("_BumpMap", LoadMapFile(mapN, "normal"));
                mat.SetFloat("_BumpScale", texture.settings.bump);
                mat.EnableKeyword("_NORMALMAP");
            }
            else mat.DisableKeyword("_NORMALMAP");

            if (hasMG)
            {
                mat.SetTexture("_MetallicGlossMap", LoadMapFile(mapMG, "data"));
                mat.EnableKeyword("_METALLICGLOSSMAP");
            }
            else
            {
                mat.DisableKeyword("_METALLICGLOSSMAP");
                mat.SetFloat("_Glossiness", 0.2f);
            }

            if (hasH)
            {
                mat.SetTexture("_ParallaxMap", LoadMapFile(mapH, "height"));
                mat.SetFloat("_Parallax", Mathf.Clamp(texture.settings.parallax, 0.005f, 0.08f));
                mat.EnableKeyword("_PARALLAXMAP");
            }

            if (hasE)
            {
                mat.SetTexture("_EmissionMap", LoadMapFile(mapE, "emission"));
                mat.SetColor("_EmissionColor", Color.white * texture.settings.emissive);
                mat.EnableKeyword("_EMISSION");
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }

            // World-anchored sampling is the ONLY path for rolled surfaces: mesh UVs
            // carry the vanilla atlas (for the tint mask); the box projection lives
            // in the shader. span 0 = 1m per repeat (per-block phase).
            mat.SetFloat("_WorldSpan", texture.settings.span > 0f ? texture.settings.span : 1f);
            mat.EnableKeyword("_WORLDUV");
            // metallic ceiling (config metallic_cap): applied in-shader as
            // min(), so it tunes per relaunch without a cache rebake and
            // subtle metals pass through untouched
            mat.SetFloat("_MetallicCap", texture.settings.metallicCap);
            return mat;
        }
    }
}
