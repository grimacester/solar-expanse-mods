// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.10.0: shades hold the ideal temperature.
// Whole shades are a coarse control: Mercury is too hot with 16 and freezes over with 17. When a world has more shades switched on than
// it needs, only as many as needed take effect, fractions included (the rest are turned edge-on), so the average temperature stays at
// the game's ideal (the top of its temperature curve). The enabled slider keeps working: it is the most the world may use.
// Worked out once per climate update (monthly), before the game's own temperature step, by asking the climate model that is running
// (the game's or Realistic Climate's) on a copy, so it fits every world, air and sunlight:
//  - need = the shading at which the ideal temperature is in balance. Between the hot and the frozen state that balance is unstable: with a
//    fixed number of shades a world drifts off to one side (white ice reflects light, vapour traps heat). A control that keeps
//    correcting holds it there, so the temperature step starts from the ideal temperature instead of falling to either side.
//  - Only if the world can get there: a frozen one must warm up past the ideal with its shades open, a hot one must cool down below it
//    with all of them closed. Until then it uses none, or all.
// [Physics] ShadesHoldIdealTemperature = false: every shade that is switched on counts, as before.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using ScriptableObjectScripts;
using HP = Data.ScriptableObject.Terraformation.TerraformationConfig.HabitabilityParametersNew;

namespace MirrorReadout
{
    public static class AutoShade
    {
        const int TooltipId = -42;   // FacilityBaseDescriptor::GetFacilityStats: throwaway stack for a shade that is not built yet
        const double MaxShade = 0.99;

        sealed class Plan
        {
            public double use = double.PositiveInfinity;   // share of the sunlight the shades may block; infinity = all of them
            public double need = double.NaN;               // share that holds the goal; NaN = too cold even without shades, or unknown
            public double goalC, goalK;
            public bool held;
            public string logged;
        }

        static ConfigEntry<bool> on;
        static ConditionalWeakTable<ObjectInfo, Plan> plans = new ConditionalWeakTable<ObjectInfo, Plan>();
        static AccessTools.FieldRef<ObjectInfo, HP> bonus;
        static double trial = double.NaN;   // while working out a plan: the shading to try
        static int warned;

        internal static bool Init(ConfigFile c, Harmony h)
        {
            on = c.Bind("Physics", "ShadesHoldIdealTemperature", true,
                "A world with more shades than it needs uses only as many as needed, fractions included, to hold the ideal average temperature. The enabled slider sets the most it may use. " +
                "false = every shade that is switched on blocks sunlight, for example to freeze a world on purpose.");
            try
            {
                bonus = AccessTools.FieldRefAccess<ObjectInfo, HP>("bonusHabitabilityParameters");
                h.Patch(AccessTools.Method(typeof(HP), "UpdateTemperature"), prefix: new HarmonyMethod(typeof(AutoShade), nameof(BeforeTemperature)) { priority = Priority.First });
                return true;
            }
            catch (Exception e) { on = null; Plugin.Log.LogError("Shade control hook failed, every shade counts: " + e.Message); return false; }
        }

