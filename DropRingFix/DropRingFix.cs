// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Drop Ring Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: once an interstellar ship has reached another star, the first ship or cargo dragged after each game start opens
// the bug report window "ObjectInfo.ShowOrbitDragAndDropHighlight objectInfo:<star>.LowOrbit".
// Cause: dragging draws a drop ring round every body with a low orbit. The game skips objects circling a planet, but the
// interstellar ship is an object of type Orbit with a low orbit of its own, and after arrival its parent is a star system.
// So the game tries to draw a ring round the ship, at a place that is not on the map, and fails.
// Fix: objects whose parent is another star system get no drop ring. Nothing can be dropped there.
using System;
using BepInEx;
using BepInEx.Logging;
using Data;
using Game.Info;
using HarmonyLib;

namespace DropRingFix
{
    [BepInPlugin("com.grimacester.solarexpanse.dropringfix", "Drop Ring Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.dropringfix";
        static ManualLogSource Log;
        static bool started, said;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "No drop ring for objects at other stars, so dragging a ship no longer opens the bug report window.").Value)
            { Log.LogInfo("Drop Ring Fix 1.0.0 disabled in config"); return; }
            try
            {
                new Harmony(HarmonyId).Patch(AccessTools.Method(typeof(ObjectInfo), "ShowOrbitDragAndDropHighlight"), prefix: new HarmonyMethod(typeof(Plugin), nameof(Pre)));
                Log.LogInfo("Drop Ring Fix 1.0.0 active");
            }
            catch (Exception e) { Log.LogError("Drop Ring Fix hook failed: " + e.Message); }
        }

        static bool Pre(ObjectInfo __instance)
        {
            var p = __instance.parentObjectInfo;
            if (p == null || p.objectTypes != EObjectTypes.SolarSystem) return true;
            if (!said) { said = true; Log.LogInfo("No drop ring for " + __instance.ObjectName + " at " + p.ObjectName); }
            return false;
        }
    }
}
