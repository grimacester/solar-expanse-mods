// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station Solar Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Split out of Electrolysis Fix 1.3.0 (same code, now its own plugin and config file).
// Game bug: SpaceStationConstructionFacility.OnLoadState calls CreateStartBuilding on every save
// load, which AddFacility()s the station's hidden built-in panel (module_station_power_solar_hide)
// again, so each load adds +1 panel (+2.5E at Earth distance).
// Fix: (1) skip CreateStartBuilding while OnLoadState is running (new stations still get their
// panel from OnBuildInternal); (2) optionally cap existing hidden-panel stacks to 1.
// (2) changes the in-memory count, so the next save stores the corrected count.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.ObjectInfoDataScripts;
using Manager;

namespace StationSolarFix
{
    [BepInPlugin("com.grimacester.solarexpanse.stationsolarfix", "Station Solar Fix", "1.0.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.stationsolarfix";
        const string HiddenPanel = "module_station_power_solar_hide";
        static ManualLogSource Log;
        static bool inLoad, started;
        static int skipped;
        static FieldInfo fList, fQty, fEnabled;
        static readonly HashSet<ObjectInfoData> checkedObjs = new HashSet<ObjectInfoData>();

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool on = Config.Bind("StationSolar", "StopDuplicateOnLoad", true, "Stop the game adding another hidden station solar panel every time a save is loaded").Value;
            bool cap = Config.Bind("StationSolar", "CapExistingHiddenPanels", true, "Reduce stations that already have extra hidden panels back to 1 (saved on your next save)").Value;
            if (!on && !cap) { Log.LogInfo("Station Solar Fix 1.0.2 disabled in config"); return; }
            try
            {
                var h = new Harmony(HarmonyId);
                var t = AccessTools.TypeByName("SpaceStationConstructionFacility");
                int n = 0;
                if (on && t != null)
                {
                    h.Patch(AccessTools.Method(t, "OnLoadState"),
                        new HarmonyMethod(typeof(Plugin).GetMethod("LoadPre", BindingFlags.Static | BindingFlags.NonPublic)),
                        new HarmonyMethod(typeof(Plugin).GetMethod("LoadPost", BindingFlags.Static | BindingFlags.NonPublic)));
                    h.Patch(AccessTools.Method(t, "CreateStartBuilding"),
                        new HarmonyMethod(typeof(Plugin).GetMethod("CreatePre", BindingFlags.Static | BindingFlags.NonPublic)));
                    n += 2;
                }
                if (cap)
                {
                    fList = AccessTools.Field(typeof(ObjectInfoData), "listFacility");
                    fQty = AccessTools.Field(typeof(Facility), "quantity");
                    fEnabled = AccessTools.Field(typeof(Facility), "enabled");
                    var m = AccessTools.Method(typeof(ObjectInfoData), "CalculateMultiplierOrUpdatePowerConsumptions");
                    if (fList != null && fQty != null && fEnabled != null && m != null)
                    {
                        h.Patch(m, new HarmonyMethod(typeof(Plugin).GetMethod("PowerPre", BindingFlags.Static | BindingFlags.NonPublic)));
                        n++;
                    }
                    else Log.LogWarning("Station cap: game fields not found, cap disabled");
                }
                Log.LogInfo("Station Solar Fix 1.0.2 active: stopDuplicate=" + on + ", capExisting=" + cap + ", " + n + " hooks");
            }
            catch (Exception e) { Log.LogError("Station Solar Fix failed to hook: " + e); }
            // Each load makes new objects; without this the ones of every earlier load stay in memory.
            try { LoadSaveManager.StaticOnSaveStateLoaded += ok => checkedObjs.Clear(); } catch (Exception e) { Log.LogWarning("Load hook not set: " + e.Message); }
        }

        static void LoadPre() { inLoad = true; }
        static void LoadPost() { inLoad = false; }

        static bool CreatePre()
        {
            if (!inLoad) return true;
            skipped++;
            Log.LogInfo("Blocked duplicate hidden station panel on load (#" + skipped + ")");
            return false;
        }

        static void PowerPre(ObjectInfoData __instance)
        {
            if (__instance == null || LoadSaveManager.OnExtractAllFromSaveData || checkedObjs.Contains(__instance)) return;
            checkedObjs.Add(__instance);
            try
            {
                var list = fList.GetValue(__instance) as List<Facility>;
                if (list == null) return;
                foreach (var f in list)
                {
                    if (f == null || f.facilityDescriptor == null || f.facilityDescriptor.name != HiddenPanel) continue;
                    long q = (long)fQty.GetValue(f), e = (long)fEnabled.GetValue(f);
                    if (q <= 1) continue;
                    fQty.SetValue(f, 1L);
                    fEnabled.SetValue(f, Math.Min(e, 1L));
                    Log.LogInfo("Capped hidden station panels on " + __instance + ": " + q + " -> 1 (enabled " + e + " -> " + Math.Min(e, 1L) + ")");
                }
            }
            catch (Exception ex) { Log.LogWarning("Station cap error: " + ex.Message); }
        }
    }
}
