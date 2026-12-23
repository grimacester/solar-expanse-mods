// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// EarthGov Economy
// In the base game Earth's industry never grows, runs out of oxygen, fuel, carbon and metal, and its prices only move when
// somebody trades. This mod gives EarthGov (the World Government) a working industry and keeps it working:
//  - Every start date gets the industry and deposits Earth would have by then: enough mines and power for every factory.
//  - Once a year EarthGov reviews its industry: slow growth, faster in goods whose price is above normal.
//  - One price rule: a good's price drifts toward a target set by how many years of it Earth has in storage.
//  - Earth sells only what it holds above five years of its own use. Below one year it asks the player for more at a raised
//    price; below three months a supplier of last resort refills three years, so Earth never stops.
//  - Research any company finishes reaches Earth's power plants five years later. Clean power retires coal plants, but only
//    fusion ends coal: the "Fusion for Earth" contract.
// Existing saves are brought in line once, on the first load: buildings and deposits change, stockpiles stay.
// Everything the mod remembers is stored in the save, in EarthGov's own number table (keys "earthgov.*"); the game ignores it
// when the mod is gone.
// Plan.cs = the numbers, Economy.cs = buildings, deposits, storage, Market.cs = prices and offers, Quest.cs = the contract.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;
using ScriptableObjectScripts;

namespace EarthGov
{
    [BepInPlugin("com.grimacester.solarexpanse.earthgov", "EarthGov Economy", "1.5.3")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> TradePower, AlignSaves, Quest, Alerts;
        internal static ConfigEntry<double> Early, Late, GoodsEarly, ChipsEarly, ChipGrowth, GoodsLate, AlloysLate, PerRival, OceanShare, ExtraMax, KeepYears, RefillYears, PlayerRares, OxygenStock, HalfLife, OfferSize, Funds;
        internal static readonly Dictionary<string, ConfigEntry<double>> Prices = new Dictionary<string, ConfigEntry<double>>();
        internal static ConfigEntry<int> CoalCap, TechDelay, ReactorDays;
        static int warned;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            AlignSaves = Config.Bind("General", "AlignExistingSaves", true, "The first time an existing save loads with this mod, EarthGov's buildings and Earth's deposits are set to where they would be on that date. Stockpiles stay. false = the save keeps what Earth has until the next yearly review.");
            Quest = Config.Bind("General", "FusionForEarth", true, "Adds the Fusion for Earth contract after the game's own fusion power contract is done.");
            Alerts = Config.Bind("General", "ShortageAlerts", true, "Tells you when Earth has less than a year of something its industry needs.");
            PlayerRares = Config.Bind("Start", "PlayerRareMetals", 1000.0, "Tonnes of rare metals each company starts a new game with (the game gives 500).");
            OxygenStock = Config.Bind("Start", "StartingOxygenTonnes", 12e6, "Tonnes of oxygen EarthGov starts a new game with. Its coal plants burn more than its hydrogen plants make, so this has to last until fusion; 12 million t lasts past 2300. The air is left alone.");
            Early = Config.Bind("Growth", "PerYearUntil2100", .015, "Yearly growth of Earth's industry until 2100 (0.015 = 1.5%).");
            Late = Config.Bind("Growth", "PerYearAfter2100", .01, "Yearly growth after 2100.");
            GoodsEarly = Config.Bind("Growth", "GoodsPerYearUntil2100", .0187, "Yearly growth of alloy, exotic alloy, glass and polymer factories until 2100.");
            ChipsEarly = Config.Bind("Growth", "ElectronicsPerYearUntil2100", .0087, "Yearly growth of electronics factories until 2100.");
            GoodsLate = Config.Bind("Growth", "GoodsPerYearAfter2100", .006, "Yearly growth of exotic alloy, glass and polymer factories after 2100.");
            AlloysLate = Config.Bind("Growth", "AlloysPerYearAfter2100", .005, "Yearly growth of alloy smelters after 2100.");
            ChipGrowth = Config.Bind("Growth", "ElectronicsAndFarms", .0015, "Yearly growth of electronics factories after 2100, and of farms.");
            ExtraMax = Config.Bind("Growth", "ExtraGrowthAtHighPrice", .05, "Most extra growth per year for a good whose price is above normal.");
            CoalCap = Config.Bind("Power", "MostCoalPlants", 20, "Earth never runs more coal plants than this.");
            TechDelay = Config.Bind("Power", "ResearchDelayYears", 5, "Years after a company finishes a power upgrade until Earth's plants have it too.");
            ReactorDays = Config.Bind("Power", "ReactorBuildDays", 1200, "Days EarthGov needs to build the reactor once the parts are delivered.");
            PerRival = Config.Bind("Growth", "ExtraPerRival", 0.0, "Extra output and starting stock for each rival company the game plays (0.1 = 10% each). In a ten-year test four rivals bought nothing from Earth, so this is off.");
            OceanShare = Config.Bind("Growth", "WaterFromTheOcean", .05, "Share of the water Earth's mines dig up that is drawn from the ocean, which slowly drops. Water released on Earth fills it again. 0 = the ocean stays as it is.");
            KeepYears = Config.Bind("Market", "KeepYears", 5.0, "Earth only sells what it holds above this many years of its own use.");
            RefillYears = Config.Bind("Market", "LastResortYears", 3.0, "Years of use the supplier of last resort delivers when Earth has less than three months left.");
            TradePower = Config.Bind("Market", "TradePower", false, "Lets power be bought and sold on the market, as in the base game. Restart the game after a change.");
            foreach (var p in new[] { new KeyValuePair<string, double>("human", 2000), new KeyValuePair<string, double>("steel", 400), new KeyValuePair<string, double>("fuel", 150), new KeyValuePair<string, double>("hydrogen", 200) })
                Prices[p.Key] = Config.Bind("Prices", p.Key == "human" ? "People" : p.Key == "steel" ? "Alloys" : p.Key == "fuel" ? "Fuel" : "Hydrogen", p.Value, "Normal price on Earth's market. 0 = as in the base game. Restart the game after a change.");
            HalfLife = Config.Bind("Market", "PriceHalfLifeYears", 1.0, "Years for a price to close half the gap to its target.");
            OfferSize = Config.Bind("Market", "OfferSize", 1.5, "Size of EarthGov's offers, times the game's usual trade size for the good. Grows with Earth's industry.");
            Funds = Config.Bind("Market", "Funds", 1e12, "EarthGov's balance is topped up to this, so it can always buy.");
            var h = new Harmony("com.grimacester.solarexpanse.earthgov");
            try { h.PatchAll(typeof(Plugin).Assembly); Log.LogInfo("patches applied: " + h.GetPatchedMethods().Count()); }
            catch (Exception e) { Log.LogError("patching failed, EarthGov stays as the game made it: " + e); try { h.UnpatchSelf(); } catch { } }
        }

