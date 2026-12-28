// Scans the Library~ directory convention into a flat model; pure C# +
// System.IO (offline-testable). Convention and config semantics:
// docs/dives/20-config-formats.md; pipeline context: docs/dives/17.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TextureRoller
{
    // A Library is the RESULT of one Scan — a snapshot, not a live handle
    // on the folder; rescan to refresh. Construction only via Scan.
    public class Library
    {
        Library() { }

        public List<Texture> textures = new List<Texture>();
        public List<string> errors = new List<string>();
        public List<string> warnings = new List<string>();

        public class Settings
        {
            public float bump = 1.0f;
            public float parallax = 0.05f;   // <= 0 disables
            public int resolution = 512;     // max texture size; larger sources are
                                             // downscaled at cache time (0 = off,
                                             // floor 128 — below that nothing reads)
            public float metallic = 0f;
            public float metallicCap = 1f;      // artistic ceiling min()'d over the
                                                // artistic ceiling min()'d over final metalness (docs/dives/04);
                                                // 1 = off
            public float emissive = 0f;         // > 0: surface glows (HDR intensity;
                                                // mask from Minecraft _s alpha if authored,
                                                // else synthesized from albedo luminance)
            public float ao = 1f;               // ambient-occlusion strength multiplied
                                                // into the albedo bake (0 = ignore the
                                                // AO map, 1 = full crevice shading)
            public float span = 0f;             // > 0: WORLD-ANCHORED sampling, this many
                                                // > 0: world-anchored, meters per repeat; 0 = per-block phase.
                                                // Clamped to what the source pixels afford (ClampSpanToDensity).

            public Settings Clone() => (Settings)MemberwiseClone();

            // Overlay one parsed config layer; the cascade calls this per layer
            // (root -> category -> [slug]). sourceLabel prefixes every warning.
            public void ApplyOverrides(Dictionary<string, string> configEntries, List<string> warnings, string sourceLabel)
            {
                foreach (KeyValuePair<string, string> pair in configEntries)
                {
                    string value = pair.Value.Trim();
                    switch (pair.Key)
                    {
                        case "bump": bump = ParseFloat(value, bump, warnings, sourceLabel, "bump"); break;
                        case "parallax":
                            parallax = value.Equals("off", StringComparison.OrdinalIgnoreCase)
                                ? 0f : ParseFloat(value, parallax, warnings, sourceLabel, "parallax");
                            break;
                        case "metallic": metallic = ParseFloat(value, metallic, warnings, sourceLabel, "metallic"); break;
                        case "metallic_cap":
                            metallicCap = value.Equals("off", StringComparison.OrdinalIgnoreCase)
                                ? 1f : ParseFloat(value, metallicCap, warnings, sourceLabel, "metallic_cap");
                            metallicCap = metallicCap < 0f ? 0f : (metallicCap > 1f ? 1f : metallicCap);
                            break;
                        case "resolution":
                            if (value.Equals("off", StringComparison.OrdinalIgnoreCase)) resolution = 0;
                            else if (int.TryParse(value, out int res))
                            {
                                if (res != 0 && res < 128)
                                {
                                    warnings.Add($"{sourceLabel}: resolution {res} below the 128 floor; using 128");
                                    res = 128;
                                }
                                resolution = res;
                            }
                            else warnings.Add($"{sourceLabel}: 'resolution = {value}' is not a number; ignored");
                            break;
                        case "emissive": emissive = ParseFloat(value, emissive, warnings, sourceLabel, "emissive"); break;
                        case "span":
                            span = value.Equals("off", StringComparison.OrdinalIgnoreCase)
                                ? 0f : ParseFloat(value, span, warnings, sourceLabel, "span");
                            if (span < 0f) span = 0f;
                            break;
                        case "ao":
                            ao = value.Equals("off", StringComparison.OrdinalIgnoreCase)
                                ? 0f : ParseFloat(value, ao, warnings, sourceLabel, "ao");
                            ao = ao < 0f ? 0f : (ao > 1f ? 1f : ao);
                            break;
                        case "name": break;   // handled by the scanner
                        default: warnings.Add($"{sourceLabel}: unknown config key '{pair.Key}' ignored"); break;
                    }
                }
            }

            static float ParseFloat(string value, float fallback, List<string> warnings, string sourceLabel, string key)
            {
                if (float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)) return parsed;
                warnings.Add($"{sourceLabel}: '{key} = {value}' is not a number; ignored");
                return fallback;
            }
        }

        // File-layout convention: Standard (self-describing map families) vs
        // Minecraft (labpbr packed _n/_s sidecars) — docs/dives/20.
        public enum Dialect
        {
            Standard,
            Minecraft,
        }

        public class Texture
        {
            public string slug;
            public string displayName;
            public string category;     // palette tab label (owning directory's display name)
            public Dialect dialect;
            public string albedoPath;
            public string normalPath;   // may be null
            public string specPath;     // may be null (Minecraft dialect only)
                                        // Standard-dialect maps below: metalness stays
                                        // continuous here (no labpbr 230-threshold).
            public bool normalIsDX;     // only a DirectX-convention normal exists:
                                        // green channel is flipped at cache time
            public string roughnessPath;
            public string metalnessPath;
            public string displacementPath;
            public string emissionPath;
            public string aoPath;          // ambient occlusion: multiplied into the
                                           // albedo bake (photoscan albedos are de-lit;
                                           // the crevice shading lives in this map)
            public Settings settings;
            public DateTime sourceStamp;   // newest of albedo/companions/configs
            // manifest-backed texture (packaged installs): no sources on
            // disk, maps come prebaked from the shipped bake; never
            // processed, never staleness-checked (see Manifest.Merge)
            public bool prebaked;
            // palette slot: manifest order for shipped textures (adopted
            // by a superseding source-backed texture); scan-order textures
            // keep MaxValue and sort after, in scan order (stable sort)
            public int paletteOrder = int.MaxValue;
        }

        // Every map kind the standard dialect names — parsed honestly even
        // when unused; whether a kind feeds the material pipeline is
        // BuildStandardTexture's decision (it reads the kinds it wants).
        public enum StandardMapKind
        {
            Color,
            NormalGL,
            NormalDX,
            Normal,
            Roughness,
            Metalness,
            Displacement,
            Emission,
            AmbientOcclusion,   // multiplied into the albedo bake (see Texture.aoPath)
            Opacity,            // claimed, unread
        }

        public readonly struct StandardMap
        {
            public readonly StandardMapKind Kind;
            public readonly string Stem;   // family key: everything before the suffix

            public StandardMap(StandardMapKind kind, string stem)
            {
                Kind = kind;
                Stem = stem;
            }
        }

        // Diagnostics are collected on the model rather than logged in place:
        // this file is Unity-free (testable offline), warnings must not stop
        // the scan, and the consumer needs the complete picture — errors gate
        // registration, warnings get logged in one pass.
        public static Library Scan(string rootPath)
        {
            var library = new Library();
            if (!Directory.Exists(rootPath))
            {
                library.errors.Add($"library folder not found: {rootPath}");
                return library;
            }

            string rootIniPath = Path.Combine(rootPath, "config.ini");
            Dictionary<string, Dictionary<string, string>> rootIni = ParseIni(rootIniPath);
            var defaults = new Settings();
            if (rootIni.TryGetValue("", out Dictionary<string, string> rootTop))
                defaults.ApplyOverrides(rootTop, library.warnings, "config.ini");
            DateTime rootStamp = FileStamp(rootIniPath);

            // slug -> owning category label, maintained incrementally: texture
            // slugs key the roll-code registry and the cache filenames, so one
            // slug in two places would be one texture with two identities —
            // hard error, and the message names both offenders.
            var slugOwners = new Dictionary<string, string>();
            var categorySlugs = new HashSet<string>();
            foreach (string dir in Directory.GetDirectories(rootPath)
                         .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            {
                string dirName = Path.GetFileName(dir);
                if (dirName.StartsWith(".")) continue;

                List<Texture> textures = ScanCategoryDirectory(dir, dirName, defaults, rootStamp, library.warnings);
                if (textures.Count == 0) continue;
                if (!categorySlugs.Add(Slugify(StripOrderPrefix(dirName))))
                    library.warnings.Add($"duplicate category name ('{dirName}') — merging into one palette tab");

                foreach (Texture texture in textures)
                {
                    if (slugOwners.TryGetValue(texture.slug, out string owner))
                    {
                        library.errors.Add($"texture slug collision: '{texture.slug}' in both '{owner}' and '{texture.category}' — rename or remove one (slugs key roll codes and the texture cache)");
                        continue;
                    }
                    slugOwners[texture.slug] = texture.category;
                    library.textures.Add(texture);
                }
            }

            if (library.textures.Count == 0)
                library.errors.Add($"no textures found in {rootPath} — expected one subdirectory per category");
            ApplyDisplayNames(library, Path.Combine(rootPath, NAMES_FILE));
            return library;
        }

        // Palette labels, separate from slugs. names.ini maps [slug] -> name =
        // label. A texture keeps its source filename (provenance, and the slug
        // that keys roll codes, the cache and favorites); only the label under
        // its swatch changes. Deliberately its own file and deliberately NOT
        // folded into any texture's sourceStamp: renaming must never re-bake,
        // and a config.ini edit would mark a whole tab stale. Display names are
        // not part of saves, so they stay free to change after release.
        public const string NAMES_FILE = "names.ini";

        static void ApplyDisplayNames(Library library, string namesPath)
        {
            Dictionary<string, Dictionary<string, string>> names = ParseIni(namesPath);
            var bySlug = new Dictionary<string, Texture>();
            foreach (Texture texture in library.textures) bySlug[texture.slug] = texture;
            foreach (KeyValuePair<string, Dictionary<string, string>> section in names)
            {
                if (section.Key.Length == 0) continue;
                if (!bySlug.TryGetValue(section.Key, out Texture texture))
                {
                    library.warnings.Add($"{NAMES_FILE}: [{section.Key}] matches no texture; ignored");
                    continue;
                }
                if (section.Value.TryGetValue("name", out string label) && label.Trim().Length > 0)
                    texture.displayName = label.Trim();
            }
        }

        // Everything a category scan shares across both dialect builders: the
        // cascade-resolved settings, the category's parsed config, the newest
        // config stamp, and the slug set enforcing per-category uniqueness.
        class CategoryContext
        {
            public string dirName;
            public string category;
            public Settings settings;
            public DateTime stamp;
            public Dictionary<string, Dictionary<string, string>> ini;
            public HashSet<string> slugs = new HashSet<string>();
            public List<string> warnings;
        }

        // One category directory's pngs, classified by dialect. File ownership
        // is fully decided here — the builders never re-derive it.
        class DialectSplit
        {
            public Dictionary<string, Dictionary<StandardMapKind, string>> standardFamilies =
                new Dictionary<string, Dictionary<StandardMapKind, string>>(StringComparer.OrdinalIgnoreCase);
            public List<string> minecraftAlbedos = new List<string>();
            public HashSet<string> minecraftSidecars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        // defaults: the settings CASCADE parent (root config.ini already
        // applied) — cloned per category, then per texture, so overrides layer
        // root -> category dir -> [texture] section without mutating the parent.
        // rootStamp: newest root-config mtime; folded into every texture's
        // sourceStamp so a root config edit invalidates the whole cache.
        static List<Texture> ScanCategoryDirectory(string dir, string dirName, Settings defaults,
                                                   DateTime rootStamp, List<string> warnings)
        {
            string iniPath = Path.Combine(dir, "config.ini");
            Dictionary<string, Dictionary<string, string>> ini = ParseIni(iniPath);
            ini.TryGetValue("", out Dictionary<string, string> top);
            top = top ?? new Dictionary<string, string>();

            Settings categorySettings = defaults.Clone();
            categorySettings.ApplyOverrides(top, warnings, $"{dirName}/config.ini");

            var context = new CategoryContext
            {
                dirName = dirName,
                category = top.TryGetValue("name", out string nameOverride) ? nameOverride.Trim() : StripOrderPrefix(dirName),
                settings = categorySettings,
                stamp = Max(rootStamp, FileStamp(iniPath)),
                ini = ini,
                warnings = warnings,
            };

            List<string> pngs = Directory.GetFiles(dir, "*.png")
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
            DialectSplit split = SplitByDialect(pngs);

            // standard families build first so they win slug collisions
            // against a stray Minecraft-dialect file of the same name
            var textures = new List<Texture>();
            foreach (KeyValuePair<string, Dictionary<StandardMapKind, string>> pair in split.standardFamilies.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                Texture texture = BuildStandardTexture(context, pair.Key, pair.Value);
                if (texture != null) textures.Add(texture);
            }

            var consumedSidecars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string albedo in split.minecraftAlbedos)
            {
                Texture texture = BuildMinecraftTexture(context, dir, albedo, consumedSidecars);
                if (texture != null) textures.Add(texture);
            }

            foreach (string sidecar in split.minecraftSidecars)
                if (!consumedSidecars.Contains(sidecar))
                    warnings.Add($"{dirName}: sidecar map '{Path.GetFileName(sidecar)}' has no matching albedo");

            // the documented invariant — texture order = alphanumeric filename
            // sort — must hold across dialects too, so the per-dialect build
            // groups are re-interleaved by albedo filename
            textures.Sort((a, b) => string.Compare(
                Path.GetFileName(a.albedoPath), Path.GetFileName(b.albedoPath), StringComparison.OrdinalIgnoreCase));

            if (textures.Count == 0)
                warnings.Add($"{dirName}: no textures found; category skipped");
            return textures;
        }

        // Split by ORIGIN. Two passes: a bare ambientCG preview image is only
        // recognizable once its _Color family exists — otherwise it would
        // register as a Minecraft-dialect albedo of the same material.
        static DialectSplit SplitByDialect(List<string> pngs)
        {
            var split = new DialectSplit();
            var standardFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in pngs)
            {
                string baseName = Path.GetFileNameWithoutExtension(file);
                StandardMap? classified = ClassifyStandardMap(baseName);
                if (classified != null)
                {
                    if (!split.standardFamilies.TryGetValue(classified.Value.Stem, out Dictionary<StandardMapKind, string> family))
                        split.standardFamilies[classified.Value.Stem] = family = new Dictionary<StandardMapKind, string>();
                    family[classified.Value.Kind] = file;
                    standardFiles.Add(file);
                }
                else if (baseName.EndsWith("_n", StringComparison.OrdinalIgnoreCase) ||
                         baseName.EndsWith("_s", StringComparison.OrdinalIgnoreCase))
                    split.minecraftSidecars.Add(file);
            }

            var stdBaseNames = new HashSet<string>(
                split.standardFamilies.Keys.Select(CleanStdBase), StringComparer.OrdinalIgnoreCase);
            foreach (string file in pngs)
            {
                if (standardFiles.Contains(file) || split.minecraftSidecars.Contains(file)) continue;
                // the excluded remainder is a standard set's preview image —
                // it belongs to no dialect and is deliberately dropped
                if (!stdBaseNames.Contains(CleanStdBase(Path.GetFileNameWithoutExtension(file))))
                    split.minecraftAlbedos.Add(file);
            }
            return split;
        }

        // One standard-dialect family -> a Texture, or null (warned) when the
        // family lacks its _Color map or its name is unusable/colliding.
        static Texture BuildStandardTexture(CategoryContext context, string familyStem, Dictionary<StandardMapKind, string> family)
        {
            if (!family.TryGetValue(StandardMapKind.Color, out string colorPath))
            {
                context.warnings.Add($"{context.dirName}: standard PBR set '{familyStem}' has no _Color map; skipped");
                return null;
            }
            string cleanBase = StripOrderPrefix(CleanStdBase(familyStem));
            string slug = Slugify(cleanBase);
            if (slug.Length == 0 || !context.slugs.Add(slug))
            {
                context.warnings.Add($"{context.dirName}: standard set '{familyStem}' name unusable or colliding; skipped");
                return null;
            }
            family.TryGetValue(StandardMapKind.NormalGL, out string normalGl);
            family.TryGetValue(StandardMapKind.Normal, out string normalPlain);
            family.TryGetValue(StandardMapKind.NormalDX, out string normalDx);
            var texture = new Texture
            {
                slug = slug,
                displayName = Prettify(cleanBase),
                category = context.category,
                dialect = Dialect.Standard,
                albedoPath = colorPath,
                normalPath = normalGl ?? normalPlain ?? normalDx,
                normalIsDX = normalGl == null && normalPlain == null && normalDx != null,
                roughnessPath = family.TryGetValue(StandardMapKind.Roughness, out string roughness) ? roughness : null,
                metalnessPath = family.TryGetValue(StandardMapKind.Metalness, out string metalness) ? metalness : null,
                displacementPath = family.TryGetValue(StandardMapKind.Displacement, out string displacement) ? displacement : null,
                emissionPath = family.TryGetValue(StandardMapKind.Emission, out string emission) ? emission : null,
                aoPath = family.TryGetValue(StandardMapKind.AmbientOcclusion, out string ao) ? ao : null,
                settings = context.settings.Clone(),
            };
            if (context.ini.TryGetValue(slug, out Dictionary<string, string> section))
                texture.settings.ApplyOverrides(section, context.warnings, $"{context.dirName}/config.ini [{slug}]");
            // an authored emission map should glow without requiring a
            // config line; explicit config still overrides
            if (texture.emissionPath != null && texture.settings.emissive <= 0f)
                texture.settings.emissive = 1f;
            ClampSpanToDensity(texture, context.warnings);
            texture.sourceStamp = Max(context.stamp, FileStamp(texture.albedoPath), FileStamp(texture.normalPath),
                Max(FileStamp(texture.roughnessPath), FileStamp(texture.metalnessPath),
                    Max(FileStamp(texture.displacementPath), FileStamp(texture.emissionPath), FileStamp(texture.aoPath))));
            return texture;
        }

        // One Minecraft-dialect albedo -> a Texture, or null (warned) when no
        // name can be derived or the slug collides. Claims both candidate
        // sidecar paths into consumedSidecars whether they exist or not —
        // orphan detection only ever looks up files that do exist.
        static Texture BuildMinecraftTexture(CategoryContext context, string dir, string albedo, HashSet<string> consumedSidecars)
        {
            string baseName = Path.GetFileNameWithoutExtension(albedo);
            string strippedName = StripOrderPrefix(baseName);
            string slug = Slugify(strippedName);
            if (slug.Length == 0)
            {
                context.warnings.Add($"{context.dirName}: cannot derive a name from '{Path.GetFileName(albedo)}'; skipped");
                return null;
            }
            if (!context.slugs.Add(slug))
            {
                context.warnings.Add($"{context.dirName}: texture slug collision '{slug}' (from '{Path.GetFileName(albedo)}'); skipped");
                return null;
            }

            string normal = Path.Combine(dir, baseName + "_n.png");
            string spec = Path.Combine(dir, baseName + "_s.png");
            consumedSidecars.Add(normal);
            consumedSidecars.Add(spec);
            var texture = new Texture
            {
                slug = slug,
                displayName = Prettify(strippedName),
                category = context.category,
                dialect = Dialect.Minecraft,
                albedoPath = albedo,
                normalPath = File.Exists(normal) ? normal : null,
                specPath = File.Exists(spec) ? spec : null,
                settings = context.settings.Clone(),
            };
            if (context.ini.TryGetValue(slug, out Dictionary<string, string> section))
                texture.settings.ApplyOverrides(section, context.warnings, $"{context.dirName}/config.ini [{slug}]");
            ClampSpanToDensity(texture, context.warnings);
            texture.sourceStamp = Max(context.stamp, FileStamp(albedo), FileStamp(texture.normalPath), FileStamp(texture.specPath));
            return texture;
        }

        // ---------- text helpers ----------

        public static string Slugify(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant())
                sb.Append(char.IsLetterOrDigit(c) ? c : '_');
            return Regex.Replace(sb.ToString(), "_+", "_").Trim('_');
        }

        public static string StripOrderPrefix(string s) =>
            Regex.Replace(s, @"^\s*\d+[\s._-]*", "").Trim();

        public static string Prettify(string s)
        {
            string spaced = Regex.Replace(s, "[_-]+", " ").Trim();
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(spaced.ToLowerInvariant());
        }

        // ---------- ini ----------

        // Sections keyed by slugified section name; top-level keys under "".
        // Also reused by PaletteUI for palette-ui.ini (sectionless key=value).
        public static Dictionary<string, Dictionary<string, string>> ParseIni(string path)
        {
            var result = new Dictionary<string, Dictionary<string, string>> { [""] = new Dictionary<string, string>() };
            if (!File.Exists(path)) return result;
            Dictionary<string, string> current = result[""];
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    string section = Slugify(line.Substring(1, line.Length - 2));
                    if (!result.TryGetValue(section, out current))
                        result[section] = current = new Dictionary<string, string>();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                current[line.Substring(0, eq).Trim().ToLowerInvariant()] = line.Substring(eq + 1).Trim();
            }
            return result;
        }

        // ---------- misc ----------

        // baseName: filename without extension ("MetalPlates006_2K-PNG_Color").
        // Returns the (Kind, Stem) pair parsed out of it for standard-dialect
        // naming, or null when the name isn't standard naming — which is the
        // expected outcome for every Minecraft-dialect file and routes it onward.
        static StandardMap? ClassifyStandardMap(string baseName)
        {
            int underscore = baseName.LastIndexOf('_');
            if (underscore <= 0) return null;
            StandardMapKind? kind = baseName.Substring(underscore + 1).ToLowerInvariant() switch
            {
                "color" or "albedo" or "basecolor" => StandardMapKind.Color,
                "normalgl" => StandardMapKind.NormalGL,
                "normaldx" => StandardMapKind.NormalDX,
                "normal" => StandardMapKind.Normal,
                "roughness" => StandardMapKind.Roughness,
                "metalness" or "metallic" => StandardMapKind.Metalness,
                "displacement" or "height" => StandardMapKind.Displacement,
                "emission" or "emissive" => StandardMapKind.Emission,
                "ambientocclusion" or "ao" => StandardMapKind.AmbientOcclusion,
                "opacity" => StandardMapKind.Opacity,
                _ => null,
            };
            if (kind == null) return null;
            return new StandardMap(kind.Value, baseName.Substring(0, underscore));
        }

        // strip resolution/format markers so "MetalPlates006_2K-PNG" and the
        // "MetalPlates006" preview image resolve to the same identity
        static string CleanStdBase(string s) =>
            Regex.Replace(s, @"[-_](\d+K)([-_](PNG|JPG))?$", "", RegexOptions.IgnoreCase);

        static DateTime FileStamp(string path) =>
            path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

        // longest edge of a PNG, from the IHDR header (bytes 16-23:
        // big-endian width, height). Pure System.IO on purpose — the span
        // clamp below runs in the offline harness too. 0 = unreadable.
        static int PngMaxDim(string path)
        {
            try
            {
                using (FileStream fs = File.OpenRead(path))
                {
                    byte[] header = new byte[24];
                    if (fs.Read(header, 0, 24) < 24) return 0;
                    int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
                    int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
                    return Math.Max(width, height);
                }
            }
            catch (Exception) { return 0; }
        }

        // Density floor: span beyond sourceRes/resolution would bake below the
        // configured px/m. WARNS when it bites — a silent clamp reads as "the
        // span config didn't work" (the 97-texture lesson, docs/dives/17).
        static void ClampSpanToDensity(Texture texture, List<string> warnings)
        {
            if (texture.settings.span <= 0f) return;
            int sourceMax = PngMaxDim(texture.albedoPath);
            if (sourceMax <= 0) return;
            float floor = texture.settings.resolution > 0 ? texture.settings.resolution : 512f;
            float maxSpan = sourceMax / floor;
            if (texture.settings.span > maxSpan)
            {
                warnings.Add($"{texture.slug}: span {texture.settings.span:0.##} needs a " +
                    $"{(int)Math.Ceiling(texture.settings.span * floor)}px source at {floor:0}px/m " +
                    $"but the albedo is {sourceMax}px — clamped to {maxSpan:0.##} " +
                    "(reimport at higher resolution, or lower the span/resolution config)");
                texture.settings.span = maxSpan;
            }
        }

        static DateTime Max(params DateTime[] times) => times.Max();
    }
}
