// Realistic Climate 1.2.6
// * Pressure tooltip, GASES section: each gas in the air with its share by volume (mole fraction, how real air is
//   described: Earth N2 78%, O2 21%) and by mass in brackets. Moles use the game's own molar masses (the ones its
//   partial pressures use). Shown with either climate model.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using UnityEngine;

namespace RealisticClimate
{
    static partial class Climate
    {
        static System.Reflection.FieldInfo pressElemField;
        static readonly Dictionary<ObjectInfo, KeyValuePair<float, string>> gasCache = new Dictionary<ObjectInfo, KeyValuePair<float, string>>();
        const string GasTag = "<link=\"rcgases\"></link>";

        static readonly Dictionary<string, string> GasName = new Dictionary<string, string>
        {
            { "nitrogen", "Nitrogen" }, { "oxygen", "Oxygen" }, { "co2", "Carbon dioxide" }, { "water", "Water vapour" },
            { "noblegas", "Noble gas (Ar)" }, { "hydrogen", "Hydrogen" }, { "hel3", "Helium-3" }, { "fuel", "Methane" },
        };

        public static void GasListPostfix(UIBasicInfoHabitabilityParameters __instance, ObjectInfo __0)
        {
            if (__instance == null || __0 == null || !Plugin.GasTooltip.Value) return;
            try
            {
                if (pressElemField == null) pressElemField = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), "pressure");
                var elem = pressElemField != null ? pressElemField.GetValue(__instance) : null;
                if (elem == null) return;
                if (tooltipField == null) tooltipField = AccessTools.Field(elem.GetType(), "tooltip");
                var tip = tooltipField != null ? tooltipField.GetValue(elem) : null;
                if (tip == null) return;
                if (customText == null) customText = AccessTools.Property(tip.GetType(), "CustomTextFromCode");
                string cur = customText.GetValue(tip, null) as string ?? "";
                int at = cur.IndexOf(GasTag, StringComparison.Ordinal);
                if (at >= 0) cur = cur.Substring(0, at);
                string add = GasSection(__0) ?? "";
                customText.SetValue(tip, cur + add, null);
            }
            catch (Exception e) { if (tipErrors++ < 3) Plugin.Log.LogWarning("gas tooltip skipped: " + e); }
        }

        static string GasSection(ObjectInfo o)
        {
            KeyValuePair<float, string> hit;
            if (gasCache.TryGetValue(o, out hit) && Time.unscaledTime - hit.Key < 2f) return hit.Value;
            string s = BuildGasSection(o);
            if (gasCache.Count > 100) gasCache.Clear();
            gasCache[o] = new KeyValuePair<float, string>(Time.unscaledTime, s);
            return s;
        }

        static string BuildGasSection(ObjectInfo o)
        {
            if (IsSun(o)) return null;
            var gases = GasRows(o);
            if (gases.Count == 0) return null;
            var rows = new List<KeyValuePair<string, double[]>>(); // name, {moles, mass}
            double nAll = 0, mAll = 0;
            foreach (var kv in gases)
            {
                string id = ResId(kv.Key);
                double M = kv.Key.TerraformationInfo.resourceMolarMass;
                double alt;
                if (!(M > 0)) M = Molar.TryGetValue(id, out alt) ? alt : 30;
                double n = kv.Value / M;
                nAll += n; mAll += kv.Value;
                string name;
                if (!GasName.TryGetValue(id, out name)) name = id;
                rows.Add(new KeyValuePair<string, double[]>(name, new[] { n, kv.Value }));
            }
            if (!(nAll > 0) || !(mAll > 0)) return null;
            var sb = new StringBuilder();
            sb.Append(GasTag).Append("\n\n<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>GASES</color></b></font></size>\n")
              .Append("<color=#999999>by volume (by mass)</color>\n");
            foreach (var r in rows.OrderByDescending(r => r.Value[0]))
                sb.Append(r.Key).Append(": ").Append(Share(r.Value[0] / nAll))
                  .Append(" <color=#999999>(").Append(Share(r.Value[1] / mAll)).Append(")</color>\n");
            string chem = ChemistryNote(o);
            if (chem != null) sb.Append(chem);
            string bosch = BoschNote(o);
            if (bosch != null) sb.Append(bosch);
            return sb.ToString().TrimEnd('\n');
        }

        // 78.1%, 0.93%, 415 ppm, <1 ppm
        static string Share(double x)
        {
            if (x >= 0.1) return F(x * 100, "0.0") + "%";
            if (x >= 0.001) return F(x * 100, "0.00") + "%";
            if (x >= 1e-6) return F(x * 1e6, "0") + " ppm";
            return "<1 ppm";
        }
    }
}
