// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Distance Fix 1.0.2 - BepInEx 5 plugin for Solar Expanse.
// Game bug: ObjectInfo.DistanceToSunInAU takes SolarBody.a of the first object up the parent chain that has a SolarBody.
// An asteroid, comet or dwarf planet pushed into a planet's or moon's orbit still has its own SolarBody while a save loads,
// so EnergyProductionFacility.StackAndSetup works out (and keeps) its solar power at its old distance: Salacia captured at
// Venus made 0.55E from 100 arrays after a load (Kuiper belt, 42 AU) instead of ~1.9KE, until a new facility re-stacked them.
// 1.0.1: 1.0.0 alone did not help: at load StackAndSetup runs before Captured Moons re-parents the body,
//        so the 1/d^2 factor (multiplayerEnergyDistance) was still cached from 42 AU. Now each daily ProductEnergy of a solar
//        facility/module on a captured body refreshes that factor from the current distance.
// 1.0.2: the same for solar modules and stations in the low orbit of a captured body.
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
    [BepInPlugin("com.grimacester.solarexpanse.captureddistancefix", "Captured Distance Fix", "1.0.2")]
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
            { Log.LogInfo("Captured Distance Fix 1.0.2 disabled in config"); return; }
            try
            {
                new Harmony(HarmonyId).Patch(AccessTools.PropertyGetter(typeof(ObjectInfo), "DistanceToSunInAU"), prefix: new HarmonyMethod(typeof(Plugin), nameof(DistPre)));
                int n = 1;
                foreach (var tn in new[] { "Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.EnergyProductionFacility", "Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.EnergyProductionModule" })
                {
                    var t = AccessTools.TypeByName(tn);
                    var m = t == null ? null : AccessTools.Method(t, "ProductEnergy", new[] { typeof(bool), typeof(double), typeof(bool) });
                    var f = t == null ? null : AccessTools.Field(t, "multiplayerEnergyDistance");
                    if (m == null || f == null) { Log.LogWarning("Solar refresh: " + tn + " not found"); continue; }
                    distField[t] = f;
                    new Harmony(HarmonyId).Patch(m, prefix: new HarmonyMethod(typeof(Plugin), nameof(SolarPre)));
                    n++;
                }
                Log.LogInfo("Captured Distance Fix 1.0.2 active: " + n + " hooks; captured bodies use their parent's distance to the Sun, solar output refreshed daily");
            }
            catch (Exception e) { Log.LogError("Captured Distance Fix hook failed: " + e.Message); }
        }

        static readonly Dictionary<Type, System.Reflection.FieldInfo> distField = new Dictionary<Type, System.Reflection.FieldInfo>();
        static readonly System.Reflection.FieldInfo fDesc = AccessTools.Field(typeof(Game.ObjectInfoDataScripts.Facility), "facilityDescriptor");
        static readonly HashSet<int> solarLogged = new HashSet<int>();
        static void SolarPre(object __instance)
        {
            try
            {
                var pi = __instance as Game.ObjectInfoDataScripts.ProductionItem;
                var oid = pi == null ? null : pi.ObjectInfoData;
                var o = oid == null ? null : oid.ObjectInfo;
                if (o == null || CapturedAt(o) == null) return;
                var d = fDesc == null ? null : fDesc.GetValue(__instance) as Data.ScriptableObject.FacilityBaseDescriptor;
                if (d == null || d.energyProductionData == null || !d.energyProductionData.solarPanels) return;
                System.Reflection.FieldInfo f;
                if (!distField.TryGetValue(__instance.GetType(), out f)) { var t = __instance.GetType(); while (t != null && !distField.TryGetValue(t, out f)) t = t.BaseType; if (f == null) return; }
                float au = o.DistanceToSunInAU; if (au <= 0f) return;
                float want = 1f / (au * au), had = (float)f.GetValue(__instance);
                if (Math.Abs(had - want) <= want * 1e-4f) return;
                f.SetValue(__instance, want);
                if (solarLogged.Add(o.id)) Log.LogInfo(string.Format("{0}: solar output factor {1:G4} -> {2:G4} ({3:0.###} AU)", o.ObjectName, had, want, au));
            }
            catch (Exception e) { if (solarLogged.Add(-1)) Log.LogWarning("Solar refresh failed: " + e.Message); }
        }
        // The captured body itself, or the one whose orbit this is.
        static ObjectInfo CapturedAt(ObjectInfo o)
        {
            for (int i = 0; i < 4 && o != null; i++)
            {
                if (IsCapturedNow(o)) return o;
                if (o.objectTypes != EObjectTypes.Orbit) return null;
                o = o.parentObjectInfo;
            }
            return null;
        }
        static bool IsCapturedNow(ObjectInfo o)
        {
            switch (o.objectTypes) { case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: break; default: return false; }
            var p = o.parentObjectInfo; if (p == null) return false;
            return p.objectTypes == EObjectTypes.Planet || p.objectTypes == EObjectTypes.Moons || p.objectTypes == EObjectTypes.Orbit;
        }

        static bool DistPre(ObjectInfo __instance, ref float __result)
        {
            var body = CapturedAt(__instance);
            if (body == null) return true;   // not captured, or still in its own solar orbit
            var p = body.parentObjectInfo;
            __result = p.DistanceToSunInAU;
            if (logged.Add(__instance.id)) Log.LogInfo(string.Format("{0} orbits {1}: distance to the Sun {2:0.###} AU", __instance.ObjectName, p.ObjectName, __result));
            return false;
        }
    }
}
