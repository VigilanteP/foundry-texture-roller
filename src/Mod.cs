using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Composition root: Mod.Instance is the ONE mutable static; every patch
    // trampolines through it null-guarded, so null = fully inert (docs/dives/17).
    public class Mod
    {
        public static Mod Instance;

        public readonly RollCodes Codes;
        public readonly Shapes Shapes;
        public readonly VisualTracker Tracker;
        public readonly Roller Roller;
        public readonly Favorites Favorites;
        public readonly PaletteUI Palette;
        public readonly BrushPreview Preview;
        public readonly MaterialPicker Picker;

        public Mod(RollCodes codes)
        {
            Codes = codes;
            Shapes = new Shapes();
            Tracker = new VisualTracker();
            Roller = new Roller(codes, Shapes, Tracker);
            Favorites = new Favorites(Favorites.PathFor(Materials.LIB_DIR));
            Preview = new BrushPreview(codes);
            // the palette reads the brush's live tint to know which
            // material is selected — provider, not a reference, so the
            // palette can't reach the rest of the preview
            Palette = new PaletteUI(codes, Favorites, () => Preview.LastTint);
            Picker = new MaterialPicker(Tracker);
        }

        public void OnStreamOut(ulong entityId)
        {
            UnityEngine.Vector3Int key;
            if (Tracker.TryForget(entityId, out key)) Roller.DestroyVisualByKey(key);
        }

        // World-scoped state must not outlive its world; codes/preview/picker are
        // process-correct and survive (docs/dives/17).
        public void ResetWorldState()
        {
            Roller.Reset();
            Tracker.Reset();
            Shapes.Invalidate();
            GoRoller.Reset();
            MaskConfig.Load();   // re-read mask.ini so edits apply on save reload, no relaunch
            Palette.Teardown();
        }

        // Parallax setting -> live materials: fade globals plus the keyword
        // per material. Runs at boot and on every world load, so a
        // main-menu change lands without a relaunch (every variant ships:
        // multi_compile). Enable only where a height map is bound — the
        // keyword over the default black map reads as full-depth offset.
        public void ApplyParallaxSetting()
        {
            int mode = Settings.parallax.value;
            float fadeStart = mode == Settings.PARALLAX_NEAR ? 6f : 12f;
            Shader.SetGlobalFloat("_TrollerPomFadeStart", fadeStart);
            Shader.SetGlobalFloat("_TrollerPomFadeEnd", fadeStart * 2f);
            foreach (KeyValuePair<int, RollCodes.Entry> kv in Codes.Entries)
            {
                ApplyParallax(kv.Value.mat, mode != Settings.PARALLAX_OFF);
                ApplyParallax(kv.Value.MaskedMatIfCreated, mode != Settings.PARALLAX_OFF);
            }
        }

        static void ApplyParallax(Material m, bool on)
        {
            if (m == null) return;
            if (on && m.GetTexture("_ParallaxMap") != null) m.EnableKeyword("_PARALLAXMAP");
            else m.DisableKeyword("_PARALLAXMAP");
        }
    }

    // GameRoot is the per-world-session root MonoBehaviour: Awake runs on
    // game-scene entry, OnDestroy on world teardown (it calls
    // World.Shutdown there). Resetting on BOTH sides makes a crashed or
    // skipped teardown unable to leak one world's state into the next.
    [HarmonyPatch(typeof(GameRoot), "Awake")]
    static class Patch_WorldLoad
    {
        static void Postfix()
        {
            try
            {
                Mod.Instance?.ResetWorldState();
                Mod.Instance?.ApplyParallaxSetting();
            }
            catch (Exception e) { LogOnce.Error("world-load", e); }
        }
    }

    [HarmonyPatch(typeof(GameRoot), "OnDestroy")]
    static class Patch_WorldUnload
    {
        static void Prefix()
        {
            try { Mod.Instance?.ResetWorldState(); }
            catch (Exception e) { LogOnce.Error("world-unload", e); }
        }
    }
}
