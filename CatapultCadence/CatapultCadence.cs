// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Catapult Cadence
// A magnetic catapult on a cyclic route fires one pod and then sits idle until that pod lands, which is
// about once a year on an asteroid -> Mars run. With this mod each catapult route can fire again 30 days
// (configurable) after its last shot: the pod in flight is released from the route and flies on as an
// ordinary one-off mission, and the route moves to a fresh pod from the same catapult, which plans its next
// shot as usual. Each pod is a real ship, drawn on the map and delivered by the game when it lands.
// Released pods' paths are hidden from every map layer by default (setting PodLayer: Hidden, Missions or
// Cyclic). Only the player's catapults; at most MaxPodsPerCatapult pods in flight per site.
// 2.7.1: a route that needs two or more catapults at once gets its turn on a shared stack.
// 2.7.0: several routes can share one catapult and take turns (Turns below); a route that lacks goods does not hold up the others.
// The catapult is offered for another route from the start, not only after the first pod is released. Extra pods are found again on
// load even when Enabled is off. Routes that use several catapults at once move on with all their pods.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.VisualizationScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Data.ScriptableObject;
using CustomUpdate;

namespace CatapultCadence
{
    public enum PodLayerChoice { Missions, Hidden, Cyclic }

    [BepInPlugin("com.grimacester.solarexpanse.catapultcadence", "Catapult Cadence", "2.7.1")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> CooldownDays;
        internal static ConfigEntry<int> MaxPods;
        internal static ConfigEntry<PodLayerChoice> PodLayer;
        internal static ConfigEntry<bool> LaunchSoonest;
        internal const int PoolBase = 1000;   // pod indices from here up never clash with real catapult units
        DateTime? lastScan;
        float nextHide; int hideErrs;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Let cyclic catapult routes fire again after the cooldown, using extra pods.");
            CooldownDays = Config.Bind("General", "CooldownDays", 30f, "Days after a shot before the route may fire again.");
            MaxPods = Config.Bind("General", "MaxPodsPerCatapult", 24, "Most released pods in flight at once from one catapult site.");
            PodLayer = Config.Bind("General", "PodLayer", PodLayerChoice.Hidden, "Catapult pods' path lines: Hidden (default; pods stay visible, lines are not drawn), Missions (released pods move to the mission layer), or Cyclic (vanilla).");
            LaunchSoonest = Config.Bind("General", "LaunchSoonest", true, "Catapults launch on the soonest date instead of waiting for the cheapest window (they burn no fuel). Within the first CooldownDays a later date that arrives sooner wins; the route still fires again CooldownDays after planning.");
            new Harmony("com.grimacester.solarexpanse.catapultcadence").PatchAll();
            Log.LogInfo("Catapult Cadence active");
        }

        internal static DateTime? Now()
        {
            try
            {
                if (MonoBehaviourSingleton<Manager.TimeController>.InstanceIsNull) return null;
                return MonoBehaviourSingleton<Manager.TimeController>.Instance.CurrentTime;
            }
            catch { return null; }
        }

