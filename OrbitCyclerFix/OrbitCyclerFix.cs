// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Orbit Cycler Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Orbit Cycler (ThinkRhino) adds a button to the mission planner that steps through a body, its orbit and its stations.
// It also stepped through stations that were scrapped: the game keeps destroyed objects in its list of all objects, because
// saves and contracts still look them up there, and only marks them as destroyed. The button's own list now leaves them out.
// Does nothing without Orbit Cycler. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;

namespace OrbitCyclerFix
{
    [BepInPlugin("com.grimacester.solarexpanse.orbitcyclerfix", "Orbit Cycler Fix", "1.0.0")]
    [BepInDependency("jason.solarexpanse.orbitcycler", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.orbitcyclerfix";
        static bool started;
        static ManualLogSource Log;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            var button = AccessTools.TypeByName("SolarExpanse.OrbitCycler.OrbitCyclerButton");
            if (button == null) { Log.LogInfo("Orbit Cycler is not installed; nothing to fix"); return; }
            var target = AccessTools.Method(button, "BuildEndpoints", new[] { typeof(ObjectInfo) });
            if (target == null || target.ReturnType != typeof(List<ObjectInfo>)) { Log.LogWarning("Orbit Cycler has changed; its list is left as it is"); return; }
            new Harmony(HarmonyId).Patch(target, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("Post", BindingFlags.Static | BindingFlags.NonPublic)));
            Log.LogInfo("Orbit Cycler Fix 1.0.0 active: destroyed stations are left out");
        }

        static void Post(List<ObjectInfo> __result)
        {
            try
            {
                int n = __result == null ? 0 : __result.RemoveAll(o => o == null || o.IsInGameDestroy);
                if (n > 0 && logs++ < 5) Log.LogInfo("Left " + n + " destroyed station(s) out of the list");
            }
            catch (Exception e) { if (logs++ < 5) Log.LogWarning("Orbit Cycler Fix skipped: " + e.Message); }
        }
    }
}
