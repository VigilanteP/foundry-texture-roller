using System;
using System.Collections.Generic;
using System.Reflection;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Spherical fly-camera capture fix (Settings.cameraFix, opt-in). VERIFIED
    // working in-game (view + shadows both render through a full orbit).
    //
    // FOUNDRY's Spherical fly camera culls the world against frustums that
    // don't track the orbiting camera, so trees, terrain, and their shadows
    // pop in and out as you sweep. Two separate managed cull frustums drive
    // it, both recomputed every OnLateUpdate; we neutralize both by stamping
    // permissive planes so nothing is frustum-culled and the whole world (and
    // its shadows) draws. The fix for culling is to stop culling.
    //   - VIEW cull:  CameraFrustumSystem.Handle recomputes plane arrays the
    //                 compute renderer uploads for view culling.
    //   - SHADOW cull: ComputeRendering.ShadowFrustum.updateShadowFrustumPlanes
    //                 builds a List<Plane> uploaded (RenderPass.UpdatePerFrameData)
    //                 as the shadow-caster cull frustum. A separate buffer, so
    //                 the view flood alone leaves shadows broken.
    //
    // Gated on the SETTING only (off by default). FOOTGUN: while on, culling is
    // disabled in EVERY camera mode, so leaving it on tanks framerate in normal
    // play — enable only while capturing. A Spherical-only gate was attempted
    // and pulled: it silently disabled the working view flood because it hooked
    // the wrong cam class (FoundryGhostCamCircle.LateUpdate never fires; the
    // active Spherical cam is GhostCameraCircle). TODO: re-add the gate on
    // GhostCameraCircle and verify in-game before shipping it.
    public static class CameraFix
    {
        static FieldInfo fUnityPlanes, fUnityVec4, fNativePlanes, fNativeVec4;   // view cull
        static FieldInfo fShadowPlanes;                                          // shadow cull

        const float BIG = 1e9f;   // plane distance large enough that every world point tests "inside"
        static readonly Vector3[] AXES =
        {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back,
        };

        static bool Active => Settings.cameraFix.value == Settings.CAMFIX_ON;

        public static void Install()
        {
            var harmony = new Harmony("peter.textureroller.camfix");

            // --- view cull ---
            Type frustumType = AccessTools.TypeByName("CameraFrustumSystem");
            Type lateUpdateType = AccessTools.TypeByName("OnLateUpdate");
            MethodInfo viewTarget = frustumType != null && lateUpdateType != null
                ? AccessTools.Method(frustumType, "Handle", new[] { lateUpdateType })
                : null;
            if (viewTarget == null)
            {
                Debug.LogWarning("[TextureRoller] CameraFix: view-cull recompute not found; disabled");
                return;
            }
            fUnityPlanes = AccessTools.Field(frustumType, "unityFrustumPlanes");
            fUnityVec4 = AccessTools.Field(frustumType, "untiyFrustumPlaneVector4s");   // game's typo
            fNativePlanes = AccessTools.Field(frustumType, "nativeFrustumPlanes");
            fNativeVec4 = AccessTools.Field(frustumType, "nativeFrustumPlaneVector4s");
            harmony.Patch(viewTarget, prefix: new HarmonyMethod(typeof(CameraFix), nameof(ViewFloodPrefix)));

            // --- shadow cull (separate buffer from the view frustum) ---
            Type shadowType = AccessTools.TypeByName("ComputeRendering.ShadowFrustum");
            MethodInfo shadowTarget = shadowType != null
                ? AccessTools.Method(shadowType, "updateShadowFrustumPlanes",
                    new[] { typeof(Camera), typeof(Vector3), typeof(float), typeof(float) })
                : null;
            fShadowPlanes = shadowType != null ? AccessTools.Field(shadowType, "shadowFrustumPlanes") : null;
            if (shadowTarget != null && fShadowPlanes != null)
                harmony.Patch(shadowTarget, prefix: new HarmonyMethod(typeof(CameraFix), nameof(ShadowFloodPrefix)));
            else
                Debug.LogWarning("[TextureRoller] CameraFix: shadow-cull recompute not found; shadows will still cull in Spherical");

            Debug.Log("[TextureRoller] CameraFix: patched view + shadow cull");
        }

        // Skip the view-cull recompute and stamp permissive planes.
        static bool ViewFloodPrefix(object __instance)
        {
            if (!Active) return true;
            try
            {
                var unityPlanes = (Plane[])fUnityPlanes.GetValue(__instance);
                var unityVec4 = (Vector4[])fUnityVec4.GetValue(__instance);
                var nativePlanes = (Plane[])fNativePlanes.GetValue(__instance);
                var nativeVec4 = (Vector4[])fNativeVec4.GetValue(__instance);
                for (int i = 0; i < 6; i++)
                {
                    Vector3 n = AXES[i];
                    var permissive = new Plane(n, BIG);
                    var vec4 = new Vector4(n.x, n.y, n.z, BIG);
                    unityPlanes[i] = permissive;
                    unityVec4[i] = vec4;
                    nativePlanes[i] = permissive;
                    nativeVec4[i] = vec4;
                }
            }
            catch (Exception e) { LogOnce.Error("camfix", e); return true; }
            return false;
        }

        // Skip the shadow-cull recompute and stamp 13 permissive planes into
        // the List<Plane> the renderer uploads as the shadow-caster frustum.
        static bool ShadowFloodPrefix(object __instance)
        {
            if (!Active) return true;
            try
            {
                var planes = (List<Plane>)fShadowPlanes.GetValue(__instance);
                planes.Clear();
                for (int i = 0; i < 13; i++)
                    planes.Add(new Plane(AXES[i % AXES.Length], BIG));
            }
            catch (Exception e) { LogOnce.Error("camfix-shadow", e); return true; }
            return false;
        }
    }
}
