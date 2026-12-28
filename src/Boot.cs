using System;
using System.IO;
using System.Reflection;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    public static class Boot
    {
        public static bool done;

        // Supplies System.Numerics.Vectors, which the game omits — modInfo
        // byte-loads can't satisfy native typerefs; see docs/dives/13.
        // The dll deploys beside the mod's own assemblies (Paths.VectorsDll).
        static void EnsureNumericsVectors()
        {
            string vectorsDll = Paths.VectorsDll;
            if (vectorsDll == null)
            {
                Debug.LogWarning("[TextureRoller] mod folder not found via ModManager; Vectors preload skipped");
                return;
            }
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
                args.Name.StartsWith("System.Numerics.Vectors", StringComparison.Ordinal)
                    ? Assembly.LoadFrom(vectorsDll) : null;
            try { Assembly.LoadFrom(vectorsDll); }
            catch (Exception e) { Debug.LogWarning("[TextureRoller] Vectors facade preload failed: " + e.Message); }
        }

        public static void RegisterNow()
        {
            if (done) return;
            done = true;
            Paths.Resolve();
            EnsureNumericsVectors();
            try { Register(); }
            catch (Exception e) { Debug.LogError("[TextureRoller] register failed: " + e); }
        }

        static void Register()
        {
            // The gather's own AssetManager.initialize() runs AFTER this prefix;
            // call it ourselves (idempotent) or the donor lookup is empty.
            AssetManager.initialize();
            Materials.GatherDonor();

            // The bundle's one convergence-shader donor (docs/dives/06). Missing
            // bundle fails LOUD and registers nothing.
            Material donor = Materials.Donor();
            if (donor == null)
            {
                Debug.LogError("[TextureRoller] donor bundle (peter.textureroller_bundle) missing or "
                    + "failed to load — NO textures will register. Reinstall the mod.");
                return;
            }

            // Write firewall roots, declared before anything writes (docs/dives/20).
            WriteGuard.DeclareRoot(Materials.CACHE_DIR);
            WriteGuard.DeclareRoot(Materials.LIB_DIR);
            WriteGuard.DeclareRoot(PaletteUI.INI);
            WriteGuard.DeclareRoot(Paths.MaskIni);

            // per-family tint-mask config (mask.ini); self-seeds on first run
            MaskConfig.Load();

            // First-run seeds (packaged layout only): the user library dir
            // with a pointer to the guide, and the palette-ui template so
            // layout tuning has a file to edit. The dev layout already IS
            // these files.
            if (!Paths.Dev)
            {
                WriteGuard.CreateDirectory(Materials.LIB_DIR);
                string readme = Path.Combine(Materials.LIB_DIR, "README.txt");
                if (!File.Exists(readme))
                    WriteGuard.WriteAllText(readme,
                        "Texture Roller user library.\n"
                        + "Drop texture sources here to add your own: one subdirectory per\n"
                        + "palette category, PNG files inside (ambientCG-style map families\n"
                        + "or Minecraft resource-pack layout). Full guide: docs/guide on\n"
                        + "the mod's GitHub page, linked from the Workshop description.\n");
                if (!File.Exists(Paths.PaletteIni)
                    && Paths.PaletteIniTemplate != null && File.Exists(Paths.PaletteIniTemplate))
                    WriteGuard.WriteAllText(Paths.PaletteIni, File.ReadAllText(Paths.PaletteIniTemplate));
            }

            // Composition root: publish Mod.Instance LAST — the mod is inert until
            // then and forever after a failed boot (docs/dives/17).
            var codes = new RollCodes();
            Materials.RegisterLibrary(donor, codes);
            Mod.Instance = new Mod(codes);
            Mod.Instance.ApplyParallaxSetting();
            // Each optional feature stands alone: a game update that breaks one
            // must not take the others down with it. The try has to sit out here
            // because a missing field throws before the callee's own try starts.
            TryInstall("copy-material badge", () => MaterialPickerBadge.Register());
            TryInstall("fly-camera fix", () => CameraFix.Install());   // opt-in (Settings.cameraFix)
            TryInstall("flood fill", () => FloodFill.Install());
        }

        static void TryInstall(string feature, Action install)
        {
            try { install(); }
            catch (Exception e) { Debug.LogError("[TextureRoller] " + feature + " unavailable: " + e); }
        }
    }

    // THE registration trigger: prefix immediately before the streaming gather
    // body = self-ordering boot (docs/dives/12-harmony-modloading.md).
    [HarmonyPatch(typeof(TextureStreamingProcessor), "OnAddedToManager")]
    public static class StreamingPatch
    {
        static void Prefix() { Boot.RegisterNow(); }
    }
}
