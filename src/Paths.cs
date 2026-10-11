using System.IO;
using C3.ModKit;
using UnityEngine;

namespace TextureRoller
{
    // Runtime path resolution, replacing the dev-only absolute constants.
    // Two layouts, detected once at boot:
    //   DEV: this repo checked out on the machine (detected by the repo
    //   library existing) — everything lives in the repo, edits are live.
    //   PACKAGED: the mod install folder (local Mods/ or Steam Workshop,
    //   found via ModManager.tryGetMod().sourceFolder) is treated as
    //   READ-ONLY and carries meshes/, the shipped bake (bake/ = prebaked
    //   dds + manifest.ini) and the palette-ui template; user-owned state
    //   lives under the game's persistentDataPath: Library/, cache/,
    //   palette-ui.ini. Shipped bake overlays the user cache (lookup
    //   user-first, see TextureCache.FindMap); nothing ever writes into
    //   the install folder.
    public static class Paths
    {
        const string DEV_ROOT = @"Z:\home\peter\projects\foundry\mods\textureroller";
        public const string MOD_ID = "peter.textureroller";

        public static bool Dev { get; private set; }
        public static string LibDir { get; private set; }
        public static string CacheDir { get; private set; }        // user bakes (writable)
        public static string ShippedBakeDir { get; private set; }  // packaged prebake (read-only; null if absent)
        public static string ManifestPath { get; private set; }    // null when no shipped bake
        public static string MeshDir { get; private set; }
        public static string PaletteIni { get; private set; }
        public static string PaletteIniTemplate { get; private set; }  // packaged seed source (may be null)
        public static string MaskIni { get; private set; }
        public static string MaskIniTemplate { get; private set; }     // packaged seed source (may be null)
        public static string VectorsDll { get; private set; }

        static bool resolved;

        public static void Resolve()
        {
            if (resolved) return;
            resolved = true;

            string modRoot = null;
            C3.ModKit.Mod gameMod;   // our own Mod class shadows the ModKit type
            if (ModManager.tryGetMod(MOD_ID, out gameMod)) modRoot = gameMod.sourceFolder;
            // sourceFolder can be RELATIVE (the game reports "Mods\..."):
            // resolve it against the working dir, and if that doesn't land
            // on a real directory, fall back to where our own assembly
            // actually sits — the only anchor that is always the install
            // folder regardless of the launcher's cwd.
            try
            {
                if (modRoot != null) modRoot = Path.GetFullPath(modRoot);
                if (modRoot == null || !Directory.Exists(modRoot))
                {
                    string asmDir = Path.GetDirectoryName(
                        System.Reflection.Assembly.GetExecutingAssembly().Location);
                    if (!string.IsNullOrEmpty(asmDir)) modRoot = asmDir;
                }
            }
            catch { }

            // force-packaged.txt in the mod folder overrides dev detection:
            // the packaged code paths are testable on the dev machine
            // without hiding the repo
            Dev = Directory.Exists(Path.Combine(DEV_ROOT, "Library~"))
                  && (modRoot == null || !File.Exists(Path.Combine(modRoot, "force-packaged.txt")));
            if (Dev)
            {
                LibDir = Path.Combine(DEV_ROOT, "Library~");
                CacheDir = Path.Combine(DEV_ROOT, "cache~");
                MeshDir = Path.Combine(DEV_ROOT, "meshes");
                PaletteIni = Path.Combine(DEV_ROOT, "palette-ui.ini");
                MaskIni = Path.Combine(DEV_ROOT, "mask.ini");
            }
            else
            {
                string userRoot = Path.Combine(Application.persistentDataPath, "TextureRoller");
                LibDir = Path.Combine(userRoot, "Library");
                CacheDir = Path.Combine(userRoot, "cache");
                PaletteIni = Path.Combine(userRoot, "palette-ui.ini");
                MaskIni = Path.Combine(userRoot, "mask.ini");
                if (modRoot != null)
                {
                    MeshDir = Path.Combine(modRoot, "meshes");
                    PaletteIniTemplate = Path.Combine(modRoot, "palette-ui.ini");
                    MaskIniTemplate = Path.Combine(modRoot, "mask.ini");
                    string bake = Path.Combine(modRoot, "bake");
                    string manifest = Path.Combine(bake, Manifest.FILE);
                    if (File.Exists(manifest))
                    {
                        ShippedBakeDir = bake;
                        ManifestPath = manifest;
                    }
                }
            }
            if (modRoot != null)
                VectorsDll = Path.Combine(modRoot, "System.Numerics.Vectors.dll");
            Debug.Log("[TextureRoller] paths: " + (Dev ? "dev layout, " : "packaged layout, ")
                + "mod root " + (modRoot ?? "NOT FOUND") + ", library " + LibDir
                + (ShippedBakeDir != null ? ", shipped bake present" : ""));
        }
    }
}
