// Realistic Climate: population growth from housing, food and habitability.
//
// Game (ObjectInfoData::GetBirthChance, build 0.26.12.2.15): rate = (housing + food) / 2 x populationParameter (0.01),
// housing = free / (2h + |free|), food = (stock / body's year in days + intake - use) / (2k + |...|). Habitability is not
// an input, the ceiling is 1%/yr, and dividing the stock by the orbital period starves outer bodies (Titan 37 years of
// supplies -> food 0.38).
//
// Habitability model: rate = (housing + food + habitability) / 3 x MaxRate (0.01; the game has no deaths):
//   housing      = the game's own term, unchanged;
//   food         = years the stockpile lasts / FoodYears (5), capped at 1; 1 whenever intake covers use;
//                  the game's negative term when the stockpile is empty and the colony is short;
//   habitability = (score - 50) / 50, clamped -1..1, more only above a score of 100 (2.7.0) (the score the game shows: this mod's colony score under
//                  [Habitability] Model Realistic, the game's otherwise). 2.6.0: asked for directly; ObjectInfo makes a new
//                  HabitabilityParameters object at every update, so its Result was mostly the game's own score.
// Comm-sat bonus, the player-only rule and the minimum population stay the game's.

using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Data;
using Game;
using Manager;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.CompanyScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using ScriptableObjectScripts;
using UnityEngine;

namespace HabitabilityRework
{
    static partial class Hab
    {
        static AccessTools.FieldRef<ObjectInfoData, Company> popCompany;
        static AccessTools.FieldRef<ObjectInfoData, RowResourcesData> popCrew, popSupply;
        static AccessTools.FieldRef<ObjectInfoData, double> popAccum;
        static System.Reflection.MethodInfo popSummaries;
        static bool inYearTick;
        static int popErrors;

        internal static bool PopOn => string.Equals(Plugin.PopModel.Value, "Habitability", StringComparison.OrdinalIgnoreCase);

        internal static void PatchPopulation(Harmony h, ref int ok)
        {
            try
            {
                popCompany = AccessTools.FieldRefAccess<ObjectInfoData, Company>("company");
                popCrew = AccessTools.FieldRefAccess<ObjectInfoData, RowResourcesData>("crewResource");
                popSupply = AccessTools.FieldRefAccess<ObjectInfoData, RowResourcesData>("supplyResource");
                popAccum = AccessTools.FieldRefAccess<ObjectInfoData, double>("accumNaturalGrowthModifiers");
                popSummaries = AccessTools.Method(typeof(ObjectInfoData), "UpdateFacilityRelatedSummaries", new[] { typeof(bool), typeof(bool) });
                h.Patch(AccessTools.Method(typeof(ObjectInfoData), "GetBirthChance"), prefix: new HarmonyMethod(typeof(Hab), "BirthPrefix"));
                h.Patch(AccessTools.Method(typeof(ObjectInfoData), "OnEachYearPopulationGrowth"),
                    prefix: new HarmonyMethod(typeof(Hab), "YearPrefix"), finalizer: new HarmonyMethod(typeof(Hab), "YearFinalizer"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("population growth hook failed (game growth kept): " + e); }
        }

        static void YearPrefix() { inYearTick = true; }
        static Exception YearFinalizer(Exception __exception) { inYearTick = false; return __exception; }

        static bool BirthPrefix(ObjectInfoData __instance, ref double __result)
        {
            if (!PopOn || __instance == null) return true;
            try
            {
                var company = popCompany(__instance);
                if (company == null || !company.IsPlayer) { __result = 0; return false; }
                var cfg = company.Definition.PopulationConfig;
                var crew = popCrew(__instance);
                if (crew.Value < 0) crew.Value = 0;
                double pop = crew.Value;
                if (cfg.minPopulationSize > pop) { __result = 0; return false; }
                popSummaries.Invoke(__instance, new object[] { false, true }); // refreshes the comm-sat modifier, as the game does

                // housing: the game's term
                long cap = __instance.GetPopulationHabitats().Item2;
                double free = cap - pop;
                double housing = free / (cfg.housingExpectancyModifier * 2.0 + Math.Abs(free));

                // food: years the stockpile lasts against the shortfall
                var sup = popSupply(__instance);
                double use = MyNearZero(sup.OutTake) ? cfg.minConsumptionRate * pop : sup.OutTake;
                double net = sup.InTake - use, stock = Math.Max(0, sup.Value);
                double years = net >= 0 ? double.PositiveInfinity : stock / (-net * 365.25);
                double food;
                if (net >= 0) food = 1;
                else if (stock > 1e-6) food = Math.Min(1, years / Math.Max(0.01, Plugin.PopFoodYears.Value));
                else food = net / (cfg.foodDemandMultiplier * 2.0 + Math.Abs(net)); // empty and short: the game's starvation term

                // habitability
                var o = oidObject(__instance);
                double game = o != null && o.HabitabilityParameters != null ? VanillaResult(o.HabitabilityParameters) : 50, score = game;
                if (HabOn && o != null) { Env e; double own = ColonyOf(__instance, out e).score; if (!double.IsNaN(own)) score = own; }
                double hab = Math.Max(-1, Math.Min(1 + Math.Max(0, score - 100) / 50, (score - Plugin.PopHabZero.Value) / Math.Max(1, Plugin.PopHabFull.Value - Plugin.PopHabZero.Value)));

                double rate = (housing + food + hab) / 3.0 * Plugin.PopMaxRate.Value;
                double births = rate * pop;
                double accum = popAccum(__instance);
                if (births > 1e-9) births *= accum;
                __result = births;

                if (inYearTick && Plugin.PopLog.Value)
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                        "population growth {0}: {1:0} people, {2:0.00}%/yr = {3:0.0} births | housing {4:0.00} ({5:0} free of {6}), food {7:0.00} ({8}), habitability {9:0.00} (score {10:0}, the game's {12:0}), comm-sats x{11:0.000}",
                        SafeName(o), pop, pop > 0 ? births / pop * 100 : 0, births, housing, free, cap, food,
                        net >= 0 ? "intake covers use" : stock > 1e-6 ? years.ToString("0.0", CultureInfo.InvariantCulture) + " yr of supply" : "EMPTY, short " + (-net).ToString("0.00", CultureInfo.InvariantCulture) + "/day",
                        hab, score, accum, game));
                return false;
            }
            catch (Exception e)
            {
                if (popErrors++ < 5) Plugin.Log.LogWarning("population growth left to the game: " + e);
                return true;
            }
        }

        static bool MyNearZero(double v) { return Math.Abs(v) < 1e-6; }
    }
}
