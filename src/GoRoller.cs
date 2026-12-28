using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // The roll path for shapes the game renders as ordinary GameObjects.
    // A template only gets a VisualSM (and a streaming proxy, and so a call
    // through Patch_SetColor) when its materials support FOUNDRY's instanced
    // shader; the office wall plaque's don't, so its paint never reaches the
    // Roller and a roll code showed up as raw murk tint. Every paint of a
    // GameObject-rendered buildable, live or on stream-in, goes through
    // ColorManager.updateColor (ColorToolHH, the streaming colour event, and
    // BuildableObjectGO.init all call it), so that is the seam here.
    //
    // The stand-in is a CHILD of the buildable's GameObject at identity: it
    // moves, hides and dies with its owner for free, and a pooled GO that is
    // reused gets re-evaluated by the init-time updateColor call.
    public static class GoRoller
    {
        const string STANDIN = "troller_roll";

        // renderers the stand-in hid, per owner, so an unroll restores exactly them
        static readonly Dictionary<int, List<MeshRenderer>> hidden = new Dictionary<int, List<MeshRenderer>>();

        // true = let vanilla tint run; false = we rendered, swallow it
        public static bool OnUpdateColor(ColorManager cm, VisualSMI smi, Color color)
        {
            Mod mod = Mod.Instance;
            if (mod == null || smi != null || cm.colorMeshRenderers == null) return true;
            BuildableObjectGO owner = null;
            foreach (MeshRenderer r in cm.colorMeshRenderers)
                if (r != null && (owner = r.GetComponentInParent<BuildableObjectGO>()) != null) break;
            if (owner == null || owner.template == null || owner.template.visualSM != null) return true;
            Shapes.ShapeInfo shape;
            if (!mod.Shapes.TryGetGoShape(owner.template.identifier, out shape)) return true;

            byte red = Byte(color.r), green = Byte(color.g), blue = Byte(color.b);
            RollCodes.Entry e;
            Transform existing = owner.transform.Find(STANDIN);
            if (!mod.Codes.TryDecode(red, green, blue, out e) || shape.Mesh == null)
            {
                if (existing != null) Unroll(owner, existing.gameObject);
                return true;   // plain colour (or no usable mesh): vanilla paints
            }

            GameObject go = existing != null ? existing.gameObject : null;
            if (go == null)
            {
                go = new GameObject(STANDIN);
                go.transform.SetParent(owner.transform, false);   // identity: mesh is in prefab-root space
                go.layer = owner.gameObject.layer;
                go.AddComponent<MeshFilter>().sharedMesh = shape.Mesh;
                go.AddComponent<MeshRenderer>();
                Hide(owner, shape);
            }
            Roller.ApplyRoll(go.GetComponent<MeshRenderer>(), shape, e);
            Debug.Log("[TextureRoller] rolled " + e.slug + " as " + shape.ident + " (GameObject path)");
            return false;
        }

        // Hide the vanilla renderers the stand-in mesh replaces: those whose
        // GameObject name matches a part's source tag ("" = the coloured ones).
        static void Hide(BuildableObjectGO owner, Shapes.ShapeInfo shape)
        {
            var sources = new HashSet<string>(shape.partSources ?? new string[0]);
            bool any = sources.Contains("") || sources.Count == 0;
            var list = new List<MeshRenderer>();
            foreach (MeshRenderer r in owner.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.gameObject.name == STANDIN || !r.enabled) continue;
                if (any ? IsColored(owner, r) : sources.Contains(r.gameObject.name))
                {
                    r.enabled = false;
                    list.Add(r);
                }
            }
            if (list.Count == 0)   // tags didn't match any live child: fall back to the tinted set
                foreach (MeshRenderer r in ColoredOf(owner))
                    if (r != null && r.enabled) { r.enabled = false; list.Add(r); }
            hidden[owner.GetInstanceID()] = list;
        }

        static void Unroll(BuildableObjectGO owner, GameObject standin)
        {
            UnityEngine.Object.Destroy(standin);
            if (hidden.TryGetValue(owner.GetInstanceID(), out List<MeshRenderer> list))
                foreach (MeshRenderer r in list) if (r != null) r.enabled = true;
            hidden.Remove(owner.GetInstanceID());
            Debug.Log("[TextureRoller] unrolled " + owner.template.identifier + " (GameObject path)");
        }

        static IEnumerable<MeshRenderer> ColoredOf(BuildableObjectGO owner)
        {
            ColorManager cm;
            return owner.tryGetColorManager(out cm) && cm.colorMeshRenderers != null
                ? cm.colorMeshRenderers : new MeshRenderer[0];
        }

        static bool IsColored(BuildableObjectGO owner, MeshRenderer r) =>
            Array.IndexOf((MeshRenderer[])ColoredOf(owner), r) >= 0;

        static byte Byte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        public static void Reset() => hidden.Clear();
    }

    [HarmonyPatch(typeof(ColorManager), "updateColor")]
    static class Patch_ColorManagerUpdate
    {
        static bool Prefix(ColorManager __instance, VisualSMI smi, Color color)
        {
            try { return GoRoller.OnUpdateColor(__instance, smi, color); }
            catch (Exception e) { LogOnce.Error("go-roll", e); return true; }
        }
    }
}
