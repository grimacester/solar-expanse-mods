// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Shortage Warning
// The game only tells you that supplies or reactor fuel are gone once they are gone, when a new shipment is years away.
// Once a month this looks at every planet, moon, asteroid and station you own and puts a notice in the game's own
// list when supplies, or the fuel of a running power plant, will run out within a year at the current rate.
// Fuels are read from the power plants' own data, so plants added by other mods or game updates are covered too.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Data.ScriptableObject;
using Extensions;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;

namespace ShortageWarning
{
    [BepInPlugin("com.grimacester.solarexpanse.shortagewarning", "Shortage Warning", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled, Supplies, Fuel;
        internal static ConfigEntry<int> WarnDays;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Turn the mod on or off.");
            WarnDays = Config.Bind("General", "WarnDays", 365, "Warn when something will run out within this many days.");
            Supplies = Config.Bind("General", "Supplies", true, "Warn about supplies for the people living there.");
            Fuel = Config.Bind("General", "PowerPlantFuel", true, "Warn about the fuel of running power plants (fissiles, helium-3 and whatever else a plant burns).");
            try
            {
                new Harmony("com.grimacester.solarexpanse.shortagewarning").Patch(
                    AccessTools.Method(typeof(TimeController), "SetupFutureReferenceTimestamps"),
                    postfix: new HarmonyMethod(typeof(Check), nameof(Check.Hook)));
                Log.LogInfo("Shortage Warning active: checks once a game month, warns " + WarnDays.Value + " days ahead");
            }
            catch (Exception e) { Log.LogError("hook not found (game updated?), no warnings: " + e.Message); }
        }
    }

    static class Check
    {
        const string SupplyId = "id_resource_supply";
        // A shortage already announced is announced again only after the outlook has recovered to this many times WarnDays.
        const double Recovered = 1.5;

        static readonly HashSet<string> warned = new HashSet<string>();
        static readonly Dictionary<ResourceDefinition, double> fullUse = new Dictionary<ResourceDefinition, double>();
        static readonly Dictionary<ResourceDefinition, double> net = new Dictionary<ResourceDefinition, double>();
        static readonly System.Reflection.FieldInfo noteText = AccessTools.Field(typeof(NotificationData), "notification");
        static readonly System.Reflection.FieldInfo savedNotes = AccessTools.Field(typeof(NotificationManager), "notificationsDataSave");
        static int errors, reports;

        // Runs when a game starts and on every load: the shortages announced before belong to another point in time.
        internal static void Hook(TimeController __instance)
        {
            warned.Clear();
            reports = 0;
            __instance.onEachMonthChange -= OnMonth;
            __instance.onEachMonthChange += OnMonth;
        }

        static void Warn(string where, Exception e) { if (errors++ < 5) Plugin.Log.LogWarning(where + ": " + e); }

        static void OnMonth(double _)
        {
            if (!Plugin.Enabled.Value) return;
            try
            {
                var player = MonoBehaviourSingleton<GameManager>.Instance.Player;
                if (player == null) return;
                int places = 0, checkedStocks = 0;
                double soonest = double.PositiveInfinity;
                string soonestText = "";
                foreach (var oi in new List<ObjectInfo>(MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos))
                {
                    try
                    {
                        if (oi == null || oi.IsInGameDestroy || oi.IsUseInSpaceElevator) continue;
                        var d = oi.GetObjectInfoData(player);
                        if (d == null || d.ObjectInfo != oi || d.ListFacility == null) continue;
                        if (d.ListFacility.Count == 0 && (d.CrewResource == null || d.CrewResource.Value < 1)) continue;
                        places++;
                        Place(oi, d, ref checkedStocks, ref soonest, ref soonestText);
                    }
                    catch (Exception e) { Warn("place skipped", e); }
                }
                if (reports++ < 3)
                    Plugin.Log.LogInfo("Monthly check: " + places + " places, " + checkedStocks + " stocks in use, " +
                        (double.IsInfinity(soonest) ? "none running out" : "first to run out: " + soonestText));
            }
            catch (Exception e) { Warn("monthly check", e); }
        }

