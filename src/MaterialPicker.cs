using System;
using System.IO;
using System.Reflection;
using C3;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Copy Target Material: X while aiming copies the target's color from the
    // setColor tap (VisualTracker) — docs/dives/17 (UI layer).
    public class MaterialPicker
    {
        readonly RaycastHit[] hits = new RaycastHit[16];
        readonly VisualTracker tracker;

        public MaterialPicker(VisualTracker tracker)
        {
            this.tracker = tracker;
        }

        // range: FarPainter's user-set paintRange when that mod is present
        // (so both tools stretch together — a far-painting player must not
        // be short-leashed on copy), else a 15m base: vanilla paint's 6m
        // is the thing FarPainter exists to fix, and vanilla Copy Target
        // reaches noticeably farther than paint does
        object fpSetting;             // FarPainter's ModSetting<float> instance
        MemberInfo fpValueMember;     // its .value (property or field)
        bool fpProbed;

        float Range()
        {
            if (!fpProbed)
            {
                fpProbed = true;
                try
                {
                    Type cfg = AccessTools.TypeByName("FarPainter.Config");
                    FieldInfo f = cfg != null ? cfg.GetField("paintRange") : null;
                    fpSetting = f != null ? f.GetValue(null) : null;
                    if (fpSetting != null)
                    {
                        Type t = fpSetting.GetType();
                        fpValueMember = (MemberInfo)t.GetProperty("value") ?? t.GetField("value");
                        if (fpValueMember != null)
                            Debug.Log("[TextureRoller] material picker range follows FarPainter paintRange");
                    }
                }
                catch (Exception) { fpSetting = null; }
            }
            try
            {
                var property = fpValueMember as PropertyInfo;
                if (property != null) return (float)property.GetValue(fpSetting, null);
                var field = fpValueMember as FieldInfo;
                if (field != null) return (float)field.GetValue(fpSetting);
            }
            catch (Exception) { }
            return 15f;
        }

        public void OnUpdate(ColorToolHH tool)
        {
            try
            {
                if (!tool.isClientCharacterEquip || tool.relatedCharacter == null ||
                    !tool.relatedCharacter.sessionOnly_isClientCharacter) return;
                if (GlobalStateManager.checkIfCursorIsRequired()) return;
                Camera cam = GameRoot.getMainCamera();
                if (cam == null) return;
                int n = Physics.RaycastNonAlloc(
                    new Ray(cam.transform.position, cam.transform.forward), hits, Range(),
                    GlobalStaticCache.s_LayerMask_BuildableObjectFullSize |
                    GlobalStaticCache.s_LayerMask_BuildableObjectPartialSize);
                int nearest = -1;
                float best = float.MaxValue;
                for (int i = 0; i < n; i++)
                    if (hits[i].collider != null && hits[i].distance < best)
                    {
                        best = hits[i].distance;
                        nearest = i;
                    }
                if (nearest < 0) return;
                BuildableObjectGO go = hits[nearest].collider.gameObject.GetComponentInParent<BuildableObjectGO>();
                if (go == null) return;
                Color32 c;
                if (!tracker.TryGetColorForEntity(go.relatedEntityId, out c)) return;

                // extend the vanilla hint (vanilla wrote its two lines just
                // before this postfix; rebuild them + append ours)
                GameRoot.setInfoText(PoMgr._po("COLOR_TOOL_INFO_VALID",
                        "{0} to colorize. {1} to select color.\n{2}+{3} to reset object to default color.",
                        GameRoot.getHotkeyStringFromAction("Action"),
                        GameRoot.getHotkeyStringFromAction("Alternate Action"),
                        GameRoot.getHotkeyStringFromAction("Modifier 2"),
                        GameRoot.getHotkeyStringFromAction("Action"))
                    + "\nX to copy target material.");

                if (Input.GetKeyDown(KeyCode.X))
                {
                    var col = new Color(c.r / 255f, c.g / 255f, c.b / 255f);
                    tool.relatedCharacter.clientData.lastSelectedColor = col;
                    GameRoot.addLockstepEvent(new Character.SaveSync_ColorToolEvent(
                        tool.relatedCharacter.usernameHash, 3, 0, "", col));
                }
            }
            catch (Exception ex) { LogOnce.Error("material picker", ex); }
        }
    }

    [HarmonyPatch(typeof(ColorToolHH), "_updateBehavoir")]
    static class Patch_ColorToolBehavior
    {
        static void Postfix(ColorToolHH __instance) => Mod.Instance?.Picker.OnUpdate(__instance);
    }

    // The roller's bottom-center action-bar badge ("Copy Target
    // Material / X") — data-driven: ItemActionBar renders one badge per
    // genericItemActionButtons entry on the equipped item's template, so
    // this appends one to the vanilla paint roller at registration.
    public static class MaterialPickerBadge
    {
        public static void Register()
        {
            try
            {
                ItemTemplate rollerIt;
                if (!AssetManager.tryGetAsset("_base_paint_roller", out rollerIt)) return;
                ItemTemplate.GenericItemActionButtons[] btns = rollerIt.genericItemActionButtons ?? new ItemTemplate.GenericItemActionButtons[0];
                foreach (ItemTemplate.GenericItemActionButtons b in btns) if (b.action == "Copy Target Material") return;
                var ext = new ItemTemplate.GenericItemActionButtons[btns.Length + 1];
                Array.Copy(btns, ext, btns.Length);
                ext[btns.Length] = new ItemTemplate.GenericItemActionButtons
                {
                    action = "Copy Target Material",
                    hotkey = "X",
                    hotkeyIsRewiredAction = false,
                    isHold = false,
                    specialValidationId = 0,
                };
                rollerIt.genericItemActionButtons = ext;
            }
            catch (Exception e) { Debug.LogError("[TextureRoller] action badge: " + e); }
        }
    }
}
