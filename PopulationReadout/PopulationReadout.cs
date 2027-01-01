// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Population Readout
// 1. Human resource tooltip: "Population Growth: 35023%" is the expected births per year times 100 (the
//    yearly tick adds floor(chance) people plus one more at random for the fraction), not a growth rate.
//    The line now reads "Births per year: ~350 (0.85% of population)".
// 2. Communication satellite tooltip: "Population Growth Modifier: 106%" now reads as the bonus it is,
//    "Population Growth Bonus: +6% (max +10%)" (births are multiplied by 1.06). Two rows are added: how
//    many of the body's people the satellites cover, and how many more satellites would cover everyone.
//    The modifier is 1 + bonus x (people covered / population), so every satellite adds the same small
//    amount until everyone is covered.
// 3. English text only: the comm-sat building/tech description names the bonus the same way.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Data.ScriptableObject;
using ScriptableObjectScripts;

namespace PopulationReadout
{
    [BepInPlugin("com.grimacester.solarexpanse.populationreadout", "Population Readout", "1.1.2")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            new Harmony("com.grimacester.solarexpanse.populationreadout").PatchAll();
            Log.LogInfo("Population Readout active");
        }

        internal static string Short(double v)
        {
            double a = Math.Abs(v);
            if (a >= 1e9) return (v / 1e9).ToString(a >= 1e10 ? "0" : "0.#") + "B";
            if (a >= 1e6) return (v / 1e6).ToString(a >= 1e7 ? "0" : "0.#") + "M";
            if (a >= 1e3) return (v / 1e3).ToString(a >= 1e4 ? "0" : "0.#") + "K";
            return v.ToString("0");
        }
    }

    [HarmonyPatch(typeof(ResourceDefinition), "GetTooltipText")]
    static class BirthsPatch
    {
        static int warned;

        static void Postfix(ObjectInfoData __0, ref string __result)
        {
            if (__0 == null || string.IsNullOrEmpty(__result)) return;
            try
            {
                string label = Language.LEManager.Get("id_resource_human_BirthChance", null);
                if (string.IsNullOrEmpty(label)) return;
                int i = __result.IndexOf(label, StringComparison.Ordinal);
                if (i < 0) return;
                int pct = __result.IndexOf('%', i + label.Length);
                int nl = __result.IndexOf('\n', i);
                if (pct < 0 || (nl >= 0 && nl < pct)) return;
                string digits = "";
                foreach (char c in __result.Substring(i + label.Length, pct - i - label.Length)) if (char.IsDigit(c)) digits += c;
                if (digits.Length == 0) return;
                double births = long.Parse(digits) / 100.0;
                string line = "Births per year: ~" + (births >= 10 ? births.ToString("N0") : births.ToString("0.0"));
                double pop = __0.CrewResource != null ? __0.CrewResource.Value : 0;
                if (pop > 0) line += " (" + (births / pop * 100).ToString(births / pop >= 0.01 ? "0.0" : "0.00") + "% of population)";
                __result = __result.Substring(0, i) + line + __result.Substring(pct + 1);
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Births line skipped: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(FacilityBaseDescriptor), "GetFacilityStats")]
    static class CommSatPatch
    {
        static readonly System.Reflection.MethodInfo mTarget = AccessTools.Method(typeof(CommSatFacility), "GetCommSatTarget");
        static int warned;

        static void Postfix(FacilityBaseDescriptor __instance, Facility __2, List<ValueTuple<string, string>> __result)
        {
            var cs = __2 as CommSatFacility;
            if (cs == null || __result == null || __instance.CommSatConfig == null) return;
            try
            {
                var target = mTarget.Invoke(cs, null) as ObjectInfoData;
                if (target == null || target.CrewResource == null) return;
                double pop = target.CrewResource.Value;
                double covered = target.CurrentCommunicationHumanAmount;
                double perSat = __instance.CommSatConfig.communicationCapacity;
                double bonus = __instance.CommSatConfig.naturalGrowthCommunicationModifier;
                // rows hold the translation key; the window translates it when drawing
                const string key = "Game.UI.Windows.Windows.FacilityInfoWindow.NaturalGrowthModifier";
                string label = Language.LEManager.Get(key, null);
                int row = __result.FindIndex(r => r.Item1 != null && (r.Item1 == key || (!string.IsNullOrEmpty(label) && r.Item1.Contains(label))));
                if (row < 0) return;

                double share = pop > 0 ? Math.Min(1, covered / pop) : 1;
                double now = cs.NaturalGrowthModifier - 1;
                __result[row] = (__result[row].Item1, "+" + Math.Floor(now * 100 + 1e-6) + "% (max +" + Math.Round(bonus * 100) + "%)");
                var extra = new List<ValueTuple<string, string>>();
                extra.Add(("People covered:", Plugin.Short(covered) + " / " + Plugin.Short(pop) + " (" + (share * 100).ToString("0") + "%)"));
                // Other companies' satellites count too, as in the game's own number. People waiting aboard a ship are not in it: that is no lack of satellites.
                double capacity = Math.Max(covered, target.TotalCommunicationCapacity);
                if (pop > capacity && perSat > 0)
                    extra.Add(("For full coverage:", "~" + Math.Ceiling((pop - capacity) / perSat).ToString("N0") + " more satellites"));
                else
                    extra.Add(("For full coverage:", "everyone is covered"));
                __result.InsertRange(row + 1, extra);
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Satellite readout skipped: " + e.Message); }
        }
    }

    // English wording: the comm-sat effect is a bonus on top of normal growth, not a "modifier" of 100%+.
    static class Wording
    {
        static readonly Dictionary<string, KeyValuePair<string, string>> Map = new Dictionary<string, KeyValuePair<string, string>>
        {
            { "Game.UI.Windows.Windows.FacilityInfoWindow.NaturalGrowthModifier",
                new KeyValuePair<string, string>("Population Growth Modifier:", "Population Growth Bonus:") },
            { "build_commsat_orbit_Description",
                new KeyValuePair<string, string>("Increases population growth and provides income from assigned population",
                    "Adds up to +10% population growth when everyone on the body is covered, and earns income from covered population") },
        };

        // only replaces the exact English original, so other languages stay as they are
        internal static void Apply(string key, ref string text)
        {
            if (key == null || text == null) return;
            KeyValuePair<string, string> w;
            if (Map.TryGetValue(key, out w) && text == w.Key) text = w.Value;
        }
    }

    [HarmonyPatch(typeof(Language.LEManager), "Get")]
    static class WordingGetPatch
    {
        static void Postfix(string __0, ref string __result) { Wording.Apply(__0, ref __result); }
    }

    [HarmonyPatch(typeof(Language.LEManager), "GetLocString")]
    static class WordingLocPatch
    {
        static void Postfix(string __0, ref string __1) { Wording.Apply(__0, ref __1); }
    }
}