        static bool On { get { return on != null && on.Value; } }
        static void Warn(string where, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Shade control (" + where + "): " + e); }

        // ---- strength ----

        static bool IsShade(SpaceMirrorOrShadeFacility f) { return f != null && f.facilityDescriptor != null && f.facilityDescriptor.specialAbilityParameter < 0; }

        // What a stack blocks with every enabled shade square to the Sun.
        static double Full(SpaceMirrorOrShadeFacility f, ObjectInfo o)
        {
            double r = o.Radius / 1000.0;
            if (!Physics.Realistic || !(r > 0)) return -(double)f.facilityDescriptor.specialAbilityParameter * f.Enabled;
            return Math.Min(MaxShade, f.Enabled * Plugin.ShadeAreaKm2.Value / (Math.PI * r * r));
        }

        static double Total(ObjectInfo o)
        {
            double sum = 0;
            var set = o.SpaceMirrorsAndShadesTargetingThisObject;
            if (set == null || set.Count == 0) return 0;
            foreach (var id in set)
            {
                var f = (object)id != null ? id.Object as SpaceMirrorOrShadeFacility : null;
                if (IsShade(f) && f.ID != TooltipId) sum += Full(f, o);
            }
            return sum;
        }

        internal static double Strength(SpaceMirrorOrShadeFacility f, ObjectInfo o)
        {
            double full = Full(f, o);
            if (!On || f.ID == TooltipId) return full;
            double use = trial;
            if (double.IsNaN(use))
            {
                Plan p;
                if (!plans.TryGetValue(o, out p)) return full;
                use = p.use;
            }
            double total = Total(o);
            return total > use ? full * Math.Max(0, use) / total : full;
        }

        // ---- control ----

        static void BeforeTemperature(HP __instance, ObjectInfo __0)
        {
            if (!On || !double.IsNaN(trial) || __instance == null || __0 == null) return;
            try
            {
                double total = Total(__0);
                Plan p;
                if (!(total > 0)) { if (!double.IsNaN(total)) plans.Remove(__0); return; }
                var hab = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability;
                var real = __0.baseHabitabilityParameters;
                bool body = ReferenceEquals(__instance, real);
                // worlds under this gravity get their temperature from Load Climate Fix, on a copy; no air, so nothing can freeze over
                bool tiny = !body && real != null && real.gravity < hab.gravityLowerThreshold;
                if (!body && !tiny)
                {
                    // copies made for tooltips start from the held temperature too
                    if (plans.TryGetValue(__0, out p) && p.held && !__instance.temperatureWithAtmosphereOld.HasValue) __instance.temperatureWithAtmosphereOld = p.goalK;
                    return;
                }
                p = plans.GetOrCreateValue(__0);
                Work(__instance, __0, p, Math.Min(total, MaxShade), hab.temperature.maxInput, hab.temperature.minKelwin, tiny);
                Report(__0, p, total);
            }
            catch (Exception e) { plans.Remove(__0); Warn("plan", e); }
        }

        static void Work(HP hp, ObjectInfo o, Plan p, double max, double idealC, double zeroC, bool tiny)
        {
            var extra = bonus(o);   // what buildings add on top of the climate
            p.goalC = idealC;
            double goal = idealC - (extra != null ? extra.temperature : 0), goalK = goal - zeroC, nowK = hp.temperature - zeroC;
            p.goalK = goalK;
            if (tiny || !(nowK > 2) || nowK > 5000) nowK = goalK;
            var copy = new HP(hp);
            p.need = double.NaN; p.held = false;
            if (Try(copy, o, 0, goalK) < goal) p.use = 0;   // cold even in full sunlight
            else
            {
                bool enough = Try(copy, o, max, goalK) < goal;
                double lo = enough ? 0 : max, hi = enough ? max : 0.999;
                if (enough || Try(copy, o, hi, goalK) < goal)
                {
                    for (int i = 0; i < 26; i++)
                    {
                        double mid = (lo + hi) / 2;
                        if (Try(copy, o, mid, goalK) >= goal) lo = mid; else hi = mid;
                    }
                    p.need = lo;
                }
                if (!enough) p.use = double.PositiveInfinity;
                else
                {
                    bool cold = nowK < goalK;
                    double end = Math.Abs(nowK - goalK) < 0.05 ? goal : Try(copy, o, cold ? 0 : max, nowK);
                    p.held = cold ? end >= goal - 0.05 : end <= goal + 0.05;
                    p.use = p.held ? p.need : cold ? 0 : double.PositiveInfinity;
                }
            }
            // the step the game is about to do starts here (the game itself always forgets the last temperature)
            hp.temperatureWithAtmosphereOld = p.held ? goalK : nowK;
        }

        // The climate model's temperature (C) with this much shading, starting from a temperature (K).
        static double Try(HP copy, ObjectInfo o, double shading, double startK)
        {
            trial = shading;
            try { copy.temperatureWithAtmosphereOld = startK; copy.UpdateTemperature(o); }
            finally { trial = double.NaN; }
            double t = copy.temperature;
            if (double.IsNaN(t) || double.IsInfinity(t)) throw new InvalidOperationException("no temperature for " + o.ObjectName);
            return t;
        }

        // ---- readout ----

        static string N(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }

        // "Using 16.4 of 17 shades to hold 13 °C", for a number of enabled shades that together block "total".
        static string Line(Plan p, double total, double units)
        {
            string goal = N(p.goalC, "0.#") + " °C", all = N(units, "0"), noun = units == 1 ? " shade" : " shades";
            if (p.use < total) return "Using " + (p.use > 0 ? N(p.use / total * units, "0.0") : "0") + " of " + all + noun + " to " + (p.held ? "hold " : "warm up to ") + goal;
            if (double.IsNaN(p.need)) return "Using " + (units == 1 ? "1 of 1 shade" : "all " + all + noun);
            return "Using " + (units == 1 ? "1 of 1 shade" : "all " + all + noun) + (p.need > total ? ", " + N(p.need / total * units, "0.0") + " would hold " : " to cool down to ") + goal;
        }

        internal static void AddRow(SpaceMirrorOrShadeFacility f, List<ValueTuple<string, string>> rows, int after)
        {
            try
            {
                Plan p;
                if (!On || f.ID == TooltipId || f.Enabled <= 0 || f.Targets == null || f.Targets.Count == 0 || f.Targets[0] == null) return;
                ObjectInfo o = f.Targets[0].target;
                double total = o != null ? Total(o) : 0;
                if (!(total > 0) || !plans.TryGetValue(o, out p)) return;
                rows.Insert(after < 0 ? rows.Count : after + 1, (Line(p, total, f.Enabled), ""));
            }
            catch (Exception e) { Warn("tooltip", e); }
        }

        static void Report(ObjectInfo o, Plan p, double total)
        {
            double r = o.Radius / 1000.0, one = Physics.Realistic && r > 0 ? Plugin.ShadeAreaKm2.Value / (Math.PI * r * r) : 0;
            // one line when the state or the whole number of shades changes
            string key = (p.held ? "held" : p.use <= 0 ? "open" : "all") + "|" + (one > 0 && p.held ? N(Math.Floor(p.use / one), "0") : "") + "|" + N(total, "0.###");
            if (key == p.logged) return;
            p.logged = key;
            Plugin.Log.LogInfo("Shade control " + o.ObjectName + ": " + (one > 0 ? Line(p, total, Math.Round(total / one)) : "blocking " + N(Math.Min(p.use, total) * 100, "0.0") + "% of the sunlight") +
                               " (shades on could block " + N(total * 100, "0.0") + "%)");
        }

        // ---- for Realistic Climate's water forecast ----

        // The most this world's shades can block, or -1 if they are not controlled.
        public static double Limit(ObjectInfo o)
        {
            Plan p;
            double t = On && o != null && plans.TryGetValue(o, out p) ? Math.Min(MaxShade, Total(o)) : 0;
            return t > 0 ? t : -1;
        }
        // The temperature (K) they hold.
        public static double Goal(ObjectInfo o) { Plan p; return o != null && plans.TryGetValue(o, out p) ? p.goalK : double.NaN; }
    }
}
