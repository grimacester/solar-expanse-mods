// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Delta-V Guard 1.0.1 - BepInEx 5 plugin for Solar Expanse.
// Seen in a 2181-04 save: a hop from MARS [ORBIT] to the MARS ROTARY station (which sits in Mars low orbit) showed
// "required delta-v -2.1B", a 13.9 kt flight cost and a fuel bar stuck full. The planner works such a hop with
// start == calculation target (both Mars low orbit); the delta-v it hands to PMMissionParameter.SetDeltaV comes
// out NaN / infinite / negative, the porkchop casts it to int (-2,147,483,648) and the fuel math runs on garbage.
// Now: when the start and the calculation target are the same body or orbit, a non-finite, negative or absurd
// (> 1,000,000) delta-v is replaced by 0, since both ends share one orbit. Every bad value elsewhere is logged
// (not changed) so the next case can be traced.
// 1.0.4: the number on the label too: the planner shows its own broken value there, not the one it stored.
// To remove: delete the plugin folder.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace DeltaVGuard
{
    [BepInPlugin("com.grimacester.solarexpanse.deltavguard", "Delta-V Guard", "1.0.4")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.deltavguard";
        static bool started;
        static ManualLogSource Log;
        static int fixedLogs, badLogs, sameLogs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Set a broken delta-v on a hop within one orbit to 0. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Delta-V Guard is switched off in its config"); return; }
            var h = new Harmony(HarmonyId);
            var m = AccessTools.Method(typeof(PMMissionParameter), "SetDeltaV", new[] { typeof(double), typeof(double) });
            if (m != null) h.Patch(m, prefix: new HarmonyMethod(typeof(Plugin), "SetPre"));
            var label = AccessTools.Method(AccessTools.Field(typeof(PMTabSchedule), "porkchop").FieldType, "SetRequiredDeltaV");
            if (label != null) h.Patch(label, prefix: new HarmonyMethod(typeof(Plugin), "LabelPre"));
            Log.LogInfo("Delta-V Guard 1.0.4 active: " + ((m != null ? 1 : 0) + (label != null ? 1 : 0)) + "/2 hooks");
        }

        static double? repaired;   // the sum of a delta-v just repaired; the label is set right after it
        static void LabelPre(ref float __0)
        {
            if (repaired.HasValue && Bad(__0)) __0 = (float)repaired.Value;
            repaired = null;
        }

        static bool Bad(double x) { return double.IsNaN(x) || double.IsInfinity(x) || x < 0 || x > 1e6; }

        // 1.0.1: seen MARS [ORBIT] -> MARS ROTARY (station in Mars orbit) with planner delta-v 8.6e12: the planner's
        // start and target are the real objects, not one shared orbit. Treat as one orbit when they are the same object,
        // one is the other's parent, or they share a parent and one of them is an orbit (objectTypes 4).
        static object Parent(object o) { return o == null ? null : Traverse.Create(o).Field("parentObjectInfo").GetValue(); }
        static int Kind(object o) { try { return o == null ? -1 : Convert.ToInt32(Traverse.Create(o).Field("objectTypes").GetValue()); } catch { return -1; } }
        static bool SameOrbit(object a, object b)
        {
            if (a == null || b == null) return false;
            if (ReferenceEquals(a, b)) return true;
            object pa = Parent(a), pb = Parent(b);
            if (ReferenceEquals(pa, b) || ReferenceEquals(pb, a)) return true;
            return pa != null && ReferenceEquals(pa, pb) && (Kind(a) == 4 || Kind(b) == 4);
        }

        static string PName(object o) { try { return o == null ? "none" : Convert.ToString(Traverse.Create(o).Property("ObjectName").GetValue()); } catch { return "?"; } }

        static string Name(PMMissionParameter p, bool start)
        {
            try { var o = start ? p.Start : p.Target; return o == null ? "?" : o.ObjectName; } catch { return "?"; }
        }

        static void SetPre(PMMissionParameter __instance, ref double __0, ref double __1)
        {
            repaired = null;
            try
            {
                var p = __instance;
                bool same = false;
                try { same = p != null && SameOrbit(p.Start, p.Target); } catch { }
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
                    repaired = __0 + __1;
                    return;
                }
                if (badLogs++ < 30)
                    Log.LogWarning(string.Format("{0} -> {1}: planner delta-v {2} / {3} looks broken (left as is) [start kind {4} parent {5}; target kind {6} parent {7}]",
                        Name(p, true), Name(p, false), __0, __1, Kind(p.Start), PName(Parent(p.Start)), Kind(p.Target), PName(Parent(p.Target))));
            }
            catch (Exception e) { if (badLogs++ < 30) Log.LogWarning("Delta-V Guard skipped: " + e.Message); }
        }
    }
}
