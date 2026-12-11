// Delta-V Guard 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Seen 2181-04 (Frank): a hop from MARS [ORBIT] to the MARS ROTARY station (which sits in Mars low orbit) showed
// "required delta-v -2.1B", a 13.9 kt flight cost and a fuel bar stuck full. The planner works such a hop with
// start == calculation target (both Mars low orbit); the delta-v it hands to PMMissionParameter.SetDeltaV comes
// out NaN / infinite / negative, the porkchop casts it to int (-2,147,483,648) and the fuel math runs on garbage.
// Now: when the start and the calculation target are the same body or orbit, a non-finite, negative or absurd
// (> 1,000,000) delta-v is replaced by 0, since both ends share one orbit. Every bad value elsewhere is logged
// (not changed) so the next case can be traced.
// To remove: delete the plugin folder.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace DeltaVGuard
{
    [BepInPlugin("com.grimacester.solarexpanse.deltavguard", "Delta-V Guard", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.deltavguard";
        static bool started;
        static ManualLogSource Log;
        static int fixedLogs, badLogs, sameLogs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            var h = new Harmony(HarmonyId);
            var m = AccessTools.Method(typeof(PMMissionParameter), "SetDeltaV", new[] { typeof(double), typeof(double) });
            if (m != null) h.Patch(m, prefix: new HarmonyMethod(typeof(Plugin), "SetPre"));
            Log.LogInfo("Delta-V Guard 1.0.0 active: " + (m != null ? "1/1 hooks" : "0/1 hooks (SetDeltaV not found)"));
        }

        static bool Bad(double x) { return double.IsNaN(x) || double.IsInfinity(x) || x < 0 || x > 1e6; }

        static string Name(PMMissionParameter p, bool start)
        {
            try { var o = start ? p.Start : p.Target; return o == null ? "?" : o.ObjectName; } catch { return "?"; }
        }

        static void SetPre(PMMissionParameter __instance, ref double __0, ref double __1)
        {
            try
            {
                var p = __instance;
                bool same = false;
                try { same = p != null && p.Start != null && (object)p.Start == (object)p.Target; } catch { }
                if (same && sameLogs++ < 10)
                    Log.LogInfo(string.Format("Same-orbit hop {0} -> {1}: delta-v from the planner {2} / {3}", Name(p, true), Name(p, false), __0, __1));
                if (!Bad(__0) && !Bad(__1)) return;
                if (same)
                {
                    if (fixedLogs++ < 30)
                        Log.LogInfo(string.Format("Same-orbit hop {0} -> {1}: planner delta-v {2} / {3} is broken; both ends share one orbit, using 0",
                            Name(p, true), Name(p, false), __0, __1));
                    if (Bad(__0)) __0 = 0;
                    if (Bad(__1)) __1 = 0;
                    return;
                }
                if (badLogs++ < 30)
                    Log.LogWarning(string.Format("{0} -> {1}: planner delta-v {2} / {3} looks broken (left as is)", Name(p, true), Name(p, false), __0, __1));
            }
            catch (Exception e) { if (badLogs++ < 30) Log.LogWarning("Delta-V Guard skipped: " + e.Message); }
        }
    }
}