        static void Place(ObjectInfo oi, ObjectInfoData d, ref int stocks, ref double soonest, ref string soonestText)
        {
            fullUse.Clear();
            net.Clear();
            // What the buildings here made and used on the last day. Shipments are not part of it.
            foreach (var f in d.ListFacility)
            {
                if (f == null || f.facilityDescriptor == null || f.Enabled <= 0 || !f.ValidCanAddFacility) continue;
                var balance = f.GetResourceBalance(false);
                if (balance != null)
                    foreach (var kv in balance.Select(MyExtensions.ResourceStorageType.Storage))
                        if (kv.Key != null) Add(net, kv.Key, kv.Value);

                var plant = f.facilityDescriptor.energyProductionData;
                if (!Plugin.Fuel.Value || plant == null || plant.input == null || plant.energyProduction <= 0) continue;
                foreach (var i in plant.input)
                    if (i != null && i.resource != null && i.ratePerDay > 0)
                        Add(fullUse, i.resource, i.ratePerDay * f.Enabled * f.HabitabilityEfficiencyMultiplier);
            }

            foreach (var fuel in fullUse)
            {
                if (fuel.Value <= 0 || d.FastGetResource(fuel.Key) == null) continue;
                double stock = d.CheckResources(fuel.Key), change;
                net.TryGetValue(fuel.Key, out change);
                // A plant on its last ton burns only what is there, which would look like a steady stock.
                bool empty = stock < fuel.Value && change <= 0;
                Judge(oi, fuel.Key, empty ? 0 : stock, empty ? -fuel.Value : change, false, ref stocks, ref soonest, ref soonestText);
            }

            if (!Plugin.Supplies.Value) return;
            double eaten = d.GetSupplyDemandPerDay();
            if (eaten <= 0) return;
            var supply = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResourceDefinitions.GetByID(SupplyId);
            if (supply == null) return;
            double made;
            net.TryGetValue(supply, out made);
            Judge(oi, supply, d.CheckResources(supply), made - eaten, true, ref stocks, ref soonest, ref soonestText);
        }

        static void Add(Dictionary<ResourceDefinition, double> to, ResourceDefinition rd, double amount)
        {
            double had;
            to.TryGetValue(rd, out had);
            to[rd] = had + amount;
        }

        static void Judge(ObjectInfo oi, ResourceDefinition rd, double stock, double change, bool supplies, ref int stocks, ref double soonest, ref string soonestText)
        {
            stocks++;
            double days = change < -1e-9 ? Math.Max(0, stock) / -change : double.PositiveInfinity;
            if (days < soonest) { soonest = days; soonestText = rd.Name + " at " + oi.ObjectName + " in " + days.ToString("0", CultureInfo.InvariantCulture) + " days"; }
            string key = oi.id + "|" + rd.ID;
            if (days > Plugin.WarnDays.Value)
            {
                if (days > Plugin.WarnDays.Value * Recovered) warned.Remove(key);
                return;
            }
            if (!warned.Add(key)) return;
            Show(oi, rd, stock, change, days, supplies);
        }

        static void Show(ObjectInfo oi, ResourceDefinition rd, double stock, double change, double days, bool supplies)
        {
            // The game's own icons and sounds: "no supplies for the workers" and "power plant shut down".
            var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
            var src = nm.GetNotification(supplies ? ENotificationActionAfterClick.ProductionStalledDueToLackOfLifeSupport : ENotificationActionAfterClick.EnergyFacilityShutDown);
            if (src == null || noteText == null) return;
            var note = UnityEngine.Object.Instantiate(src);
            noteText.SetValue(note, days < 1
                ? "{0}: out of {1}" + (supplies ? "" : " for power")
                : "{0}: {1}" + (supplies ? "" : " for power") + " will run out in {2} ({3} t left, -{4} t a day)");
            note.addExtraText = false;

            // The game saves notices by type only, so after a load ours would come back with the original's text. Keep it out of the save.
            IList saved = null;
            try { var s = savedNotes == null ? null : savedNotes.GetValue(nm); if (s != null) saved = AccessTools.Field(s.GetType(), "listNotification").GetValue(s) as IList; }
            catch (Exception e) { Warn("notice list", e); }
            int before = saved == null ? 0 : saved.Count;
            nm.ShowNotification(note, MonoBehaviourSingleton<GameManager>.Instance.Player, oi, () => oi.MyOnMouseUpAsButton2(false, false),
                new object[] { oi.ObjectNameHighLight, rd.Name, Span(days), Num(stock), Num(-change) });
            if (saved != null && saved.Count == before + 1) saved.RemoveAt(before);
            Plugin.Log.LogInfo("Warned: " + rd.Name + " at " + oi.ObjectName + ", " + Num(stock) + " t left, -" + Num(-change) + " t a day, " + days.ToString("0", CultureInfo.InvariantCulture) + " days");
        }

        static string Span(double days)
        {
            if (days < 45) { int n = Math.Max(1, (int)Math.Round(days)); return n + (n == 1 ? " day" : " days"); }
            if (days < 700) return Math.Round(days / 30.44) + " months";
            return (days / 365.25).ToString("0.#", CultureInfo.InvariantCulture) + " years";
        }

        static string Num(double v) { return v.ToString(v >= 100 ? "#,0" : v >= 1 ? "0.#" : "0.###", CultureInfo.InvariantCulture); }
    }
}
