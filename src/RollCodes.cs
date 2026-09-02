using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Texture identity <-> painted color. The codec (band math) is pure
    // and static; the registry itself is an instance owned by Mod — read
    // through Count/Entries/TryDecode, written through Register.
    public class RollCodes
    {
        public class Entry
        {
            public string slug;
            public Material mat;
            // palette metadata: category = Library~ subdirectory the texture
            // lives in (the tab it appears under), order = scan order (the
            // user's curation order, preserved in the grid)
            public string display;
            public string category;
            public int order;

            // lazy per-texture clone with per-pixel tint-mask compositing
            // enabled — used for submeshes that need the vanilla-atlas
            // composite (the atlas/mask textures ride per-submesh in a
            // MaterialPropertyBlock, so ONE clone serves every shape)
            Material maskedMat;
            public Material MaskedMat
            {
                get
                {
                    if (maskedMat == null && mat != null)
                    {
                        maskedMat = new Material(mat);
                        maskedMat.name = mat.name + "_masked";
                        maskedMat.EnableKeyword("_TINTMASK");
                    }
                    return maskedMat;
                }
            }

            // the live clone if one exists — the settings apply must touch
            // existing clones without forcing creation
            public Material MaskedMatIfCreated => maskedMat;
        }
        readonly Dictionary<int, Entry> byCode = new Dictionary<int, Entry>();

        public int Count => byCode.Count;

        public void Register(int code, Entry entry) => byCode[code] = entry;

        public IEnumerable<KeyValuePair<int, Entry>> Entries => byCode;


        // code: registry index 0..4095 (12 bits), spread over the murk
        // band as R=40+hi4, G=32+mid4, B=16+lo4 — near-identical dark
        // browns a user is unlikely to pick by hand
        public static Color32 EncodeColor(int code)
        {
            return new Color32((byte)(40 + ((code >> 8) & 15)),
                               (byte)(32 + ((code >> 4) & 15)),
                               (byte)(16 + (code & 15)), 255);
        }

        public static string HexFor(int code)
        {
            Color32 c = EncodeColor(code);
            return ((c.r << 16) | (c.g << 8) | c.b).ToString("X6");
        }

        // True only inside the murk band AND registered (docs/dives/22).
        // Integer BoundsInt is exclusive-max, matching the band edges exactly.
        public static readonly BoundsInt MURK_BAND = new BoundsInt(40, 32, 16, 16, 16, 16);

        // the single decode: band-relative bytes -> 12-bit registry index.
        // Callers must band-check first (MURK_BAND.Contains) — this is
        // pure arithmetic and mangles out-of-band input into a wrong but
        // valid-looking code.
        public static int CodeFrom(byte r, byte g, byte b) =>
            ((r - 40) << 8) | ((g - 32) << 4) | (b - 16);

        public bool TryDecode(byte r, byte g, byte b, out Entry entry)
        {
            entry = null;
            if (!MURK_BAND.Contains(new Vector3Int(r, g, b))) return false;
            return byCode.TryGetValue(CodeFrom(r, g, b), out entry);
        }
    }

    // The persistent slug <-> code registry (Library~/roll-codes.txt,
    // "SLUG = HEX" lines). Codes are ASSIGNED (next free in the murk
    // band), never derived from names — collisions are impossible by
    // construction and renames survive by editing the registry line.
    public static class RollCodeRegistry
    {
        public static string PathFor(string libDir) => Path.Combine(libDir, "roll-codes.txt");

        // Returns slug -> code. Callers needing a membership set derive it
        // where the need lives: new HashSet<int>(result.Values).
        public static Dictionary<string, int> Load(string registryPath)
        {
            var slugToCode = new Dictionary<string, int>();
            var seenCodes = new HashSet<int>();   // duplicate-line detection only
            if (File.Exists(registryPath))
                foreach (string line in File.ReadAllLines(registryPath))
                {
                    string[] parts = line.Split('=');
                    if (parts.Length != 2 || parts[0].Trim().StartsWith("#")) continue;
                    int rgb;
                    try { rgb = Convert.ToInt32(parts[1].Trim(), 16); } catch { continue; }
                    byte r = (byte)(rgb >> 16 & 0xFF);
                    byte g = (byte)(rgb >> 8 & 0xFF);
                    byte b = (byte)(rgb & 0xFF);
                    string slug = parts[0].Trim();
                    // hand-edited lines outside the murk band warn and skip
                    // — CodeFrom would silently mangle them into some OTHER
                    // valid code
                    if (!RollCodes.MURK_BAND.Contains(new Vector3Int(r, g, b)))
                    { Debug.LogWarning("[TextureRoller] registry: '" + slug + "' has out-of-band color " + parts[1].Trim() + "; line ignored"); continue; }
                    int code = RollCodes.CodeFrom(r, g, b);
                    if (!seenCodes.Add(code))
                    { Debug.LogWarning("[TextureRoller] registry: duplicate code for '" + slug + "' ignored (hand-edit?)"); continue; }
                    slugToCode[slug] = code;
                }
            return slugToCode;
        }

        public static void Save(string registryPath, RollCodes codes)
        {
            try
            {
                var sb = new StringBuilder("# roll-code registry: paint a decor block one of these hex colors\n# to roll the texture. Codes are permanent; edit only to migrate renames.\n");
                foreach (KeyValuePair<int, RollCodes.Entry> kv in codes.Entries)
                    sb.Append(kv.Value.slug).Append(" = ").Append(RollCodes.HexFor(kv.Key)).Append("\n");
                WriteGuard.WriteAllText(registryPath, sb.ToString());
                Debug.Log("[TextureRoller] registry updated: " + codes.Count + " codes -> Library~/roll-codes.txt");
            }
            catch (Exception e) { Debug.LogError("[TextureRoller] registry: " + e); }
        }
    }
}
