// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Porkchop Probe 1.0.0 - diagnostic only, changes nothing in play.
// Far outer bodies (Pluto, Orcus, ...) cannot plan impulse transfers to the inner planets: every cell of the
// planner's 200x200 launch/arrival chart comes back empty ("Can't plan mission with impulse propulsion").
// For any chart whose start or target is a far body, this logs the date window the game chose and the
// trajectory solver's result codes on a sample of the chart, plus a scan of longer flight times, so the cause
// (window too short, solver not converging, impact, 180-degree transfer) can be pinned down.
// To remove: delete the plugin folder.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace PorkchopProbe
{
    [BepInPlugin("com.grimacester.solarexpanse.porkchopprobe", "Porkchop Probe", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            new Harmony("com.grimacester.solarexpanse.porkchopprobe").PatchAll();
            Log.LogInfo("Porkchop Probe 1.0.0 active (diagnostic: logs planner chart window and solver codes for far-body pairs)");
        }
    }

    [HarmonyPatch(typeof(LambertPorkchop), "ComputePorkchop")]
    static class ProbePatch
    {
        static int logged;
        static readonly HashSet<string> seen = new HashSet<string>();
        static readonly string[] far = { "PLUTO", "ORCUS", "ERIS", "SEDNA", "HAUMEA", "MAKEMAKE", "QUAOAR", "GONGGONG", "CHARON" };
        static MethodInfo mLambert, mWorld;

        static string Name(object orbit)
        {
            try
            {
                var nb = Traverse.Create(orbit).Method("GetNBody").GetValue();
                var oi = nb == null ? null : Traverse.Create(nb).Method("GetObjectInfo").GetValue();
                var n = oi == null ? null : Traverse.Create(oi).Property("ObjectName").GetValue() as string;
                return string.IsNullOrEmpty(n) ? (nb == null ? "?" : nb.ToString()) : n;
            }
            catch { return "?"; }
        }

        static string Date(double t)
        {
            try { return ((DateTime)mWorld.Invoke(null, new object[] { t, 3 })).ToString("yyyy-MM-dd"); }
            catch { return t.ToString("G6"); }
        }

        // ComputeLambert(r1, r2, mu, longWay, dt) -> (code, v1, v2); returns the code, or -999 on a call failure.
        static int Code(object r1, object r2, double mu, bool longWay, double dt)
        {
            try
            {
                var res = mLambert.Invoke(null, new object[] { r1, r2, mu, longWay, dt });
                return (int)res.GetType().GetField("Item1").GetValue(res);
            }
            catch { return -999; }
        }

        static object Pos(object prop, double t)
        {
            var res = Traverse.Create(prop).Method("PropagateToTime", new object[] { t }).GetValue();
            return res.GetType().GetField("Item1").GetValue(res);
        }

        static void Postfix(LambertPorkchop __instance)
        {
            if (logged >= 40) return;
            try
            {
                var tr = Traverse.Create(__instance);
                var from = tr.Field("fromOrbit").GetValue();
                var to = tr.Field("toOrbit").GetValue();
                if (from == null || to == null) return;
                string a = Name(from), b = Name(to);
                bool isFar = false;
                foreach (var f in far) if (a.ToUpperInvariant().Contains(f) || b.ToUpperInvariant().Contains(f)) isFar = true;
                if (!isFar || !seen.Add(a + "|" + b)) return;
                logged++;

                if (mLambert == null) mLambert = AccessTools.Method(typeof(LambertPorkchop), "ComputeLambert");
                if (mWorld == null) mWorld = AccessTools.Method(AccessTools.TypeByName("GravityScaler"), "GetWorldTimeDateTime");

                double d0 = tr.Field("departureStart").GetValue<double>(), d1 = tr.Field("departureEnd").GetValue<double>();
                double a0 = tr.Field("arrivalStart").GetValue<double>(), a1 = tr.Field("arrivalEnd").GetValue<double>();
                int dn = tr.Field("departureIntervals").GetValue<int>(), an = tr.Field("arrivalIntervals").GetValue<int>();
                double minFt = tr.Field("minFlightTime").GetValue<double>();
                double minRel = tr.Field("minFlightTimeHohRel").GetValue<double>(), maxRel = tr.Field("maxFlightTimeHohRel").GetValue<double>();
                double T1 = Convert.ToDouble(Traverse.Create(from).Method("GetPeriod").GetValue());
                double T2 = Convert.ToDouble(Traverse.Create(to).Method("GetPeriod").GetValue());
                double mu = Convert.ToDouble(Traverse.Create(from).Method("GetMu").GetValue());
                double hoh = 0.5 * Math.Pow((Math.Pow(T1, 2.0 / 3) + Math.Pow(T2, 2.0 / 3)) / 2, 1.5);

                Plugin.Log.LogInfo(string.Format("Probe {0} -> {1}: window depart {2}..{3}, arrive {4}..{5} ({6}x{7} cells); min flight {8:0.###} Hohmann, longest flight {9:0.###} Hohmann; HohRel min {10:0.###} max {11:0.###}; periods {12:G4} / {13:G4}, Hohmann {14:G4} (time units)",
                    a, b, Date(d0), Date(d1), Date(a0), Date(a1), dn, an, minFt / hoh, (a1 - d0) / hoh, minRel, maxRel, T1, T2, hoh));

                var fp = tr.Field("fromPropagator").GetValue();
                var tp = tr.Field("toPropagator").GetValue();
                if (fp == null || tp == null || mLambert == null) { Plugin.Log.LogWarning("Probe " + a + " -> " + b + ": no propagators or solver"); return; }

                // sample the chart the game is computing
                var tally = new SortedDictionary<string, int>();
                int ok = 0, shortCells = 0;
                for (int i = 0; i < 12; i++)
                    for (int j = 0; j < 12; j++)
                    {
                        double t1 = d0 + (d1 - d0) * i / 11.0, t2 = a0 + (a1 - a0) * j / 11.0;
                        if (t2 <= t1 + minFt) { shortCells++; continue; }
                        var r1 = Pos(fp, t1); var r2 = Pos(tp, t2);
                        int c0 = Code(r1, r2, mu, false, t2 - t1), c1 = Code(r1, r2, mu, true, t2 - t1);
                        if (c0 == 0 || c1 == 0) ok++;
                        string k = c0 + "/" + c1;
                        tally[k] = tally.TryGetValue(k, out var n) ? n + 1 : 1;
                    }
                var parts = new List<string>();
                foreach (var kv in tally) parts.Add(kv.Key + " x" + kv.Value);
                Plugin.Log.LogInfo(string.Format("Probe {0} -> {1}: chart sample 144 cells: {2} solved, {3} flight shorter than minimum; codes (short way/long way): {4}",
                    a, b, ok, shortCells, string.Join(", ", parts.ToArray())));

                // scan longer flight times from the first departure date
                var scan = new List<string>();
                foreach (double k in new[] { 0.3, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0 })
                {
                    double dt = k * hoh;
                    var r1 = Pos(fp, d0); var r2 = Pos(tp, d0 + dt);
                    scan.Add(string.Format("{0}x: {1}/{2}", k, Code(r1, r2, mu, false, dt), Code(r1, r2, mu, true, dt)));
                }
                Plugin.Log.LogInfo(string.Format("Probe {0} -> {1}: flight-time scan from {2} (in Hohmann times): {3}; codes: 0 ok, {4} not converged, {5} y negative, {6} 180-degree, {7} impact, {8} too many",
                    a, b, Date(d0), string.Join(", ", scan.ToArray()),
                    SafeConst("G_NOT_CONVERGED"), SafeConst("Y_NEGATIVE"), SafeConst("XFER_180"), SafeConst("IMPACT"), SafeConst("TOO_MANY")));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Probe skipped: " + e.Message); }
        }

        static string SafeConst(string f)
        {
            try { return Convert.ToString(Traverse.Create(typeof(LambertPorkchop)).Field(f).GetValue()); } catch { return "?"; }
        }
    }
}
