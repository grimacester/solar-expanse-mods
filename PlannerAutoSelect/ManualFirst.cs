// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Planner Auto Select 1.3.0: a one-off mission can take a launch building that a cyclic route has booked.
// Game (build 27091798, same in 27460885): a route books its launcher (space elevator, mass driver, pad, ...) as soon as its
// last shipment lands, and the building stays booked until that shipment launches (LaunchVehicle.spacecraft).
// ObjectInfoData.GetListLaunchFacility leaves booked buildings out, so on a busy route the mission planner has no launcher.
// Here:
// - the planner also lists a launch building whose booking is a route's shipment that has not left yet;
// - scheduling the mission calls that shipment off (the game's own cancel: cargo and fuel go back), then books the building;
// - the route plans its shipment again right after the one-off mission has launched. The game would try again in 30 days.
// Shipments under way are never touched, and neither are other one-off missions or the route's own settings and count.
// Off during a Solar Expanse Multiplayer session.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using CustomUpdate;
using Data.ScriptableObject;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.CycleMissionElements.CyclicalMissionNew;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Windows;
using HarmonyLib;
using Manager;

namespace PlannerAutoSelect
{
    static class ManualFirst
    {
        const double GameRetryDays = 30;   // SpaceCraftCyclicalMissionController.TryPlanCycleMission: a failed try waits this long
        static ConfigEntry<bool> enabled;
        static ManualLogSource Log;
        static int warned, told;

        static AccessTools.FieldRef<PMTab, PlanMissionWindow> fWindow;
        static AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry;
        static AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLaterDate;
        static AccessTools.FieldRef<SpaceCraftCyclicalMissionController, Spacecraft> fShip;
        static AccessTools.FieldRef<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>> fRoutes;
        static AccessTools.FieldRef<CycleMissionsData, int> fCountMission;
        static AccessTools.FieldRef<EndsDataThisManyTimes, int> fTimes;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            Log = log;
            enabled = cfg.Bind("Missions", "ManualBeforeRoutes", true, "The mission planner also offers a launch building (space elevator, mass driver, ...) that a cyclic route has booked for its next shipment. Your mission goes first and the route sends its shipment afterwards. false: a booked building is not offered, as in the base game.");
            try
            {
                fWindow = AccessTools.FieldRefAccess<PMTab, PlanMissionWindow>("planMissionWindow");
                fLastTry = AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
                fLaterDate = AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("cycleMissionPlanFlyWasCancelAndCreatedLaterDate");
                fShip = AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, Spacecraft>("sc");
                fRoutes = AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>>("SCtoCycleMissionsData");
                fCountMission = AccessTools.FieldRefAccess<CycleMissionsData, int>("countMission");
                fTimes = AccessTools.FieldRefAccess<EndsDataThisManyTimes, int>("count");
                // The list comes last: without the other hooks a booked building must not be offered.
                int n = 0;
                n += Hook(h, AccessTools.Method(typeof(PMTabSchedule), "CreateFly"), "BeforeCreate", true);
                n += Hook(h, AccessTools.Method(typeof(PMTabSchedule), "OnClickScheduleButton", new[] { typeof(bool), typeof(bool).MakeByRefType() }), "AfterSchedule", false);
                n += Hook(h, AccessTools.Method(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission"), "BeforeRoutePlan", true);
                if (n == 3) n += Hook(h, AccessTools.Method(typeof(PMTabSelectLV), "GetListLaunchLV"), "AddBooked", false);
                string line = "Manual missions first: " + n + "/4 hooks; on " + enabled.Value;
                if (n == 4) log.LogInfo(line); else log.LogWarning(line + " (game updated?)");
            }
            catch (Exception e) { log.LogError("Manual missions first failed to hook: " + e); }
        }

        static int Hook(Harmony h, MethodBase target, string name, bool prefix)
        {
            if (target == null) { Log.LogWarning(name + ": game method not found (game updated?)"); return 0; }
            var hm = new HarmonyMethod(typeof(ManualFirst), name);
            if (prefix) h.Patch(target, prefix: hm); else h.Patch(target, postfix: hm);
            return 1;
        }

        static void Warn(string what, Exception e) { if (warned++ < 10) Log.LogWarning(what + ": " + e); }
        static bool On { get { return enabled.Value && !MultiplayerSession(); } }

        // True while a session of Solar Expanse Multiplayer is on, or when that mod is there but no longer says so.
        const string MultiplayerGuid = "com.solo-ship.solarexpansemultiplayer";
        static bool sessionLooked;
        static MethodInfo inSession;
        static bool MultiplayerSession()
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(MultiplayerGuid)) return false;
            try
            {
                if (!sessionLooked)
                {
                    sessionLooked = true;
                    var type = AccessTools.TypeByName("SolarExpanseMultiplayer.Session");
                    if (type != null) inSession = AccessTools.PropertyGetter(type, "InSession");
                }
                return inSession == null || (bool)inSession.Invoke(null, null);
            }
            catch (Exception) { return true; }
        }

