// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Shows what a launcher burns per ton of cargo, so that rockets and launch buildings can be compared at a glance:
//   - a row under "launch cost" for every rocket and launch building (info window, hover text, build menu)
//   - a line in the tech tree for techs that unlock one
// At 1 g and a full load, with the company's techs, from the same two numbers the game shows next to it (launch cost and payload).
// And the Rotary Launcher's descriptions say what it cannot launch.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Game.UI.Windows.Windows.ResearchTree;
using Manager;
using ScriptableObjectScripts;
using TMPro;

namespace SurfaceToOrbitRebalance
{
    static class Texts
    {
        const string CostRow = "UI.WindowSpacecraftInfo.CostLaunch";
        const string PayloadRow = "UI.WindowSpacecraftInfo.MaxPayload";
        const string Label = "Fuel per ton to orbit at 1 g";
        const string NoModules = "Cannot launch people or modules.";
        static readonly HashSet<string> rotaryKeys = new HashSet<string> {
            "build_launch_spin_Description", "ToolTip_build_launch_spin", "id_LV_launch_spin_Fake_Description", "research_launch_spin_fluff" };
        static AccessTools.FieldRef<ResearchTreeRightPanel, TextMeshProUGUI> details;
        static int warned;

        internal static void Init(Harmony h)
        {
            Plugin.Explain(h, typeof(Language.LEManager), "GetLocString", typeof(Texts), nameof(RotaryText));
            if (Rockets.TurnaroundWorks) Plugin.Explain(h, typeof(ResearchTreeRightPanel), "ResearchTreeOnResearchDefinitionChangeNotSpawnRightElemnt", typeof(Texts), nameof(TurnaroundReward));
            if (!Plugin.FuelPerTon.Value) return;
            Plugin.Explain(h, typeof(LaunchVehicleType), "GetTooltipStats", typeof(Texts), nameof(RocketStats));
            Plugin.Explain(h, typeof(FacilityBaseDescriptor), "GetFacilityStats", typeof(Texts), nameof(BuildingStats));
            Plugin.Explain(h, typeof(UISpacecraftConstructRow), "GetTooltip", typeof(Texts), nameof(BuildMenu));
            try { details = AccessTools.FieldRefAccess<ResearchTreeRightPanel, TextMeshProUGUI>("details"); }
            catch (Exception e) { Warn(e); return; }
            Plugin.Explain(h, typeof(ResearchTreeRightPanel), "ResearchTreeOnResearchDefinitionChangeNotSpawnRightElemnt", typeof(Texts), nameof(TechTree));
        }

        static void Warn(Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Launcher text skipped: " + e); }

        static void RotaryText(string __0, ref string __1, bool __result)
        {
            if (__result && __0 != null && Plugin.NoModules.Value && rotaryKeys.Contains(__0)) __1 += " " + NoModules;
        }

        static string PerTon(LaunchVehicleType t, Company c)
        {
            if (c == null) c = MonoBehaviourSingleton<GameManager>.Instance.Player;
            var b = c.BonusController;
            double load = (double)t.maxPayload * b.GetBonus(EBonus.MaxPayloadOnCurrentObject, null) * b.GetBonus(EBonus.MaxPayloadOnCurrentObject, t, null);
            if (!(load > 0)) return null;
            double fuel = (double)t.costLaunch * b.GetBonus(EBonus.LaunchCost, null) * b.GetBonus(EBonus.LaunchCost, t, null);
            string n = "<color=white>" + (fuel / load).ToString("0.##", CultureInfo.InvariantCulture) + "</color>";
            return fuel > 0 ? n + " T " + t.FuelTypeOnStart.IconWithLinkString : n;
        }

        static void AddRow(List<ValueTuple<string, string>> rows, LaunchVehicleType t, Company c)
        {
            int i = rows == null || t == null ? -1 : rows.FindIndex(r => r.Item1 == CostRow);
            if (i < 0) return;
            var v = PerTon(t, c);
            if (v != null) rows.Insert(i + 1, new ValueTuple<string, string>(Label + ":", v));
        }

        static void RocketStats(LaunchVehicleType __instance, Company __0, List<ValueTuple<string, string>> __result)
        {
            try { AddRow(__result, __instance, __0); } catch (Exception e) { Warn(e); }
        }

        static void BuildingStats(FacilityBaseDescriptor __instance, Company __0, List<ValueTuple<string, string>> __result)
        {
            try
            {
                var t = Launcher(__instance);
                if (t == null || __result == null) return;
                // The game's launch cost of a building leaves out the fuel techs, which its flights do use (they ask for the launcher type).
                // The launcher's own row has them, and our row below it.
                int i = __result.FindIndex(r => r.Item1 == CostRow);
                if (i < 0) return;
                var own = t.GetTooltipStats(__0, false, null).FindAll(r => r.Item1 == CostRow || r.Item1 == Label + ":");
                __result.RemoveAt(i);
                __result.InsertRange(i, own);
            }
            catch (Exception e) { Warn(e); }
        }

        static LaunchVehicleType Launcher(FacilityBaseDescriptor f)
        {
            var id = (f as GroundFacilityDescriptor)?.bonusData?.fakeLVId;
            return string.IsNullOrEmpty(id) ? null : SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllLaunchVehicleType.GetByID(id);
        }

        // The build menu shows the numbers of a spacecraft but only the description of a rocket.
        static void BuildMenu(UISpacecraftConstructRow __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result)
        {
            try
            {
                var t = __instance.SpacecraftConstructRowData?.LaunchVehicleType;
                if (t == null || __result.Item2 != null || __result.Item1 != t.Tooltip) return; // another text = why it can't be built
                __result.Item2 = t.GetTooltipStats(MonoBehaviourSingleton<GameManager>.Instance.Player, true, null);
                __result.Item2.RemoveAll(r => r.Item1 == PayloadRow); // stands in the menu itself, and without a world it lacks the payload techs
            }
            catch (Exception e) { Warn(e); }
        }

        // Rapid Turnaround works in code, so the game has no reward to list for it.
        static void TurnaroundReward(ResearchDefinition __0, TextMeshProUGUI ___rewards)
        {
            if (__0 == null || __0.ID != Rockets.Tech || ___rewards == null) return;
            ___rewards.text = Language.LEManager.Get("ResearchTreeRightPanel.Rewards", null) + "\n<color=white> •<indent=6%>" + Rockets.Reward + "</indent></color>\n";
            ___rewards.gameObject.SetActive(true);
        }

        static void TechTree(ResearchTreeRightPanel __instance, ResearchDefinition __0)
        {
            try
            {
                var all = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance;
                var list = new List<LaunchVehicleType>();
                foreach (var u in new[] { __0.unlockData }.Concat(__0.unlockDataList ?? new UnlockData[0]))
                {
                    if (u == null) continue;
                    var t = u.actionUnlock == EActionUnlock.UnlockVehicleType ? all.AllLaunchVehicleType.GetByID(u.parameter1)
                          : u.actionUnlock == EActionUnlock.UnlockFacility ? Launcher(all.AllFacility.GetByID(u.parameter1)) : null;
                    if (t != null && !list.Contains(t)) list.Add(t);
                }
                if (list.Count == 0) return;
                var s = new StringBuilder("\n\n" + Label + ":");
                foreach (var t in list)
                {
                    var v = PerTon(t, null);
                    if (v != null) s.Append(list.Count == 1 ? " " + v : "\n" + t.Name + " " + v);
                }
                details(__instance).text += s.ToString();
            }
            catch (Exception e) { Warn(e); }
        }
    }
}