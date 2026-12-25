// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 2.7.0: habitability above 100.
// * Gentle days: where people live on the surface and need no gear outdoors, a small difference between day and night adds up to
//   GentleDaysBonus points: none at +-20 C (about Earth), all of it at +-5 C or less. It counts like any other part of the score, so it can
//   also make up for something nobody can change, such as low gravity.
// * Above 100 every point makes the player's mines, factories, farms and labs on that world OutputPerPoint percent faster (inputs and
//   output alike), and population growth keeps rising on its line (Population.cs). Supply use is already at its lowest at 100.
using System;
using System.Collections.Generic;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using HarmonyLib;
using UnityEngine;

namespace HabitabilityRework
{
    static partial class Hab
    {
        const double SwingNone = 20, SwingFull = 5, MaxScore = 125;

        static double Swing(Env e) { return Math.Max(0, (e.Tmax - e.Tmin) / 2); }

        // Points for gentle days, before asking whether anybody needs gear.
        static double GentlePoints(Env e)
        {
            double s = Swing(e);
            if (e.station || double.IsNaN(s)) return 0;
            return Math.Max(0, Plugin.GentleBonus.Value) * Math.Max(0, Math.Min(1, (SwingNone - s) / (SwingNone - SwingFull)));
        }

        internal static double Gentle(Env e, Housing h, double gear) { return h == Housing.Surface && gear <= 0 ? GentlePoints(e) : 0; }

        // The temperature tooltip's note where nobody needs gear against heat or cold.
        static string MildNote(Env e)
        {
            double p = GentlePoints(e);
            if (p < 0.5) return "Comfortable outdoors in normal clothes" + (Plugin.GentleBonus.Value > 0 ? ", with a jacket for the night." : ".");
            string w; bool free = Gear(e, out w) <= 0;
            return (p >= 0.8 * Plugin.GentleBonus.Value ? "Mild all year, day and night" : "Mild days and cool nights") +
                (free ? " (habitability +" + F(p, "0") + ")." : ", but outdoors people still need other gear.");
        }

        // ---------- output above 100 ----------
        static readonly Dictionary<ObjectInfoData, KeyValuePair<float, double>> thrive = new Dictionary<ObjectInfoData, KeyValuePair<float, double>>();
        static readonly Dictionary<ObjectInfo, double> thriveLogged = new Dictionary<ObjectInfo, double>();
        static bool inThrive;

        // Share by which work here is faster: 0.03 = 3%.
        internal static double Thrive(ObjectInfoData d)
        {
            if (!HabOn || inThrive || d == null || !(Plugin.OutputPerPoint.Value > 0) || oidObject == null || d.company == null || !d.company.IsPlayer) return 0;
            KeyValuePair<float, double> hit;
            if (thrive.TryGetValue(d, out hit) && Time.unscaledTime - hit.Key < 2f) return hit.Value;
            double v = 0;
            inThrive = true;
            try
            {
                var o = oidObject(d);
                if (o != null && !IsSpace(o))
                {
                    Env e; var c = ColonyOf(d, out e);
                    if (c.pop > 0 && c.score > 100) v = (c.score - 100) * Plugin.OutputPerPoint.Value / 100;
                    double last;
                    if (Math.Abs(v - (thriveLogged.TryGetValue(o, out last) ? last : 0)) >= 0.005)
                    {
                        thriveLogged[o] = v;
                        Plugin.Log.LogInfo("habitability " + SafeName(o) + ": " + F(c.score, "0.0") + ", swing +-" + F(Swing(e), "0.0") + " C, work here +" + F(v * 100, "0.0") + "%");
                    }
                }
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("output above 100 skipped: " + ex); }
            finally { inThrive = false; }
            if (thrive.Count > 2000) thrive.Clear();
            thrive[d] = new KeyValuePair<float, double>(Time.unscaledTime, v);
            return v;
        }

        static bool Works(Facility f)
        {
            return f is RefineryFacility || f is MiningFacility || f is LabFacility || f is RefineryModule || f is MiningEquipmentModule || f is LabModule;
        }

        static void EfficiencyPostfix(Facility __instance, ref double __result)
        {
            if (!(__result > 0) || !Works(__instance)) return;
            double v = Thrive(__instance.ObjectInfoData);
            if (v > 0) __result *= 1 + v;
        }

        internal static void PatchThrive(Harmony h, ref int ok)
        {
            try
            {
                h.Patch(AccessTools.PropertyGetter(typeof(Facility), "FinalEfficiencyBasedOnPowerDeliveryAndWorkforceAllocationAndResources"),
                    postfix: new HarmonyMethod(typeof(Hab), nameof(EfficiencyPostfix)));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("output above 100 hook failed: " + e); }
        }
    }
}
