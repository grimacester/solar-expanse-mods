// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.11.0: shades, mirrors and Solar Cannons together hold the ideal temperature (1.10.0: shades only).
// Whole units are a coarse control: Mercury is too hot with 16 shades and freezes over with 17. When a world has more switched on
// than it needs, only as many as needed take effect, fractions included (the rest are turned edge-on), so the average temperature stays
// at the game's ideal (the top of its temperature curve). Nothing is switched off or unassigned: the enabled slider and the cannon
// targets are the most the world may use, and the tooltip says how much of that it uses and what is wasted.
// One number per world decides about all three, so they cannot work against each other: x = 0 is bare sunlight, x > 0 is added light
// with every shade open, x < 0 is shading with every mirror and cannon turned away. Mirrors come before cannons, because cannons can be
// sent somewhere else.
// Worked out once per climate update (monthly), before the game's own temperature step, by asking the climate model that is running
// (the game's or Realistic Climate's) on a copy, so it fits every world, air and sunlight:
//  - need = the x at which the ideal temperature is in balance. Between the hot and the frozen state that balance is unstable: with fixed
//    numbers a world drifts off to one side (white ice reflects light, vapour traps heat). A control that keeps correcting holds
//    it there, so the temperature step starts from the ideal temperature instead of falling to either side.
//  - Only if the world can get there: a frozen one must warm up past the ideal with all its light and open shades, a hot one must cool
//    down below it with all its shades and no added light. Until then it uses exactly that.
// [Physics] ShadesHoldIdealTemperature / MirrorsAndCannonsHoldIdealTemperature = false: all that is switched on counts, as before.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using Data.ScriptableObject;
using Game.Info;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using ScriptableObjectScripts;
using HP = Data.ScriptableObject.Terraformation.TerraformationConfig.HabitabilityParametersNew;

namespace MirrorReadout
{
    public static class AutoShade
    {
        const int TooltipId = -42;   // FacilityBaseDescriptor::GetFacilityStats: throwaway stack for one that is not built yet
        const double MaxShade = 0.99, All = double.PositiveInfinity;
        const int Shade = 0, Mirror = 1, Cannon = 2;
        static readonly string[] One = { "shade", "mirror", "cannon" }, Many = { "shades", "mirrors", "cannons" };

        sealed class Plan
        {
            public double[] use = { All, All, All };   // most that each kind may block or add, as a share of the sunlight
            public double need = double.NaN;           // x that holds the goal, also beyond what is there; NaN = unknown
            public double goalC, goalK;
            public bool held;
            public int side;                           // not held: 1 = too cold, all light; -1 = too hot, all shades
            public string logged;
        }

        static ConfigEntry<bool> shadesOn, lightOn;
        static ConditionalWeakTable<ObjectInfo, Plan> plans = new ConditionalWeakTable<ObjectInfo, Plan>();
        static AccessTools.FieldRef<ObjectInfo, HP> bonus;
        static double[] trial, trialTotal;   // while working out a plan: the amounts to try, and what is there
        static bool raw;                     // GetFinalStrengthForObject: everything that is switched on
        static int readout;                  // inside a tooltip, where the game takes stacks away to see the difference
        static int warned;

