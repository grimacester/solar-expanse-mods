// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Route Save Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Base-game bug: when saving, CycleMissionManager.GeListPMMissionParameterDataSave copies each route's
// live state (name, mission count, pause, ends progress, fuel storage) from the first live route whose
// ship ID matches. Mass-driver / catapult routes have no ship and all share ship ID -3, so every one
// of them is saved with the FIRST such route's name, count, pause and ends state (this is why all of
// them were called "LUNA [ORBIT] 22"). This postfix redoes the copy for those routes, matching each
// save entry to its own live route (by its stored link, else by both ends).
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using CustomUpdate;
using Game.Info;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace RouteSaveFix
{
    [BepInPlugin("com.grimacester.solarexpanse.routesavefix", "Route Save Fix", "1.0.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.routesavefix";
        static ManualLogSource Log;
        static bool started;
        static int logged;
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>> fDict =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>>("SCtoCycleMissionsData");
        static FieldInfo fObjId;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Give each mass-driver route its own state in the save. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Route Save Fix is switched off in its config"); return; }
            fObjId = AccessTools.Field(typeof(ObjectInfo), "id");
            var target = AccessTools.Method(typeof(CycleMissionManager), "GeListPMMissionParameterDataSave");
            if (target == null || fObjId == null) { Log.LogWarning("Route Save Fix: game method not found (game updated?); not active"); return; }
            new Harmony(HarmonyId).Patch(target, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("Post", BindingFlags.Static | BindingFlags.NonPublic)));
            Log.LogInfo("Route Save Fix 1.0.2 active");
        }

        static int Id(ObjectInfo o) { try { return o == null ? int.MinValue : (int)fObjId.GetValue(o); } catch { return int.MinValue; } }

        static void Post(CycleMissionManager __instance, List<CycleMissionManager.PMMissionParameterCyclicalDataSave> __result)
        {
            if (__result == null) return;
            try
            {
                var dict = fDict(__instance);
                if (dict == null) return;
                // How many live routes share each ship ID; only shared IDs are affected by the bug.
                var share = new Dictionary<int, int>();
                foreach (var kv in dict) { if (kv.Key == null) continue; int k = kv.Key.ID; int n; share.TryGetValue(k, out n); share[k] = n + 1; }
                var used = new HashSet<CycleMissionsData>();
                int fixedN = 0;
                foreach (var e in __result)
                {
                    int n;
                    if (e == null || !share.TryGetValue(e.scID, out n) || n < 2) continue;
                    CycleMissionsData live = null;
                    if (e.cycleMissionsData != null && dict.ContainsValue(e.cycleMissionsData) && !used.Contains(e.cycleMissionsData)) live = e.cycleMissionsData;
                    if (live == null)
                        foreach (var kv in dict)
                        {
                            var cd = kv.Value;
                            if (kv.Key == null || cd == null || kv.Key.ID != e.scID || used.Contains(cd)) continue;
                            if (Id(cd.A) == e.A && Id(cd.B) == e.B) { live = cd; break; }
                        }
                    if (live == null) continue;
                    used.Add(live);
                    e.CountMission = live.CountMission;
                    e.endsResourceCountDataDoneA = live.EndsResourceCountDataA;
                    e.endsResourceCountDataDoneB = live.EndsResourceCountDataB;
                    e.endsResourceCountDataMaxA = live.EndsResourceCountMaxA;
                    e.endsResourceCountDataMaxB = live.EndsResourceCountMaxB;
                    e.Pause = live.Pause;
                    e.virtualStorageForFuel = live.VirtualStorageForFuel;
                    e.AtoBMaxLeftOver = live.AtoBMaxLeftOver;
                    e.btoAFuelUse = live.BtoAFuelUse;
                    e.customNameFromPlanMission = live.customNameFromPlanMission;
                    fixedN++;
                }
                if (fixedN > 0 && logged++ < 20) Log.LogInfo("Saved " + fixedN + " shared-ID (mass driver) routes with their own name and state");
            }
            catch (Exception ex) { Log.LogWarning("Route Save Fix skipped: " + ex.Message); }
        }
    }
}
