// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Distance Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Game bug: ObjectInfo.DistanceToSunInAU takes SolarBody.a of the first object up the parent chain that has a SolarBody.
// An asteroid, comet or dwarf planet pushed into a planet's or moon's orbit still has its own SolarBody while a save loads,
// so EnergyProductionFacility.StackAndSetup works out (and keeps) its solar power at its old distance: Salacia captured at
// Venus made 0.55E from 100 arrays after a load (Kuiper belt, 42 AU) instead of ~1.9KE, until a new facility re-stacked them.
// Fix: a captured small body (parent is a planet, moon or orbit) uses its parent's distance to the Sun.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Game.Info;

namespace CapturedDistanceFix
{
    [BepInPlugin("com.grimacester.solarexpanse.captureddistancefix", "Captured Distance Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.captureddistancefix";
        static ManualLogSource Log;
        static bool started;
        static readonly HashSet<int> logged = new HashSet<int>();

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("Fix", "ParentDistanceForCapturedBodies", true,
                "A captured asteroid, comet or dwarf planet (orbiting a planet or moon) uses its parent's distance to the Sun for solar power, climate and mirrors").Value)
            { Log.LogInfo("Captured Distance Fix 1.0.0 disabled in config"); return; }
            try
            {
                new Harmony(HarmonyId).Patch(AccessTools.PropertyGetter(typeof(ObjectInfo), "DistanceToSunInAU"), prefix: new HarmonyMethod(typeof(Plugin), nameof(DistPre)));
                Log.LogInfo("Captured Distance Fix 1.0.0 active: captured bodies use their parent's distance to the Sun");
            }
            catch (Exception e) { Log.LogError("Captured Distance Fix hook failed: " + e.Message); }
        }

        static bool DistPre(ObjectInfo __instance, ref float __result)
        {
            if (__instance == null) return true;
            switch (__instance.objectTypes)
            {
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: break;
                default: return true;
            }
            var p = __instance.parentObjectInfo;
            if (p == null) return true;
            var t = p.objectTypes;
            if (t != EObjectTypes.Planet && t != EObjectTypes.Moons && t != EObjectTypes.Orbit) return true;   // still in its own solar orbit
            __result = p.DistanceToSunInAU;
            if (logged.Add(__instance.id)) Log.LogInfo(string.Format("{0} orbits {1}: distance to the Sun {2:0.###} AU", __instance.ObjectName, p.ObjectName, __result));
            return false;
        }
    }
}
