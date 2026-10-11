using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TextureRoller
{
    // Shared paint-reach: how far the roller's tools cast. When the third-party
    // FarPainter mod is installed it extends vanilla paint's 6m to a user-set
    // paintRange, so every tool that aims (material picker, floodfill seed) must
    // follow the SAME value or it short-leashes a far-painting player. Reflects
    // into FarPainter.Config.paintRange once and caches; returns `fallback` when
    // FarPainter is absent. One source so the two tools never drift apart.
    public static class PaintReach
    {
        static object fpSetting;         // FarPainter's ModSetting<float> instance
        static MemberInfo fpValueMember; // its .value (property or field)
        static bool probed;

        public static float Range(float fallback)
        {
            if (!probed)
            {
                probed = true;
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
                            Debug.Log("[TextureRoller] paint reach follows FarPainter paintRange");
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
            return fallback;
        }
    }
}
