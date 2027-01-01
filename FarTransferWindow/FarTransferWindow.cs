// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Far Transfer Window 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// Impulse missions from far bodies (Pluto, Orcus, ...) down to the inner planets cannot be planned: "Can't plan
// mission with impulse propulsion". The planner's launch/arrival chart only covers flights of about 2.5 years,
// 5 to 10 % of the minimum-energy (Hohmann) time of 45 years. Such fast, steep paths make the game's trajectory
// solver fail to converge almost everywhere, and it tries the other way round only when the first one succeeds, so
// Pluto -> Earth got an empty chart (Porkchop Probe, 2026-12-12). Longer flights solve without trouble.
// When the game's own chart for such a pair comes out empty, it is computed again with an arrival range that reaches 1.2
// times the Hohmann time. A chart that has flights is left alone, so the game's pick and the chart's steps stay as they are.
// 1.1.0: before, every such pair was widened, so trips that always worked (Earth to Neptune, Pluto, ...) started on
// flights of 30 years and more. [Window] AlwaysWiden = true brings that back. Applies only when one body's year is longer
// than 100 Earth years, the other's is at least 20 times shorter, and the game's own range is under half a Hohmann time.
// To remove: delete the plugin folder.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace FarTransferWindow
{
    [BepInPlugin("com.grimacester.solarexpanse.fartransferwindow", "Far Transfer Window", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<double> ReachHohmann;
        internal static ConfigEntry<bool> AlwaysWiden;
        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            ReachHohmann = Config.Bind("Window", "ReachHohmann", 1.2, "Longest flight the planner chart covers for far-body pairs, in minimum-energy (Hohmann) transfer times.");
            AlwaysWiden = Config.Bind("Window", "AlwaysWiden", false, "Also widen the chart when the game's own chart already has flights. Plans and routes between such bodies then start on the cheapest flight, which takes decades.");
            new Harmony("com.grimacester.solarexpanse.fartransferwindow").PatchAll();
            Log.LogInfo("Far Transfer Window 1.1.0 active (planner chart reaches " + ReachHohmann.Value + "x Hohmann time for far-body pairs" + (AlwaysWiden.Value ? ", always)" : " when the game finds no flight)"));
        }
    }

    [HarmonyPatch(typeof(LambertPorkchop), "ConvertReltoAbsolute")]
    static class WindowPatch
    {
        static int logged;
        static readonly HashSet<string> seen = new HashSet<string>();
        static readonly AccessTools.FieldRef<LambertPorkchop, double> fDep0 = AccessTools.FieldRefAccess<LambertPorkchop, double>("departureStart");
        static readonly AccessTools.FieldRef<LambertPorkchop, double> fDep1 = AccessTools.FieldRefAccess<LambertPorkchop, double>("departureEnd");
        static readonly AccessTools.FieldRef<LambertPorkchop, double> fArr1 = AccessTools.FieldRefAccess<LambertPorkchop, double>("arrivalEnd");
        static readonly AccessTools.FieldRef<LambertPorkchop, bool> fMod6 = AccessTools.FieldRefAccess<LambertPorkchop, bool>("modyficatTime6");

        // Pairs whose own chart was empty, with the game time of that (planner units, a year is 59.99). Looked at again after a year.
        static readonly Dictionary<string, double> empty = new Dictionary<string, double>();
        static readonly HashSet<LambertPorkchop> could = new HashSet<LambertPorkchop>();   // charts left as they are that could be widened
        static readonly AccessTools.FieldRef<LambertPorkchop, DataGrid> fGrid = AccessTools.FieldRefAccess<LambertPorkchop, DataGrid>("vinfTotalDataGrid");
        static bool again;

        static bool HasFlights(DataGrid g)
        {
            int found = 0, all = (g.xIntervals + 1) * (g.yIntervals + 1);
            for (int i = 0; i <= g.xIntervals; i++)
                for (int j = 0; j <= g.yIntervals; j++)
                {
                    double v = g.GetData(i, j);
                    if (!double.IsNaN(v) && !double.IsInfinity(v) && v > 0) found++;
                }
            return found > all / 50;   // the solver now and then gets a stray cell right
        }

        // Called with a finished chart, before the planner reads it.
        internal static void Fill(LambertPorkchop chart)
        {
            if (again || chart == null || !could.Remove(chart)) return;
            try
            {
                var g = fGrid(chart);
                if (g == null || HasFlights(g)) return;
                var tr = Traverse.Create(chart);
                empty[Key(tr.Field("fromOrbit").GetValue(), tr.Field("toOrbit").GetValue())] = fDep0(chart);
                again = true;
                chart.ComputePorkchop(true);
            }
            catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("Far Transfer Window skipped: " + e.Message); }
            finally { again = false; }
        }

        static string Key(object from, object to) { return Name(from) + "|" + Name(to); }

        static double Period(object orbit) { return Convert.ToDouble(Traverse.Create(orbit).Method("GetPeriod").GetValue()); }

        static string Name(object orbit)
        {
            try
            {
                var nb = Traverse.Create(orbit).Method("GetNBody").GetValue();
                var oi = nb == null ? null : Traverse.Create(nb).Method("GetObjectInfo").GetValue();
                var n = oi == null ? null : Traverse.Create(oi).Property("ObjectName").GetValue() as string;
                return string.IsNullOrEmpty(n) ? "?" : n;
            }
            catch { return "?"; }
        }

        static void Postfix(LambertPorkchop __instance)
        {
            try
            {
                could.Remove(__instance);
                if (fMod6(__instance)) return;   // the game set the arrival range itself
                var tr = Traverse.Create(__instance);
                var from = tr.Field("fromOrbit").GetValue();
                var to = tr.Field("toOrbit").GetValue();
                if (from == null || to == null || ReferenceEquals(from, to)) return;
                double T1 = Period(from), T2 = Period(to);
                if (!(T1 > 0) || !(T2 > 0)) return;
                double longT = Math.Max(T1, T2), shortT = Math.Min(T1, T2);
                // planner time unit: Earth's year reads 59.99, so 6,000 is about 100 years
                if (longT < 6000 || longT / shortT < 20) return;
                double hoh = 0.5 * Math.Pow((Math.Pow(T1, 2.0 / 3) + Math.Pow(T2, 2.0 / 3)) / 2, 1.5);
                double d0 = fDep0(__instance), d1 = fDep1(__instance), a1 = fArr1(__instance);
                if (a1 - d0 >= 0.5 * hoh) return;
                double want = d1 + Plugin.ReachHohmann.Value * hoh;
                if (want <= a1) return;
                string key = Key(from, to);
                double when;
                if (!Plugin.AlwaysWiden.Value && !(empty.TryGetValue(key, out when) && Math.Abs(d0 - when) < 60)) { could.Add(__instance); return; }
                fArr1(__instance) = want;
                if (seen.Add(key) && logged++ < 40)
                    Plugin.Log.LogInfo(string.Format("{0} -> {1}: planner chart reached {2:0.###} Hohmann times; widened to {3:0.###} (Hohmann time {4:N0} days)",
                        Name(from), Name(to), (a1 - d0) / hoh, (want - d0) / hoh, hoh * 365.25 / 59.99));
            }
            catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("Far Transfer Window skipped: " + e.Message); }
        }
    }

    // A chart computed at once (asteroid pushes).
    [HarmonyPatch(typeof(LambertPorkchop), "ComputePorkchop")]
    static class AtOncePatch
    {
        static void Postfix(LambertPorkchop __instance, bool __0) { if (__0) WindowPatch.Fill(__instance); }
    }

    // The planner's chart is computed in the background; this runs on the main thread when it is done.
    [HarmonyPatch(typeof(Game.UI.Windows.Elements.PlanMissionElements.PMTabSchedule), "ComputePorkchopCustomCorutineFunctionpart1")]
    static class PlannerPatch
    {
        static void Prefix(Game.UI.Windows.Elements.PlanMissionElements.PMTabSchedule __instance) { WindowPatch.Fill(__instance.LambertPorkchop); }
    }
}
