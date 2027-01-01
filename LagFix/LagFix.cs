// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Lag Fix 1.0.3 - BepInEx 5 plugin for Solar Expanse.
// 1.0.3: a closed panel still refreshes every 30 s, because the warning dot on its button is set by that refresh.
// 1.0.1: load after the two trackers (1.0.0 loaded first and could not find them).
// Cuts background work other mods do for nothing :
//   1. Life Support Tracker and Power Tracker rebuild their whole panel every 5 s even while the panel
//      is closed (Resource Tracker already skips that). Here a closed panel refreshes every 30 s, and once
//      straight away when it is opened again.
//   2. Teddit writes two debug lines for every power module on every energy tick (about 76,000 lines,
//      7 MB, per session). Those lines are dropped before they reach the log; Teddit's warnings stay.
// Each part has a config switch. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace LagFix
{
    [BepInPlugin("com.grimacester.solarexpanse.lagfix", "Lag Fix", "1.0.3")]
    [BepInDependency("com.mod.solarexpanse.lifesupporttracker", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("com.mod.solarexpanse.powertracker", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.lagfix";
        static bool started;
        static ManualLogSource Log;
        static string[] quietPrefixes = new string[0];
        static readonly Dictionary<Type, FieldInfo> trackerField = new Dictionary<Type, FieldInfo>();
        static readonly Dictionary<Type, FieldInfo> panelField = new Dictionary<Type, FieldInfo>();
        static readonly Dictionary<Type, MethodInfo> refresh = new Dictionary<Type, MethodInfo>();
        static readonly HashSet<int> hidden = new HashSet<int>();
        static readonly Dictionary<int, float> closedNext = new Dictionary<int, float>();   // when a closed panel refreshes next, real time
        const float ClosedSeconds = 30f;
        static int dropped;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            var cfgTrackers = Config.Bind("Trackers", "RefreshOnlyWhenOpen", true, "Life Support Tracker and Power Tracker refresh every 5 s only while their panel is open, and every 30 s while it is closed");
            var cfgQuiet = Config.Bind("Logging", "DropTedditEnergyDebug", true, "Drop Teddit's per-tick energy debug lines from the log");
            quietPrefixes = Config.Bind("Logging", "TedditPrefixes", "[EnergyModule:,[EnergyThrottle:", "Teddit log lines starting with any of these are dropped (comma list)").Value
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var h = new Harmony(HarmonyId);
            int n = 0;
            if (cfgTrackers.Value)
            {
                foreach (var name in new[] { "LifeSupportTracker.UI.TrackerUpdater", "PowerTracker.UI.PowerTrackerUpdater" })
                {
                    var t = AccessTools.TypeByName(name);
                    var m = t != null ? AccessTools.Method(t, "Update") : null;
                    var f = t != null ? AccessTools.Field(t, "Tracker") : null;
                    if (m == null || f == null) { Log.LogInfo(name + " not found (mod not installed or updated); skipped"); continue; }
                    trackerField[t] = f;
                    h.Patch(m, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("TrackerPre", BindingFlags.Static | BindingFlags.NonPublic)));
                    n++;
                }
            }
            if (cfgQuiet.Value)
            {
                var log = AccessTools.Method(typeof(ManualLogSource), "Log", new[] { typeof(LogLevel), typeof(object) });
                if (log != null) { h.Patch(log, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("LogPre", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            }
            Log.LogInfo("Lag Fix 1.0.3 active: " + n + " hooks");
        }

        static bool LogPre(ManualLogSource __instance, LogLevel __0, object __1)
        {
            if ((__0 & (LogLevel.Info | LogLevel.Debug)) == 0 || __instance == null || __instance.SourceName != "Teddit") return true;
            var s = __1 as string;
            if (s == null) return true;
            foreach (var p in quietPrefixes) if (s.StartsWith(p, StringComparison.Ordinal)) { dropped++; return false; }
            return true;
        }

        static void Refresh(MonoBehaviour panel)
        {
            var pt = panel.GetType();
            MethodInfo r;
            if (!refresh.TryGetValue(pt, out r)) { r = AccessTools.Method(pt, "RefreshRows"); refresh[pt] = r; }
            if (r != null) r.Invoke(panel, null);
        }

        static bool TrackerPre(MonoBehaviour __instance)
        {
            try
            {
                var t = __instance.GetType();
                FieldInfo tf;
                if (!trackerField.TryGetValue(t, out tf)) return true;
                var panel = tf.GetValue(__instance) as MonoBehaviour;
                if (panel == null) return true;
                var pt = panel.GetType();
                FieldInfo pf;
                if (!panelField.TryGetValue(pt, out pf)) { pf = AccessTools.Field(pt, "PanelRT"); panelField[pt] = pf; }
                var rt = pf != null ? pf.GetValue(panel) as RectTransform : null;
                if (rt == null) return true;
                int id = __instance.GetInstanceID();
                if (!rt.gameObject.activeInHierarchy)
                {
                    hidden.Add(id);
                    float next;
                    if (closedNext.TryGetValue(id, out next) && Time.unscaledTime < next) return false;
                    closedNext[id] = Time.unscaledTime + ClosedSeconds;
                    Refresh(panel);
                    return false;
                }
                if (hidden.Remove(id)) Refresh(panel);   // opened again: show current numbers now
                return true;
            }
            catch { return true; }
        }
    }
}