        static DateTime Now { get { return MonoBehaviourSingleton<TimeController>.Instance.CurrentTime; } }
        static Company Player { get { return MonoBehaviourSingleton<GameManager>.Instance.Player; } }

        // ---------- bookings ----------

        static bool Uses(MissionInfo m, LaunchVehicle lv)
        {
            return ReferenceEquals(m.launchVehicleInfo2, lv) || (m.ListLaunchVehicleInfo2 != null && m.ListLaunchVehicleInfo2.Contains(lv));
        }

        static IEnumerable<LaunchVehicle> Buildings(MissionInfo m)
        {
            var one = m.launchVehicleInfo2 as LaunchVehicle;
            if (one != null && one.launchVehicleType != null && one.launchVehicleType.FakeForFacility) yield return one;
            if (m.ListLaunchVehicleInfo2 == null) yield break;
            foreach (var i in m.ListLaunchVehicleInfo2)
            {
                var lv = i as LaunchVehicle;
                if (lv != null && lv != one && lv.launchVehicleType != null && lv.launchVehicleType.FakeForFacility) yield return lv;
            }
        }

        static bool Waiting(MissionInfo m) { return m != null && !m.cancel && !m.complete && m.DateLaunch > Now; }

        // The player's route shipments that are planned but have not launched.
        static List<MissionInfo> PlannedShipments()
        {
            var player = Player;
            return MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo
                .Where(m => Waiting(m) && m.company == player && m.missionCreator == MissionInfo.EMissionCreator.Cyclical).ToList();
        }

        // The controller of the route behind a planned shipment, or null when it can't be told for certain.
        // An orbital container of a route flies as a separate pod that points back to the route's own one; that link is not in the
        // save, so after loading the route is found by its ends, launcher and cargo.
        static SpaceCraftCyclicalMissionController RouteOf(MissionInfo m)
        {
            var ship = m.spacecraftInfo2 as Spacecraft;
            if (ship == null || ship.CurrentPhase != Spacecraft.EPhase.PlanedMission || ship.HaveQueuedMissions()) return null;
            var own = ship.cyclicalMissionSCOrbitalContainerShipManagerSCForCyclicalMission;
            foreach (var s in new[] { own, ship })
                if (s != null && s.CraftCyclicalMissionController != null && s.CraftCyclicalMissionController.CycleMissionsData != null)
                    return Matches(s.CraftCyclicalMissionController.CycleMissionsData, m) ? s.CraftCyclicalMissionController : null;
            if (own != null || !ship.spacecraftType.LowOrbitContainer) return null;
            SpaceCraftCyclicalMissionController found = null;
            foreach (var kv in fRoutes(MonoBehaviourSingleton<CycleMissionManager>.Instance))
            {
                var s = kv.Key; var r = kv.Value;
                if (s == null || r == null || r.Company != m.company || !s.spacecraftType.LowOrbitContainer) continue;
                var c = s.CraftCyclicalMissionController;
                if (c == null || c.CycleMissionPlanFlyWas || !Matches(r, m)) continue;
                var lv = m.launchVehicleInfo2 != null ? m.launchVehicleInfo2.GetLaunchVehicleType() : null;
                if (r.LvTypeA != lv) continue;
                var carried = r.cargoAllStart != null ? r.cargoAllStart.Tab : null;
                if (carried != null && m.cargoAll != null && m.cargoAll.listCargo.Any(x => x.resourceType != null && !carried.Contains(x.resourceType))) continue;
                if (found != null) return null;
                found = c;
            }
            return found;
        }

        static bool Matches(CycleMissionsData r, MissionInfo m)
        {
            return (r.A == m.start && r.B == m.target) || (r.B == m.start && r.A == m.target);
        }

        // Same test as ObjectInfoData.GetListLaunchFacility: built, fully powered, switched on.
        static bool Working(ObjectInfoData data, LaunchVehicle lv)
        {
            var f = data.GetFakeLVFromFacilityReverse(lv);
            return f != null && f.BuildProgress >= 1f && f.SinglePowerProductionMultiplier == 1f && data.IsFacilityEnabled(lv);
        }

        // ---------- planner: list booked buildings too ----------

