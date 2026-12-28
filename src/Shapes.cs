using System;
using System.Collections.Generic;
using System.IO;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // The rollable-shape map: which streaming visuals (VisualSM) have a
    // prepared re-UV'd mesh, plus lazy per-shape mesh + trim-material
    // loading. Owned by Mod; invalidated on world change so the map is
    // rebuilt from the next world's templates.
    public class Shapes
    {
        // shape whitelist: visualSM -> our mesh, built lazily on first roll
        // (bot.visualSM is only populated after prefab warmup, long after
        // our registration). Shapes without a prepared mesh simply don't
        // roll — the paint stays a normal murky tint instead of lying
        // about geometry.
        public class ShapeInfo
        {
            // one per submesh: how the convergence shader treats that part.
            // composite=false: fully paintable, plain texture material.
            // composite=true: per-pixel tint-mask compositing against the
            // part's vanilla atlas (mask == null means NO paintable pixels
            // — the runtime binds a black mask, pure vanilla albedo).
            public struct Part
            {
                public bool composite;
                public Texture atlas;
                public Texture mask;
                // vanilla specular truth (USE_SPECULAR_MAP branch of the
                // game's shader): un-painted dark zones must render with
                // the REAL spec map + color, or black beams lose their
                // gloss (matte) / gain a false sheen (constants)
                public Texture specMap;
                public Color specColor;
                public bool specMapOn;
                // params branch (ComputeFoundrySpecular): x specularFactor,
                // y smoothnessFactor, z targetSaturation, w spread
                public Vector4 specParams;
            }

            public string path;
            public string ident;
            public GameObject prefab;
            public Part[] parts;
            // per part: the prefab child the part was extracted from (the tag's
            // GO name; "" = any). The GameObject roll path hides exactly these
            // vanilla renderers and leaves anything the mesh doesn't cover.
            public string[] partSources;
            MaterialPropertyBlock[] blocks;

            // The vanilla atlas, mask and spec a composite part blends against
            // (null for plain parts). Identical for every block of this shape,
            // so one property block serves them all.
            public MaterialPropertyBlock BlockFor(int partIndex)
            {
                if (blocks == null) blocks = new MaterialPropertyBlock[parts.Length];
                Part part = parts[partIndex];
                if (!part.composite) return null;
                if (blocks[partIndex] == null)
                {
                    var block = new MaterialPropertyBlock();
                    if (part.atlas != null) block.SetTexture("_AtlasTex", part.atlas);
                    block.SetTexture("_TintMask", part.mask != null ? part.mask : Materials.BlackTex);
                    // vanilla spec truth for un-painted dark zones
                    block.SetFloat("_AtlasSpecOn", part.specMapOn ? 1f : 0f);
                    if (part.specMap != null) block.SetTexture("_AtlasSpec", part.specMap);
                    block.SetColor("_AtlasSpecColor", part.specColor);
                    block.SetVector("_AtlasSpecParams", part.specParams);
                    blocks[partIndex] = block;
                }
                return blocks[partIndex];
            }
            Mesh _mesh;
            public bool dead;
            public Mesh Mesh
            {
                get
                {
                    if (_mesh == null && !dead)
                    {
                        var tags = new List<string>();
                        _mesh = Meshes.LoadObjMesh(path, "troller_" + ident, tags);
                        if (_mesh == null || (parts = ResolveParts(tags)) == null)
                            dead = true;
                    }
                    return dead ? null : _mesh;
                }
            }

            // Tag grammar "<mode>:<GO>#<slot>" (shared with merge_shapes.py) resolves
            // the part's vanilla material off the prefab; unresolvable tags kill the
            // shape rather than mis-texturing it (docs/dives/16).
            Part[] ResolveParts(List<string> tags)
            {
                if (prefab == null) return null;
                MeshRenderer[] renderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
                var resolved = new Part[tags.Count];
                partSources = new string[tags.Count];
                for (int i = 0; i < tags.Count; i++)
                {
                    string tag = tags[i];
                    int colon = tag.IndexOf(':');
                    if (colon <= 0) return null;
                    string mode = tag.Substring(0, colon);
                    tag = tag.Substring(colon + 1);
                    int slot = 0;
                    int h = tag.LastIndexOf('#');
                    if (h >= 0)
                    {
                        int.TryParse(tag.Substring(h + 1), out slot);
                        tag = tag.Substring(0, h);
                    }
                    partSources[i] = tag;
                    if (mode == "paint" || Shapes.MaskDisabled(ident))
                    {
                        resolved[i] = new Part { composite = false };
                        continue;
                    }
                    Material source = null;
                    foreach (MeshRenderer r in renderers)
                        if (r.sharedMaterials.Length > slot &&
                            (tag.Length == 0 || r.gameObject.name == tag))
                        {
                            source = r.sharedMaterials[slot];
                            break;
                        }
                    if (source == null)
                    {
                        Debug.LogWarning("[TextureRoller] " + ident + ": no renderer for part tag '" + tags[i] + "'");
                        return null;
                    }
                    bool specOn = source.IsKeywordEnabled("USE_SPECULAR_MAP") &&
                                  source.HasProperty("_SpecGlossMap");
                    float SpecFloat(string prop, float def) =>
                        source.HasProperty(prop) ? source.GetFloat(prop) : def;
                    resolved[i] = new Part
                    {
                        composite = true,
                        atlas = source.GetTexture("_MainTex"),
                        // atlas-mode parts (near-black materials) get no
                        // mask: the runtime binds black = pure vanilla
                        mask = mode == "mask" ? CleanedMask(source.GetTexture("_TintMask")) : null,
                        specMapOn = specOn,
                        specMap = specOn ? source.GetTexture("_SpecGlossMap") : null,
                        specColor = source.HasProperty("_SpecColor") ? source.GetColor("_SpecColor") : Color.gray,
                        specParams = new Vector4(
                            SpecFloat("specularFactor", 0.5f),
                            SpecFloat("smoothnessFactor", 0.5f),
                            SpecFloat("targetSaturation", 0.5f),
                            SpecFloat("targetSaturationSpread", 0.5f)),
                    };
                }
                return resolved;
            }
        }
        // Vanilla tint masks carry the atlas's painted wear as small black
        // islands (scratches, chipped paint), so a composite part showed specks
        // of vanilla through our texture: orange-edged chips on window frames.
        // tools/clean_masks.py writes wear-free copies for the base building
        // sets to meshes/masks/<texture name>.png; when one exists it replaces
        // the vanilla mask. Loaded once per texture, compressed, CPU copy freed.
        // The shader samples the mask at LOD 0 only, so no mip chain.
        static readonly Dictionary<string, Texture> cleanedMasks = new Dictionary<string, Texture>();

        static Texture CleanedMask(Texture vanilla)
        {
            if (vanilla == null) return null;
            Texture cached;
            if (cleanedMasks.TryGetValue(vanilla.name, out cached)) return cached ?? vanilla;
            Texture result = null;
            string path = Path.Combine(Meshes.MESH_DIR, "masks", vanilla.name + ".png");
            if (File.Exists(path))
            {
                var tex = new Texture2D(2, 2, TextureFormat.RGB24, false, true);
                if (tex.LoadImage(File.ReadAllBytes(path)))
                {
                    tex.name = vanilla.name + " (cleaned)";
                    // CLAMP, not the vanilla repeat: the shader's one-texel
                    // erosion samples past a UV island edge, and a face mapped
                    // to the atlas's top row (the window edge piece's seam
                    // face, v = 0.9999) wrapped to the bottom row, which is
                    // black, showing a line of raw atlas down the seam. No
                    // mask-mode mesh uses UVs outside 0..1, so nothing relies
                    // on wrapping.
                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = vanilla.filterMode;
                    tex.Compress(true);
                    tex.Apply(false, true);
                    result = tex;
                    Debug.Log("[TextureRoller] using cleaned tint mask for " + vanilla.name);
                }
                else Debug.LogWarning("[TextureRoller] could not read cleaned mask " + path);
            }
            cleanedMasks[vanilla.name] = result;
            return result ?? vanilla;
        }

        Dictionary<VisualSM, ShapeInfo> map;
        // Rollable shapes the game renders as ordinary GameObjects: a template
        // only gets a VisualSM when its materials support FOUNDRY's instanced
        // shader (VisualSMProcessor), so e.g. the office wall plaque never has
        // one and never reaches the proxy setColor path. GoRoller serves these.
        Dictionary<string, ShapeInfo> goMap;

        public bool TryGet(VisualSM visual, out ShapeInfo shape)
        {
            Ensure();
            return map.TryGetValue(visual, out shape);
        }

        public bool TryGetGoShape(string ident, out ShapeInfo shape)
        {
            Ensure();
            shape = null;
            return ident != null && goMap.TryGetValue(ident, out shape);
        }

        public void Invalidate() { map = null; goMap = null; }

        void Ensure()
        {
            if (map != null) return;
            map = new Dictionary<VisualSM, ShapeInfo>();
            goMap = new Dictionary<string, ShapeInfo>();
            foreach (KeyValuePair<ulong, BuildableObjectTemplate> kv in ItemTemplateManager.getAllBuildableObjectTemplates())
            {
                BuildableObjectTemplate bot = kv.Value;
                if (bot == null || bot.visualSM == null || bot.identifier == null) continue;
                if (!IsRollableShape(bot.identifier)) continue;
                string p = Path.Combine(Meshes.MESH_DIR, bot.identifier + ".obj");
                if (!File.Exists(p)) continue;
                // mesh parsed lazily on this shape's first roll — parsing all
                // ~70 (some huge post-subdivision) caused a first-paint hitch
                map[bot.visualSM] = new ShapeInfo { path = p, ident = bot.identifier, prefab = bot.prefabOnDisk };
            }
            Debug.Log("[TextureRoller] shape map: " + map.Count + " rollable shapes");
            // diagnostic: a non-rollable template sharing a visualSM with a
            // mapped shape would roll into that shape when painted —
            // log any collision so the identifier gate's coverage is visible
            foreach (KeyValuePair<ulong, BuildableObjectTemplate> kv in ItemTemplateManager.getAllBuildableObjectTemplates())
            {
                BuildableObjectTemplate bot = kv.Value;
                if (bot == null || bot.visualSM == null || bot.identifier == null) continue;
                if (IsRollableShape(bot.identifier)) continue;
                ShapeInfo hit;
                if (map.TryGetValue(bot.visualSM, out hit))
                    Debug.LogWarning("[TextureRoller] visualSM COLLISION: " + bot.identifier + " shares " + hit.ident);
            }

            // diagnostic (plaque hunt): rollable templates that did NOT make it
            // into the map, with the reason. A rollable shape that paints into
            // murk instead of texturing is almost always unmapped right here
            // (null visualSM at build time, or no baked mesh at MESH_DIR).
            foreach (KeyValuePair<ulong, BuildableObjectTemplate> kv in ItemTemplateManager.getAllBuildableObjectTemplates())
            {
                BuildableObjectTemplate bot = kv.Value;
                if (bot == null || bot.identifier == null || !IsRollableShape(bot.identifier)) continue;
                if (bot.visualSM != null && map.ContainsKey(bot.visualSM)) continue;
                string goPath = Path.Combine(Meshes.MESH_DIR, bot.identifier + ".obj");
                if (bot.visualSM == null && bot.prefabOnDisk != null && File.Exists(goPath))
                {
                    goMap[bot.identifier] = new ShapeInfo { path = goPath, ident = bot.identifier, prefab = bot.prefabOnDisk };
                    Debug.Log("[TextureRoller] rollable as GameObject (no visualSM): " + bot.identifier);
                    continue;
                }
                string reason = bot.visualSM == null ? "null visualSM"
                    : !File.Exists(Path.Combine(Meshes.MESH_DIR, bot.identifier + ".obj")) ? "no mesh file"
                    : "not mapped (unexpected)";
                Debug.LogWarning("[TextureRoller] rollable but UNMAPPED: " + bot.identifier + " (" + reason + ")");
            }
        }

        // Buildable shape families the mod rolls: decor, stairs, and the
        // office-decor furniture set. All are paintable and share the
        // setColor/visualSM plumbing; a mesh must also exist (checked at
        // map build) for a shape to actually roll. Keep in sync with
        // tools/extract_meshes.py's _PATTERNS.
        public static bool IsRollableShape(string ident) =>
            ident != null &&
            (ident.StartsWith("_base_decor")
             || ident.StartsWith("_base_stairs")
             || ident.StartsWith("_base_office_decor")
             || ident.StartsWith("_base_railings"));

        // The tint mask composites our paint against the vanilla atlas — a
        // system built to preserve MEANINGFUL detail: window glass/frames, wall
        // panel lines, support-beam gloss, truss lattice, pillar/chimney/ac trim.
        // On the plain SOLID building blocks there's no such detail to keep; the
        // mask only bleeds generic vanilla scratch/scrape wear into our texture
        // and clashes (worst on slopes). WHICH families are full-painted is now
        // data, not code: MaskConfig reads mask.ini (per-family true/false), so
        // the undecided ones can be flipped without a rebuild. Default: only the
        // solid base blocks on. See MaskConfig for the family list and defaults.
        public static bool MaskDisabled(string ident) => MaskConfig.Disabled(ident);
    }
}
