// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Simple Research Changes: what the basic research costs.
// The game takes a fixed sum a day for research while the player is researching something (the line "Research" in the hover text of the money
// at the top). It pays for the 100 an hour, so it belongs to the Science and Education Complex: the building says so, and when the player
// scraps it, the 100 and the cost are both gone, for good. That is kept with each save (SaveNotes.cs), never in the save itself.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using Game;
using Game.CompanyScripts;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Windows;
using Language;
using Manager;
using Extensions;
using Data.ScriptableObject;
using ScriptableObjectScripts;

namespace SimpleResearchChanges
{
    static class Upkeep
    {
        static string goneIn;          // the playthrough in which the player scrapped the complex
        static Company asked;          // the company whose costs the game is adding up right now

        static string Playthrough()
        {
            var c = MonoBehaviourSingleton<GameManager>.InstanceIsNull ? null : MonoBehaviourSingleton<GameManager>.Instance.StartGameConfig;
            return c == null || string.IsNullOrEmpty(c.gameplayID) ? "-" : c.gameplayID;
        }

        internal static bool Gone(Company c) { return goneIn != null && c != null && c.IsPlayer && goneIn == Playthrough(); }

        internal static void Init(Harmony h)
        {
            // A save from before the scrapping must never lose the complex, so a renamed save gets it back instead.
            SaveNotes.Notes.OnlyByName = true;
            SaveNotes.Notes.Init(h, Path.Combine(Paths.ConfigPath, "com.grimacester.solarexpanse.simpleresearchchanges.saves.txt"),
                () => { var d = new Dictionary<string, string>(); if (goneIn != null && goneIn == Playthrough()) d["complex"] = "scrapped"; return d; },
                d =>
                {
                    string v;
                    goneIn = d.TryGetValue("complex", out v) && v == "scrapped" ? Playthrough() : null;
                    if (goneIn != null) Complex.TakeOut(c => c.IsPlayer); // it may have been placed already
                },
                s => Plugin.Log.LogWarning(s));
        }

        static double PerDay()
        {
            var g = MonoBehaviourSingleton<GameManager>.Instance;
            return g.Economic.ResearchCostPerDay * g.DifficultyBaseMultipliers.UpkeepMultiplier;
        }

        // The line every building has in its own window, with the game's own words ("Upkeep (per month):"). The game leaves it out of the hover
        // text; labs and the complex show it there too, so that what research costs stands next to what it brings.
        static void AddLine(List<ValueTuple<string, string>> lines, double month)
        {
            lines.Add(new ValueTuple<string, string>(LEManager.Get("Game.UI.Windows.Windows.FacilityInfoWindow.Upkeep", null),
                MyExtensions.DollarString + " " + MyExtensions.ToPostfixString(month, "{0}{1}", false, false, 0, "<color=white>{0}</color>")));
        }

        [HarmonyPatch(typeof(Facility), "ToolTipStats")]
        static class HoverPatch
        {
            static void Postfix(Facility __instance, List<ValueTuple<string, string>> __result)
            {
                try
                {
                    if (__result == null) return;
                    if (Complex.Is(__instance.facilityDescriptor)) AddLine(__result, PerDay() * 30);
                    else if (Labs.IsLab(__instance.facilityDescriptor)) AddLine(__result, __instance.GetFinalUpkeepAndLicenseCost(30).Item1);
                }
                catch (Exception e) { Labs.Warn("Upkeep in the hover text", e); }
            }
        }

        // In the list of what can be built: the same sum as in the window that opens there.
        [HarmonyPatch(typeof(Facility), "ToolTipStatsStatic")]
        static class BuildHoverPatch
        {
            static void Postfix(FacilityBaseDescriptor facilityDescriptor, List<ValueTuple<string, string>> __result)
            {
                try
                {
                    if (__result == null || !Labs.IsLab(facilityDescriptor)) return;
                    AddLine(__result, facilityDescriptor.MaintenanceCostPerDay * 30 * MonoBehaviourSingleton<GameManager>.Instance.Player.BonusController.GetBonusMaintenanceReduce(facilityDescriptor));
                }
                catch (Exception e) { Labs.Warn("Upkeep in the build list", e); }
            }
        }

        // The window of the complex shows the cost as its upkeep. Only shown there: the game charges it as research, not once more as upkeep.
        static bool window;

        [HarmonyPatch(typeof(FacilityInfoWindow), "SetData", new[] { typeof(object) })]
        static class WindowPatch
        {
            static void Prefix() { window = true; }
            static void Finalizer() { window = false; }
        }

        [HarmonyPatch(typeof(Facility), "GetFinalUpkeepAndLicenseCost")]
        static class ShownUpkeepPatch
        {
            static void Postfix(Facility __instance, double days, ref ValueTuple<double, double> __result)
            {
                if (window && Complex.Is(__instance.facilityDescriptor)) __result = new ValueTuple<double, double>(PerDay() * days, 0);
            }
        }

        [HarmonyPatch(typeof(Facility), "Scrap")]
        static class ScrapPatch
        {
            static void Postfix(Facility __instance)
            {
                try
                {
                    if (!Complex.Is(__instance.facilityDescriptor) || __instance.Quantity > 0 || __instance.Company == null || !__instance.Company.IsPlayer) return;
                    goneIn = Playthrough();
                    Plugin.Log.LogInfo("The player scrapped the Science and Education Complex: no basic research and no cost for it from now on");
                }
                catch (Exception e) { Labs.Warn("Scrapping the complex", e); }
            }
        }

        [HarmonyPatch(typeof(ResearchManager), "GetResearchPointPerHour")]
        static class RatePatch
        {
            static void Postfix(ResearchManager __instance, Company ___company, ScriptableObjectScripts.ResearchDefinition rd, ref float __result)
            {
                if (Gone(___company)) __result = (float)___company.BonusController.GetBonusFromLab(rd);
            }
        }

        // Without any research the game would divide by zero and fail on the date. 100 years is the longest it shows then.
        [HarmonyPatch(typeof(ResearchDefinition), "GetWorkHourToComplete")]
        static class HoursPatch
        {
            static void Postfix(Company company, ref float __result)
            {
                if (Gone(company) && !(__result < 876000f)) __result = 876000f;
            }
        }

        [HarmonyPatch(typeof(ObjectInfoManager), "CalculateMaintenanceCostsAndIncomePerDay")]
        static class WhosePatch
        {
            static void Prefix(Company company) { asked = company; }
            static void Finalizer() { asked = null; }
        }

        [HarmonyPatch(typeof(Economic), "ResearchCostPerDay", MethodType.Getter)]
        static class CostPatch
        {
            static void Postfix(ref float __result) { if (asked != null && Gone(asked)) __result = 0; }
        }
    }
}
