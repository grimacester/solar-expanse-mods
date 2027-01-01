// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.11.0: shades, mirrors and Solar Cannons together hold the ideal temperature (1.10.0: shades only).
// 1.12.0: the tooltips judge by whole units (green = the right number, yellow = too many or too few), count on the need after the steam
// has rained out (asks Realistic Climate), and a world can be put on full power (FullPower.cs).
// 1.13.0: where a world needs shades, mirrors no longer turn away: they light the night side (EvenOut.cs) and shades cancel their heat,
// but only as far as the shades there can. x stays the sunlight as a whole, so the ideal temperature always comes first.
// Whole units are a coarse control: Mercury is too hot with 16 shades and freezes over with 17. When a world has more switched on
// than it needs, only as many as needed take effect, fractions included (the rest are turned edge-on), so the average temperature stays
// at the game's ideal (the top of its temperature curve). Nothing is switched off or unassigned: the enabled slider and the cannon
// targets are the most the world may use, and the tooltip says how much of that it uses and what is wasted.
// One number per world decides about all three, so they cannot work against each other: x = 0 is bare sunlight, x > 0 is added light,
// x < 0 is less light. Mirrors come before cannons, because cannons can be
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
            public double later = double.NaN;          // held: x once the vapour is in balance at the goal; NaN = unknown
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
            var sum = new double[4];   // 3: the part of the mirrors that sits at another planet and so lights the day side
            var set = o.SpaceMirrorsAndShadesTargetingThisObject;
            if (set == null || set.Count == 0) return sum;
            bool was = raw;
            raw = true;
            try
            {
                foreach (var id in set.ToArray())
                {
                    var f = (object)id != null ? id.Object as SpaceMirrorOrShadeFacility : null;
                    if (f == null || f.facilityDescriptor == null || f.ID == TooltipId) continue;
                    long n = Units(f, o);
                    if (n <= 0) continue;
                    double v = f.GetFinalStrengthForObject(o) ?? 0;
                    if (!(v > 0) || double.IsInfinity(v)) continue;
                    int k = Kind(f.facilityDescriptor);
                    sum[k] += v;
                    if (k == Mirror && !AtHome(f, o)) sum[3] += v;
                    if (units != null) units[k] += n;
                }
            }
            finally { raw = was; }
            return sum;
        }

        static bool AtHome(SpaceMirrorOrShadeFacility f, ObjectInfo o)
        {
            var at = f.ObjectInfoData != null ? f.ObjectInfoData.ObjectInfo : null;
            return at != null && Physics.Root(at) == Physics.Root(o);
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
                    if (k != Shade && p.side > 0) return;   // too cold for everything there is: new mirrors and cannons count at once, not from the next month on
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
                if (FullPower.On(__0) || !(ShadesOn && total[Shade] > 0) && !(LightOn && total[Mirror] + total[Cannon] > 0)) { plans.Remove(__0); return; }
                p = plans.GetOrCreateValue(__0);
                Work(__instance, __0, p, total, ShadesOn, LightOn, hab.temperature.maxInput, hab.temperature.minKelwin, tiny);
                p.later = p.held && !tiny ? Later(__0, p, total) : double.NaN;
                Report(__0, p, total, units);
            }
            catch (Exception e) { plans.Remove(__0); Warn("plan", e); }
        }

        // A tick on "full power" counts at once.
        internal static void Forget(ObjectInfo o) { if (o != null) plans.Remove(o); }

        // Steam rains out over months and takes its greenhouse effect along, so the need moves. Realistic Climate knows where it ends.
        static Func<ObjectInfo, double, double> settledSun;
        static bool sunLooked;
        static double Later(ObjectInfo o, Plan p, double[] total)
        {
            try
            {
                if (!sunLooked)
                {
                    sunLooked = true;
                    var t = AccessTools.TypeByName("RealisticClimate.Climate");
                    var m = t != null ? AccessTools.Method(t, "SettledSun") : null;
                    if (m != null) settledSun = AccessTools.MethodDelegate<Func<ObjectInfo, double, double>>(m);
                }
                double sun = settledSun != null ? settledSun(o, p.goalK) : double.NaN;
                return X(sun, total, ShadesOn, LightOn);
            }
            catch (Exception e) { Warn("later need", e); return double.NaN; }
        }
        // x for a multiple of the bare sunlight.
        static double X(double sun, double[] total, bool shades, bool light)
        {
            if (!(sun > 0) || double.IsInfinity(sun)) return double.NaN;
            if (!light) return sun / (1 + total[Mirror] + total[Cannon]) - 1;
            if (!shades) return sun / (1 - Math.Min(MaxShade, total[Shade])) - 1;
            return sun - 1;
        }

        // The amounts of each kind at x.
        static double[] At(double x, double[] total, bool shades, bool light)
        {
            var use = new[] { All, All, All };
            if (shades && light && x < total[Mirror] && !(total[3] > 0) && EvenOut.On)
            {
                // mirrors add light by night, shades take the same off again: (1 + mirrors) x (1 - shades) = the sunlight wanted
                double sun = 1 + x, most = sun / (1 - Math.Min(MaxShade, total[Shade])) - 1;   // more than this the shades cannot cancel
                use[Mirror] = Math.Min(total[Mirror], Math.Max(Math.Max(0, x), Math.Min(EvenOut.Share, most)));
                use[Shade] = Math.Max(0, 1 - sun / (1 + use[Mirror]));
                use[Cannon] = 0;
                return use;
            }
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
                // "16.4", "17" for a whole number
        static string Count(double v) { return N(v, Math.Abs(v - Math.Round(v)) < 0.05 ? "0" : "0.0"); }
        static string Noun(double v, int k) { return Count(v) == "1" ? One[k] : Many[k]; }
        const string Green = "#7FD67F", Yellow = "#FFD24A", Plain = "white";
        static string Paint(string s, string color) { return "<color=" + color + ">" + s + "</color>"; }

        // What the units of one kind do for a world, judged by whole units: with 1.5 of 2 in use, 2 is right.
        struct Verdict
        {
            public bool known, full;    // known: this world is controlled; full: on full power
            public string color;        // for the number that is there
            public long spare;          // whole units it can do without, also once the steam has settled
            public double used, need, later;   // units; need and later NaN = unknown
        }

        static Verdict Judge(Plan p, double[] total, int k, double n, bool shades, bool light)
        {
            var v = new Verdict { known = true, color = Yellow, later = double.NaN };
            v.used = (k != Shade && p.side > 0 ? 1 : Math.Min(1, p.use[k] / total[k])) * n;
            v.need = double.IsNaN(p.need) ? double.NaN : At(p.need, total, shades, light)[k] / total[k] * n;
            if (p.held)
            {
                if (!double.IsNaN(p.later)) v.later = At(p.later, total, shades, light)[k] / total[k] * n;
                double need = double.IsNaN(v.later) ? v.used : Math.Max(v.used, v.later);
                v.spare = Math.Max(0, (long)Math.Floor(n - need + 0.02));
                if (v.spare == 0 && need <= n + 0.1) v.color = Green;
            }
            else if (p.side == (k == Shade ? -1 : 1)) { }           // all in use and still not there
            else if (k == Shade && p.need < 0) v.color = Plain;     // open while the world thaws, needed again after that
            else v.spare = (long)n;
            return v;
        }

        static Verdict Look(ObjectInfo o, int k, out Plan p, out double units)
        {
            p = null; units = 0;
            var v = new Verdict { color = Plain };
            if (o == null) return v;
            if (FullPower.On(o)) { v.full = true; return v; }
            if (!(k == Shade ? ShadesOn : LightOn) || !plans.TryGetValue(o, out p)) return v;
            var n = new long[3];
            var total = Total(o, n);
            if (n[k] <= 0 || !(total[k] > 0)) return v;
            units = n[k];
            return Judge(p, total, k, n[k], ShadesOn, LightOn);
        }

        static string Goal(Plan p) { return N(p.goalC, "0.#") + " °C"; }

        // Only when it changes the whole number: nobody should send away what is needed again in a few months.
        static void AddLater(List<ValueTuple<string, string>> rows, Verdict v, double all, int k, double part, string mark)
        {
            if (double.IsNaN(v.later) || Math.Ceiling(v.later - 0.1) <= Math.Ceiling(v.used - 0.02)) return;
            rows.Add((mark + "Once its steam rains out", v.later > all + 0.1 ? Paint("not enough", Yellow) : Paint(Count(v.later * part), Plain) + " " + Noun(v.later * part, k)));
        }

        // Shades and mirrors: one row, "Holds 13 °C with: 16.4 of 17 shades", for the part of them in this stack.
        static List<ValueTuple<string, string>> Lines(Verdict v, Plan p, double all, int k, double n, bool details, string intro)
        {
            var rows = new List<ValueTuple<string, string>>();
            Action<string, string> add = (label, value) => rows.Add((intro == null ? label : intro + char.ToLowerInvariant(label[0]) + label.Substring(1), value));
            if (v.full) { add("Full power", "ideal temperature ignored"); return rows; }
            if (!v.known || !(all > 0)) return rows;
            double part = n / all;
            string of = Paint(Count(v.used * part) + " of " + Count(n), v.color) + " " + (n == 1 ? One[k] : Many[k]);
            if (p.held) { add("Holds " + Goal(p) + " with", of); if (details) AddLater(rows, v, all, k, part, ""); }
            else if (p.side == (k == Shade ? -1 : 1)) add("Not at " + Goal(p) + " yet", "all " + Paint(Count(n), v.color) + " " + (n == 1 ? One[k] : Many[k]) + " in use");
            else add(k == Shade ? "Open to let it warm up" : "Turned away", of);
            return rows;
        }

        static readonly List<ValueTuple<string, string>> None = new List<ValueTuple<string, string>>();
        static string Name(ObjectInfo o) { return CultureInfo.InvariantCulture.TextInfo.ToTitleCase((o.ObjectName ?? "?").ToLowerInvariant()); }

        // Rows for a built stack of shades or mirrors and the body they work for.
        internal static List<ValueTuple<string, string>> Rows(SpaceMirrorOrShadeFacility f, ObjectInfo o, bool details)
        {
            try
            {
                if (o == null || f.ID == TooltipId) return None;
                Plan p; double all;
                int k = Kind(f.facilityDescriptor);
                long n = Units(f, o);
                if (n <= 0) return None;
                var v = Look(o, k, out p, out all);
                return Lines(v, p, all, k, n, details, null);
            }
            catch (Exception e) { Warn("tooltip", e); return None; }
        }

        // Cannons, hover: "Titan: 10 cannons", the number says whether there is something to look at.
        internal static ValueTuple<string, string> CannonHover(ObjectInfo o, long n)
        {
            var v = new Verdict { color = Plain };
            try { Plan p; double all; v = Look(o, Cannon, out p, out all); }
            catch (Exception e) { Warn("cannon hover", e); }
            return (Name(o), Paint(n.ToString(CultureInfo.InvariantCulture), v.color) + " " + (n == 1 ? One[Cannon] : Many[Cannon]) + (v.full ? ", full power" : ""));
        }

        // Cannons, full window: a header per world, its rows without lines in between (Block, see StatBlocks).
        internal static List<ValueTuple<string, string>> CannonBlock(ObjectInfo o, long n, string change)
        {
            var rows = new List<ValueTuple<string, string>> { ("<b>" + Paint(Name(o), Plain) + "</b>", "") };
            const string B = StatBlocks.Mark;
            try
            {
                Plan p; double all;
                var v = Look(o, Cannon, out p, out all);
                rows.Add((B + "Cannons assigned", Paint(n.ToString(CultureInfo.InvariantCulture), v.color)));
                rows.Add((B + "Temp. change", change));
                if (v.full) rows.Add((B + "Full power", "ideal temperature ignored"));
                if (!v.known || !(all > 0)) return rows;
                if (p.held)
                {
                    rows.Add((B + "Holds " + Goal(p) + " with", Paint(Count(v.used * n / all), Plain) + " " + Noun(v.used * n / all, Cannon)));
                    AddLater(rows, v, all, Cannon, n / all, B);
                }
                long spare = Math.Min(n, v.spare);
                if (spare > 0) rows.Add((B + "Wasted", Paint(spare.ToString(CultureInfo.InvariantCulture), Yellow) + " " + (spare == 1 ? One[Cannon] : Many[Cannon])));
            }
            catch (Exception e) { Warn("cannon tooltip", e); }
            return rows;
        }

        // Rows for the build list: what is already there, so nobody has to guess whether to build another one.
        internal static List<ValueTuple<string, string>> BuildRows(FacilityBaseDescriptor d, ObjectInfo at)
        {
            try
            {
                if (d == null || at == null || (int)at.objectTypes != 4 || at.ParentObjectInfo == null) return None;   // 4 Orbit
                Plan p; double all;
                int k = Kind(d);
                if (k == Cannon) return None;
                var v = Look(at.ParentObjectInfo, k, out p, out all);
                return v.known ? Lines(v, p, all, k, all, true, "Already here: ") : None;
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
            Plugin.Log.LogInfo("Light control " + o.ObjectName + ": " + (p.held ? "holding " : p.side > 0 ? "too cold for " : "too hot for ") + N(p.goalC, "0.#") + " °C, using " + text + (double.IsNaN(p.later) ? "" : Settled(p, total, units)));
        }

        static string Settled(Plan p, double[] total, long[] units)
        {
            string text = "";
            var use = At(p.later, total, ShadesOn, LightOn);
            for (int k = 0; k < 3; k++) if (units[k] > 0 && total[k] > 0 && !double.IsInfinity(use[k])) text += (text == "" ? "" : ", ") + Count(use[k] / total[k] * units[k]) + " " + Many[k];
            return text == "" ? "" : "; once the vapour settles " + text;
        }

        // ---- for Habitability Rework's temperature tooltip ----

        // Could shades plus mirrors even out day and night here, and is the player not using both yet? Only on worlds that are warm
        // enough without added light, and only when both can be built.
        public static bool CouldEvenOut(ObjectInfo o)
        {
            try
            {
                if (o == null || !ShadesOn || !LightOn || !EvenOut.On || FullPower.On(o) || !EvenOut.Unlocked()) return false;
                var total = Total(o);
                if (total[Shade] > 0 && total[Mirror] > 0) return false;
                Plan p;
                if (plans.TryGetValue(o, out p) && !double.IsNaN(p.need)) return p.need <= 0;
                return total[Mirror] + total[Cannon] <= 0 && o.HabitabilityParameters.temperature >= AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature.maxInput;
            }
            catch (Exception e) { Warn("evening out", e); return false; }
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
