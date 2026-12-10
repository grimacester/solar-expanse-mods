// Fleet Launch Fix 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// A mission sometimes never departs: it launches, then sits at the start forever while its progress climbs
// past 100% and its planned intercept drifts into the past. It happens to a ship that once flew as an
// extra member of a multi-ship mission (one beyond the formation slots the game draws): the game switches
// that ship's update script off for the flight and never switches it back on after landing. If that ship
// later leads a mission, nothing moves it from "Launch" to "Fly". Reloading the save clears it, but a
// mission whose arrival date has passed is not saved, so it is lost.
// This switches the lead ship back on at launch. Ships still in a flight formation are left alone.
// 1.1.0: the game links only a cyclic route's LEAD ship to the route (CycleMissionManager keys the lead).
// Between legs the other fleet members have no route, so the planner lists offer them as free ships and
// they can be sent elsewhere, which breaks the route's next leg. Now a ship in a route's ship list is not
// offered for planning, except in that route's own edit window (so it can be taken out of the route there).
// To remove: delete the plugin folder.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using CustomUpdate;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace FleetLaunchFix
{
    [BepInPlugin("com.grimacester.solarexpanse.fleetlaunchfix", "Fleet Launch Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.fleetlaunchfix";
        static bool started;
        static ManualLogSource Log;
        static int fixedLogs, hiddenLogs, warned;
        static readonly AccessTools.FieldRef<Spacecraft, Spacecraft> fParent =
            AccessTools.FieldRefAccess<Spacecraft, Spacecraft>("multiMissionParent");
        static readonly AccessTools.FieldRef<Spacecraft, UnityEngine.Transform[]> fSlots =
            AccessTools.FieldRefAccess<Spacecraft, UnityEngine.Transform[]>("multiMissionPosition");

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            var h = new Harmony(HarmonyId);
            int n = 0;
            try
            {
                var launch = AccessTools.Method(typeof(Spacecraft), "Launch", Type.EmptyTypes);
                if (launch != null) { h.Patch(launch, postfix: new HarmonyMethod(typeof(Plugin), nameof(LaunchPost))); n++; }
                else Log.LogWarning("Spacecraft.Launch not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("Launch hook failed: " + e.Message); }
            try
            {
                var set = AccessTools.Method(typeof(Spacecraft), "SetMultiMission", new[] { typeof(Spacecraft), typeof(int) });
                if (set != null) { h.Patch(set, postfix: new HarmonyMethod(typeof(Plugin), nameof(SetMultiPost))); n++; }
                else Log.LogWarning("Spacecraft.SetMultiMission not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("SetMultiMission hook failed: " + e.Message); }
            try
            {
                var ready = AccessTools.Method(typeof(Spacecraft), "IsReadyToPlan", Type.EmptyTypes);
                if (ready != null) { h.Patch(ready, postfix: new HarmonyMethod(typeof(Plugin), nameof(ReadyPost))); n++; }
                else Log.LogWarning("Spacecraft.IsReadyToPlan not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("IsReadyToPlan hook failed: " + e.Message); }
            Log.LogInfo("Fleet Launch Fix 1.1.0 active: " + n + "/3 hooks");
        }

        static string Name(Spacecraft sc)
        {
            try { return "ship " + sc.ID + " (" + (sc.spacecraftType != null ? sc.spacecraftType.name : "?") + ")"; }
            catch { return "ship ?"; }
        }

        static bool IsPlayer(Spacecraft sc)
        {
            try { var c = sc.GetCompany(); return c != null && c.IsPlayer; } catch { return false; }
        }

        // The lead ship of a mission has no fleet parent. If its script is off, FixedUpdate never runs and the
        // ship never changes from Launch to Fly. Switch it on right after the game's Launch().
        static void LaunchPost(Spacecraft __instance)
        {
            try
            {
                if (__instance == null || __instance.enabled || fParent(__instance) != null) return;
                __instance.enabled = true;
                if (IsPlayer(__instance) && fixedLogs++ < 50)
                    Log.LogInfo(Name(__instance) + " was still switched off from an earlier fleet mission; switched on so it departs");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("LaunchPost: " + e.Message); }
        }

        // Diagnostic only: note when the game switches an extra fleet member off.
        static void SetMultiPost(Spacecraft __instance, Spacecraft __0, int __1)
        {
            try
            {
                if (__instance == null || __instance.enabled || __0 == null || !IsPlayer(__instance) || hiddenLogs++ >= 20) return;
                var slots = fSlots(__instance);
                Log.LogInfo(Name(__instance) + " flies as fleet member " + __1 + " behind " + Name(__0) + " (formation slots " +
                    (slots != null ? slots.Length.ToString() : "none") + "); the game switches it off for the flight");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("SetMultiPost: " + e.Message); }
        }

        // --- 1.1.0: keep cyclic fleet members out of the planner lists ---
        static CycleMissionManager manager;
        static System.Reflection.PropertyInfo uiInstance, uiCurrent;
        static int keptLogs;
        static readonly System.Collections.Generic.HashSet<int> keptIds = new System.Collections.Generic.HashSet<int>();

        static CycleMissionManager Manager()
        {
            if (manager != null) return manager;
            var p = AccessTools.Property(typeof(CycleMissionManager).BaseType, "Instance");
            manager = p != null ? p.GetValue(null, null) as CycleMissionManager : null;
            return manager;
        }

        static object CurrentWindow()
        {
            if (uiInstance == null)
            {
                var t = AccessTools.TypeByName("Game.UI.UIManager");
                if (t == null) return null;
                uiInstance = AccessTools.Property(t.BaseType, "Instance");
                uiCurrent = AccessTools.Property(t, "Current");
            }
            if (uiInstance == null || uiCurrent == null) return null;
            var ui = uiInstance.GetValue(null, null);
            return ui != null ? uiCurrent.GetValue(ui, null) : null;
        }

        // The game's IsReadyToPlan already says no for the lead (it holds the route) and for members in flight
        // (they reach the route through their fleet parent). Idle members between legs slip through; stop them.
        static void ReadyPost(Spacecraft __instance, ref bool __result)
        {
            try
            {
                if (!__result || __instance == null || __instance.scFromFacility || fParent(__instance) != null) return;
                var type = __instance.spacecraftType;
                if (type == null || type.MagneticCatapult || type.LowOrbitContainer) return;
                if (__instance.CycleMissionsData != null) return;
                var m = Manager();
                if (m == null) return;
                CycleMissionsData route = null;
                foreach (var cd in m.GetAllCycleMission())
                {
                    var list = cd != null ? cd.ListSC : null;
                    if (list == null) continue;
                    foreach (var s in list) if (ReferenceEquals(s, __instance)) { route = cd; break; }
                    if (route != null) break;
                }
                if (route == null) return;
                var w = CurrentWindow() as PlanCyclicalMissionWindow;
                if (w != null && Convert.ToInt32(w.CurrentMode) == 1 && ReferenceEquals(w.ToEdit, route)) return;   // editing this route: may be removed
                __result = false;
                if (IsPlayer(__instance) && keptIds.Add(__instance.ID) && keptLogs++ < 50)
                    Log.LogInfo(Name(__instance) + " is a fleet member of route " +
                        (string.IsNullOrEmpty(route.customNameFromPlanMission) ? "?" : route.customNameFromPlanMission) + "; not offered for other missions");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("ReadyPost: " + e.Message); }
        }
    }
}
