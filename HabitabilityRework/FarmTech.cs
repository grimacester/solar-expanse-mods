// Habitability Rework 2.4.1 (2.4.0 looked for the game's bonus in the wrong field and added nothing): Biological Machines also raises the output of the Agricultural Complex (build_earthfarm).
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
        const string Tech = "research_biotech_5", Complex = "build_earthfarm";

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
                if (rd == null || __instance.AllFacility.GetByID(Complex) == null)
                {
                    Plugin.Log.LogWarning("Agricultural Complex bonus skipped: tech or building not found");
                    return;
                }
                if (Add(rd, bonus)) Plugin.Log.LogInfo("Biological Machines: Agricultural Complex output +" + bonus + "%");
            }
            catch (Exception e) { Plugin.Log.LogError("Agricultural Complex bonus failed: " + e); }
        }

        // A tech keeps its first reward in unlockData and any more in unlockDataList; the game applies and lists both.
        internal static bool Add(ResearchDefinition rd, float bonus)
        {
            var list = rd.unlockDataList ?? new UnlockData[0];
            if (Targets(rd.unlockData) || list.Any(Targets)) return false;   // already added
            var add = new UnlockData
            {
                actionUnlock = EActionUnlock.UnlockBonus,
                bonus = EBonus.ProductionEfficiency,
                bonusParameter = bonus,
                parameter1 = "",
                parameter2 = "",
                id_ComponentOrOther = new[] { Complex },
                id_ComponentOrOtherBoolShowUI = new List<UnlockData.MyStringBool>(),
            };
            rd.unlockDataList = list.Concat(new[] { add }).ToArray();
            return true;
        }

        static bool Targets(UnlockData u)
        {
            return u != null && u.actionUnlock == EActionUnlock.UnlockBonus && u.bonus == EBonus.ProductionEfficiency
                && u.id_ComponentOrOther != null && u.id_ComponentOrOther.Contains(Complex);
        }
    }
}