        static void AddBooked(PMTabSelectLV __instance, ObjectInfo objectInfo, List<RowRocketData> __result)
        {
            try
            {
                if (__result == null || objectInfo == null || !On) return;
                var win = fWindow(__instance);
                if (win == null || win.ForCode || win is PlanCyclicalMissionWindow) return;
                var p = win.PMMissionParameter;
                if (p == null || p.Hypothetical || p.ForCyclicalMission || p.FlyCompany != Player) return;
                var data = objectInfo.GetObjectInfoData(p.FlyCompany);
                if (data == null) return;
                foreach (var m in PlannedShipments())
                {
                    if (m.start != objectInfo) continue;
                    foreach (var lv in Buildings(m))
                    {
                        if (__result.Any(r => r.launchVehicle == lv) || !Working(data, lv) || RouteOf(m) == null) continue;
                        __result.Add(new RowRocketData { launchVehicle = lv });
                    }
                }
            }
            catch (Exception e) { Warn("Listing booked launch buildings skipped", e); }
        }

        // ---------- scheduling ----------

        // Right before the game takes the cargo and creates the mission.
        static void BeforeCreate(PMTabSchedule __instance)
        {
            try
            {
                if (!On) return;
                var win = fWindow(__instance);
                var p = win != null ? win.PMMissionParameter : null;
                if (p == null || p.LoadingFromSave || p.ForCyclicalMission || p.FlyCompany != Player || p.LVList == null) return;
                var wanted = p.LVList.OfType<LaunchVehicle>().Where(l => l.launchVehicleType != null && l.launchVehicleType.FakeForFacility).ToList();
                if (wanted.Count == 0) return;
                foreach (var m in PlannedShipments())
                    if (wanted.Any(l => Uses(m, l))) Postpone(m, p.DepartureTimeDate);
            }
            catch (Exception e) { Warn("Postponing a route's shipment failed", e); }
        }

        static void Postpone(MissionInfo m, DateTime until)
        {
            var c = RouteOf(m);
            if (c == null) { Log.LogWarning("Manual mission: no route found for the planned shipment " + m.missionName + ", left as it is"); return; }
            var ship = (Spacecraft)m.spacecraftInfo2;
            var route = c.CycleMissionsData;
            var from = m.start;
            var cargo = m.cargoAll;
            var launch = m.DateLaunch;
            // Set for a shipment planned more than 20 days ahead without its cargo; the game doesn't count those.
            var later = fLaterDate(c);
            bool counted = !later.HasValue || Math.Abs((later.Value - launch).TotalDays) > 1;
            fLaterDate(c) = null;
            c.CycleMissionPlanFlyWas = true;    // CancelMission makes the ship idle, which would plan the next shipment on the spot
            ship.CancelMission(m);
            if (!m.cancel) { Log.LogWarning("Manual mission: the game did not cancel the planned shipment " + m.missionName); return; }
            if (counted) Uncount(route, from, cargo);
            RetryAfter(c, until);
            c.CycleMissionPlanFlyWas = false;
            Log.LogInfo("Manual mission first at " + from.ObjectName + ": shipment of route " + (string.IsNullOrEmpty(route.customNameFromPlanMission) ? route.A.ObjectName + " - " + route.B.ObjectName : route.customNameFromPlanMission)
                + " planned for " + launch.ToString("yyyy-MM-dd") + " waits until after " + until.ToString("yyyy-MM-dd"));
        }

        // The route's daily check passes again one day after the launch, when the building is free, and at the latest after the game's own
        // 30 days: the one-off mission can be cancelled, or another launcher can be free by then.
        static void RetryAfter(SpaceCraftCyclicalMissionController c, DateTime launch)
        {
            var at = launch.AddDays(1 - GameRetryDays);
            fLastTry(c) = at < Now ? at : Now;
        }

        // Booked by a route's shipment that has not left yet.
        internal static bool IsBooked(ILaunchVehicleInfo info)
        {
            try { var lv = info as LaunchVehicle; return lv != null && On && PlannedShipments().Any(m => Uses(m, lv)); }
            catch (Exception e) { Warn("Looking up a booking skipped", e); return false; }
        }

