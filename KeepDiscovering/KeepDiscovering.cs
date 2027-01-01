// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Keep Discovering - BepInEx 5 plugin for Solar Expanse.
// Observatories in asteroid-discovery mode switch themselves off when nothing is left to find, and
// never come back on when new undiscovered asteroids appear later (e.g. after you delete one).
// SimpleTweaks' KeepScanning only checks at the moment an asteroid is destroyed, before its
// replacement exists. This re-checks every few in-game days: each idle observatory of yours is
// given a discovery order while undiscovered asteroids are waiting. Observatories you stop by hand
// stay off until you start them again.
//
// 1.1.0 adds the same for observation (resource exploration) mode. In the game, an observing
// observatory that runs out of targets switches to discovery, and nothing ever switches one back
// when a newly discovered object has resources to observe. Now, while something is waiting to be
// observed and no observatory of yours is observing, one is put on observation: an idle one first,
// else one of two or more on discovery (so with observatories at two or more places, both modes
// keep running). The same applies the other way when discovery work waits and none is discovering.
// A target you pick by hand is always finished first; after it the observatory counts as automatic.
// Observatories on spacecraft are left to the game for observation. Option Observation.Enabled.
//
// 1.2.0 crash guard: ordering observation of a group (e.g. Centaurs) could make OrderExploration and
// ScheduleNextExplorationStep call each other without end (the group pick does not skip destroyed
// objects, the step does), and the game died of a stack overflow with nothing in the log. Destroyed
// objects leave the group before the pick, and nested OrderExploration / FindNextTargetRecurrently
// calls are capped and logged.
//
// 1.4.1: two saves written at the same moment of the game keep their own notes.
// 1.4.0: a target picked by hand is finished with all its resources, not only the first; an observatory moved from discovery
// to observation keeps the days it had already searched; observatories stopped by hand stay stopped after loading a save;
// those switched off or without power are not given work.
//
// 1.3.0 adds one line to the telescope/observatory descriptions (build list tooltips): telescopes at
// one place work on one target together, speed 2*(1-0.5^n) (ObservatoryFacility::MyUpdate), so past
// about 8 they add nothing; more places run more targets. Option Tooltip.StackingHint.
// Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.IO;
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
    [BepInPlugin("com.grimacester.solarexpanse.keepdiscovering", "Keep Discovering", "1.4.1")]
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
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgDays = Config.Bind("Discovery", "CheckEveryDays", 5.0, "In-game days between checks for idle observatories");
            cfgObserve = Config.Bind("Observation", "Enabled", true,
                "Also keep one observatory observing (exploring resources) while discovered objects have resources left to observe. Needs observatories at two or more places to run both modes at once.");
            var h = new Harmony(HarmonyId);
            int n = 0, want = 0;
            n += Hook(h, "MyUpdate", null, "UpdatePost", ref want);
            n += Hook(h, "StopOperation", "StopPre", null, ref want);
            n += Hook(h, "OrderDiscovery", "OrderPre", "DiscoveryPost", ref want);
            n += Hook(h, "OrderExploration", "OrderPre", null, ref want);
            n += Hook(h, "ScheduleNextExplorationStep", "ExplStepPre", "StepPost", ref want);
            n += Hook(h, "OnObjectDiscovered", "StepPre", "StepPost", ref want);
            n += Guard(h, "OrderExploration", "OrderDepthPre", "OrderDepthFin", ref want);
            n += Guard(h, "FindNextTargetRecurrently", "FindDepthPre", "FindDepthFin", ref want);
            n += Hook(h, "FindNextObjectForExplorationFromObjectInfoGroups", "PruneGroupPre", null, ref want);
            if (mObservable == null || mTargetData == null) Log.LogWarning("Observation helpers not found (game updated?); observation part off");
            cfgHint = Config.Bind("Tooltip", "StackingHint", true,
                "Add a line to the telescope and observatory descriptions: up to 8 per place add speed (max 2x), more places run more targets.");
            if (cfgHint.Value)
            {
                want++;
                try
                {
                    var m = AccessTools.Method(typeof(Language.LEManager), "GetLocString");
                    if (m == null) Log.LogWarning("Hook not found (game updated?): LEManager.GetLocString");
                    else { h.Patch(m, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("HintPost", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
                }
                catch (Exception e) { Log.LogWarning("Tooltip hook failed: " + e.Message); }
            }
            want++;
            try { if (SaveNotes.Notes.Init(h, Path.Combine(Paths.ConfigPath, "com.grimacester.solarexpanse.keepdiscovering.saves.txt"), Collect, Loaded, s => { if (guardLogs++ < 20) Log.LogWarning(s); })) n++; }
            catch (Exception e) { Log.LogWarning("Save notes failed: " + e.Message); }
            Log.LogInfo("Keep Discovering 1.4.1: " + n + "/" + want + " hooks, check every " + cfgDays.Value + " days, observation " + (cfgObserve.Value ? "on" : "off") + ", stacking hint " + (cfgHint.Value ? "on" : "off"));
        }

        // Description keys of the ground observatory, the telescope facility and the space telescope module.
        static readonly HashSet<string> HintKeys = new HashSet<string> {
            "build_observatory_Description", "build_space_telescope_Description", "module_hubel_telescope_Description",
            "ToolTip_build_observatory", "ToolTip_build_space_telescope", "ToolTip_module_hubel_telescope" };
        const string HintText = "\n\nStacking: telescopes at one location share one target. Up to 8 add speed (1 = 1x, 2 = 1.5x, 8 = 2x max); more locations run more targets at once.";
        static ConfigEntry<bool> cfgHint;

        static void HintPost(string __0, ref string __1, bool __result)
        {
            try
            {
                if (__result && __0 != null && HintKeys.Contains(__0) && __1 != null && !__1.EndsWith(HintText)) __1 += HintText;
            }
            catch { }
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

        static int Guard(Harmony h, string method, string pre, string fin, ref int want)
        {
            want++;
            try
            {
                var m = AccessTools.Method(typeof(ObservatoryFacility), method);
                if (m == null) { Log.LogWarning("Guard not found (game updated?): " + method); return 0; }
                h.Patch(m, prefix: new HarmonyMethod(typeof(Plugin).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.First },
                    finalizer: new HarmonyMethod(typeof(Plugin).GetMethod(fin, BindingFlags.Static | BindingFlags.NonPublic)));
                return 1;
            }
            catch (Exception e) { Log.LogWarning("Guard " + method + " failed: " + e.Message); return 0; }
        }

        // --- Crash guard (1.2.0) ---
        const int MaxOrderDepth = 6, MaxFindDepth = 64;
        static int orderDepth, findDepth, guardLogs;
        static readonly List<string> orderChain = new List<string>();

        static string NameOf(object o)
        {
            try
            {
                var oi = o as ObjectInfo; if (oi != null) return oi.ObjectName + (oi.IsInGameDestroy ? " (destroyed)" : "");
                var g = o as ObjectInfoGroups; if (g != null) return "group " + g.ObjectName;
            }
            catch { }
            return o == null ? "null" : o.GetType().Name;
        }

        static bool OrderDepthPre(ObservatoryFacility __instance, object __0, ref bool __result, ref bool __state)
        {
            __state = false;
            if (orderDepth >= MaxOrderDepth)
            {
                if (guardLogs++ < 20) Log.LogWarning("Stopped an observation loop at " + Where(__instance) + " (it would crash the game): " + string.Join(" -> ", orderChain.ToArray()) + " -> " + NameOf(__0));
                __result = false;
                return false;
            }
            orderDepth++; __state = true;
            orderChain.Add(NameOf(__0));
            return true;
        }
        static Exception OrderDepthFin(Exception __exception, bool __state)
        {
            if (__state) { orderDepth--; if (orderChain.Count > 0) orderChain.RemoveAt(orderChain.Count - 1); }
            return __exception;
        }

        static bool FindDepthPre(object __0, ref bool __result, ref bool __state)
        {
            __state = false;
            if (findDepth >= MaxFindDepth)
            {
                if (guardLogs++ < 20) Log.LogWarning("Stopped an endless next-target search at " + NameOf(__0) + " (object tree loops back on itself)");
                __result = false;
                return false;
            }
            findDepth++; __state = true;
            return true;
        }
        static Exception FindDepthFin(Exception __exception, bool __state)
        {
            if (__state) findDepth--;
            return __exception;
        }

        static readonly FieldInfo fTargetGroup = AccessTools.Field(typeof(ObservatoryFacility), "targetGroup");
        static ObjectInfoGroups GroupOf(object wrapped)
        {
            if (wrapped == null) return null;
            var g = wrapped as ObjectInfoGroups;
            if (g != null) return g;
            foreach (var m in wrapped.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.GetParameters().Length == 0 && typeof(ObjectInfoGroups).IsAssignableFrom(m.ReturnType))
                    return m.Invoke(wrapped, null) as ObjectInfoGroups;
            return null;
        }

        // The game's group pick takes any member with unobserved rows, destroyed or not; the next step then
        // finds a destroyed target done and asks the group again. Destroyed members leave the group, as VirtualDestroy does.
        static void PruneGroupPre(ObservatoryFacility __instance)
        {
            try
            {
                var grp = GroupOf(fTargetGroup == null ? null : fTargetGroup.GetValue(__instance));
                if (grp == null) return;
                var list = Traverse.Create(grp).Field("objectInGroup").GetValue<List<ObjectInfo>>();
                if (list == null) return;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var o = list[i];
                    if (o != null && !o.IsInGameDestroy) continue;
                    string nm = "(gone)"; try { if ((object)o != null) nm = o.ObjectName; } catch { }
                    if (guardLogs++ < 20) Log.LogWarning("Took destroyed " + nm + " out of " + grp.ObjectName + " (observation would loop on it)");
                    list.RemoveAt(i);
                }
            }
            catch (Exception e) { if (guardLogs++ < 20) Log.LogWarning("Group check failed: " + e.Message); }
        }

        // StopOperation is the player's Stop button (the game's own "nothing left" path doesn't call it).
        static void StopPre(ObservatoryFacility __instance)
        {
            if (busy || __instance == null) return;
            stoppedByHand.Add(__instance);
            manual.Remove(__instance);
            searched.Remove(__instance);
        }

        // An order that neither this plugin nor the game's own "next target" step gave is the player's.
        static void OrderPre(ObservatoryFacility __instance)
        {
            if (busy || __instance == null) return;
            stoppedByHand.Remove(__instance);
            if (gameStep == 0 && Ours(__instance)) manual.Add(__instance);
        }

        // ---------- days already searched ----------
        // Discovery takes about two years. An observatory this plugin takes away from it goes on where it was when it comes back.
        static readonly Dictionary<ObservatoryFacility, double> searched = new Dictionary<ObservatoryFacility, double>();
        static readonly FieldInfo fDays = AccessTools.Field(typeof(ObservatoryFacility), "workingDaysToFinishWork");
        static double DaysLeft(ObservatoryFacility o) { try { return fDays != null ? (double)fDays.GetValue(o) : 0; } catch { return 0; } }
        static void DiscoveryPost(ObservatoryFacility __instance, bool __result)
        {
            double left;
            if (!__result || __instance == null || !searched.TryGetValue(__instance, out left)) return;
            searched.Remove(__instance);
            if (left > 0 && left < DaysLeft(__instance)) fDays.SetValue(__instance, left);
        }

        // ---------- kept with each save (SaveNotes.cs) ----------
        // place.building > stop (stopped by hand), hand (target picked by hand), or the days an interrupted discovery still needs
        static string KeyOf(ObservatoryFacility o) { return o.ObjectInfoData.ObjectInfo.id + "." + o.ID; }
        static bool Ours(ObservatoryFacility o) { return o != null && o.ObjectInfoData != null && o.ObjectInfoData.ObjectInfo != null && o.ObjectInfoData.company != null && o.ObjectInfoData.company.IsPlayer; }

        static Dictionary<string, string> Collect()
        {
            var d = new Dictionary<string, string>();
            foreach (var k in searched) if (Ours(k.Key)) d[KeyOf(k.Key)] = k.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var o in manual) if (Ours(o) && Mode(o) != Idle) d[KeyOf(o)] = "hand";
            foreach (var o in stoppedByHand) if (Ours(o) && Mode(o) == Idle) d[KeyOf(o)] = "stop";
            return d;
        }

        static void Loaded(Dictionary<string, string> notes)
        {
            stoppedByHand.Clear(); manual.Clear(); searched.Clear();
            gameStep = 0; lastCheck = DateTime.MinValue;
            var player = MonoBehaviourSingleton<GameManager>.Instance.Player;
            if (notes.Count == 0 || player == null) return;
            foreach (var oi in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
            {
                var d = oi == null ? null : oi.GetObjectInfoData(player);
                if (d == null) continue;
                foreach (var f in d.ListFacility)
                {
                    var o = f as ObservatoryFacility; string v; double left;
                    if (!Ours(o) || !notes.TryGetValue(KeyOf(o), out v)) continue;
                    if (v == "stop") stoppedByHand.Add(o);
                    else if (v == "hand") manual.Add(o);
                    else if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out left)) searched[o] = left;
                }
            }
        }

        // The game moves on by itself once a target is done: a hand-picked target is finished, back to automatic.
        static void StepPre(ObservatoryFacility __instance) { gameStep++; if (__instance != null) manual.Remove(__instance); }
        // The first step inside OrderExploration itself leaves the order as it is; the others come after every resource, and the
        // target is finished when none is left.
        static readonly MethodInfo mUnexplored = AccessTools.Method(typeof(ObservatoryFacility), "GetListOfUnexploredResource");
        static void ExplStepPre(ObservatoryFacility __instance)
        {
            gameStep++;
            if (__instance == null || orderDepth > 0 || !manual.Contains(__instance)) return;
            try
            {
                var t = TargetOf(__instance);
                var rows = mUnexplored != null ? mUnexplored.Invoke(__instance, null) as System.Collections.ICollection : null;
                if (t != null && !t.IsInGameDestroy && rows != null && rows.Count > 0) return;
            }
            catch { }
            manual.Remove(__instance);
        }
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

        // Switched on and with power: the others make no progress.
        static bool Works(ObservatoryFacility o)
        {
            try { return o.Enabled > 0 && o.FinalEfficiencyBasedOnPowerDeliveryAndWorkforceAllocationAndResources > 0; } catch { return true; }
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
            if (stoppedByHand.Count + manual.Count + searched.Count > 0)
            {
                var now = new HashSet<ObservatoryFacility>(obs);
                stoppedByHand.IntersectWith(now); manual.IntersectWith(now);
                foreach (var k in searched.Keys.Where(k => !now.Contains(k)).ToList()) searched.Remove(k);
            }
            if (obs.Count == 0) return;

            bool observeOn = cfgObserve.Value && mObservable != null && mTargetData != null;
            var targets = observeOn ? ObservableTargets(all, obs) : new List<ObjectInfo>();
            Func<ObservatoryFacility, bool> isIdle = o => Mode(o) == Idle && !stoppedByHand.Contains(o) && Works(o);
            Func<ObservatoryFacility, bool> canObserve = o => !FromShip(o);

            // 1. Something to observe and nobody observing: an idle observatory first, else take one of 2+ on discovery.
            if (targets.Count > 0 && !obs.Any(o => Mode(o) == Observe && Works(o)))
            {
                var pick = obs.FirstOrDefault(o => isIdle(o) && canObserve(o));
                if (pick == null)
                {
                    var disc = obs.Where(o => Mode(o) == Discover && Works(o)).ToList();
                    if (disc.Count >= 2) pick = disc.Where(o => canObserve(o) && !manual.Contains(o)).OrderByDescending(DaysLeft).FirstOrDefault();   // the one that has done the least
                    if (pick != null) { searched[pick] = DaysLeft(pick); pick.StopOperation(); }
                }
                if (pick != null) StartObserving(pick, targets);
            }

            // 2. Something to discover and nobody discovering: likewise, taking one of 2+ observers if none is idle.
            if (free > 0 && !obs.Any(o => Mode(o) == Discover && Works(o)) && !obs.Any(isIdle))
            {
                var exp = obs.Where(o => Mode(o) == Observe && Works(o)).ToList();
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