        void Update()
        {
            if (!Enabled.Value) return;
            if (MonoBehaviourSingleton<CycleMissionManager>.InstanceIsNull) return;
            if (Time.unscaledTime >= nextHide)
            {
                nextHide = Time.unscaledTime + 1f;
                try { Cadence.HidePods(); } catch (Exception e) { if (hideErrs++ < 5) Log.LogWarning("Pod hide failed: " + e.Message); }
            }
            var now = Now(); if (now == null) return;
            if (lastScan.HasValue && Math.Abs((now.Value - lastScan.Value).TotalHours) < 12) return;
            lastScan = now;
            try { Cadence.Scan(now.Value); }
            catch (Exception e) { Log.LogError("Catapult scan failed: " + e); }
        }
    }

    internal static class Cadence
    {
        static readonly AccessTools.FieldRef<Spacecraft, DateTime> fLaunch = AccessTools.FieldRefAccess<Spacecraft, DateTime>("launchTime");
        static readonly AccessTools.FieldRef<Spacecraft, TrajectoryObject> fTraj = AccessTools.FieldRefAccess<Spacecraft, TrajectoryObject>("trajectoryObject");
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>> fSC2D =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>>("SCtoCycleMissionsData");
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Company, List<CycleMissionManager.PMMissionParameterCyclicalDataSave>>> fSaves =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Company, List<CycleMissionManager.PMMissionParameterCyclicalDataSave>>>("dictionaryMission");
        static readonly AccessTools.FieldRef<ObjectInfoData, Dictionary<ObjectInfoData.FacilityIntTuple, Spacecraft>> fFakes =
            AccessTools.FieldRefAccess<ObjectInfoData, Dictionary<ObjectInfoData.FacilityIntTuple, Spacecraft>>("fakeSCFromFacilityList");
        static readonly AccessTools.FieldRef<CycleMissionsData, List<ISpacecraftInfo>> fListSC = AccessTools.FieldRefAccess<CycleMissionsData, List<ISpacecraftInfo>>("listSC");
        internal static readonly MethodInfo mGetFake = AccessTools.Method(typeof(ObjectInfoData), "GetFakeSCFromFacility");
        static readonly HashSet<int> warnedFull = new HashSet<int>();
        // days a route's pod waited after planning for a faster trip; the route's next shot comes that much sooner
        internal static readonly Dictionary<Spacecraft, double> Waits = new Dictionary<Spacecraft, double>();

        internal static bool IsPlayerCatapult(Spacecraft sc)
        {
            if (sc == null || sc.spacecraftType == null || !sc.spacecraftType.MagneticCatapult) return false;
            var co = sc.GetCompany();
            return co != null && co.IsPlayer;
        }

        internal static Spacecraft MintFake(ObjectInfoData data, Facility f, int index, SpacecraftType type)
        {
            var key = new ObjectInfoData.FacilityIntTuple { facility = f, i = index };
            return mGetFake.Invoke(data, new object[] { key, type }) as Spacecraft;
        }

        internal static void Scan(DateTime now)
        {
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            var routes = fSC2D(mgr);
            if (routes == null) return;
            foreach (var kv in routes.ToList())
            {
                var sc = kv.Key; var d = kv.Value;
                if (sc == null || d == null || !IsPlayerCatapult(sc)) continue;
                Unstick(sc, d, now);
                if (sc.CurrentPhase != Spacecraft.EPhase.Fly) continue;
                Shot(sc, d, now);
                double waited; Waits.TryGetValue(sc, out waited);
                if ((now - fLaunch(sc)).TotalDays < Math.Max(1, Plugin.CooldownDays.Value - waited)) continue;
                var traj = fTraj(sc);
                if (traj == null || (traj.EndDate - now).TotalDays < 2) continue;   // about to land anyway
                Handoff(mgr, routes, sc, d);
            }
            // a pod that landed starts afresh (kept until then: a released pod still says when its catapult is free again)
            foreach (var sc in Waits.Keys.ToList())
            {
                CycleMissionsData d;
                if (sc == null || sc.CurrentPhase == Spacecraft.EPhase.None && !Planned(sc, sc != null && routes.TryGetValue(sc, out d) ? d : null)) Waits.Remove(sc);
            }
        }

        static bool Planned(Spacecraft sc, CycleMissionsData d)
        {
            var ctl = sc.CraftCyclicalMissionController;
            return d != null && (d.wasSetPMParameterForCodeJobSystem || ctl != null && ctl.CycleMissionPlanFlyWas);
        }

        // ---------- turns: several routes on one launcher ----------
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
        static readonly Dictionary<CycleMissionsData, DateTime> lastShot = new Dictionary<CycleMissionsData, DateTime>();
        static readonly Dictionary<CycleMissionsData, DateTime> aheadSince = new Dictionary<CycleMissionsData, DateTime>();
        const double RetryDays = 30;   // the game tries a route without goods again after this many days
        const double PatienceDays = 3; // a route whose turn it is but that never tries (held back by something else) is passed over
        // 2.7.1: a route that needs more catapults at once than are free now. The others wait for it, or they would take each one as it gets
        // ready and it would never shoot; but no longer than a catapult needs to get ready.
        static readonly Dictionary<CycleMissionsData, DateTime> shortSince = new Dictionary<CycleMissionsData, DateTime>();

        static Facility LauncherOf(Dictionary<ObjectInfoData.FacilityIntTuple, Spacecraft> fakes, Spacecraft sc)
        {
            foreach (var kv in fakes) if (ReferenceEquals(kv.Value, sc)) return kv.Key.facility;
            return null;
        }

        // the pods of a route: its own and, when it uses several catapults at once, the ones that fly along
        static IEnumerable<Spacecraft> PodsOf(Spacecraft lead, CycleMissionsData d)
        {
            yield return lead;
            var ls = fListSC(d);
            if (ls != null) foreach (var i in ls) { var s = i as Spacecraft; if (s != null && !ReferenceEquals(s, lead)) yield return s; }
        }

        internal static bool OnRoute(Dictionary<Spacecraft, CycleMissionsData> routes, Spacecraft sc)
        {
            if (routes == null || sc == null) return false;
            if (routes.ContainsKey(sc)) return true;
            foreach (var kv in routes)
            {
                if (!IsPlayerCatapult(kv.Key) || kv.Value == null) continue;
                var ls = fListSC(kv.Value);
                if (ls != null) foreach (var i in ls) if (ReferenceEquals(i, sc)) return true;
            }
            return false;
        }

        // Notes the shot of a pod. The pod keeps its launch time after landing, so a flight too short to be seen counts too.
        static void Shot(Spacecraft sc, CycleMissionsData d, DateTime now)
        {
            DateTime t = fLaunch(sc), had;
            if (t <= now && (!lastShot.TryGetValue(d, out had) || had > now || t > had)) lastShot[d] = t;
        }

        // when this idle route shot last; after a load from the game's list of flights
        static DateTime LastShot(Spacecraft sc, CycleMissionsData d, DateTime now)
        {
            DateTime t;
            if (!lastShot.TryGetValue(d, out t) || t > now)
            {
                t = DateTime.MinValue;
                var routes = Routes(); CycleMissionsData of;   // a flight by another route's pod is not this route's, also between the same two places
                foreach (var m in MonoBehaviourSingleton<Manager.MissionInfoManager>.Instance.ListMissionInfo)
                    if (m != null && !m.cancel && m.missionCreator == MissionInfo.EMissionCreator.Cyclical && m.start == d.A && m.target == d.B
                        && m.company == sc.GetCompany() && m.DateLaunch <= now && m.DateLaunch > t
                        && !(m.spacecraftInfo2 is Spacecraft p && routes != null && routes.TryGetValue(p, out of) && !ReferenceEquals(of, d))) t = m.DateLaunch;
                lastShot[d] = t;
            }
            Shot(sc, d, now);
            return lastShot[d];
        }

        // May this route plan its next shot now? Routes that share a launcher take turns: the one that shot longest ago goes first,
        // unless it lacks goods (the game then lets it wait a month) or is paused. A launcher is free again when its last pod has
        // landed or CooldownDays after its shot, as for a route on its own.
        internal static bool MayPlan(Spacecraft sc, DateTime now)
        {
            var routes = Routes(); CycleMissionsData mine;
            if (routes == null || !routes.TryGetValue(sc, out mine) || mine == null || mine.A == null) return true;
            if (mine.Pause || sc.CurrentPhase != Spacecraft.EPhase.None || Planned(sc, mine)) return true;   // nothing to plan; the game sees to it
            var data = mine.A.GetObjectInfoData(sc.GetCompany());
            var fakes = data != null ? fFakes(data) : null;
            var f = fakes != null ? LauncherOf(fakes, sc) : null;
            if (f == null) return true;
            long units = Math.Max(1, Math.Min(f.Quantity, f.Enabled));

            var pods = new HashSet<Spacecraft>();
            foreach (var kv in fakes) if (ReferenceEquals(kv.Key.facility, f) && kv.Value != null) pods.Add(kv.Value);
            long wanted = 0, need = 1, busy = 0;
            var sharing = new List<KeyValuePair<Spacecraft, CycleMissionsData>>();
            foreach (var kv in routes)
            {
                if (kv.Value == null || kv.Key == null || !pods.Contains(kv.Key)) continue;
                int n = PodsOf(kv.Key, kv.Value).Count(pods.Contains);
                wanted += n;
                if (ReferenceEquals(kv.Key, sc)) need = Math.Min(n, units); else sharing.Add(kv);
                if (kv.Key.CurrentPhase != Spacecraft.EPhase.Fly && (kv.Key.CurrentPhase != Spacecraft.EPhase.None || Planned(kv.Key, kv.Value))) busy += n;
            }
            if (sharing.Count == 0 || wanted <= units) return true;   // a catapult for each
            foreach (var p in pods)
            {
                if (p.CurrentPhase != Spacecraft.EPhase.Fly) continue;
                double waited; Waits.TryGetValue(p, out waited);
                if ((now - fLaunch(p)).TotalDays < Math.Max(1, Plugin.CooldownDays.Value - waited)) busy++;
            }
            if (units - busy < need) return false;

            var mineLast = LastShot(sc, mine, now);
            foreach (var kv in sharing)
            {
                var o = kv.Key; var d = kv.Value; var ctl = o.CraftCyclicalMissionController;
                var last = ctl != null ? fLastTry(ctl) : null;
                bool canTry = ctl != null && !d.Pause && o.CurrentPhase == Spacecraft.EPhase.None && !Planned(o, d)
                    && (!last.HasValue || (now - last.Value).TotalDays >= RetryDays);
                var t = canTry ? LastShot(o, d, now) : DateTime.MinValue;
                if (!canTry || t > mineLast || t == mineLast && o.ID > sc.ID) { aheadSince.Remove(d); shortSince.Remove(d); continue; }
                DateTime since;
                if (Math.Min(PodsOf(o, d).Count(pods.Contains), units) > units - busy)
                {
                    aheadSince.Remove(d);   // its own time to try starts when enough are free
                    if (!shortSince.TryGetValue(d, out since) || since > now) { shortSince[d] = now; return false; }
                    if ((now - since).TotalDays <= Plugin.CooldownDays.Value + 1) return false;
                    continue;
                }
                shortSince.Remove(d);
                if (!aheadSince.TryGetValue(d, out since) || since > now) { aheadSince[d] = now; return false; }
                if ((now - since).TotalDays < PatienceDays) return false;
            }
            aheadSince.Remove(mine); shortSince.Remove(mine);
            foreach (var kv in sharing) shortSince.Remove(kv.Value);   // one shot ahead of it, then they wait for it again
            return true;
        }

        // 2.6.0: a route whose launch was cancelled keeps "planned a flight" set on its pod with no flight behind
        // it, and the game then never plans again (until a reload). After 2 idle days, clear the flag, as the
        // game's own "try fix Cyclical mission" does for its 10-day case.
        // 2.6.2: the check asked IsReadyToPlan, which is never true for a pod that belongs to a route, so it never ran. It now asks
        // for no flight at all, no planning under way and a launcher that works, for 2 days and 5 real seconds.
        class Idle { public DateTime day; public float real; }
        static readonly Dictionary<Spacecraft, Idle> idleSince = new Dictionary<Spacecraft, Idle>();
        static bool HasMission(Spacecraft sc)
        {
            foreach (var m in MonoBehaviourSingleton<Manager.MissionInfoManager>.Instance.ListMissionInfo)
                if (m != null && !m.cancel && !m.complete && ReferenceEquals(m.spacecraftInfo2, sc)) return true;
            return false;
        }

        // A launcher that can shoot now: switched on, built and with full power. The same test as GetListSpacecraftFacility.
        internal static bool Works(Facility f) { return f != null && f.Enabled > 0 && f.BuildProgress >= 1 && f.SinglePowerProductionMultiplier == 1; }

        static bool LauncherWorks(Spacecraft sc, CycleMissionsData d)
        {
            var data = d.A != null ? d.A.GetObjectInfoData(sc.GetCompany()) : null;
            var fakes = data != null ? fFakes(data) : null;
            if (fakes != null) foreach (var kv in fakes) if (kv.Value == sc) return Works(kv.Key.facility);
            return false;
        }

        static void Unstick(Spacecraft sc, CycleMissionsData d, DateTime now)
        {
            var ctl = sc.CraftCyclicalMissionController;
            bool stuck = ctl != null && ctl.CycleMissionPlanFlyWas && sc.CurrentPhase == Spacecraft.EPhase.None
                && !d.wasSetPMParameterForCodeJobSystem && !HasMission(sc) && LauncherWorks(sc, d);
            if (!stuck) { idleSince.Remove(sc); return; }
            Idle t0;
            if (!idleSince.TryGetValue(sc, out t0)) { idleSince[sc] = new Idle { day = now, real = Time.unscaledTime }; return; }
            if ((now - t0.day).TotalDays < 2 || Time.unscaledTime - t0.real < 5f) return;
            idleSince.Remove(sc);
            ctl.CycleMissionPlanFlyWas = false;
            Plugin.Log.LogInfo("Catapult route " + (d.A != null ? d.A.ObjectName : "?") + " -> " + (d.B != null ? d.B.ObjectName : "?") +
                ": pod #" + sc.ID + " sat idle after a cancelled launch; route will plan again");
        }

        // a pool pod (slot >= PoolBase) of this launcher, for the launch check. 2.6.2: only while the launcher works; pool pods
        // left even from a catapult that was switched off or had no power.
        internal static void AddPoolPods(ObjectInfoData data, List<Game.UI.Windows.Elements.ObjectInfoElements.RowRocketData> list)
        {
            var fakes = data != null ? fFakes(data) : null;
            if (fakes == null || list == null) return;
            foreach (var kv in fakes)
            {
                if (kv.Key.i < Plugin.PoolBase || kv.Value == null || !IsPlayerCatapult(kv.Value) || !Works(kv.Key.facility)) continue;
                if (list.Exists(r => r != null && r.spacecraft == kv.Value)) continue;
                list.Add(new Game.UI.Windows.Elements.ObjectInfoElements.RowRocketData { spacecraft = kv.Value });
            }
        }

        // keep catapult pods off the cyclic layer (also after a reload). Hidden also hides the pod still on its route.
        internal static void HidePods()
        {
            if (Plugin.PodLayer.Value == PodLayerChoice.Cyclic || ShipManager.Instance == null) return;
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            var routes = fSC2D(mgr);
            var ships = ShipManager.Instance.ListAllSpaceShip;
            if (ships == null) return;
            bool all = Plugin.PodLayer.Value == PodLayerChoice.Hidden;
            LinesOff.RemoveWhere(t => t == null);
            foreach (var sc in ships)
            {
                if (!IsPlayerCatapult(sc)) continue;
                var ph = sc.CurrentPhase;
                if (ph != Spacecraft.EPhase.Fly && ph != Spacecraft.EPhase.Launch) continue;
                if (!all && routes != null && routes.ContainsKey(sc)) continue;
                SetPodLayer(sc);
            }
        }

        // 2.3.0 moved pods to a layer no toggle shows, which hid the pod itself too; put any such pod back
        static readonly Manager.LabelsManager.ELayerLabel NeverShown = (Manager.LabelsManager.ELayerLabel)(1 << 30);
        internal static readonly HashSet<TrajectoryObject> LinesOff = new HashSet<TrajectoryObject>();
        static readonly AccessTools.FieldRef<TrajectoryObject, LineRenderer> fLine = AccessTools.FieldRefAccess<TrajectoryObject, LineRenderer>("lineRender");
        static readonly FieldInfo fMesh = AccessTools.Field(typeof(TrajectoryObject), "lineMeshOrbitPredictor");
        static readonly FieldInfo fMeshT = AccessTools.Field(typeof(TrajectoryObject), "lineMeshOrbitPredictorTarget");

        static void SetPodLayer(Spacecraft sc)
        {
            var traj = fTraj(sc); if (traj == null) return;
            if (Plugin.PodLayer.Value == PodLayerChoice.Hidden)
            {
                if (traj.LayerLabel == NeverShown) traj.LayerLabel = Manager.LabelsManager.ELayerLabel.CycleMission;
                if (LinesOff.Add(traj)) HideLines(traj);
                return;
            }
            var want = Manager.LabelsManager.ELayerLabel.TrajectoryMission;
            if (traj.LayerLabel != want) traj.LayerLabel = want;
        }

        // hide only the path lines; the pod and its label stay on the map
        internal static void HideLines(TrajectoryObject traj)
        {
            var lr = fLine(traj); if (lr) lr.enabled = false;
            foreach (var f in new[] { fMesh, fMeshT })
            {
                var m = f != null ? f.GetValue(traj) as UnityEngine.Object : null;
                if (m) AccessTools.Method(m.GetType(), "SetVisible")?.Invoke(m, new object[] { false });
            }
        }

        // an idle pool pod of this launcher, or a new one; null if MaxPodsPerCatapult are already in flight
        internal static Spacecraft FreePod(ObjectInfoData data, Facility f, SpacecraftType type, Dictionary<Spacecraft, CycleMissionsData> routes, ObjectInfo site, ICollection<Spacecraft> taken = null)
        {
            var fakes = data != null ? fFakes(data) : null;
            if (fakes == null || f == null || type == null) return null;
            Spacecraft next = null; int top = Plugin.PoolBase - 1, busy = 0;
            foreach (var kv in fakes)
            {
                if (kv.Key.facility != f || kv.Key.i < Plugin.PoolBase || kv.Value == null) continue;
                top = Math.Max(top, kv.Key.i);
                if (OnRoute(routes, kv.Value) || taken != null && taken.Contains(kv.Value)) continue;
                if (next == null && kv.Value.IsReadyToPlan()) next = kv.Value; else busy++;
            }
            string where = site != null ? site.ObjectName : "?";
            if (next == null)
            {
                if (busy >= Plugin.MaxPods.Value)
                {
                    if (site == null || warnedFull.Add(site.id)) Plugin.Log.LogWarning("Catapult at " + where + ": " + busy + " pods already in flight (MaxPodsPerCatapult), waits");
                    return null;
                }
                next = MintFake(data, f, top + 1, type);
            }
            if (next == null || !next.IsReadyToPlan()) { Plugin.Log.LogWarning("Catapult at " + where + ": no free pod, waits"); return null; }
            if (site != null) warnedFull.Remove(site.id);
            return next;
        }

        // the launcher's own slot cannot take a new flight: its pod is under way or belongs to a route
        internal static bool SlotTaken(ObjectInfoData data, Facility f, int index)
        {
            var fakes = data != null ? fFakes(data) : null;
            Spacecraft sc;
            return fakes != null && fakes.TryGetValue(new ObjectInfoData.FacilityIntTuple { facility = f, i = index }, out sc) && sc != null && !sc.IsReadyToPlan();
        }

        internal static Dictionary<Spacecraft, CycleMissionsData> Routes()
        {
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.InstanceIsNull ? null : MonoBehaviourSingleton<CycleMissionManager>.Instance;
            return mgr != null ? fSC2D(mgr) : null;
        }

        static void Handoff(CycleMissionManager mgr, Dictionary<Spacecraft, CycleMissionsData> routes, Spacecraft old, CycleMissionsData d)
        {
            var site = d.A; var co = old.GetCompany();
            if (site == null) return;
            var data = site.GetObjectInfoData(co);
            var fakes = data != null ? fFakes(data) : null;
            if (fakes == null) return;
            // a fresh pod for the route, and one for each pod that flies along
            var fresh = new Dictionary<Spacecraft, Spacecraft>();
            foreach (var p in PodsOf(old, d).ToList())
            {
                if (!IsPlayerCatapult(p)) continue;
                var f = LauncherOf(fakes, p);
                if (f == null) { Plugin.Log.LogWarning("Catapult route at " + site.ObjectName + ": launcher not found, left as is"); return; }
                var n = FreePod(data, f, p.spacecraftType, routes, site, fresh.Values);
                if (n == null) return;
                fresh[p] = n;
            }
            var next = fresh[old];
            warnedFull.Remove(site.id);

            // move the route to the new pod
            lastShot[d] = fLaunch(old);
            routes.Remove(old);
            routes[next] = d;
            var saves = fSaves(mgr);
            if (saves != null && co != null && saves.TryGetValue(co, out var list))
                foreach (var e in list)
                    if (e != null && (e.cycleMissionsData == d || e.scID == old.ID))
                    {
                        e.scID = next.ID;
                        e.scTypeFacilityQuantityIndex = next.FacilityQuantityIndex;
                        if (e.scIDList != null) for (int i = 0; i < e.scIDList.Count; i++) foreach (var kv in fresh) if (e.scIDList[i] == kv.Key.ID) { e.scIDList[i] = kv.Value.ID; break; }
                    }
            var ls = fListSC(d);
            if (ls != null) for (int i = 0; i < ls.Count; i++) foreach (var kv in fresh) if (ReferenceEquals(ls[i], kv.Key)) { ls[i] = kv.Value; break; }
            if (next.CraftCyclicalMissionController != null) next.CraftCyclicalMissionController.CycleMissionPlanFlyWas = false;
            if (Plugin.PodLayer.Value != PodLayerChoice.Cyclic) foreach (var p in fresh.Keys) SetPodLayer(p);

            var traj = fTraj(old);
            Plugin.Log.LogInfo("Catapult " + site.ObjectName + " -> " + (d.B != null ? d.B.ObjectName : "?") + ": pod #" + old.ID + " flies on (arrives " +
                (traj != null ? traj.EndDate.ToString("yyyy-MM-dd") : "?") + "), route continues with pod #" + next.ID + " (slot " + next.FacilityQuantityIndex + ")");
        }
    }

    // routes that share a launcher take turns
    [HarmonyPatch(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission")]
    static class TurnPatch
    {
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, Spacecraft> fSc = AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, Spacecraft>("sc");
        static int errs;
        // a window that only asks how the flight would look (afterFind) always gets its answer
        static bool Prefix(SpaceCraftCyclicalMissionController __instance, Delegate afterFind, Delegate afterFind2)
        {
            if (!Plugin.Enabled.Value || afterFind != null || afterFind2 != null) return true;
            try
            {
                var sc = fSc(__instance);
                if (!Cadence.IsPlayerCatapult(sc)) return true;
                var now = Plugin.Now();
                return now == null || Cadence.MayPlan(sc, now.Value);
            }
            catch (Exception e) { if (errs++ < 5) Plugin.Log.LogWarning("Catapult turn skipped: " + e); return true; }
        }
    }

    // a saved route or pod in flight that uses an extra pod slot must find its ship again on load, also when the mod is switched off
    [HarmonyPatch(typeof(ObjectInfoData), "GetSpaceraftFromFacility")]
    static class PodSlotPatch
    {
        static readonly AccessTools.FieldRef<ObjectInfoData, Company> fCompany = AccessTools.FieldRefAccess<ObjectInfoData, Company>("company");
        static readonly AccessTools.FieldRef<ObjectInfoData, List<Facility>> fFacilities = AccessTools.FieldRefAccess<ObjectInfoData, List<Facility>>("listFacility");
        static void Postfix(ObjectInfoData __instance, string __0, int __1, ref Spacecraft __result)
        {
            if (__result != null || string.IsNullOrEmpty(__0)) return;
            try
            {
                var type = SerializedMonoBehaviourSingleton<Manager.AllScriptableObjectManager>.Instance.AllSpacecraftType.GetByID(__0);
                if (type == null || !type.MagneticCatapult) return;
                var co = fCompany(__instance);
                if (co == null || !co.IsPlayer) return;
                var owner = __instance.ObjectInfo.GetObjectInfoData(co);
                foreach (var fac in fFacilities(owner))
                {
                    var fb = fac as FacilityBonus;
                    if (fb == null || fb.BonusData == null || fb.BonusData.fakeSCId != __0) continue;
                    if (__1 < Plugin.PoolBase) return;
                    var sc = Cadence.MintFake(__instance, fac, __1, type);
                    if (sc != null && sc.IsReadyToPlan()) { __result = sc; return; }
                }
            }
            catch (Exception e) { Plugin.Log.LogError("Pod slot lookup failed: " + e); }
        }
    }

    // 2.5.0: a pod still in flight keeps the launcher's own slot busy for years, so the planner
    // offered no catapult at all. Offer an idle pool pod in its place. 2.7.0: also while that pod belongs to a route.
    [HarmonyPatch(typeof(ObjectInfoData), "GetListSpacecraftFacility")]
    static class PlannerPodPatch
    {
        static readonly AccessTools.FieldRef<ObjectInfoData, Company> fCompany = AccessTools.FieldRefAccess<ObjectInfoData, Company>("company");
        static readonly AccessTools.FieldRef<ObjectInfoData, List<Facility>> fFacilities = AccessTools.FieldRefAccess<ObjectInfoData, List<Facility>>("listFacility");
        static int logged;

        static void Postfix(ObjectInfoData __instance, bool __0, List<Game.UI.Windows.Elements.ObjectInfoElements.RowRocketData> __result)
        {
            if (__result == null) return;
            if (__0)
            {
                // only during a catapult launch: the game cancels a catapult launch whose pod is not in this list
                if (LaunchCheckPatch.Active) try { Cadence.AddPoolPods(__instance, __result); } catch (Exception e) { Plugin.Log.LogWarning("Launch pod list skipped: " + e.Message); }
                return;
            }
            if (!Plugin.Enabled.Value) return;
            try
            {
                var co = fCompany(__instance);
                if (co == null || !co.IsPlayer) return;
                var owner = __instance.ObjectInfo.GetObjectInfoData(co);
                var all = SerializedMonoBehaviourSingleton<Manager.AllScriptableObjectManager>.Instance.AllSpacecraftType;
                foreach (var fac in fFacilities(owner))
                {
                    var fb = fac as FacilityBonus;
                    if (fb == null || fb.BonusData == null || !Cadence.Works(fac)) continue;
                    var type = all.GetByID(fb.BonusData.fakeSCId);
                    if (type == null || !type.MagneticCatapult) continue;
                    for (int i = 0; i < fac.Quantity && i < fac.Enabled; i++)
                    {
                        if (!Cadence.SlotTaken(__instance, fac, i)) continue;
                        var sc = Cadence.FreePod(__instance, fac, type, Cadence.Routes(), __instance.ObjectInfo);
                        if (sc == null || __result.Exists(r => r != null && r.spacecraft == sc)) continue;
                        __result.Add(new Game.UI.Windows.Elements.ObjectInfoElements.RowRocketData { spacecraft = sc });
                        if (logged++ < 20) Plugin.Log.LogInfo("Catapult at " + __instance.ObjectInfo.ObjectName + ": slot " + i + " is busy, offering pod slot " + sc.FacilityQuantityIndex);
                        break;   // one idle pod per launcher is enough; the next is found when that one is used
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Planner pod offer skipped: " + e.Message); }
        }
    }

    // 2.6.0: at launch, RocketLauncher+LaunchSpaceCraft.OnLaunch cancels a catapult mission unless its pod is in
    // the launcher's GetListSpacecraftFacility(true), which only covers slots below the facility's Quantity.
    // Pool pods (slot >= 1000) were therefore cancelled the moment they should fire. While OnLaunch runs, the
    // list also holds this launcher's pool pods.
    [HarmonyPatch]
    static class LaunchCheckPatch
    {
        [ThreadStatic] static int depth;
        internal static bool Active { get { return depth > 0; } }
        static MethodBase TargetMethod()
        {
            var t = AccessTools.Inner(typeof(RocketLauncher), "LaunchSpaceCraft");
            var m = t != null ? AccessTools.Method(t, "OnLaunch") : null;
            if (m == null) Plugin.Log.LogWarning("RocketLauncher+LaunchSpaceCraft.OnLaunch not found; pool pods may be cancelled at launch");
            return m;
        }
        static bool Prepare() { return TargetMethod() != null; }
        static void Prefix() { depth++; }
        static Exception Finalizer(Exception __exception) { if (depth > 0) depth--; return __exception; }
    }

    // 2.1.0: a catapult burns no fuel, so waiting for the cheapest window gains nothing. When the planner
    // (by hand or in the background for a cyclic route) lays out a catapult launch, pick the soonest
    // departure on the plot and, for that day, the least-energy path. The game's own pick waited for the
    // next minimum-energy window (Lutetia -> Mars: about every 3.7 years).
    [HarmonyPatch(typeof(Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements.DeltaVPicker), "MyInit")]
    static class SoonestPatch
    {
        static readonly AccessTools.FieldRef<Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements.DeltaVPicker, DataGrid> fGrid =
            AccessTools.FieldRefAccess<Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements.DeltaVPicker, DataGrid>("dataGrid");
        static int logged;

        // __0 isPlayer, __1 randomBestOption, __4 mission parameter
        static void Postfix(Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements.DeltaVPicker __instance, bool __0, bool __1, PMMissionParameter __4)
        {
            if (!Plugin.Enabled.Value || !Plugin.LaunchSoonest.Value || !__0 || __1 || __4 == null || __instance == null) return;
            try
            {
                var sc = __4.SC; var type = sc != null ? sc.GetTypeSpaceCraft() : null;
                if (type == null || !type.MagneticCatapult || __4.OrbitCase) return;
                var grid = fGrid(__instance); if (grid == null) return;
                int nx = grid.xIntervals + 1, ny = grid.yIntervals + 1;
                float gi = __instance.MinI, gj = __instance.MinJ;
                var before = __4.DepartureTimeDate;
                // earliest departure first, then any departure within the first CooldownDays that arrives sooner
                DateTime d0 = DateTime.MinValue, bestArr = DateTime.MaxValue, bestDep = DateTime.MinValue;
                int bi = -1, bj = -1;
                for (int i = 0; i < nx; i++)
                {
                    int cj = -1; double cv = double.MaxValue;
                    for (int j = 0; j < ny; j++)
                    {
                        double v = grid.GetData(i, j);
                        if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) continue;
                        if (v < cv) { cv = v; cj = j; }
                    }
                    if (cj < 0) continue;
                    __instance.SetPosition(i, cj);
                    var dep = __4.DepartureTimeDate; var arr = __4.Arrival;
                    if (arr <= dep) continue;
                    if (bi < 0) d0 = dep;
                    else if ((dep - d0).TotalDays > Plugin.CooldownDays.Value) break;
                    if (arr < bestArr) { bestArr = arr; bestDep = dep; bi = i; bj = cj; }
                }
                if (bi >= 0)
                {
                    __instance.SetPosition(bi, bj);
                    double wait = Math.Max(0, (bestDep - d0).TotalDays);
                    var ship = sc as Spacecraft;
                    if (ship != null) Cadence.Waits[ship] = wait;
                    if (logged++ < 30) Plugin.Log.LogInfo("Catapult launch " + (__4.Start != null ? __4.Start.ObjectName : "?") + " -> " + (__4.Target != null ? __4.Target.ObjectName : "?") +
                        ": leaves " + __4.DepartureTimeDate.ToString("yyyy-MM-dd") + (wait >= 1 ? " (waited " + Math.Round(wait) + " days for a faster trip)" : "") +
                        ", cheapest window was " + before.ToString("yyyy-MM-dd") + ", arrives " + __4.Arrival.ToString("yyyy-MM-dd"));
                    return;
                }
                __instance.SetPosition(gi, gj);   // nothing usable: keep the game's pick
            }
            catch (Exception e) { Plugin.Log.LogWarning("Soonest catapult launch skipped: " + e.Message); }
        }
    }

    // the game turns path lines back on whenever map layers change; keep pod lines off
    [HarmonyPatch(typeof(TrajectoryObject), "InstanceOnLayersChange")]
    static class LinesOffPatch
    {
        static void Postfix(TrajectoryObject __instance)
        {
            if (__instance == null || !Cadence.LinesOff.Contains(__instance)) return;
            if (Plugin.PodLayer.Value != PodLayerChoice.Hidden) { Cadence.LinesOff.Remove(__instance); return; }
            try { Cadence.HideLines(__instance); } catch { }
        }
    }

    // released pods land quietly (no popup every month); the cargo is delivered as normal
    [HarmonyPatch(typeof(Spacecraft), "ShowNotificationLand")]
    static class QuietLandPatch
    {
        static bool Prefix(Spacecraft __instance)
        {
            if (!Plugin.Enabled.Value || !Cadence.IsPlayerCatapult(__instance) || __instance.FacilityQuantityIndex < Plugin.PoolBase || __instance.CycleMissionsData != null) return true;
            var m = __instance.GetMissionInfo();
            return m != null && m.missionCreator != MissionInfo.EMissionCreator.Cyclical;   // a flight planned by hand still says it landed
        }
    }
}
