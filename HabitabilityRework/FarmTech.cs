// Habitability Rework 2.4.0: Biological Machines also raises the output of the Agricultural Complex (build_earthfarm).
// * In the game four techs raise hydroponic output (+70% together: 0.59 water per supply) and none touches the open-air farm
//   (1.00 water per supply), so the late farm, which needs nitrogen and breathable air, wasted the most water.
// * +80% gives 0.556 water per supply, just under hydroponics. The colony gets 0.53 water back per supply eaten
//   (life_support.yaml), so anything above +88% would make water from nothing: the setting stops there.
// * The bonus is added to the tech itself, next to the game's own, so the tech's text lists it. The game applies a finished
//   tech's bonuses again on every load, so saves that already have the tech get it too.
using System;
using System.Collections.Generic;
using System.Linq;
using Game.CompanyScripts;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;

namespace HabitabilityRework
{
    static class FarmTech
    {
        const string Tech = "research_biotech_5", Hydroponics = "build_farm", Complex = "build_earthfarm";

        internal static void Patch(Harmony h, ref int ok)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(AllScriptableObjectManager), "InitializeSingleton"), postfix: new HarmonyMethod(typeof(FarmTech), nameof(Postfix)));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("Agricultural Complex tech hook failed: " + e); }
        }

        static void Postfix(AllScriptableObjectManager __instance)
        {
            try
            {
                float bonus = Plugin.ComplexBonus.Value;
                if (bonus <= 0) return;
                var rd = __instance.AllResearchDefinition.GetByID(Tech);
                if (rd == null || rd.unlockDataList == null || __instance.AllFacility.GetByID(Complex) == null)
                {
                    Plugin.Log.LogWarning("Agricultural Complex bonus skipped: tech or building not found");
                    return;
                }
                if (rd.unlockDataList.Any(u => Targets(u, Complex))) return;   // already added
                var model = rd.unlockDataList.FirstOrDefault(u => Targets(u, Hydroponics));
                if (model == null) { Plugin.Log.LogWarning("Agricultural Complex bonus skipped: " + Tech + " has no hydroponics bonus to copy"); return; }

                var add = (UnlockData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(model, null);
                add.id_ComponentOrOther = new[] { Complex };
                add.id_ComponentOrOtherBoolShowUI = new List<UnlockData.MyStringBool>();
                add.bonusParameter = bonus;
                // cached target lists of the copied bonus
                AccessTools.Field(typeof(UnlockData), "list").SetValue(add, null);
                AccessTools.Field(typeof(UnlockData), "list2").SetValue(add, null);
                rd.unlockDataList = rd.unlockDataList.Concat(new[] { add }).ToArray();
                Plugin.Log.LogInfo("Biological Machines: Agricultural Complex output +" + bonus + "%");
            }
            catch (Exception e) { Plugin.Log.LogError("Agricultural Complex bonus failed: " + e); }
        }

        static bool Targets(UnlockData u, string id)
        {
            return u != null && u.actionUnlock == EActionUnlock.UnlockBonus && u.bonus == EBonus.ProductionEfficiency
                && u.id_ComponentOrOther != null && u.id_ComponentOrOther.Contains(id);
        }
    }
}
