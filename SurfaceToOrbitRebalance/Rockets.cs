// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Two changes that make the later rockets worth their research:
//   - the hydrogen rockets burn less launch fuel: Pelican half, Magpie and Teratorn a third less
//   - the tech Rapid Turnaround (Teddit data in this mod's folder): reusable rockets are ready to fly again in half the time
// The game counts a rocket's wait as (1 - reusability) x build days in several places, each time for the rocket's own company.
// While one of them runs for a company with the tech, the rocket type shows half the missing reusability; afterwards it is put back,
// so companies without the tech keep the base game's times. Single-use rockets and launch buildings have no wait to halve.
using System;
using System.Collections.Generic;
using HarmonyLib;
using CustomUpdate;
using Data.ScriptableObject;
using Game;
using Manager;
using ScriptableObjectScripts;

namespace SurfaceToOrbitRebalance
{
    static class Rockets
    {
        internal const string Tech = "research_rapidturnaround";
        internal const string Reward = "Halves the time between flights of reusable rockets";
        static readonly Dictionary<string, float> fuel = new Dictionary<string, float> { { "lv_nuke_small", 1f / 2 }, { "lv_nuke_mid", 2f / 3 }, { "lv_nuke_large", 2f / 3 } };
        static readonly HashSet<LaunchVehicleType> lowered = new HashSet<LaunchVehicleType>();
        internal static bool TurnaroundWorks;
        static int warned;

        internal static void Init(Harmony h)
        {
            if (Plugin.HydrogenFuel.Value)
                try { h.Patch(AccessTools.Method(typeof(AllScriptableObjectManager), "InitializeSingleton"), postfix: new HarmonyMethod(typeof(Rockets), nameof(LowerFuel))); }
                catch (Exception e) { Plugin.Log.LogError("Hydrogen rockets unchanged (game updated?): " + e.Message); }
            var all = new List<System.Reflection.MethodBase>();
            foreach (var n in new[] { "IsReadyToLaunchReusable", "GetDataReadyToLaunch", "ProgressReusable", "ProgressReusable2" }) all.Add(AccessTools.Method(typeof(LaunchVehicle), n));
            all.Add(AccessTools.Method(typeof(LaunchVehicleType), "GetTooltipStats"));
            if (all.Contains(null)) { Plugin.Log.LogError("The tech Rapid Turnaround has no effect (game updated?)"); return; }
            for (int i = 0; i < all.Count; i++)
                h.Patch(all[i], prefix: new HarmonyMethod(typeof(Rockets), i < 4 ? nameof(Before) : nameof(BeforeStats)) { priority = Priority.First }, finalizer: new HarmonyMethod(typeof(Rockets), i < 4 ? nameof(After) : nameof(AfterStats)));
            TurnaroundWorks = true;
        }

        // The assets stay in memory when another game is loaded, so each rocket is lowered once.
        static void LowerFuel(AllScriptableObjectManager __instance)
        {
            try
            {
                foreach (var f in fuel)
                {
                    var t = __instance.AllLaunchVehicleType.GetByID(f.Key);
                    if (t == null || !lowered.Add(t)) continue;
                    float was = t.costLaunch;
                    t.costLaunch = (float)Math.Round(was * f.Value);
                    Plugin.Log.LogInfo(f.Key + " launch fuel " + was + " -> " + t.costLaunch);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Hydrogen rockets unchanged: " + e); }
        }

        static bool Has(Company c)
        {
            if (c == null) c = MonoBehaviourSingleton<GameManager>.Instance.Player;
            var rd = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResearchDefinition.GetByID(Tech); // null without Teddit
            return rd != null && c != null && c.ResearchManager.IsComplete(rd);
        }

        static float Shorten(LaunchVehicleType t, Company c)
        {
            try
            {
                if (t == null || t.reusability <= 0 || t.reusability >= 1 || !Has(c)) return -1;
                float was = t.reusability;
                t.reusability = (1 + was) / 2;
                return was;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Rapid Turnaround skipped: " + e); return -1; }
        }

        static void Before(LaunchVehicle __instance, out float __state) { __state = Shorten(__instance.launchVehicleType, __instance.company); }
        static void After(LaunchVehicle __instance, float __state) { if (__state > 0) __instance.launchVehicleType.reusability = __state; }
        static void BeforeStats(LaunchVehicleType __instance, Company __0, out float __state) { __state = Shorten(__instance, __0); }
        static void AfterStats(LaunchVehicleType __instance, float __state) { if (__state > 0) __instance.reusability = __state; }
    }
}