// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station Removal Redirect 1.0.3 - BepInEx 5 plugin for Solar Expanse.
// Vanilla: scrapping a space station deletes every route that uses it, but ships already flying a leg
// to it keep going, "arrive" at an object that no longer exists and are lost with their cargo.
// This plugin, at the moment a station is scrapped, points everything at it to the orbit of the body it
// circled (e.g. MARS [ORBIT]) instead:
//   - routes keep running, with that end moved to the orbit (they are not deleted);
//   - ships in flight to the station arrive in that orbit and unload there;
//   - ships docked at the station are moved to that orbit.
// On loading a save it also rescues ships still heading to, or sitting at, a station scrapped earlier.
// 1.0.3: the game writes the ends of a route, and the start and target of a mission, into the save from copies made when they were
// planned. Those copies kept the scrapped station, so the route pointed at it again after a load, or lost its ship. They are changed
// too, and older saves are corrected while they load. Flights planned from the station start in the orbit, and a cancelled one gives
// its cargo and fuel back there. A route between the station and that same orbit ends: both ends would be the same place. So does a
// route whose ship was still being built on the station, or whose launcher stood on it.
// Only space stations (ids the game gives as body + 11000 + 1000 * n) are affected.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CustomUpdate;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.VisualizationScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Manager;

