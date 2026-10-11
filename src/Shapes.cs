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
                        mask = mode == "mask" ? source.GetTexture("_TintMask") : null,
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
        Dictionary<VisualSM, ShapeInfo> map;

        public bool TryGet(VisualSM visual, out ShapeInfo shape)
        {
            Ensure();
            return map.TryGetValue(visual, out shape);
        }

        public void Invalidate() => map = null;

        void Ensure()
        {
            if (map != null) return;
            map = new Dictionary<VisualSM, ShapeInfo>();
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
