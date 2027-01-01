// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Launch Fuel Fix 1.0.2 - BepInEx 5 plugin for Solar Expanse. Ships only with EarthGov Economy and does not load without it:
// many players count on the base game's free fuel, and its Earth stops selling fuel after some decades.
// When you plan a mission from your home body without enough propellant in storage, the game offers to buy the rest.
// It takes the money and launches, but the fuel comes from nowhere: no offer shrinks, no seller loses fuel or gets paid,
// and it works even when the market has none (PMTabSchedule.OnClickScheduleButton only calls MoneyController.RemoveMoney).
// This goes for the ship's own propellant and for the launcher's: rockets, magnetic rails and the spin launcher burn some,
// the mass driver and the space elevator burn none.
// Now the missing fuel is bought from the sell offers on the home body, cheapest first, at their prices. The seller's stock
// goes down, the price reacts, and the planner shows what it will really cost.
// When too little is for sale:
//   Block  the mission cannot be scheduled, and the button's tooltip says how much is missing (default).
//   Allow  what is for sale is bought, and only the rest appears from nowhere at the market price, as in the base game.
// 1.0.1: needs EarthGov Economy; was part of Bug Fixes for one evening, never released there.
// 1.0.2: a ship in orbit that can fuel up there no longer brings up the game's question a second time, for $0.
// Cyclic routes are not touched: the game never lets them buy fuel, they need it in storage.
// To remove: delete the plugin. Nothing is stored in the save.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI;
using Game.UI.Windows.Elements.PlanMissionElements;
using Manager;
using ScriptableObjectScripts;

namespace LaunchFuelFix
{
    public enum Shortage { Block, Allow }

    [BepInPlugin("com.grimacester.solarexpanse.launchfuelfix", "Launch Fuel Fix", "1.0.2")]
    [BepInDependency(EarthGov)]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.launchfuelfix", EarthGov = "com.grimacester.solarexpanse.earthgov";
        internal static ManualLogSource Log;
        static ConfigEntry<bool> enabledCfg;
        static ConfigEntry<Shortage> shortage;
        static int warned;

        void Awake()
        {
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            enabledCfg = Config.Bind("General", "Enabled", true, "Fuel bought for a launch comes out of the offers on your home body's market instead of appearing from nowhere.");
            shortage = Config.Bind("General", "WhenTooLittleIsForSale", Shortage.Block,
                "Block: the mission cannot be scheduled. Allow: what is for sale is bought and the rest appears from nowhere at the market price, as in the base game.");
            var h = new Harmony(Id);
            try { h.PatchAll(typeof(Plugin).Assembly); Log.LogInfo("active"); }
            catch (Exception e) { Log.LogError("patching failed, launches buy fuel as in the base game: " + e); try { h.UnpatchSelf(); } catch { } }
        }