namespace StationRemovalRedirect
{
    [BepInPlugin("com.grimacester.solarexpanse.stationremovalredirect", "Station Removal Redirect", "1.0.3")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.stationremovalredirect";
        static bool started;
        static ManualLogSource Log;
        static Plugin inst;
        static int logs;

        static readonly FieldInfo fRoutes = AccessTools.Field(typeof(CycleMissionManager), "SCtoCycleMissionsData");
        static readonly FieldInfo fRoutesPending = AccessTools.Field(typeof(CycleMissionManager), "toAddAfterBuild");
        static readonly FieldInfo fA = AccessTools.Field(typeof(CycleMissionsData), "a");
        static readonly FieldInfo fB = AccessTools.Field(typeof(CycleMissionsData), "b");
        static readonly FieldInfo fEnd = AccessTools.Field(typeof(TrajectoryObject), "endObjectInfo");
        static readonly FieldInfo fEndReal = AccessTools.Field(typeof(TrajectoryObject), "endReal");
        static readonly FieldInfo fStart = AccessTools.Field(typeof(TrajectoryObject), "startObjectInfo");
        static readonly FieldInfo fStartReal = AccessTools.Field(typeof(TrajectoryObject), "startReal");
        static readonly FieldInfo fSaved = AccessTools.Field(typeof(CycleMissionManager), "dictionaryMission");
        static readonly FieldInfo fStartLast = AccessTools.Field(typeof(SpaceCraftCyclicalMissionController), "startLast");
        static readonly FieldInfo fTargetLast = AccessTools.Field(typeof(SpaceCraftCyclicalMissionController), "targetLast");
        static readonly FieldInfo fOn = AccessTools.Field(typeof(Spacecraft), "currentlyOnThisObject");
        static readonly FieldInfo[] fShipTargets = new[] { "targetFake", "trajectoryObjectEndObjectInfoCopy", "asteroidImpactChangeTo" }
            .Select(n => AccessTools.Field(typeof(Spacecraft), n)).Where(f => f != null).ToArray();
        static readonly MethodInfo mSetOn = AccessTools.Method(typeof(Spacecraft), "SetCurrentlyOnThisObject", new[] { typeof(ObjectInfo) });

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            inst = this;
            var target = AccessTools.Method(typeof(ObjectInfo), "VirtualDestroy", new[] { typeof(ObjectInfo) });
            if (target == null || fA == null || fB == null || fEnd == null || fRoutes == null) { Log.LogWarning("Station Removal Redirect: game code not found (game updated?); not active"); return; }
            var h = new Harmony(HarmonyId);
            h.Patch(target, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("DestroyPre", BindingFlags.Static | BindingFlags.NonPublic)));
            var load = AccessTools.Method(typeof(Game.Company), "LoadCyclicalMission");
            if (load != null) h.Patch(load, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("LoadPre", BindingFlags.Static | BindingFlags.NonPublic)));
            else Log.LogWarning("Route load code not found; routes in older saves are only corrected after the load");
            var loadFlights = AccessTools.Method(typeof(Game.Company), "LoadMission");
            if (loadFlights != null) h.Patch(loadFlights, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("LoadFlightsPre", BindingFlags.Static | BindingFlags.NonPublic)));
            else Log.LogWarning("Flight load code not found; flights in older saves are only corrected after the load");
            try { LoadSaveManager.StaticOnSaveStateLoaded += OnLoaded; } catch (Exception e) { Log.LogWarning("Load hook not set: " + e.Message); }
            Log.LogInfo("Station Removal Redirect 1.0.3 active");
        }

        static bool Loading()
        {
            try { return LoadSaveManager.OnExtractAllFromSaveData; } catch { return false; }
        }

        // The orbit object of the body a space station circles, or null if o is not a station.
        static ObjectInfo OrbitFor(ObjectInfo o)
        {
            try
            {
                if (o == null) return null;
                var p = o.parentObjectInfo;
                if (p == null) return null;
                int k = o.id - p.id - 11000;
                if (k < 0 || k % 1000 != 0) return null;
                var nb = p.LowOrbitCustom;
                var orbit = nb != null ? nb.GetObjectInfo() : null;
                if (orbit == null || orbit == o || orbit.IsInGameDestroy) return null;
                return orbit;
            }
            catch { return null; }
        }

        // Runs before the game deletes the station's routes, so they are moved instead.
        static void DestroyPre(ObjectInfo __instance)
        {
            try
            {
                if (__instance == null || __instance.IsInGameDestroy || Loading()) return;
                var orbit = OrbitFor(__instance);
                if (orbit == null) return;
                var d = new Dictionary<ObjectInfo, ObjectInfo> { { __instance, orbit } };
                Crew(__instance, orbit);
                var end = new List<CycleMissionsData>();
                var same = new List<MissionInfo>();
                int t = Trajectories(d), m = Missions(d, same), r = Routes(d, end), s = Ships(d);
                End(end, same);
                Log.LogWarning("Station " + __instance.ObjectName + " scrapped: " + r + " route end(s), " + t + " flight(s), " + m + " planned start(s) and " + s + " ship(s) moved to " + orbit.ObjectName);
            }
            catch (Exception e) { Log.LogWarning("Station Removal Redirect skipped: " + e.Message); }
        }

        static void OnLoaded(bool ok)
        {
            if (inst != null) inst.StartCoroutine(AfterLoad());
        }

        // After a load, rescue ships still pointing at stations scrapped before this plugin was installed.
        static IEnumerator AfterLoad()
        {
            yield return null;
            yield return null;
            Check();
            // The game makes the saved flights one by one over the next frames. One more look when the last is there.
            float t0 = Time.realtimeSinceStartup;
            int quiet = 0;
            while (quiet < 30 && Time.realtimeSinceStartup - t0 < 180)
            {
                var todo = fTodo == null || GameManager.Instance == null ? null : fTodo.GetValue(GameManager.Instance) as ICollection;
                quiet = todo != null && todo.Count > 0 ? 0 : quiet + 1;
                yield return null;
            }
            Check();
            crewFrom.Clear();
        }
        static readonly FieldInfo fTodo = AccessTools.Field(typeof(GameManager), "list");
        static readonly HashSet<ObjectInfo> crewFrom = new HashSet<ObjectInfo>();

        static void Check()
        {
            try
            {
                foreach (var o in crewFrom) { var orbit = OrbitFor(o); if (orbit != null) Crew(o, orbit); }
                var d = new Dictionary<ObjectInfo, ObjectInfo>();
                foreach (var tr in Live<TrajectoryObject>())
                    foreach (var f in new[] { fEnd, fEndReal })
                        Consider(f != null ? f.GetValue(tr) as ObjectInfo : null, d);
                foreach (var sc in Live<Spacecraft>())
                {
                    Consider(fOn.GetValue(sc) as ObjectInfo, d);
                    foreach (var f in fShipTargets) Consider(f.GetValue(sc) as ObjectInfo, d);
                }
                foreach (var c in AllRoutes()) { Consider(c.Value.A, d); Consider(c.Value.B, d); }
                foreach (var mi in MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo) if (Open(mi)) Consider(mi.start, d);
                if (d.Count == 0) return;
                var end = new List<CycleMissionsData>();
                var same = new List<MissionInfo>();
                int t = Trajectories(d), m = Missions(d, same), r = Routes(d, end), s = Ships(d);
                End(end, same);
                Log.LogWarning("Load: " + string.Join(", ", d.Select(kv => kv.Key.ObjectName + " -> " + kv.Value.ObjectName).ToArray()) + " (scrapped stations): " + r + " route end(s), " + t + " flight(s), " + m + " planned start(s), " + s + " ship(s) redirected");
            }
            catch (Exception e) { Log.LogWarning("Station Removal Redirect load check skipped: " + e.Message); }
        }

        // The ids in the save, before the game looks for each route's ship at one of its ends.
        static void LoadPre(Game.CompanyDataSave __0, List<Spacecraft> __2)
        {
            try
            {
                if (__0 == null || __0.listMissionCyclical == null) return;
                foreach (var s in __0.listMissionCyclical)
                {
                    if (s == null) continue;
                    int a = Alive(s.A), b = Alive(s.B);
                    if (a == b || (a == s.A && b == s.B)) continue;   // both ends the same: ended after the load
                    // A ship saved on the scrapped station is only found there; ship and route are moved together after the load.
                    if (__2 != null && __2.Any(x => x != null && (x.ID == s.scID || (s.scIDList != null && s.scIDList.Contains(x.ID)))
                        && fOn.GetValue(x) is ObjectInfo on && on.IsInGameDestroy)) continue;
                    Log.LogWarning("Load: a route in the save still used a scrapped station; its ends " + s.A + " and " + s.B + " are now " + a + " and " + b);
                    s.A = a; s.B = b;
                }
            }
            catch (Exception e) { Log.LogWarning("Route check while loading skipped: " + e.Message); }
        }

        // Flights are made from these one by one in the frames after the load, too late for AfterLoad.
        static void LoadFlightsPre(Game.CompanyDataSave __0)
        {
            try
            {
                if (__0 == null || __0.listMission == null) return;
                crewFrom.Clear();
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                int n = 0;
                foreach (var m in __0.listMission)
                {
                    if (m == null || m.cancel || m.arrival < now) continue;
                    int id; bool hit = false;
                    if (m.start != null && m.target != null && m.start.Object is ObjectInfo p && m.target.Object is ObjectInfo q && Alive(p.id) == Alive(q.id)) continue;   // from a place to itself: left to the check after the load
                    if (m.target != null && m.target.Object is ObjectInfo t && (id = Alive(t.id)) != t.id) { m.target = new IdForObjectInfo(id); hit = true; }
                    if (m.departureTimeDate > now && !m.scIsFromFacility && m.start != null && m.start.Object is ObjectInfo o && (id = Alive(o.id)) != o.id)
                    {
                        m.start = new IdForObjectInfo(id); hit = true; crewFrom.Add(o);
                        Refund(m.cargoAllData, o.id, id);
                        if (m.transaction != null && fPaidAt != null)
                            foreach (var x in m.transaction) if (x != null && (int)fPaidAt.GetValue(x) == o.id) fPaidAt.SetValue(x, id);
                    }
                    if (hit) n++;
                }
                if (n > 0) Log.LogWarning("Load: " + n + " flight(s) in the save still used a scrapped station; they use the orbit there now");
            }
            catch (Exception e) { Log.LogWarning("Flight check while loading skipped: " + e.Message); }
        }
        static readonly FieldInfo fPaidAt = AccessTools.Field(typeof(Game.ObjectInfoDataScripts.ObjectInfoData.TransactionRemoveResource), "objectInfoDataID");

        // Where the cargo of a cancelled flight goes back to: in the save, and in the game.
        static void Refund(Game.ObjectInfoDataScripts.CargoAllData c, int from, int to)
        {
            if (c == null) return;
            foreach (var l in new[] { c.listCargoData, c.listCargoDataToOrbit, c.listCargoGravityAssists })
                if (l != null) foreach (var x in l) if (x != null && x.idObjectInfoToRevert == from) x.idObjectInfoToRevert = to;
            if (c.cargoFuel != null && c.cargoFuel.idObjectInfoToRevert == from) c.cargoFuel.idObjectInfoToRevert = to;
        }

        static void Refund(Game.ObjectInfoDataScripts.CargoAll c, ObjectInfo from, ObjectInfo to)
        {
            if (c == null) return;
            foreach (var l in new[] { c.listCargo, c.listCargoToOrbit, c.listCargoGravityAssists })
                if (l != null) foreach (var x in l) if (x != null && x.objectInfo != null && x.objectInfo.GetObjectInfo() == from) x.objectInfo = to;
            if (c.cargoFuel != null && c.cargoFuel.objectInfo != null && c.cargoFuel.objectInfo.GetObjectInfo() == from) c.cargoFuel.objectInfo = to;
        }

        // The people still on the station. A flight planned from there takes its crew only when it leaves.
        static void Crew(ObjectInfo from, ObjectInfo to)
        {
            foreach (var a in from.ObjectsInfoData.ToList())
            {
                if (a == null || a.company == null || a.CrewResource == null || a.CrewResource.Value <= 0) continue;
                var b = to.GetObjectInfoData(a.company);
                if (b == null || b.CrewResource == null) continue;
                double v = a.CrewResource.Value;
                b.CrewResource.Value += v; a.CrewResource.Value = 0;
                Log.LogInfo(v.ToString("0") + " people moved from " + from.ObjectName + " to " + to.ObjectName);
            }
        }

        static int Alive(int id)
        {
            var o = MonoBehaviourSingleton<ObjectInfoManager>.Instance.GetByID(id);
            if (o == null || !o.IsInGameDestroy) return id;
            var orbit = OrbitFor(o);
            return orbit == null ? id : orbit.id;
        }

        static void Consider(ObjectInfo o, Dictionary<ObjectInfo, ObjectInfo> d)
        {
            if (o == null || d.ContainsKey(o) || !o.IsInGameDestroy) return;
            var orbit = OrbitFor(o);
            if (orbit != null) d[o] = orbit;
        }

        static IEnumerable<T> Live<T>() where T : Component
        {
            return Resources.FindObjectsOfTypeAll<T>().Where(x => x != null && x.gameObject.scene.IsValid());
        }

        static List<KeyValuePair<object, CycleMissionsData>> AllRoutes()
        {
            var l = new List<KeyValuePair<object, CycleMissionsData>>();
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            if (mgr == null) return l;
            foreach (var fi in new[] { fRoutes, fRoutesPending })
            {
                var dict = fi != null ? fi.GetValue(mgr) as IDictionary : null;
                if (dict == null) continue;
                foreach (DictionaryEntry kv in dict)
                    if (kv.Value is CycleMissionsData c) l.Add(new KeyValuePair<object, CycleMissionsData>(kv.Key, c));
            }
            return l;
        }

        static int Routes(Dictionary<ObjectInfo, ObjectInfo> d, List<CycleMissionsData> end)
        {
            int n = 0;
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            var moved = new HashSet<CycleMissionsData>();
            foreach (var kv in AllRoutes())
            {
                var cm = kv.Value;
                var ship = kv.Key as Spacecraft;
                ObjectInfo to;
                // Its launcher, or the ship itself half built, was lost with the station: nothing is left to fly it.
                if (ship != null && ship.scFromFacility && cm.A != null && d.TryGetValue(cm.A, out to)) { fA.SetValue(cm, to); end.Add(cm); continue; }
                if (kv.Key is Data.SpacecraftConstructData build && build.GetActualPosition() is ObjectInfo at && d.TryGetValue(at, out to))
                {
                    if (cm.cargoAllStart != null) cm.cargoAllStart.ReleaseSpaceModule(to.GetObjectInfoData(cm.Company));   // the game forgets these for a ship not built yet
                    end.Add(cm);
                    continue;
                }
                bool idleAtA = ship != null && (int)ship.CurrentPhase == 0 && fOn.GetValue(ship) as ObjectInfo == cm.A;
                foreach (var f in new[] { fA, fB })
                {
                    var o = f.GetValue(cm) as ObjectInfo;
                    if (o != null && d.TryGetValue(o, out to)) { f.SetValue(cm, to); n++; moved.Add(cm); }
                }
                if (moved.Contains(cm) && cm.A == cm.B)
                {
                    // The fuel kept for the way back. The game gives it back by where the ship is, which both ends being one place would confuse.
                    if (ship != null && !idleAtA && cm.VirtualStorageForFuel != null)
                    {
                        cm.A.GetObjectInfoData(cm.Company).AddResources(cm.VirtualStorageForFuel);
                        cm.VirtualStorageForFuel = null; cm.AtoBMaxLeftOver = null;
                    }
                    end.Add(cm);
                }
                var ctrl = ship == null ? null : ship.CraftCyclicalMissionController;
                if (ctrl == null) continue;
                foreach (var f in new[] { fStartLast, fTargetLast })
                {
                    var o = f == null ? null : f.GetValue(ctrl) as ObjectInfo;
                    if (o != null && d.TryGetValue(o, out to)) f.SetValue(ctrl, to);
                }
            }
            var all = fSaved == null ? null : fSaved.GetValue(mgr) as IDictionary;
            if (all != null)
                foreach (var v in all.Values)
                    if (v is IEnumerable l)
                        foreach (var x in l)
                            if (x is CycleMissionManager.PMMissionParameterCyclicalDataSave s && s.cycleMissionsData != null && moved.Contains(s.cycleMissionsData))
                            { s.A = s.cycleMissionsData.A.id; s.B = s.cycleMissionsData.B.id; }
            return n;
        }

        // After the ships have moved: the cargo of a leg not launched yet goes back to where the ship is.
        static void End(List<CycleMissionsData> end, List<MissionInfo> same)
        {
            foreach (var m in same)
            {
                try
                {
                    if (m.cancel || !(m.spacecraftInfo2 is Spacecraft sc) || (sc.CycleMissionsData != null && end.Contains(sc.CycleMissionsData))) continue;
                    m.Cancel();
                    if (sc.GetMissionInfo() == m || sc.HaveQueuedMissions()) sc.CancelMission(m);
                    Log.LogInfo("Flight " + m.missionName + " cancelled: it would start and end in " + m.target.ObjectName);
                }
                catch (Exception e) { Log.LogWarning("Flight " + m.missionName + " could not be cancelled: " + e.Message); }
            }
            foreach (var cm in end.Distinct())
            {
                string name = (cm.A == null ? "?" : cm.A.ObjectName) + " to " + (cm.B == null ? "?" : cm.B.ObjectName);
                try { MonoBehaviourSingleton<CycleMissionManager>.Instance.RemoveCycleMission(cm); Log.LogInfo("Route " + name + " ended with the scrapped station"); }
                catch (Exception e) { Log.LogWarning("Route " + name + " could not be ended: " + e.Message); }
            }
        }

        // Planned, not launched yet.
        static bool Open(MissionInfo m)
        {
            return m != null && !m.cancel && !m.complete && m.trajectoryObject != null && m.DateLaunch > MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
        }

        // What the game keeps for each mission besides its trajectory: the copy for the save, and where a cancelled one's fuel goes.
        static int Missions(Dictionary<ObjectInfo, ObjectInfo> d, List<MissionInfo> same)
        {
            int n = 0;
            var mgr = MonoBehaviourSingleton<MissionInfoManager>.Instance;
            foreach (var m in mgr.ListMissionInfo)
            {
                if (m == null || m.cancel || m.complete) continue;
                try
                {
                    ObjectInfo to;
                    var save = mgr.GetMissionInfoSaveFromMissionInfo(m);
                    if (save != null && save.target != null && save.target.Object is ObjectInfo t && d.TryGetValue(t, out to) && (save.start == null || save.start.Object as ObjectInfo != to)) save.target = new IdForObjectInfo(to);
                    if (!Open(m)) continue;
                    var from = m.start;
                    if (from != null && d.TryGetValue(from, out to)) { Refund(m.cargoAll, from, to); if (save != null) Refund(save.cargoAllData, from.id, to.id); }
                    if (from != null && d.TryGetValue(from, out to) && !(m.spacecraftInfo2 is Spacecraft own && own.scFromFacility))
                    {
                        foreach (var f in new[] { fStart, fStartReal })
                            if (f != null && f.GetValue(m.trajectoryObject) is ObjectInfo o && d.ContainsKey(o)) f.SetValue(m.trajectoryObject, to);
                        if (save != null) save.start = new IdForObjectInfo(to);
                        n++;
                    }
                    if (m.start != null && m.start == m.target && d.ContainsValue(m.start)) same.Add(m);   // the targets were moved before
                    if (m.transactionToCancel == null) continue;
                    foreach (var x in m.transactionToCancel)
                        if (x != null && x.ObjectInfoData != null && x.ObjectInfoData.ObjectInfo != null && d.TryGetValue(x.ObjectInfoData.ObjectInfo, out to))
                            x.ObjectInfoData = to.GetObjectInfoData(m.company);
                }
                catch (Exception e) { if (logs++ < 20) Log.LogWarning("Mission not moved: " + e.Message); }
            }
            return n;
        }

        static int Trajectories(Dictionary<ObjectInfo, ObjectInfo> d)
        {
            int n = 0;
            foreach (var tr in Live<TrajectoryObject>())
            {
                bool hit = false;
                foreach (var f in new[] { fEnd, fEndReal })
                {
                    if (f == null) continue;
                    var o = f.GetValue(tr) as ObjectInfo;
                    ObjectInfo to;
                    if (o != null && d.TryGetValue(o, out to)) { f.SetValue(tr, to); hit = true; }
                }
                if (hit) n++;
            }
            return n;
        }

        static int Ships(Dictionary<ObjectInfo, ObjectInfo> d)
        {
            int n = 0;
            foreach (var sc in Live<Spacecraft>())
            {
                ObjectInfo to;
                foreach (var f in fShipTargets)
                {
                    var o = f.GetValue(sc) as ObjectInfo;
                    if (o != null && d.TryGetValue(o, out to)) f.SetValue(sc, to);
                }
                var on = fOn.GetValue(sc) as ObjectInfo;
                if (on != null && d.TryGetValue(on, out to))
                {
                    try { mSetOn.Invoke(sc, new object[] { to }); } catch { fOn.SetValue(sc, to); }
                    if (fOn.GetValue(sc) as ObjectInfo != to) continue;   // the game refuses for some special ships
                    n++;
                    if (logs++ < 20) Log.LogInfo("Ship " + sc.ID + " moved from scrapped " + on.ObjectName + " to " + to.ObjectName);
                }
            }
            return n;
        }
    }
}
