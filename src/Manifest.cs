// The shipped-bake manifest: what Library.Scan would have derived from
// source PNGs, for installs that ship only the prebaked dds cache
// (Library~ sources live in the GitHub repo instead — see the release
// checklist in PLAN.md). Written offline by tools/prebake from the dev
// library + registry; read at boot and merged into the scanned model.
// Unity-free on purpose: shared source with the offline generator.
//
// Format (Library.ParseIni dialect):
//   format = <cache FORMAT_VERSION the bake was made with>
//   [slug]
//   display/category = strings, code = registry index (decimal),
//   order = palette order, span/bump/parallax/metallic_cap/emissive
//   = the settings the runtime needs without sources (bake-only keys
//   like resolution/ao are already spent).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace TextureRoller
{
    public static class Manifest
    {
        public const string FILE = "manifest.ini";

        // The single source of the cache format version (TextureCache
        // aliases it): lives here so the Unity-free offline generator and
        // the runtime can never disagree.
        public const int FORMAT = 5;

        // Merge the manifest at path into a scanned library: adds a
        // prebaked Texture per section whose slug no source-backed texture
        // claims (a source appearing for a shipped slug SUPERSEDES the
        // manifest entry — the user converted it to source-backed), adopts
        // the manifest's palette order onto superseding textures, and
        // returns every slug -> code so shipped codes stay STABLE across
        // installs (codes are painted colors in saved worlds). Returns the
        // manifest's format version, 0 when unreadable.
        public static int Merge(Library library, string path, Dictionary<string, int> codesBySlug)
        {
            Dictionary<string, Dictionary<string, string>> ini = Library.ParseIni(path);
            int format = 0;
            Dictionary<string, string> top;
            if (ini.TryGetValue("", out top) && top.TryGetValue("format", out string formatRaw))
                int.TryParse(formatRaw, out format);

            var bySlug = new Dictionary<string, Library.Texture>();
            foreach (Library.Texture t in library.textures) bySlug[t.slug] = t;

            var added = new List<Library.Texture>();
            foreach (KeyValuePair<string, Dictionary<string, string>> section in ini)
            {
                if (section.Key.Length == 0) continue;
                string slug = section.Key;
                Dictionary<string, string> e = section.Value;

                int code;
                if (e.TryGetValue("code", out string codeRaw) && int.TryParse(codeRaw, out code))
                    codesBySlug[slug] = code;

                int order = int.MaxValue;
                if (e.TryGetValue("order", out string orderRaw)) int.TryParse(orderRaw, out order);

                Library.Texture existing;
                if (bySlug.TryGetValue(slug, out existing))
                {
                    existing.paletteOrder = order;   // superseded: keep its palette slot
                    continue;
                }

                var settings = new Library.Settings
                {
                    span = FloatOf(e, "span", 0f),
                    bump = FloatOf(e, "bump", 1f),
                    parallax = FloatOf(e, "parallax", 0f),
                    metallicCap = FloatOf(e, "metallic_cap", 1f),
                    emissive = FloatOf(e, "emissive", 0f),
                };
                added.Add(new Library.Texture
                {
                    slug = slug,
                    displayName = e.TryGetValue("display", out string display) ? display : slug,
                    category = e.TryGetValue("category", out string category) ? category : "Textures",
                    prebaked = true,
                    paletteOrder = order,
                    settings = settings,
                });
            }
            library.textures.AddRange(added);
            return format;
        }

        static float FloatOf(Dictionary<string, string> entries, string key, float fallback)
        {
            string raw;
            if (!entries.TryGetValue(key, out raw)) return fallback;
            float parsed;
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                ? parsed : fallback;
        }
    }
}