        internal static bool On { get { return enabledCfg != null && enabledCfg.Value; } }
        internal static bool Blocks { get { return shortage.Value == Shortage.Block; } }
        internal static void Warn(string where, Exception e) { if (warned++ < 10) Log.LogWarning(where + ": " + e); }
    }

    // What one planned mission still has to buy.
    struct Need
    {
        internal ResourceDefinition ship, launcher;
        internal double shipTons, launcherTons;
        internal bool Same { get { return ship == launcher; } }
        internal bool Any { get { return shipTons > 0 || launcherTons > 0; } }
    }

    static class Fuel
    {
        const double Grain = .001;

        // Only missions the player plans by hand from the home body can buy fuel.
        internal static bool Applies(PMMissionParameter p)
        {
            return Plugin.On && p != null && !p.Hypothetical && !p.LoadingFromSave && !p.DontCheckRemoveFuel && !PMTabSchedule.noRemoveFuel && !p.ForCyclicalMissionOrOtherNoPopup
                && p.FlyCompany != null && p.FlyCompany == MonoBehaviourSingleton<GameManager>.Instance.Player
                && p.Start != null && p.Start == p.FlyCompany.mainObjectInfo && p.StartData != null && p.CargoAll != null;
        }

        // The game checks the ship's and the launcher's fuel against the same storage separately. Here the ship is served first.
        internal static Need Missing(PMMissionParameter p)
        {
            var n = new Need { ship = p.FuelNeedToStart, launcher = p.FuelNeedToStartLV };
            n.shipTons = Math.Max(0, p.AllFuelNeedNotOnPlanet);
            n.launcherTons = Math.Max(0, p.AllFuelNeedNotOnPlanetStartLV);
            if (n.Same && p.AllFuelNeed > 0 && p.AllFuelNeedLV > 0)
            {
                bool away = p.StartHermesCase != p.Start;
                double cargo = p.CargoAll.CheckResourcesInCargo(n.ship), home = p.StartData.CheckResources(n.ship), ship = p.AllFuelNeed;
                if (away) ship = Math.Max(0, ship - Math.Max(0, p.StartHermesCase.GetObjectInfoData(p.FlyCompany).CheckResources(n.ship) - cargo));
                else home -= cargo;
                n.launcherTons = Math.Max(0, Math.Max(0, ship + p.AllFuelNeedLV - Math.Max(0, home)) - n.shipTons);
            }
            if (n.shipTons < 1e-6) n.shipTons = 0;
            if (n.launcherTons < 1e-6) n.launcherTons = 0;
            return n;
        }

        static List<Offer> Offers(PMMissionParameter p, ResourceDefinition rd)
        {
            var found = new List<Offer>();
            foreach (var o in MonoBehaviourSingleton<MarketOfferManager>.Instance.Offerts)
                if (o != null && !o.BuySell && !o.OfferDone && o.CountLeft > 0 && o.Company != null && o.Company != p.FlyCompany && o.Rd == rd && o.WhereOffer == p.Start) found.Add(o);
            if (found.Count > 1) found.Sort((a, b) => a.PricePerUnit.CompareTo(b.PricePerUnit));
            return found;
        }

        internal static double ForSale(PMMissionParameter p, ResourceDefinition rd)
        {
            double sum = 0; foreach (var o in Offers(p, rd)) sum += o.CountLeft; return sum;
        }

        internal static bool Enough(PMMissionParameter p, Need n)
        {
            if (n.Same) return !n.Any || n.shipTons + n.launcherTons <= ForSale(p, n.ship) + Grain;
            return (n.shipTons <= 0 || n.shipTons <= ForSale(p, n.ship) + Grain) && (n.launcherTons <= 0 || n.launcherTons <= ForSale(p, n.launcher) + Grain);
        }

        // Price of `tons`, after `before` tons of the cheapest offers are gone. What no offer covers counts at the market price.
        internal static double Cost(PMMissionParameter p, ResourceDefinition rd, double tons, double before)
        {
            double cost = 0;
            if (tons <= 0) return 0;
            foreach (var o in Offers(p, rd))
            {
                double left = o.CountLeft, skip = Math.Min(left, before); before -= skip;
                double take = Math.Min(left - skip, tons); tons -= take;
                cost += take * o.PricePerUnit;
                if (tons <= 0) return cost;
            }
            return cost + tons * p.Start.GetPrice(rd);
        }

        internal static double CostShip(PMMissionParameter p, Need n) { return Cost(p, n.ship, n.shipTons, 0); }
        internal static double CostLauncher(PMMissionParameter p, Need n) { return Cost(p, n.launcher, n.launcherTons, n.Same ? n.shipTons : 0); }

        // Moves the missing fuel from the market into the company's storage on the home body.
        internal static bool Buy(PMMissionParameter p, Need n)
        {
            if (n.Same) return Buy(p, n.ship, n.shipTons + n.launcherTons);
            return Buy(p, n.ship, n.shipTons) && Buy(p, n.launcher, n.launcherTons);
        }

        static bool Buy(PMMissionParameter p, ResourceDefinition rd, double tons)
        {
            if (tons <= 0) return true;
            var money = p.FlyCompany.MoneyController;
            double want = tons + Grain, left = want, paid = 0;                 // a kilogram over, so rounding never leaves the tank short
            foreach (var o in Offers(p, rd))
            {
                double take = Math.Min(left, o.CountLeft), price = take * o.PricePerUnit;
                // Offer.FullFill takes the money but delivers nothing when the balance ends below zero, and launches may use credit.
                double credit = Math.Max(0, price - money.CurrentMoney); if (credit > 0) { credit += 1; money.AddMoney(credit); }
                bool ok = o.FullFill(p.FlyCompany, take);
                if (credit > 0) money.RemoveMoney(credit);
                if (!ok) return false;
                left -= take; paid += price;
                if (left <= 0) break;
            }
            double created = 0;
            if (left > Grain * 2)
            {
                if (Plugin.Blocks) return false;
                created = left;
                double price = created * p.Start.GetPrice(rd);
                money.RemoveMoney(price); paid += price;
                p.StartData.AddResources(rd, created);
            }
            Plugin.Log.LogInfo("bought " + tons.ToString("N1") + " t of " + rd.ID + " for a launch from " + p.Start.ObjectName + ", $" + paid.ToString("N0")
                + (created > 0 ? " (" + created.ToString("N1") + " t was not for sale and appeared from nowhere)" : "") + "; still for sale " + ForSale(p, rd).ToString("N0") + " t");
            return true;
        }

        static string T(double t) { return (t < 10 ? Math.Ceiling(t * 10) / 10 : Math.Ceiling(t)).ToString("#,0.#") + " t"; }
        static string D(double t) { return (t < 10 ? Math.Floor(t * 10) / 10 : Math.Floor(t)).ToString("#,0.#") + " t"; }

        internal static string Ask(PMMissionParameter p, Need n)
        {
            var s = "Not enough fuel in storage. Buy this on the market and launch?\n";
            if (n.Same) s += Line(p, n.ship, n.shipTons + n.launcherTons);
            else s += (n.shipTons > 0 ? Line(p, n.ship, n.shipTons) : "") + (n.launcherTons > 0 ? Line(p, n.launcher, n.launcherTons) : "");
            return s + "\nCost: <color=white>$" + (CostShip(p, n) + CostLauncher(p, n)).ToString("N0") + "</color>";
        }

        static string Line(PMMissionParameter p, ResourceDefinition rd, double tons)
        {
            double sale = ForSale(p, rd);
            return "\n<color=white>" + T(tons) + "</color> of " + rd.Name + " (" + D(sale) + " for sale" + (tons > sale + Grain ? ", the rest is delivered at the market price" : "") + ")";
        }

        // Why the launch is blocked, or null.
        internal static string Why(PMMissionParameter p)
        {
            if (!Plugin.Blocks) return null;
            var n = Missing(p);
            if (!n.Any || Enough(p, n)) return null;
            string s = "";
            if (n.Same) s = Short(p, n.ship, n.shipTons + n.launcherTons);
            else s = Short(p, n.ship, n.shipTons) + Short(p, n.launcher, n.launcherTons);
            return s;
        }

        static string Short(PMMissionParameter p, ResourceDefinition rd, double tons)
        {
            double sale = ForSale(p, rd);
            return tons <= sale + Grain ? "" : "\n" + p.Start.ObjectName + " has " + D(sale) + " of " + rd.Name + " for sale. This launch needs " + T(tons) + " more than you have in storage.";
        }

        // The fuel slider went as far as the money reached.
        internal static void Cap(PMMissionParameter p, ref double max)
        {
            try
            {
                if (!Applies(p) || !Plugin.Blocks || p.SC == null) return;
                var rd = p.FuelNeedToStart;
                double have = p.StartDataCheckResources.CheckResourcesInterface(rd) + p.CargoAll.cargoFuel.cargoMass - p.CargoAll.CheckResourcesInCargo(rd);
                if (p.StartHermesCase != p.Start) have += p.StartHermesCaseDataCheckResources.CheckResourcesInterface(rd);
                double cap = Math.Max(0, have) + ForSale(p, rd);
                if (max > cap) max = cap;
            }
            catch (Exception e) { Plugin.Warn("slider", e); }
        }
    }

    [HarmonyPatch(typeof(PMMissionParameter))]
    static class PlannerPatch
    {
        [HarmonyPostfix, HarmonyPatch("get_FuelCostAllInDollar")]
        static void CostShip(PMMissionParameter __instance, ref double __result)
        {
            try { if (Fuel.Applies(__instance)) __result = Fuel.CostShip(__instance, Fuel.Missing(__instance)); } catch (Exception e) { Plugin.Warn("cost", e); }
        }

        [HarmonyPostfix, HarmonyPatch("get_FuelCostAllInDollarLV")]
        static void CostLauncher(PMMissionParameter __instance, ref double __result)
        {
            try { if (Fuel.Applies(__instance)) __result = Fuel.CostLauncher(__instance, Fuel.Missing(__instance)); } catch (Exception e) { Plugin.Warn("launcher cost", e); }
        }

        [HarmonyPostfix, HarmonyPatch("get_CanIBuyFuelOnPlanetAndHaveMony")]
        static void CanBuy(PMMissionParameter __instance, ref bool __result) { Gate(__instance, ref __result); }

        [HarmonyPostfix, HarmonyPatch("get_CanIBuyFuelForLVOnPlanetAndHaveMony")]
        static void CanBuyLauncher(PMMissionParameter __instance, ref bool __result) { Gate(__instance, ref __result); }

        static void Gate(PMMissionParameter p, ref bool ok)
        {
            try { if (ok && Plugin.On && Plugin.Blocks && Fuel.Applies(p) && !Fuel.Enough(p, Fuel.Missing(p))) ok = false; } catch (Exception e) { Plugin.Warn("offers", e); }
        }

        [HarmonyPostfix, HarmonyPatch("CheckCanRemoveFuel")]
        static void Check(PMMissionParameter __instance, ref bool __result, ref bool ___removeFuelOkSC, ref bool ___removeFuelOkLV)
        {
            try
            {
                if (!__result || !Plugin.On || !Plugin.Blocks || !Fuel.Applies(__instance)) return;
                var n = Fuel.Missing(__instance);
                if (Fuel.Enough(__instance, n)) return;
                __result = false;
                if (n.shipTons > 0) ___removeFuelOkSC = false;
                if (n.launcherTons > 0) ___removeFuelOkLV = false;
            }
            catch (Exception e) { Plugin.Warn("check", e); }
        }

        [HarmonyPostfix, HarmonyPatch("MaxValueSliderFuel", new[] { typeof(bool) }, new[] { ArgumentType.Ref })]
        static void Max1(PMMissionParameter __instance, ref double __result) { Fuel.Cap(__instance, ref __result); }

        [HarmonyPostfix, HarmonyPatch("MaxValueSliderFuel2")]
        static void Max2(PMMissionParameter __instance, ref double __result) { Fuel.Cap(__instance, ref __result); }

        [HarmonyPostfix, HarmonyPatch("MaxValueSliderFuelToCalculateLoadLimit2")]
        static void Max3(PMMissionParameter __instance, ref double __result) { Fuel.Cap(__instance, ref __result); }
    }

    // The schedule button. The game's "buy the fuel?" popup keeps its place, but Yes now buys on the market and presses the
    // button again: the fuel is in storage by then, so the game takes all of it from there.
    [HarmonyPatch(typeof(PMTabSchedule), "OnClickScheduleButton", new[] { typeof(bool), typeof(bool) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]
    static class ButtonPatch
    {
        internal static PMTabSchedule Tab;
        static void Prefix(PMTabSchedule __instance, bool justCheckCanCreatedFly) { Tab = justCheckCanCreatedFly ? null : __instance; }
        static void Finalizer() { Tab = null; }
    }

    [HarmonyPatch(typeof(UIManager), "ShowPopUP", new[] { typeof(string), typeof(Action), typeof(Action), typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool),
        typeof(string), typeof(Action), typeof(bool), typeof(string), typeof(string), typeof(string), typeof(string) })]
    static class PopupPatch
    {
        static readonly MethodInfo click = AccessTools.Method(typeof(PMTabSchedule), "OnClickScheduleButton", new[] { typeof(bool), typeof(bool).MakeByRefType() });

        // The button can also bring up a contract's warning; only the fuel question carries a price.
        static bool AsksForFuel(Action a)
        {
            var t = a == null || a.Target == null ? null : a.Target.GetType();
            if (t == null) return false;
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (f.Name == "FuelCostAllInDollar" || f.Name == "fuelNeedRemoveCostLvReduceOffMonySpend") return true;
            return false;
        }

        static bool Prefix(ref string text, ref Action onOK)
        {
            var tab = ButtonPatch.Tab;
            if (tab == null || !AsksForFuel(onOK)) return true;
            try
            {
                var p = tab.PlanMissionWindow.PMMissionParameter;
                if (!Fuel.Applies(p)) return true;
                var n = Fuel.Missing(p);
                if (!n.Any)
                {
                    // Nothing to buy: the game sets the fuel on the ground aside for the ship first, although the ship can use what is in orbit,
                    // and then finds too little for the launcher. Its own Yes takes the fuel from the right places.
                    ButtonPatch.Tab = null;
                    onOK();
                    return false;
                }
                text = Fuel.Ask(p, n);
                onOK = () => Yes(tab, p);
            }
            catch (Exception e) { Plugin.Warn("popup", e); }
            return true;
        }

        static void Yes(PMTabSchedule tab, PMMissionParameter p)
        {
            try
            {
                var n = Fuel.Missing(p);
                if (Plugin.Blocks && !Fuel.Enough(p, n)) { Plugin.Log.LogWarning("the fuel is no longer for sale, not launching"); return; }
                if (!Fuel.Buy(p, n)) { Plugin.Log.LogWarning("the purchase did not go through, not launching; what was bought is in storage"); return; }
                click.Invoke(tab, new object[] { false, false });
            }
            catch (Exception e) { Plugin.Warn("purchase", e); }
        }
    }

    [HarmonyPatch(typeof(PMTabSchedule), "GetTextToltip")]
    static class TooltipPatch
    {
        static void Postfix(PMMissionParameter __0, ref string __result)
        {
            try { if (Fuel.Applies(__0)) { var why = Fuel.Why(__0); if (why != null) __result += "\n" + why; } } catch (Exception e) { Plugin.Warn("tooltip", e); }
        }
    }
}
