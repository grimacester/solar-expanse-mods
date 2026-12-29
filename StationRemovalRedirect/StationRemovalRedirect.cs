// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station Removal Redirect 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Vanilla: scrapping a space station deletes every route that uses it, but ships already flying a leg
// to it keep going, "arrive" at an object that no longer exists and are lost with their cargo.
// This plugin, at the moment a station is scrapped, points everything at it to the orbit of the body it
// circled (e.g. MARS [ORBIT]) instead:
//   - routes keep running, with that end moved to the orbit (they are not deleted);
//   - ships in flight to the station arrive in that orbit and unload there;
//   - ships docked at the station are moved to that orbit.
// On loading a save it also rescues ships still heading to, or sitting at, a station scrapped earlier.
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
using Game.VisualizationScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Manager;

namespace StationRemovalRedirect
{
    [BepInPlugin("com.grimacester.solarexpanse.stationremovalredirect", "Station Removal Redirect", "1.0.2")]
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
            new Harmony(HarmonyId).Patch(target, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("DestroyPre", BindingFlags.Static | BindingFlags.NonPublic)));
            try { LoadSaveManager.StaticOnSaveStateLoaded += OnLoaded; } catch (Exception e) { Log.LogWarning("Load hook not set: " + e.Message); }
            Log.LogInfo("Station Removal Redirect 1.0.2 active");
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
                int r = Routes(d), t = Trajectories(d), s = Ships(d);
                Log.LogWarning("Station " + __instance.ObjectName + " scrapped: " + r + " route end(s), " + t + " flight(s) and " + s + " ship(s) moved to " + orbit.ObjectName);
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
            try
            {
                var d = new Dictionary<ObjectInfo, ObjectInfo>();
                foreach (var tr in Live<TrajectoryObject>())
                    foreach (var f in new[] { fEnd, fEndReal })
                        Consider(f != null ? f.GetValue(tr) as ObjectInfo : null, d);
                foreach (var sc in Live<Spacecraft>())
                {
                    Consider(fOn.GetValue(sc) as ObjectInfo, d);
                    foreach (var f in fShipTargets) Consider(f.GetValue(sc) as ObjectInfo, d);
                }
                if (d.Count == 0) yield break;
                int r = Routes(d), t = Trajectories(d), s = Ships(d);
                Log.LogWarning("Load: " + string.Join(", ", d.Select(kv => kv.Key.ObjectName + " -> " + kv.Value.ObjectName).ToArray()) + " (scrapped stations): " + r + " route end(s), " + t + " flight(s), " + s + " ship(s) redirected");
            }
            catch (Exception e) { Log.LogWarning("Station Removal Redirect load check skipped: " + e.Message); }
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

        static int Routes(Dictionary<ObjectInfo, ObjectInfo> d)
        {
            int n = 0;
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            if (mgr == null) return 0;
            var seen = new HashSet<CycleMissionsData>();
            foreach (var fi in new[] { fRoutes, fRoutesPending })
            {
                var dict = fi != null ? fi.GetValue(mgr) as IDictionary : null;
                if (dict == null) continue;
                foreach (var v in dict.Values)
                {
                    var cm = v as CycleMissionsData;
                    if (cm == null || !seen.Add(cm)) continue;
                    foreach (var f in new[] { fA, fB })
                    {
                        var o = f.GetValue(cm) as ObjectInfo;
                        ObjectInfo to;
                        if (o != null && d.TryGetValue(o, out to)) { f.SetValue(cm, to); n++; }
                    }
                }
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
                    n++;
                    if (logs++ < 20) Log.LogInfo("Ship " + sc.ID + " moved from scrapped " + on.ObjectName + " to " + to.ObjectName);
                }
            }
            return n;
        }
    }
}
