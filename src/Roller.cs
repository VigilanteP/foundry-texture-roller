using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // The roll path: the setColor seam decides swallow-and-render vs vanilla
    // paint; owns the stand-in GameObjects (docs/dives/17, roll path).
    public class Roller
    {
        class Vis
        {
            public GameObject go;
            public int code;
        }

        readonly Dictionary<Vector3Int, Vis> visuals = new Dictionary<Vector3Int, Vis>();
        readonly RollCodes codes;
        readonly Shapes shapes;
        readonly VisualTracker tracker;

        // rate-limited roll logging: a lone roll logs instantly, but bulk
        // operations — shift-paint areas, stream-in of a big textured build
        // (2000+ events from one look at a pillar field) — collapse into one
        // summary line per 5s window instead of wrecking Player.log
        float lastRollLog;
        int suppressed;

        public Roller(RollCodes codes, Shapes shapes, VisualTracker tracker)
        {
            this.codes = codes;
            this.shapes = shapes;
            this.tracker = tracker;
        }

        void LogRoll(string msg)
        {
            float now = Time.realtimeSinceStartup;
            if (now - lastRollLog >= 5f)
            {
                Debug.Log("[TextureRoller] " + msg +
                    (suppressed > 0 ? " (+" + suppressed + " more in the last burst)" : ""));
                lastRollLog = now;
                suppressed = 0;
            }
            else suppressed++;
        }

        public void DestroyVisualByKey(Vector3Int key)
        {
            Vis vis;
            if (visuals.TryGetValue(key, out vis))
            {
                if (vis.go != null) UnityEngine.Object.Destroy(vis.go);
                visuals.Remove(key);
            }
        }

        public void Reset()
        {
            foreach (Vis vis in visuals.Values)
                if (vis.go != null) UnityEngine.Object.Destroy(vis.go);
            visuals.Clear();
        }

        // proxy = the streaming proxy whose setColor is being called;
        // red/green/blue = the tint about to be applied — OUR signal
        // channel when they decode to a roll code. Return false = swallow
        // the vanilla tint (we rendered instead); true = vanilla paints.
        public bool OnSetColor(ref BuildableObjectProxy proxy, byte red, byte green, byte blue)
        {
            VisualSMI smi = proxy.smi;
            if (smi == null || codes.Count == 0) return true;
            RollCodes.Entry e;
            bool valid = codes.TryDecode(red, green, blue, out e);
            var m = (Matrix4x4)AccessTools.Field(typeof(VisualSMI), "matrix").GetValue(smi);
            Vector4 pos = m.GetColumn(3);
            Vector3Int key = VisualTracker.KeyFor(pos);
            tracker.RecordColor(key, new Color32(red, green, blue, 255));
            // Identifier gate: visualSM assets are shared across templates, so known
            // non-decor never rolls and neons swallow texture codes entirely
            // (docs/dives/22). Unknown identifiers fall through to the shape gate.
            string ident;
            if (tracker.TryGetIdent(key, out ident) && !ident.StartsWith("_base_decor"))
                return !(valid && ident.StartsWith("_base_neon"));
            Shapes.ShapeInfo shape = null;
            if (valid)
            {
                if (proxy.template == null ||
                    !shapes.TryGet(proxy.template.visualSM, out shape) ||
                    shape.Mesh == null)
                    return true;   // shape not rollable: normal paint applies
            }
            Vis vis;
            visuals.TryGetValue(key, out vis);
            if (valid)
            {
                int code = RollCodes.CodeFrom(red, green, blue);
                if (vis == null || vis.go == null)
                {
                    vis = new Vis { code = -1, go = new GameObject("troller_roll") };
                    vis.go.transform.position = pos;
                    vis.go.transform.rotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                    vis.go.AddComponent<MeshFilter>().sharedMesh = shape.Mesh;
                    vis.go.AddComponent<MeshRenderer>();
                    visuals[key] = vis;
                }
                if (vis.code != code)
                {
                    MeshRenderer mr = vis.go.GetComponent<MeshRenderer>();
                    // materials.Length must equal subMeshCount (surplus repaints the last
                    // submesh). Composite parts share ONE masked material per texture;
                    // per-part atlas/mask/spec ride per-submesh MPBs (docs/dives/11).
                    var mats = new Material[shape.parts.Length];
                    for (int i = 0; i < shape.parts.Length; i++)
                        mats[i] = shape.parts[i].composite ? e.MaskedMat : e.mat;
                    // materials FIRST: SetPropertyBlock(block, i) validates i
                    // against the renderer's CURRENT materials array — blocks
                    // assigned before it grows log "index out of range" (which
                    // also arms the game's disable-your-mods boot warning)
                    mr.sharedMaterials = mats;
                    for (int i = 0; i < shape.parts.Length; i++)
                    {
                        Shapes.ShapeInfo.Part part = shape.parts[i];
                        if (!part.composite) continue;
                        var block = new MaterialPropertyBlock();
                        if (part.atlas != null) block.SetTexture("_AtlasTex", part.atlas);
                        block.SetTexture("_TintMask", part.mask != null ? part.mask : Materials.BlackTex);
                        // vanilla spec truth for un-painted dark zones
                        block.SetFloat("_AtlasSpecOn", part.specMapOn ? 1f : 0f);
                        if (part.specMap != null) block.SetTexture("_AtlasSpec", part.specMap);
                        block.SetColor("_AtlasSpecColor", part.specColor);
                        block.SetVector("_AtlasSpecParams", part.specParams);
                        mr.SetPropertyBlock(block, i);
                    }
                    vis.code = code;
                    LogRoll("rolled " + e.slug + " as " + shape.ident + " @" + pos);
                }
                smi.SetIsEnabled(false);
                return false;
            }
            if (vis != null)
            {
                if (vis.go != null) UnityEngine.Object.Destroy(vis.go);
                visuals.Remove(key);
                smi.SetIsEnabled(true);
                LogRoll("unrolled @" + pos);
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(BuildableObjectProxy), "setColor")]
    static class Patch_SetColor
    {
        static bool Prefix(ref BuildableObjectProxy __instance, byte red, byte green, byte blue)
        {
            try
            {
                Mod mod = Mod.Instance;
                return mod == null || mod.Roller.OnSetColor(ref __instance, red, green, blue);
            }
            catch (Exception e) { LogOnce.Error("roll", e); return true; }
        }
    }

    [HarmonyPatch(typeof(StreamingBuildingProxySystem), "StreamIn")]
    static class Patch_StreamIn
    {
        static void Prefix(ref PollEventData_MachineVisibilityOn evt)
        {
            try { Mod.Instance?.Tracker.OnStreamIn(ref evt); }
            catch (Exception e) { LogOnce.Error("stream-in", e); }
        }
    }

    // Rolled visuals die with their proxy: StreamOut fires on visibility
    // loss AND on demolition — without this, a demolished rolled block
    // leaves a ghost mesh (entity gone, visual immortal). Stream-in
    // recreates from the persisted color, so nothing is lost.
    [HarmonyPatch(typeof(StreamingBuildingProxySystem), "StreamOut")]
    static class Patch_StreamOut
    {
        static void Prefix(ref PollEventData_MachineVisibilityOff evt)
        {
            try { Mod.Instance?.OnStreamOut(evt.entityId); }
            catch (Exception e) { LogOnce.Error("stream-out", e); }
        }
    }
}
