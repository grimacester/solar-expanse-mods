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
        internal const double O2Sealed = 11, O2Breathable = 16, O2Toxic = 50, CO2Mask = 1, CO2Toxic = 3, OpenAirKPa = 35, NarcosisAtm = 3;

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

        static string Tons(double t)
        {
            t = Math.Abs(t);
            return (t >= 1e6 ? F(t / 1e6, "0.00") + "M" : t >= 1e4 ? F(t / 1e3, "0") + "k" : t >= 1e3 ? F(t / 1e3, "0.0") + "k" : F(Math.Ceiling(t), "0")) + "<color=#707070>T</color>";
        }

        // 0 red, 1 yellow, 2 green
        static void SetIcon(object elem, TerraformationConfig.HabitabilityClass.ParameterSettings p, int level)
        {
            if (paramIcon == null) paramIcon = AccessTools.Field(elem.GetType(), "icon");
            var icon = paramIcon != null ? paramIcon.GetValue(elem) as UnityEngine.UI.Image : null;
            if (icon != null && p != null && p.gradient != null) icon.color = p.gradient.Evaluate(level == 2 ? 1f : level == 1 ? 0.668f : 0f); // the game's own three colors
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

        // Must run before AddNote: it writes the whole tooltip.
        static void SetOxygen(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e)
        {
            if (!Plugin.OxygenMeter.Value) return;
            ShowToolTip tip;
            var elem = Elem(ui, "composition", out tip);
            if (elem == null) return;
            double kPa = e.P * Atm / 1000;
            int level = O2Level(e.O2);
            if (tip != null)
            {
                var sb = new StringBuilder("<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>OXYGEN</color></b></font></size>\n\n");
                sb.Append("Oxygen pressure: <color=").Append(Tint(level)).Append('>').Append(F(e.O2, "0.0")).Append("</color><color=#707070>kPa</color>");
                if (kPa > 0) sb.Append(" (").Append(F(100 * e.O2 / kPa, "0")).Append("<color=#707070>% of the air</color>)");
                sb.Append("\nBreathable: 16 to 50<color=#707070>kPa</color> (Earth: 21)\n");
                if (level != 2 && e.P <= NarcosisAtm && e.g >= 0.08)
                {
                    double mass = 0, moles = 0, o2 = 0, molar = 32;
                    foreach (var kv in GasRows(o))
                    {
                        double M = kv.Key.TerraformationInfo.resourceMolarMass;
                        if (!(M > 0)) continue;
                        mass += kv.Value; moles += kv.Value / M;
                        if (ResId(kv.Key) == "oxygen") { o2 += kv.Value; molar = M; }
                    }
                    double t = O2Tons(e.O2 > O2Toxic ? O2Toxic : O2Breathable, mass, moles, o2, molar, o.IdealAtmosphereMass);
                    if (!double.IsNaN(t) && Math.Abs(t) >= 1)
                        sb.Append(t > 0 ? "Oxygen still needed: " : "Oxygen to remove: ").Append(Tons(t)).Append('\n');
                }
                if (e.CO2 >= 0.1)
                    sb.Append("\nCO<sub>2</sub> pressure: <color=").Append(Tint(e.CO2 >= CO2Toxic ? 0 : e.CO2 >= CO2Mask ? 1 : 2)).Append('>').Append(F(e.CO2, "0.0"))
                      .Append("</color><color=#707070>kPa</color> (harmless under 1, poisonous from 3)\n");
                sb.Append("\nLungs need enough oxygen pressure, not a share of the air. Thin air is fine if most of it is oxygen: from 0.35 atm people need no mask or suit.");
                tip.CustomTextFromCode = sb.ToString();
            }
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.composition, level);
        }

        static readonly System.Text.RegularExpressions.Regex IdealP = new System.Text.RegularExpressions.Regex(@"Ideal Atmospheric Pressure: [^\n]*");

        static void SetPressure(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e)
        {
            if (!Plugin.PressureMeter.Value) return;
            ShowToolTip tip;
            var elem = Elem(ui, "pressure", out tip);
            if (elem == null) return;
            string w; double v = GearPart(e, 0, out w);
            int level = v <= 0 ? 2 : v <= 20 ? 1 : 0; // no gear / a mask / a suit or worse
            if (tip != null && !string.IsNullOrEmpty(tip.CustomTextFromCode))
            {
                string line = "Comfortable: 0.35 to 3<color=#707070>atm</color>";
                double missing = OpenAirKPa * 1000 / Atm * o.IdealAtmosphereMass - o.CurrentAtmosphereMass;
                if (missing >= 1 && e.g >= 0.08) line += "\nGas still needed: " + Tons(missing) + " (any kind)";
                tip.CustomTextFromCode = IdealP.Replace(tip.CustomTextFromCode, line, 1); // other languages keep the game's line
            }
            SetIcon(elem, AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.pressure, level);
        }
    }
}
