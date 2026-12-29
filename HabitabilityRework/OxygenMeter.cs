// Habitability Rework 2.1.0: the oxygen meter shows breathable oxygen.
// * The game's composition meter is oxygen's share of the air by mass, best at 19.5%. That share says nothing about a thin
//   atmosphere: 20% oxygen at 0.05 atm is unbreathable, and nearly pure oxygen at 0.35 atm (what people breathe in a
//   spacesuit) reads as bad. Lungs care about the oxygen's own pressure, which is also what this mod's score has always used.
// * Icon and tooltip now use that pressure (kPa) with the score's own limits: under 11 sealed mask (red), 11-16 light mask
//   (yellow), 16-50 breathable (green), over 50 toxic (red). The tooltip says how many tons are missing.
// * The pressure icon follows the score too (the game's is fully green only at 1 atm): 0.35-3 atm costs nothing (green).
// Display only: hp.composition and hp.pressure keep the game's values, so contracts and the open-air farm's limits are untouched.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Data.ScriptableObject.Terraformation;
using Extensions;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace HabitabilityRework
{
    static partial class Hab
    {
        // The limits GearPart scores by.
        internal const double O2Sealed = 11, O2Breathable = 16, O2Toxic = 50, CO2Mask = 1, CO2Toxic = 3, SuitKPa = 15, OpenAirKPa = 35, NarcosisAtm = 3;

        // Oxygen's partial pressure (kPa) after adding `add` tons of oxygen. Tons and moles are in the game's units (tons / molar mass).
        internal static double O2After(double add, double massAll, double molesAll, double o2Tons, double o2Molar, double idealMass)
        {
            double n = molesAll + add / o2Molar;
            return n > 0 && idealMass > 0 ? (o2Tons + add) / o2Molar / n * (massAll + add) / idealMass * Atm / 1000 : 0;
        }

        // Tons of oxygen to add (negative: to remove) until its partial pressure is `target` kPa.
        internal static double O2Tons(double target, double massAll, double molesAll, double o2Tons, double o2Molar, double idealMass)
        {
            if (!(idealMass > 0) || !(o2Molar > 0)) return double.NaN;
            double lo = -o2Tons, hi = Math.Max(1, target * 1000 / Atm * idealMass);
            for (int i = 0; i < 60 && O2After(hi, massAll, molesAll, o2Tons, o2Molar, idealMass) < target; i++) hi *= 2;
            for (int i = 0; i < 80; i++)
            {
                double mid = (lo + hi) / 2;
                if (O2After(mid, massAll, molesAll, o2Tons, o2Molar, idealMass) >= target) hi = mid; else lo = mid;
            }
            return hi;
        }

        static string Mt(double tons)
        {
            double m = tons / 1e6;
            return F(m, m >= 100 ? "0" : m >= 0.1 ? "0.00" : m >= 0.01 ? "0.###" : "0.####") + "<color=#707070>Mt</color>";
        }

        // "0.02atm (0.18Mt)"; without the mass where it means nothing (NaN)
        static string Amount(string value, string unit, double tons)
        {
            return value + "<color=#707070>" + unit + "</color>" + (double.IsNaN(tons) ? "" : " (" + Mt(Math.Max(0, tons)) + ")");
        }
        // 2.8.9 (playtest): players see atm only; the score keeps its kPa limits. Limits read as "0.16", "0.49", "0.01".
        static string Limit(double kPa, double tons) { return Amount(F(kPa * 1000 / Atm, "0.00"), "atm", tons); }
        // A measured value: two decimals from 0.1 atm, more below so small ones never read 0, and more next to a limit
        // so a value short of it does not read the same as the limit.
        internal static string AtmText(double kPa, params double[] limits)
        {
            double atm = kPa * 1000 / Atm;
            if (!(atm > 0)) return "0";
            if (atm < 0.00001) return "<0.00001";
            string s = F(atm, atm >= 0.1 ? "0.00" : atm >= 0.01 ? "0.000" : atm >= 0.001 ? "0.0000" : "0.00000");
            foreach (double l in limits) if (kPa != l && s == F(l * 1000 / Atm, "0.00")) return F(atm, "0.000");
            return s;
        }
        static string Tinted(int level, string text) { return "<color=" + Tint(level) + ">" + text + "</color>"; }

        // Total tons of one gas in this air when its partial pressure is `kPa`, everything else staying as it is.
        static double GasTotal(ObjectInfo o, string id, double kPa, double molarDefault, out double have)
        {
            double mass = 0, moles = 0, molar = molarDefault; have = 0;
            foreach (var kv in GasRows(o))
            {
                double M = kv.Key.TerraformationInfo.resourceMolarMass;
                if (!(M > 0)) continue;
                mass += kv.Value; moles += kv.Value / M;
                if (ResId(kv.Key) == id) { have += kv.Value; molar = M; }
            }
            return have + O2Tons(kPa, mass, moles, have, molar, o.IdealAtmosphereMass);
        }

        // 0 red, 1 yellow, 2 green
        static void SetIcon(object elem, TerraformationConfig.HabitabilityClass.ParameterSettings p, int level)
        {
            if (paramIcon == null) paramIcon = AccessTools.Field(elem.GetType(), "icon");
            var icon = paramIcon != null ? paramIcon.GetValue(elem) as UnityEngine.UI.Image : null;
            // The game's gradients are three flat steps (red, yellow, green) whose edges differ per meter: take the step itself.
            // 2.1.0-2.4.1 evaluated the gradient right on the yellow edge and got green for gravity, pressure and oxygen.
            var keys = p != null && p.gradient != null ? p.gradient.colorKeys : null;
            if (icon != null && keys != null && keys.Length > 0)
            {
                var c = keys[Math.Min(level, keys.Length - 1)].color;
                c.a = 1; // the green key is stored with alpha 0
                icon.color = c;
            }
        }

        static object Elem(UIBasicInfoHabitabilityParameters ui, string field, out ShowToolTip tip)
        {
            var elem = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), field)?.GetValue(ui);
            if (elem != null && paramTip == null) paramTip = AccessTools.Field(elem.GetType(), "tooltip");
            tip = elem != null && paramTip != null ? paramTip.GetValue(elem) as ShowToolTip : null;
            return elem;
        }

        internal static int O2Level(double o2) { return o2 < O2Sealed || o2 > O2Toxic ? 0 : o2 < O2Breathable ? 1 : 2; }

        static string Tint(int level) { return level == 2 ? "#7be07b" : level == 1 ? "#ffd75e" : "#ff7a6b"; }

        // CO2 before industry warmed Earth: 280 ppm of one atmosphere. In the game's climate that gives 13 to 14 C on Earth
        // without mirrors or shades (sim: new-game air 13.0 C; an old playtest save 14.1 C there, 24.6 C at its 4,000 ppm).
        internal const double CO2PreWarming = 0.00028 * Atm / 1000;
        // The game's own reference world (its ocean is the 1 EO of the water meter): Earth.
        static bool IsEarth(ObjectInfo o)
        {
            var m = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            return o != null && m != null && m.MainObjectInfoPlayer == o;
        }

        // Must run before AddNote: it writes the whole tooltip.
        static void SetOxygen(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e)
        {
            if (!Plugin.OxygenMeter.Value) return;
            ShowToolTip tip;
            var elem = Elem(ui, "composition", out tip);
            if (elem == null) return;
            int level = O2Level(e.O2);
            if (tip != null)
            {
                var sb = new StringBuilder("<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>OXYGEN</color></b></font></size>\n\n");
                double o2, co2;
                bool tons = e.P <= NarcosisAtm && e.g >= 0.08 && HoldsAir(o); // targets in tons only where they can be reached
                double need = GasTotal(o, "oxygen", O2Breathable, 32, out o2), max = GasTotal(o, "oxygen", O2Toxic, 32, out o2);
                double maxCO2 = GasTotal(o, "co2", CO2Mask, 44, out co2);
                sb.Append("Oxygen: ").Append(Tinted(level, Amount(AtmText(e.O2, O2Breathable, O2Toxic), "atm", o2)))
                  .Append("\nNeed ").Append(Limit(O2Breathable, tons ? need : double.NaN)).Append(" to breathe.")
                  .Append("\nAbove ").Append(Limit(O2Toxic, tons ? max : double.NaN)).Append(" is toxic.");
                bool earth = IsEarth(o);
                if (e.CO2 >= 0.05 || earth)
                    sb.Append("\n\nCO<sub>2</sub>: ").Append(Tinted(e.CO2 >= CO2Toxic ? 0 : e.CO2 >= CO2Mask ? 1 : 2, Amount(AtmText(e.CO2), "atm", co2)))
                      .Append("\nMaximum to breathe: ").Append(Limit(CO2Mask, tons ? maxCO2 : double.NaN));
                if (earth)
                    sb.Append("\nPre-warming: ").Append(Amount(AtmText(CO2PreWarming), "atm", tons ? GasTotal(o, "co2", CO2PreWarming, 44, out co2) : double.NaN));
                tip.CustomTextFromCode = sb.ToString();
            }
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.composition, level);
        }

        // What gravity feels like with the countermeasure techs (each one 0.2 g toward 1 g), in g.
        static double AdjustedG(double ratio, HashSet<string> done)
        {
            int drugs = (done.Contains(ResDrug1) ? 1 : 0) + (done.Contains(ResDrug2) ? 1 : 0);
            return ratio + (ratio < 1 ? 1 : -1) * Math.Min(Math.Abs(1 - ratio), 0.2 * drugs);
        }

        // Green costs nothing; red from where GravityNote says bones waste away or hearts strain.
        internal static int GravLevel(double g) { return GravPen(g) <= 0 ? 2 : g < 0.3 || g >= 1.6 ? 0 : 1; }
        // Green in normal clothes; red where only heated suits or heavy cooling suits help.
        internal static int TempLevel(double c) { return c < -60 || c > 80 ? 0 : c < ColdNightC || c > HotDayC ? 1 : 2; }

        // Playtest 2026-12-25: red = full pressure suit, yellow = a counterpressure suit is enough.
        // Playtest 2026-12-27: green only where the score takes nothing for thin air (GearPart: sealed oxygen mask up to OpenAirKPa).
        internal static int PressLevel(double atm)
        {
            double kPa = atm * Atm / 1000;
            return kPa < 6.3 || atm > 30 ? 0 : kPa < OpenAirKPa || atm > NarcosisAtm ? 1 : 2;
        }
        // The radiation tooltip's own words: harmless, within worker limits, anything worse.
        internal static int DoseLevel(double mSv) { return mSv < 2.4 ? 2 : mSv < 20 ? 1 : 0; }

        // Share of the surface under water for a water amount in "ideal" units (the game's ideal is Earth's ocean per surface area, 71% there).
        internal static double SeaShare(double ratio) { return 1 - Math.Exp(-1.238 * Math.Max(0, ratio)); }
        // What the tooltip shows (playtest 2026-12-29): up to the ideal the share of the surface under water, above it the amount of water
        // in proportion (71 = one ideal), so it passes 100 and says how much there is to remove. The two meet at the ideal; the number
        // never jumps or falls. Display only: Realistic Climate's sea cover stays under 100.
        internal static double SeaPercent(double ratio) { return 100 * Math.Max(SeaShare(ratio), SeaShare(1) * ratio); }
        // Green is the Agricultural Complex's own range (0.3-1.2 of the ideal); red is next to no sea, or next to no land.
        const double FarmWaterMin = 0.3, FarmWaterMax = 1.2;
        internal static int WaterLevel(double ratio) { return ratio < 0.03 || ratio > 3 ? 0 : ratio < FarmWaterMin || ratio > FarmWaterMax ? 1 : 2; }

        static void SetWater(UIBasicInfoHabitabilityParameters ui, ObjectInfo o)
        {
            ShowToolTip tip;
            var elem = Elem(ui, "water", out tip);
            double ideal = o.IdealWaterAmount, now = o.CurrentWaterAmount;
            if (elem == null || !(ideal > 0)) return;
            double ratio = now / ideal;
            int level = WaterLevel(ratio);
            if (tip != null)
                tip.CustomTextFromCode = "<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>WATER</color></b></font></size>\n\n" +
                    "Liquid water: " + Tinted(level, Mt(now) + ", " + F(SeaPercent(ratio), "0") + "% sea") +
                    "\nIdeal: " + Mt(ideal) + ", 71% sea like Earth";
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.water, level);
        }

        static string GText(double g) { return F(g, g >= 0.1 || g <= 0 ? "0.00" : "0.000") + "<color=#707070>g</color>"; }

        static void SetGravity(UIBasicInfoHabitabilityParameters ui, Env e, bool spinStation, HashSet<string> done)
        {
            ShowToolTip tip;
            var elem = Elem(ui, "gravity", out tip);
            if (elem == null) return;
            double natural = e.station ? 0 : e.g / 9.80665, felt = e.station ? (spinStation ? 1 : 0) : AdjustedG(natural, done);
            if (tip != null)
            {
                var sb = new StringBuilder("<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>GRAVITY</color></b></font></size>\n\n");
                sb.Append("Natural gravity: ").Append(Tinted(GravLevel(natural), GText(natural)));
                if (Math.Abs(felt - natural) > 0.005) sb.Append("\nAdjusted gravity: ").Append(Tinted(GravLevel(felt), GText(felt)));
                sb.Append("\nIdeal gravity: 1<color=#707070>g</color>");
                tip.CustomTextFromCode = sb.ToString();
            }
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.gravity, GravLevel(felt));
        }

        const string RcWater = "<link=\"rcwater\">"; // where Realistic Climate's water forecast starts

        static void SetTemperature(UIBasicInfoHabitabilityParameters ui, Env e)
        {
            ShowToolTip tip;
            var elem = Elem(ui, "temperature", out tip);
            if (elem == null) return;
            var set = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            if (tip != null)
            {
                string old = tip.CustomTextFromCode ?? "";
                int water = old.IndexOf(RcWater, StringComparison.Ordinal);
                Func<double, string> t = c => Tinted(TempLevel(c), F(c, "0.0") + "<color=#707070>°C</color>");
                tip.CustomTextFromCode = "<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>TEMPERATURE</color></b></font></size>\n\n" +
                    "Average: " + t(e.Tmean) + "\nMinimum: " + t(e.Tmin) + "\nMaximum: " + t(e.Tmax) +
                    "\nIdeal: " + F(set.maxInput, "0") + "<color=#707070>°C</color>" + (water >= 0 ? old.Substring(water) : "");
            }
            string w; double gear = GearPart(e, 2, out w);
            SetIcon(elem, set, Math.Min(TempLevel(e.Tmean), gear <= 0 ? 2 : gear < 30 ? 1 : 0)); // never green when days or nights cost habitability
        }

        const string RcGases = "<link=\"rcgases\">"; // where Realistic Climate's GASES list starts

        static void SetPressure(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e)
        {
            if (!Plugin.PressureMeter.Value) return;
            ShowToolTip tip;
            var elem = Elem(ui, "pressure", out tip);
            if (elem == null) return;
            int level = PressLevel(e.P);
            if (tip != null)
            {
                string old = tip.CustomTextFromCode ?? "";
                int gases = old.IndexOf(RcGases, StringComparison.Ordinal);
                bool holds = HoldsAir(o), tons = holds && e.g >= 0.08;
                double perAtm = o.IdealAtmosphereMass;
                var sb = new StringBuilder("<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>PRESSURE</color></b></font></size>\n\n");
                sb.Append("Pressure: ").Append(Tinted(level, Amount(F(e.P, e.P >= 100 ? "0" : e.P >= 0.01 || e.P <= 0 ? "0.00" : "0.0000"), "atm", o.CurrentAtmosphereMass)));
                if (!holds) sb.Append("\nGravity is too low to hold an atmosphere.");
                else
                {
                    Func<double, string> at = kPa => Limit(kPa, tons ? kPa * 1000 / Atm * perAtm : double.NaN);
                    sb.Append("\n").Append(at(SuitKPa)).Append(" needs no pressure suit.")
                      .Append("\n").Append(at(OpenAirKPa)).Append(" with enough oxygen is breathable.")
                      .Append("\nAbove ").Append(Amount(F(NarcosisAtm, "0"), "atm", tons ? NarcosisAtm * perAtm : double.NaN)).Append(" is too dense.");
                }
                tip.CustomTextFromCode = sb.ToString() + (gases >= 0 ? old.Substring(gases) : "");
            }
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.pressure, level);
        }
    }
}