        internal static bool Init(ConfigFile c, Harmony h)
        {
            shadesOn = c.Bind("Physics", "ShadesHoldIdealTemperature", true,
                "A world with more shades than it needs uses only as many as needed, fractions included, to hold the ideal average temperature. The enabled slider sets the most it may use. " +
                "false = every shade that is switched on blocks sunlight, for example to freeze a world on purpose.");
            lightOn = c.Bind("Physics", "MirrorsAndCannonsHoldIdealTemperature", true,
                "The same for orbital mirrors and Solar Cannons: a world takes only as much of their light as holds the ideal average temperature, and the tooltip says how many are wasted there. Nothing is unassigned. " +
                "false = all their light arrives, for example to boil a world on purpose.");
            try
            {
                bonus = AccessTools.FieldRefAccess<ObjectInfo, HP>("bonusHabitabilityParameters");
                h.Patch(AccessTools.Method(typeof(SpaceMirrorOrShadeFacility), "GetFinalStrengthForObject"), postfix: new HarmonyMethod(typeof(AutoShade), nameof(Ease)));
                h.Patch(AccessTools.Method(typeof(FacilityBaseDescriptor), "GetFacilityStats"), prefix: new HarmonyMethod(typeof(AutoShade), nameof(ReadoutStart)), finalizer: new HarmonyMethod(typeof(AutoShade), nameof(ReadoutEnd)));
                h.Patch(AccessTools.Method(typeof(HP), "UpdateTemperature"), prefix: new HarmonyMethod(typeof(AutoShade), nameof(BeforeTemperature)) { priority = Priority.First });
                return true;
            }
            catch (Exception e) { shadesOn = lightOn = null; Plugin.Log.LogError("Light control hook failed, every shade, mirror and cannon counts: " + e.Message); return false; }
        }

