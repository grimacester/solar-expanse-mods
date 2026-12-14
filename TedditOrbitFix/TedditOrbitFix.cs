// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Teddit Orbit Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Teddit 1.14.7's "removeOrbit" (used by the Orbit Remover mod: small moons such as Phobos and Deimos
// lose their [ORBIT] and ships dock with the body directly, like an asteroid) has one patch that no
// longer loads: the game now has two PMTabSchedule.CalculateCostStart overloads, so Teddit's patch
// target is ambiguous and it is skipped ("Skipped incompatible patch
// 'PatchPMTabScheduleCalculateCostStartRemovedOrbitBodies'" in the log). That patch makes leaving a
// removed-orbit body free for orbit-only ships with no launch vehicle; without it the planner charges
// a surface launch they cannot do. This applies the same rule to the overload every caller ends in.
// Does nothing unless a Teddit mod removes an orbit. Delete the folder to undo.
using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace TedditOrbitFix
{
    [BepInPlugin("com.grimacester.solarexpanse.tedditorbitfix", "Teddit Orbit Fix", "1.0.1")]
    [BepInDependency("com.teddit.teddit", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.tedditorbitfix";
        static bool started;
        static ManualLogSource Log;
        static MethodInfo hasRemovedOrbit;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            var bp = AccessTools.TypeByName("Teddit.BodyPatcher");
            hasRemovedOrbit = bp == null ? null : AccessTools.Method(bp, "BodyHasRemovedOrbit", new[] { typeof(ObjectInfo) });
            var target = AccessTools.Method(typeof(PMTabSchedule), "CalculateCostStart", new[] { typeof(PMMissionParameter), typeof(double), typeof(bool).MakeByRefType() });
            if (hasRemovedOrbit == null || target == null) { Log.LogWarning("Teddit Orbit Fix: Teddit or the game method not found; not active"); return; }
            new Harmony(HarmonyId).Patch(target, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("Post", BindingFlags.Static | BindingFlags.NonPublic)));
            Log.LogInfo("Teddit Orbit Fix 1.0.1 active (replaces Teddit's skipped CalculateCostStart patch)");
        }

        // Same rule as Teddit's own postfix: start body has its orbit removed, no launch vehicle, and the
        // ship is an orbit-only craft (not a low-orbit container) -> no launch cost, launch allowed.
        static void Post(PMMissionParameter __0, ref double __result, ref bool __2)
        {
            try
            {
                if (__0 == null || __0.Start == null || __0.LV != null) return;
                if (!(bool)hasRemovedOrbit.Invoke(null, new object[] { __0.Start })) return;
                var type = __0.SC != null ? __0.SC.GetTypeSpaceCraft() : null;
                if (type == null || !type.OrbitSC || type.LowOrbitContainer) return;
                __2 = true;
                __result = 0;
                if (logs++ < 10) Log.LogInfo("Free departure from " + __0.Start.ObjectName + " (orbit removed)");
            }
            catch (Exception e) { if (logs++ < 10) Log.LogWarning("Teddit Orbit Fix skipped: " + (e.InnerException ?? e).Message); }
        }
    }
}