        internal static void Warn(string where, Exception e) { if (warned++ < 10) Log.LogWarning(where + ": " + e); }

        // A popup in the game's own notification list.
        internal static void Notice(ObjectInfo at, string words)
        {
            try
            {
                var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
                var src = nm != null ? nm.GetNotification((ENotificationActionAfterClick)30) : null;
                var text = AccessTools.Field(typeof(NotificationData), "notification");
                if (src == null || text == null) return;
                var note = UnityEngine.Object.Instantiate(src);
                text.SetValue(note, words.Replace("{", "(").Replace("}", ")"));
                note.addExtraText = false;
                nm.ShowNotification(note, MonoBehaviourSingleton<GameManager>.Instance.Player, at, null, new object[0]);
            }
            catch (Exception e) { Warn("notice", e); }
        }
    }

    // A new game goes through InitFromStartGameConfiguration, which calls the same loader a save uses.
    [HarmonyPatch(typeof(GameManager), "InitFromStartGameConfiguration")]
    static class NewGamePatch
    {
        internal static bool Fresh;
        static void Prefix() { Fresh = true; }
        static void Finalizer() { Fresh = false; }
    }

    [HarmonyPatch(typeof(LoadSaveManager), "ExtractAllFromSaveData")]
    static class LoadPatch
    {
        static int load;

        static void Prefix()
        {
            load++;
            Economy.Ready = false;
            try { var all = AllScriptableObjectManager.Instance.AllResourceDefinitions; GoodsPatch.Strip(all.ListResourceDefinitionInMarketPlaceOffer); GoodsPatch.Strip(all.ListResourceDefinitionInMarketPlaceOfferAndEmpty); } catch (Exception e) { Plugin.Warn("goods", e); }
            try { Market.Normal(); } catch (Exception e) { Plugin.Warn("prices", e); }
            try { EarthQuest.Register(); } catch (Exception e) { Plugin.Warn("contract", e); }
        }

        static void Postfix(LoadSaveManager __instance)
        {
            try { __instance.StartCoroutine(Begin(NewGamePatch.Fresh, load)); } catch (Exception e) { Plugin.Warn("load", e); }
        }

        static IEnumerator Begin(bool fresh, int mine)
        {
            yield return null;
            if (mine != load) yield break;
            try { Economy.Begin(fresh); } catch (Exception e) { Plugin.Warn("start", e); }
        }
    }

    // The game writes a company's number table to the save as an empty list: it makes the entries but never adds them.
    // Only this mod's own entries are put in.
    [HarmonyPatch]
    static class MemoryPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return typeof(DictionaryStringInt).GetMethods().First(m => m.Name == "op_Implicit" && m.ReturnType == typeof(DictionaryStringInt));
        }

        static void Postfix(Dictionary<string, int> __0, DictionaryStringInt __result)
        {
            try
            {
                var list = AccessTools.Field(typeof(DictionaryStringInt), "stringInt").GetValue(__result) as List<StringInt>;
                if (list == null || list.Count > 0 || __0 == null) return;
                foreach (var kv in __0) if (kv.Key.StartsWith("earthgov.")) list.Add(new StringInt { key = kv.Key, val = kv.Value });
            }
            catch (Exception e) { Plugin.Warn("memory", e); }
        }
    }

    // The market manager's own daily step: a safe place for a once-a-day call.
    [HarmonyPatch(typeof(MarketOfferManager), "ONEachDayChange")]
    static class DayPatch
    {
        static void Postfix()
        {
            if (!Economy.Ready) return;
            try { Economy.Day(); } catch (Exception e) { Plugin.Warn("day", e); }
        }
    }
}