        static bool ShadesOn { get { return shadesOn != null && shadesOn.Value; } }
        static bool LightOn { get { return lightOn != null && lightOn.Value; } }
        static void Warn(string where, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Light control (" + where + "): " + e); }

        static void ReadoutStart() { readout++; }
        static void ReadoutEnd() { if (readout > 0) readout--; }

        // ---- strength ----

        static int Kind(FacilityBaseDescriptor d) { return d.specialAbilityParameter < 0 ? Shade : Plugin.IsCannon(d) ? Cannon : Mirror; }

        // What a stack blocks with every enabled shade square to the Sun.
        internal static double ShadeStrength(SpaceMirrorOrShadeFacility f, ObjectInfo o)
        {
            double r = o.Radius / 1000.0;
            if (!Physics.Realistic || !(r > 0)) return -(double)f.facilityDescriptor.specialAbilityParameter * f.Enabled;
            return Math.Min(MaxShade, f.Enabled * Plugin.ShadeAreaKm2.Value / (Math.PI * r * r));
        }

        // How many of the stack work for this body.
        static long Units(SpaceMirrorOrShadeFacility f, ObjectInfo o)
        {
            if (f.Targets == null) return 0;
            foreach (var t in f.Targets) if (t != null && (ObjectInfo)t.target == o) return Kind(f.facilityDescriptor) == Shade ? f.Enabled : Math.Max(0, t.allocatedCount);
            return 0;
        }

        // Per kind: what everything that is switched on would block or add, and how many units that is.
        static double[] Total(ObjectInfo o, long[] units = null)
        {
            var sum = new double[3];
            var set = o.SpaceMirrorsAndShadesTargetingThisObject;
            if (set == null || set.Count == 0) return sum;
            bool was = raw;
            raw = true;
            try
            {
                foreach (var id in set)
                {
                    var f = (object)id != null ? id.Object as SpaceMirrorOrShadeFacility : null;
                    if (f == null || f.facilityDescriptor == null || f.ID == TooltipId) continue;
                    long n = Units(f, o);
                    if (n <= 0) continue;
                    double v = f.GetFinalStrengthForObject(o) ?? 0;
                    if (!(v > 0) || double.IsInfinity(v)) continue;
                    int k = Kind(f.facilityDescriptor);
                    sum[k] += v;
                    if (units != null) units[k] += n;
                }
            }
            finally { raw = was; }
            return sum;
        }

        // GetFinalStrengthForObject, for the game's sums and for everyone who reads them (day/night swing, planet light).
        static void Ease(SpaceMirrorOrShadeFacility __instance, ObjectInfo __0, ref double? __result)
        {
            if (raw || !__result.HasValue || !(__result.Value > 0) || __0 == null || __instance.ID == TooltipId || __instance.facilityDescriptor == null) return;
            try
            {
                int k = Kind(__instance.facilityDescriptor);
                double use, total;
                if (trial != null) { use = trial[k]; total = trialTotal[k]; }
                else
                {
                    Plan p;
                    if (!(k == Shade ? ShadesOn : LightOn) || !plans.TryGetValue(__0, out p) || double.IsInfinity(use = p.use[k])) return;
                    total = Total(__0)[k];
                    if (total <= use) return;
                }
                if (!double.IsInfinity(use) && total > 0) __result = __result.Value * Math.Max(0, use) / total;
            }
            catch (Exception e) { Warn("strength", e); }
        }

        // ---- control ----

        static void BeforeTemperature(HP __instance, ObjectInfo __0)
        {
            if (trial != null || !(ShadesOn || LightOn) || __instance == null || __0 == null) return;
            try
            {
                Plan p;
                var hab = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability;
                var real = __0.baseHabitabilityParameters;
                bool body = ReferenceEquals(__instance, real);
                // worlds under this gravity get their temperature from Load Climate Fix, on a copy; no air, so nothing can freeze over
                bool tiny = !body && readout == 0 && real != null && real.gravity < hab.gravityLowerThreshold;
                if (!body && !tiny)
                {
                    // copies made for tooltips only read the plan (the game takes the stack away for them), and start from the held temperature too
                    if (plans.TryGetValue(__0, out p) && p.held && !__instance.temperatureWithAtmosphereOld.HasValue) __instance.temperatureWithAtmosphereOld = p.goalK;
                    return;
                }
                var units = new long[3];
                var total = Total(__0, units);
                if (!(ShadesOn && total[Shade] > 0) && !(LightOn && total[Mirror] + total[Cannon] > 0)) { plans.Remove(__0); return; }
                p = plans.GetOrCreateValue(__0);
                Work(__instance, __0, p, total, ShadesOn, LightOn, hab.temperature.maxInput, hab.temperature.minKelwin, tiny);
                Report(__0, p, total, units);
            }
            catch (Exception e) { plans.Remove(__0); Warn("plan", e); }
        }

        // The amounts of each kind at x.
        static double[] At(double x, double[] total, bool shades, bool light)
        {
            var use = new[] { All, All, All };
            if (shades) use[Shade] = Math.Max(0, -x);
            if (light)
            {
                double add = Math.Max(0, x);
                use[Mirror] = total[Cannon] > 0 ? Math.Min(total[Mirror], add) : add;
                use[Cannon] = add - use[Mirror];
            }
            return use;
        }

        static void Work(HP hp, ObjectInfo o, Plan p, double[] total, bool shades, bool light, double idealC, double zeroC, bool tiny)
        {
            var extra = bonus(o);   // what buildings add on top of the climate
            p.goalC = idealC;
            double goal = idealC - (extra != null ? extra.temperature : 0), goalK = goal - zeroC, nowK = hp.temperature - zeroC;
            p.goalK = goalK;
            if (tiny || !(nowK > 2) || nowK > 5000) nowK = goalK;
            double lo = shades ? -Math.Min(MaxShade, total[Shade]) : 0, hi = light ? total[Mirror] + total[Cannon] : 0;
            var copy = new HP(hp);
            Func<double, double, double> model = (x, startK) => Try(copy, o, At(x, total, shades, light), total, startK);
            p.need = double.NaN; p.held = false; p.side = 0;
            if (model(hi, goalK) < goal)
            {
                p.side = 1;
                p.need = hi > 0 ? Beyond(model, hi, hi * 64, goal, goalK) : double.NaN;
            }
            else if (model(lo, goalK) > goal)
            {
                p.side = -1;
                p.need = lo < 0 ? Beyond(model, -0.999, lo, goal, goalK) : double.NaN;
            }
            else
            {
                p.need = Balance(model, lo, hi, goal, goalK);
                bool cold = nowK < goalK;
                double end = Math.Abs(nowK - goalK) < 0.05 ? goal : model(cold ? hi : lo, nowK);
                p.held = cold ? end >= goal - 0.05 : end <= goal + 0.05;
                if (!p.held) p.side = cold ? 1 : -1;
            }
            p.use = At(p.held ? p.need : p.side > 0 ? hi : lo, total, shades, light);
            // the step the game is about to do starts here (the game itself always forgets the last temperature)
            hp.temperatureWithAtmosphereOld = p.held ? goalK : nowK;
        }

        // The x between lo (at or below the goal) and hi (at or above it) where the goal is in balance; NaN if it is not in between.
        static double Balance(Func<double, double, double> model, double lo, double hi, double goal, double goalK)
        {
            if (model(lo, goalK) > goal || model(hi, goalK) < goal) return double.NaN;
            for (int i = 0; i < 30; i++)
            {
                double mid = (lo + hi) / 2;
                if (model(mid, goalK) >= goal) hi = mid; else lo = mid;
            }
            return (lo + hi) / 2;
        }

        // More than there is, for the tooltip only: a model that gives up on such extremes just means no advice.
        static double Beyond(Func<double, double, double> model, double lo, double hi, double goal, double goalK)
        {
            try { return Balance(model, lo, hi, goal, goalK); }
            catch (InvalidOperationException) { return double.NaN; }
        }

        // The climate model's temperature (C) with these amounts, starting from a temperature (K).
        static double Try(HP copy, ObjectInfo o, double[] use, double[] total, double startK)
        {
            trialTotal = total; trial = use;
            try { copy.temperatureWithAtmosphereOld = startK; copy.UpdateTemperature(o); }
            finally { trial = null; }
            double t = copy.temperature;
            if (double.IsNaN(t) || double.IsInfinity(t)) throw new InvalidOperationException("no temperature for " + o.ObjectName);
            return t;
        }

        // ---- readout ----

        static string N(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }
        static string White(string s) { return "<color=white>" + s + "</color>"; }
        // "16.4", "17" for a whole number
        static string Count(double v) { return N(v, Math.Abs(v - Math.Round(v)) < 0.05 ? "0" : "0.0"); }
        static string Some(double v, int k) { string n = Count(v); return White(n) + " " + (n == "1" ? One[k] : Many[k]); }

        // What n units of a kind do for this world. "name" goes in front of the labels when a stack has several targets.
        static List<ValueTuple<string, string>> Lines(Plan p, double[] total, int k, double n, string name, bool shades, bool light)
        {
            var rows = new List<ValueTuple<string, string>>();
            string goal = N(p.goalC, "0.#") + " °C";
            Action<string, string> add = (label, value) => rows.Add((name == null ? label : name + ": " + char.ToLowerInvariant(label[0]) + label.Substring(1), value));
            double used = Math.Min(1, p.use[k] / total[k]) * n, enough = double.IsNaN(p.need) ? double.NaN : At(p.need, total, shades, light)[k] / total[k] * n;
            string of = White(Count(used)) + " of " + White(Count(n)) + " " + (n == 1 ? One[k] : Many[k]);
            bool helps = p.side == (k == Shade ? -1 : 1);
            if (p.held || !helps)
            {
                double spare = n - used;
                add(p.held ? "Holds " + goal + " with" : k == Shade ? "Open to let it warm up" : "Turned away", of);
                // while a frozen world warms up its open shades may still be needed later
                if (spare >= 0.05 && (p.held || k != Shade)) add(k == Cannon ? "Wasted" : "Not needed", "<color=#FFB040>" + Count(spare) + "</color> " + (Count(spare) == "1" ? One[k] : Many[k]));
            }
            else
            {
                add("Not at " + goal + " yet", "all " + Some(n, k) + " in use");
                if (enough > n) add("Needed for " + goal, Some(enough, k));
                else if (enough > 0) add(k == Shade ? "Enough once cooled down" : "Enough once warmed up", Some(enough, k));
            }
            return rows;
        }

        // Rows for a built stack and one of its targets.
        internal static List<ValueTuple<string, string>> Rows(SpaceMirrorOrShadeFacility f, ObjectInfo o, bool named)
        {
            try
            {
                Plan p;
                int k = Kind(f.facilityDescriptor);
                if (o == null || f.ID == TooltipId || !(k == Shade ? ShadesOn : LightOn) || !plans.TryGetValue(o, out p)) return None;
                long n = Units(f, o);
                var total = Total(o);
                if (n <= 0 || !(total[k] > 0)) return None;
                return Lines(p, total, k, n, named ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase((o.ObjectName ?? "?").ToLowerInvariant()) : null, ShadesOn, LightOn);
            }
            catch (Exception e) { Warn("tooltip", e); return None; }
        }
        static readonly List<ValueTuple<string, string>> None = new List<ValueTuple<string, string>>();

        // Rows for the build list: what is already there, so nobody has to guess whether to build another one.
        internal static List<ValueTuple<string, string>> BuildRows(FacilityBaseDescriptor d, ObjectInfo at)
        {
            try
            {
                if (d == null || at == null || (int)at.objectTypes != 4 || at.ParentObjectInfo == null) return None;   // 4 Orbit
                ObjectInfo o = at.ParentObjectInfo;
                Plan p;
                int k = Kind(d);
                if (k == Cannon || !(k == Shade ? ShadesOn : LightOn) || !plans.TryGetValue(o, out p)) return None;
                var units = new long[3];
                var total = Total(o, units);
                if (units[k] <= 0 || !(total[k] > 0)) return None;
                return Lines(p, total, k, units[k], "Already here", ShadesOn, LightOn);
            }
            catch (Exception e) { Warn("build tooltip", e); return None; }
        }

        static void Report(ObjectInfo o, Plan p, double[] total, long[] units)
        {
            string text = "";
            string key = p.held + "|" + p.side;
            for (int k = 0; k < 3; k++)
            {
                if (units[k] <= 0 || !(total[k] > 0)) continue;
                double used = Math.Min(1, p.use[k] / total[k]) * units[k], need = double.IsNaN(p.need) ? double.NaN : At(p.need, total, ShadesOn, LightOn)[k] / total[k] * units[k];
                text += (text == "" ? "" : ", ") + Count(used) + " of " + units[k] + " " + (units[k] == 1 ? One[k] : Many[k]) + (p.held || double.IsNaN(need) || double.IsInfinity(need) ? "" : " (" + Count(need) + " would hold)");
                key += "|" + k + ":" + units[k] + ":" + N(Math.Floor(used + 0.001), "0");
            }
            // one line when the state or the whole numbers change
            if (key == p.logged) return;
            p.logged = key;
            Plugin.Log.LogInfo("Light control " + o.ObjectName + ": " + (p.held ? "holding " : p.side > 0 ? "too cold for " : "too hot for ") + N(p.goalC, "0.#") + " °C, using " + text);
        }

        // ---- for Realistic Climate's water forecast ----

        // The least (0) and most (1) sunlight the control can give this world, 1 = bare sunlight, and (2) the temperature (K) it holds;
        // null if it is not controlled.
        public static double[] SunRange(ObjectInfo o)
        {
            Plan p;
            if (o == null || !(ShadesOn || LightOn) || !plans.TryGetValue(o, out p)) return null;
            var total = Total(o);
            double shade = Math.Min(MaxShade, total[Shade]), light = total[Mirror] + total[Cannon];
            return new[] { (LightOn ? 1 : 1 + light) * (1 - shade), (1 + light) * (ShadesOn ? 1 : 1 - shade), p.goalK };
        }
        // 1.10.0's version of the same, for Realistic Climate 1.19.1.
        public static double Limit(ObjectInfo o)
        {
            Plan p;
            double t = ShadesOn && o != null && plans.TryGetValue(o, out p) ? Math.Min(MaxShade, Total(o)[Shade]) : 0;
            return t > 0 ? t : -1;
        }
        public static double Goal(ObjectInfo o) { Plan p; return o != null && plans.TryGetValue(o, out p) ? p.goalK : double.NaN; }
    }
}
