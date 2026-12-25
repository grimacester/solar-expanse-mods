// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.9.1: orbital mirrors always light the body they orbit (realistic model only).
// With realistic optics a mirror's light spreads out long before it reaches another planet, so aiming one elsewhere is a trap, and
// Solar Cannons do that job. A mirror stack has no targeting button any more, like shades. A stack that already aims somewhere else
// keeps what it has and keeps its button until its last other target is removed; no new targets can be added.
// [Physics] MirrorsStayHome = false, or Physics.Model = Game, gives the game's rules back. Solar Cannons are not touched.
using System;
using System.Linq;
using HarmonyLib;
using BepInEx.Configuration;
using Game.Info;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.MirrorTargetElements;
using Game.UI.Windows.Windows;

namespace MirrorReadout
{
    static class MirrorLock
    {
        static ConfigEntry<bool> on;
        static int warned;
        internal const int Hooks = 3;

        internal static int Init(ConfigFile c, Harmony h)
        {
            on = c.Bind("Physics", "MirrorsStayHome", true,
                "Realistic model: orbital mirrors always light the body they orbit and cannot be aimed elsewhere (Solar Cannons can). Mirrors already aimed elsewhere keep their targets until you remove them.");
            int ok = 0;
            ok += Hook(h, AccessTools.PropertyGetter(typeof(SpaceMirrorOrShadeFacility), "HasCustomAction"), "Button");
            ok += Hook(h, AccessTools.DeclaredMethod(typeof(MirrorTargetingWindow), "UpdateRows"), "NoNewRows");
            ok += Hook(h, AccessTools.DeclaredMethod(typeof(MirrorTargetingWindow), "SearchFieldFilter"), "Filter");
            return ok;
        }

        static int Hook(Harmony h, System.Reflection.MethodBase m, string post)
        {
            try { h.Patch(m, postfix: new HarmonyMethod(typeof(MirrorLock), post)); return 1; }
            catch (Exception e) { Plugin.Log.LogError("Mirror lock, hook " + post + " failed: " + e.Message); return 0; }
        }

        // 1.10.1: the mirror tooltip says where its light goes.
        internal static bool On { get { return on != null && on.Value && Physics.Realistic; } }
        internal const string AimLabel = "Aim", AimText = "<color=white>Only the body it orbits</color>";

        static void Warn(Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Mirror lock: " + e.Message); }

        // A mirror stack (no shade, no cannon) with the game's default row on its own body.
        internal static bool Applies(SpaceMirrorOrShadeFacility f)
        {
            return on != null && on.Value && Physics.Realistic && f != null && f.facilityDescriptor != null && f.facilityDescriptor.specialAbilityParameter > 0
                && !Plugin.IsCannon(f.facilityDescriptor) && f.Targets != null && f.Targets.Count > 0 && f.Targets[0] != null && f.Targets[0].isDefault;
        }

        static void Button(SpaceMirrorOrShadeFacility __instance, ref bool __result)
        {
            try { if (__result && Applies(__instance) && !__instance.Targets.Skip(1).Any(t => t != null && t.mirrorsCount > 0)) __result = false; }
            catch (Exception e) { Warn(e); }
        }

        static void NoNewRows(SpaceMirrorOrShadeFacility ___facility, Game.UI.CommonControls.MyButton ___addRowButton)
        {
            try { if (___addRowButton != null) ___addRowButton.interactable = !Applies(___facility); }
            catch (Exception e) { Warn(e); }
        }

        static void Filter(SpaceMirrorOrShadeFacility ___facility, MirrorTargetRow __0, ObjectInfo __1, ref bool __result)
        {
            try { if (__result && Applies(___facility)) __result = __0.TargetInfo != null && (ObjectInfo)__0.TargetInfo.target == __1; }
            catch (Exception e) { Warn(e); }
        }
    }
}
