using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace TextureRoller
{
    // Per-family control of the tint-mask disabler, in mask.ini so a family can
    // be flipped without a code change and without an in-game UI. Per family:
    //   true  = full paint (mask OFF): our texture alone, no vanilla atlas
    //   false = keep the vanilla mask (glass/frames/panel lines/beam gloss)
    // The defaults reproduce the built-in behaviour (only the solid base blocks
    // are full-painted). Edit mask.ini and reload the save to apply — the shape
    // map re-resolves per world, so a save reload picks up edits with no relaunch.
    public static class MaskConfig
    {
        // family -> default full-paint bit; also the seeded file's line order.
        static readonly string[,] DEFAULTS =
        {
            { "base", "true" },        // solid blocks (cube/corner/slope/round): only generic scratch wear to lose
            { "wall", "false" },       // panel lines
            { "support", "false" },    // structural beam gloss
            { "pillar", "false" },
            { "chimney", "false" },
            { "ac", "false" },
            { "truss", "false" },      // open lattice
            { "window", "false" },     // glass / frames
            { "stairs", "false" },
            { "office_decor", "false" },
            { "railings", "false" },
        };

        static Dictionary<string, bool> map;

        public static void Load()
        {
            var m = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < DEFAULTS.GetLength(0); i++)
                m[DEFAULTS[i, 0]] = ParseBool(DEFAULTS[i, 1], false);
            try
            {
                string path = Paths.MaskIni;
                if (path != null)
                {
                    if (!File.Exists(path))
                    {
                        if (Paths.MaskIniTemplate != null && File.Exists(Paths.MaskIniTemplate))
                            WriteGuard.WriteAllText(path, File.ReadAllText(Paths.MaskIniTemplate));
                        else
                            WriteGuard.WriteAllText(path, DefaultText());
                    }
                    // sectionless key=value, same parser as every ini in the mod
                    Dictionary<string, string> ini = Library.ParseIni(path)[""];
                    var missing = new StringBuilder();
                    for (int i = 0; i < DEFAULTS.GetLength(0); i++)
                    {
                        string fam = DEFAULTS[i, 0], v;
                        if (ini.TryGetValue(fam, out v)) m[fam] = ParseBool(v, m[fam]);
                        else missing.Append(fam).Append(" = ").Append(DEFAULTS[i, 1]).Append("\n");
                    }
                    if (missing.Length > 0) WriteGuard.AppendAllText(path, missing.ToString());
                }
            }
            catch (Exception e) { Debug.LogError("[TextureRoller] mask.ini: " + e); }
            map = m;
            var on = new StringBuilder();
            foreach (KeyValuePair<string, bool> kv in m) if (kv.Value) on.Append(' ').Append(kv.Key);
            Debug.Log("[TextureRoller] mask disabled (full paint) for families:" + (on.Length > 0 ? on.ToString() : " none"));
        }

        // true = force full paint for this shape's family (tint mask off).
        public static bool Disabled(string ident)
        {
            if (ident == null) return false;
            if (map == null) Load();
            string fam = Family(ident);
            bool on;
            return fam != null && map.TryGetValue(fam, out on) && on;
        }

        // The family key an identifier maps to. office_decor is checked before
        // the bare decor prefix (its identifier contains "decor" too).
        static string Family(string ident)
        {
            if (ident.StartsWith("_base_office_decor")) return "office_decor";
            if (ident.StartsWith("_base_decor_"))
            {
                int start = "_base_decor_".Length;
                int end = ident.IndexOf('_', start);
                return end > start ? ident.Substring(start, end - start) : ident.Substring(start);
            }
            if (ident.StartsWith("_base_stairs")) return "stairs";
            if (ident.StartsWith("_base_railings")) return "railings";
            return null;
        }

        static bool ParseBool(string v, bool def)
        {
            if (v == null) return def;
            switch (v.Trim().ToLowerInvariant())
            {
                case "true": case "1": case "on": case "yes": return true;
                case "false": case "0": case "off": case "no": return false;
                default: return def;
            }
        }

        static string DefaultText()
        {
            var sb = new StringBuilder();
            sb.Append("# Texture Roller — tint-mask control, per shape family.\n");
            sb.Append("#   true  = full paint (mask off): our texture alone\n");
            sb.Append("#   false = keep the vanilla mask (glass / frames / panel lines / beam gloss)\n");
            sb.Append("# Edit a value and reload the save to apply. No relaunch needed.\n\n");
            for (int i = 0; i < DEFAULTS.GetLength(0); i++)
                sb.Append(DEFAULTS[i, 0]).Append(" = ").Append(DEFAULTS[i, 1]).Append("\n");
            return sb.ToString();
        }
    }
}
