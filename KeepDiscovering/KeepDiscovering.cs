// Keep Discovering 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// Observatories in asteroid-discovery mode switch themselves off when nothing is left to find, and
// never come back on when new undiscovered asteroids appear later (e.g. after you delete one).
// SimpleTweaks' KeepScanning only checks at the moment an asteroid is destroyed, before its
// replacement exists. This re-checks every few in-game days: each idle observatory of yours is
// given a discovery order while undiscovered asteroids are waiting. Observatories you stop by hand
// stay off until you start them again (this session; after a reload they count as idle).
//
// 1.1.0 adds the same for observation (resource exploration) mode. In the game, an observing
// observatory that runs out of targets switches to discovery, and nothing ever switches one back
// when a newly discovered object has resources to observe. Now, while something is waiting to be
// observed and no observatory of yours is observing, one is put on observation: an idle one first,
// else one of two or more on discovery (so with observatories at two or more places, both modes
// keep running). The same applies the other way when discovery work waits and none is discovering.
// A target you pick by hand is always finished first; after it the observatory counts as automatic.
// Observatories on spacecraft are left to the game for observation. Option Observation.Enabled.
// Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;

namespace KeepDiscovering
{
    [BepInPlugin("com.grimacester.solarexpanse.keepdiscovering", "Keep Discovering", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.keepdiscovering";
        const int Idle = 0, Observe = 1, Discover = 2;
        static ManualLogSource Log;
        static bool started, busy, warned;
        static int gameStep;   // >0 while the game itself picks an observatory's next target
        static ConfigEntry<double> cfgDays;
        static ConfigEntry<bool> cfgObserve;
        static DateTime lastCheck = DateTime.MinValue;
        static readonly HashSet<ObservatoryFacility> stoppedByHand = new HashSet<ObservatoryFacility>();
        static readonly HashSet<ObservatoryFacility> manual = new HashSet<ObservatoryFacility>();
        static int restarts, observeLogs;

        static readonly MethodInfo mObservable = AccessTools.Method(typeof(ObservatoryFacility), "ObjectIsObservableAndIsNotFullyObserved");
        static readonly MethodInfo mTargetData = AccessTools.Method(typeof(ObservatoryFacility), "GetTargetObjectInfoDataForCompany");

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            cfgDays = Config.Bind("Discovery", "CheckEveryDays", 5.0, "In-game days between checks for idle observatories");
            cfgObserve = Config.Bind("Observation", "Enabled", true,
                "Also keep one observatory observing (exploring resources) while discovered objects have resources left to observe. Needs observatories at two or more places to run both modes at once.");
            var h = new Harmony(HarmonyId);
            int n = 0, want = 0;
            n += Hook(h, "MyUpdate", null, "UpdatePost", ref want);
            n += Hook(h, "StopOperation", "StopPre", null, ref want);
            n += Hook(h, "OrderDiscovery", "OrderPre", null, ref want);
            n += Hook(h, "OrderExploration", "OrderPre", null, ref want);
            n += Hook(h, "ScheduleNextExplorationStep", "ExplStepPre", "StepPost", ref want);
            n += Hook(h, "OnObjectDiscovered", "StepPre", "StepPost", ref want);
            if (mObservable == null || mTargetData == null) Log.LogWarning("Observation helpers not found (game updated?); observation part off");
            Log.LogInfo("Keep Discovering 1.1.0: " + n + "/" + want + " hooks, check every " + cfgDays.Value + " days, observation " + (cfgObserve.Value ? "on" : "off"));
        }

        static int Hook(Harmony h, string method, string pre, string post, ref int want)
        {
            want++;
            var m = AccessTools.Method(typeof(ObservatoryFacility), method);
            if (m == null) { Log.LogWarning("Hook not found (game updated?): " + method); return 0; }
            h.Patch(m,
                prefix: pre == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic)),
                postfix: post == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(post, BindingFlags.Static | BindingFlags.NonPublic)));
            return 1;
        }

        // StopOperation is the player's Stop button (the game's own "nothing left" path doesn't call it).
        static void StopPre(ObservatoryFacility __instance)
        {
            if (busy || __instance == null) return;
            stoppedByHand.Add(__instance);
            manual.Remove(__instance);
        }

        // An order that neither this plugin nor the game's own "next target" step gave is the player's.
        static void OrderPre(ObservatoryFacility __instance)
        {
            if (busy || __instance == null) return;
            stoppedByHand.Remove(__instance);
            if (gameStep == 0) manual.Add(__instance);
        }

        // The game moves on by itself once a target is done: a hand-picked target is finished, back to automatic.
        static void StepPre(ObservatoryFacility __instance) { gameStep++; if (__instance != null) manual.Remove(__instance); }
        // ScheduleNextExplorationStep(true) is the first step inside OrderExploration itself; only (false) means a target was finished.
        static void ExplStepPre(ObservatoryFacility __instance, bool __0) { gameStep++; if (__instance != null && !__0) manual.Remove(__instance); }
        static void StepPost() { if (gameStep > 0) gameStep--; }

        static void UpdatePost()
        {
            if (busy) return;
            try
            {
                if (LoadSaveManager.OnExtractAllFromSaveData) return;
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                if (lastCheck != DateTime.MinValue && now >= lastCheck && (now - lastCheck).TotalDays < cfgDays.Value) return;
                lastCheck = now;
                busy = true;
                Check();
            }
            catch (Exception e) { if (!warned) { warned = true; Log.LogWarning("Check failed: " + e.Message); } }
            finally { busy = false; }
        }

        static bool FromShip(ObservatoryFacility o)
        {
            try { return o.facilityDescriptor != null && o.facilityDescriptor.ObservatoryFacilityFromSC; } catch { return false; }
        }

        static int Mode(ObservatoryFacility o) { return (int)o.WorkMode; }

        static ObjectInfo TargetOf(ObservatoryFacility o)
        {
            try { var d = mTargetData.Invoke(o, null) as ObjectInfoData; return d != null ? d.ObjectInfo : null; } catch { return null; }
        }

        static void Check()
        {
            Company player = MonoBehaviourSingleton<GameManager>.Instance.Player;
            var mgr = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            if (player == null || mgr == null) return;
            var all = mgr.allObjectInfos.ToList();

            int free = 0;
            foreach (var oi in all)
            {
                if (oi == null || (int)oi.objectTypes != 2) continue;   // asteroids
                var d = oi.GetObjectInfoData(player);
                if (d != null && !d.IsDiscoveredOrNotAsteroid && !d.IsBeingCurrentlyDiscovered && !d.IsHideToDiscover) free++;
            }

            var obs = new List<ObservatoryFacility>();
            foreach (var oi in all)
            {
                var d = oi == null ? null : oi.GetObjectInfoData(player);
                if (d == null) continue;
                foreach (var f in d.ListFacility)
                {
                    var o = f as ObservatoryFacility;
                    if (o != null && o.Quantity >= 1) obs.Add(o);
                }
            }
            if (obs.Count == 0) return;

            bool observeOn = cfgObserve.Value && mObservable != null && mTargetData != null;
            var targets = observeOn ? ObservableTargets(all, obs) : new List<ObjectInfo>();
            Func<ObservatoryFacility, bool> isIdle = o => Mode(o) == Idle && !stoppedByHand.Contains(o);
            Func<ObservatoryFacility, bool> canObserve = o => !FromShip(o);

            // 1. Something to observe and nobody observing: an idle observatory first, else take one of 2+ on discovery.
            if (targets.Count > 0 && !obs.Any(o => Mode(o) == Observe))
            {
                var pick = obs.FirstOrDefault(o => isIdle(o) && canObserve(o));
                if (pick == null)
                {
                    var disc = obs.Where(o => Mode(o) == Discover).ToList();
                    if (disc.Count >= 2) pick = disc.FirstOrDefault(o => canObserve(o) && !manual.Contains(o));
                    if (pick != null) pick.StopOperation();
                }
                if (pick != null) StartObserving(pick, targets);
            }

            // 2. Something to discover and nobody discovering: likewise, taking one of 2+ observers if none is idle.
            if (free > 0 && !obs.Any(o => Mode(o) == Discover) && !obs.Any(isIdle))
            {
                var exp = obs.Where(o => Mode(o) == Observe).ToList();
                var pick = exp.Count >= 2 ? exp.FirstOrDefault(o => !manual.Contains(o)) : null;
                if (pick != null) { pick.StopOperation(); if (pick.OrderDiscovery(null)) { free--; Note("Moved an observatory at " + Where(pick) + " from observation to discovery"); } }
            }

            // 3. Idle ones: discovery while asteroids wait (as in 1.0), then observation for the rest.
            foreach (var o in obs.Where(isIdle).ToList())
            {
                if (free > 0)
                {
                    if (o.OrderDiscovery(null))
                    {
                        free--;
                        if (restarts++ < 20) Log.LogInfo("Restarted discovery at " + Where(o));
                        continue;
                    }
                }
                if (targets.Count > 0 && canObserve(o)) StartObserving(o, targets);
            }
        }

        // Discovered objects with resources not yet observed, nearest the Sun first, minus those already being observed.
        static List<ObjectInfo> ObservableTargets(List<ObjectInfo> all, List<ObservatoryFacility> obs)
        {
            var probe = obs[0];
            var taken = new HashSet<ObjectInfo>(obs.Where(o => Mode(o) == Observe).Select(TargetOf).Where(t => t != null));
            var list = new List<ObjectInfo>();
            foreach (var oi in all)
            {
                if (oi == null || taken.Contains(oi)) continue;
                try { if ((bool)mObservable.Invoke(probe, new object[] { oi })) list.Add(oi); } catch { }
            }
            return list.OrderBy(o => { try { return o.DistanceToCentralObjectAu; } catch { return double.MaxValue; } }).ToList();
        }

        static void StartObserving(ObservatoryFacility o, List<ObjectInfo> targets)
        {
            while (targets.Count > 0)
            {
                var t = targets[0];
                targets.RemoveAt(0);
                if (o.OrderExploration(t)) { Note("Observation started at " + Where(o) + " on " + t.ObjectName); return; }
            }
        }

        static string Where(ObservatoryFacility o)
        {
            try { return o.ObjectInfoData.ObjectInfo.ObjectName; } catch { return "?"; }
        }

        static void Note(string s) { if (observeLogs++ < 40) Log.LogInfo(s); }
    }
}