        // The game counts a shipment towards the route's end when it is planned (<TryPlanCycleMission>b__0). Same conditions, backwards.
        static void Uncount(CycleMissionsData r, ObjectInfo start, CargoAll cargo)
        {
            var low = r.A.LowOrbitCustom;
            var above = r.B.parentObjectInfo;
            if (start == r.B || (low != null && low.GetObjectInfo() == r.B) || (above != null && above.LowOrbitCustom == low && r.B.interstellarConstructionFacility))
            {
                if (fCountMission(r) > 0) fCountMission(r)--;
                var times = r.EndsData as EndsDataThisManyTimes;
                if (times != null && fTimes(times) > 0) fTimes(times)--;
            }
            var sum = r.EndsData as EndsDataResourceCount;
            if (sum == null || cargo == null) return;
            var side = start == r.A ? sum.EndsResourceCountDataA : sum.EndsResourceCountDataB;
            if (side == null || side.listData == null) return;
            foreach (var x in cargo.listCargo.Concat(cargo.listCargoToOrbit))
            {
                var part = x.resourceType == null ? null : side.listData.FirstOrDefault(d => d.rd == x.resourceType);
                if (part != null) part.count = Math.Max(0, part.count - x.cargoMass);
            }
        }

        // For an orbital container the game puts the pod in the launcher before it asks its questions (no fuel, contract warning).
        // Answer No and the building stays taken by a pod without a mission. Give it back to the shipment that booked it, or free it.
        static void AfterSchedule(PMTabSchedule __instance)
        {
            try
            {
                if (!On) return;
                var win = fWindow(__instance);
                var p = win != null ? win.PMMissionParameter : null;
                if (p == null || p.FlyCompany != Player || p.LVList == null) return;
                foreach (var lv in p.LVList.OfType<LaunchVehicle>())
                {
                    if (lv.launchVehicleType == null || !lv.launchVehicleType.FakeForFacility || lv.spacecraft == null) continue;
                    if (lv.spacecraft.CurrentPhase != Spacecraft.EPhase.None || lv.spacecraft.HaveQueuedMissions()) continue;
                    var m = MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo.FirstOrDefault(x => Waiting(x) && x.company == p.FlyCompany && Uses(x, lv));
                    var ship = m != null ? m.spacecraftInfo2 as Spacecraft : null;
                    if (ship != null) ship.PutInLaunchVehicle(lv); else if (m == null) lv.spacecraft = null;
                }
            }
            catch (Exception e) { Warn("Freeing the launch building skipped", e); }
        }

        // ---------- the route waits its turn ----------

        // A route that looks for a launcher while a one-off mission holds it fails and tries again in 30 days. Wait for that launch instead.
        static bool BeforeRoutePlan(SpaceCraftCyclicalMissionController __instance, Action<PMMissionParameter, Spacecraft> afterFind, Action<PMMissionParameter> afterFind2)
        {
            try
            {
                if (afterFind != null || afterFind2 != null || __instance.CycleMissionPlanFlyWas) return true;
                var r = __instance.CycleMissionsData;
                var ship = fShip(__instance);
                if (r == null || ship == null || r.Pause || r.wasSetPMParameterForCodeJobSystem || ship.CurrentPhase != Spacecraft.EPhase.None) return true;
                var last = fLastTry(__instance);
                if (last.HasValue && last.Value > Now) fLastTry(__instance) = last = null;   // 1.3.0 could put a route to sleep for years
                if (last.HasValue && (Now - last.Value).TotalDays < GameRetryDays) return true;
                if (r.Company != Player || !On) return true;
                bool back = !ship.spacecraftType.LowOrbitContainer && ship.CurrentlyOnThisObject != r.A && ship.CurrentlyOnThisObject == r.B;
                var start = back ? r.B : r.A;
                var type = back ? r.LvTypeB : r.LvTypeA;
                if (start == null || type == null || !type.FakeForFacility) return true;
                DateTime? free = null;
                foreach (var m in MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo)
                {
                    if (m == null || m.cancel || m.complete || m.company != r.Company || m.start != start || m.missionCreator == MissionInfo.EMissionCreator.Cyclical) continue;
                    if (m.DateLaunch.AddDays(1) <= Now || !Buildings(m).Any(l => l.launchVehicleType == type)) continue;
                    if (!free.HasValue || m.DateLaunch < free.Value) free = m.DateLaunch;
                }
                if (!free.HasValue) return true;
                var list = start.GetListLaunchVehicle(r.Company, true);
                if (list == null || list.Count(x => x.launchVehicle != null && x.launchVehicle.launchVehicleType == type && x.launchVehicle.spacecraft == null) >= r.CountSC) return true;
                RetryAfter(__instance, free.Value);
                if (told++ < 40) Log.LogInfo("Route " + r.customNameFromPlanMission + " waits for the one-off mission leaving " + start.ObjectName + " on " + free.Value.ToString("yyyy-MM-dd"));
                return false;
            }
            catch (Exception e) { Warn("Route wait skipped", e); return true; }
        }
    }
}
