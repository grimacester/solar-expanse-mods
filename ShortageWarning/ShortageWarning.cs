// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Shortage Warning
// The game only tells you that supplies or reactor fuel are gone once they are gone, when a new shipment is years away.
// Every ten days (and right after loading) this looks at every planet, moon, asteroid and station you own and puts a notice in the game's own
// list when supplies, or the fuel of a running power plant, will run out within a year at the current rate.
// Places that come close are then followed day by day with an average of the last 30 days, so one odd day neither
// triggers nor hides a warning. Fuels are read from the power plants' own data, so plants added by other mods or game updates are covered too.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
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
    [BepInPlugin("com.grimacester.solarexpanse.shortagewarning", "Shortage Warning", "1.1.1")]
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
                Log.LogInfo("Shortage Warning active: checks every place every ten days, warns " + WarnDays.Value + " days ahead");
            }
            catch (Exception e) { Log.LogError("hook not found (game updated?), no warnings: " + e.Message); }
        }
    }

    static class Check
    {
        const string SupplyId = "id_resource_supply";
        // Places within this many times WarnDays are followed daily. A shortage already announced is announced again
        // only after the outlook has been better than this.
        const double Near = 1.5;
        const int AverageDays = 30, MinDays = 10;
        // With less than UrgentDays left there is no time for an average: the second day in a row that says so is enough.
        const int UrgentDays = 15, ScanDays = 10;

        // One stock in use at one place, as it is today.
        struct Need { public ResourceDefinition Rd; public bool Supplies; public double Stock, Change; }

        // One stock followed day by day.
        class Watch { public ObjectInfo Oi; public ResourceDefinition Rd; public bool Supplies, Warned; public double Stock, Average; public int Days; }

        static readonly Dictionary<string, Watch> watched = new Dictionary<string, Watch>();
        static readonly List<string> keys = new List<string>();
        static readonly List<Need> needs = new List<Need>();
        static readonly Dictionary<ResourceDefinition, double> fullUse = new Dictionary<ResourceDefinition, double>();
        static readonly Dictionary<ResourceDefinition, double> net = new Dictionary<ResourceDefinition, double>();
        static readonly System.Reflection.FieldInfo noteText = AccessTools.Field(typeof(NotificationData), "notification");
        static readonly System.Reflection.FieldInfo savedNotes = AccessTools.Field(typeof(NotificationManager), "notificationsDataSave");
        static int errors, reports, nextScanIn;

        // Runs when a game starts and on every load: what was announced before belongs to another point in time.
        internal static void Hook(TimeController __instance)
        {
            watched.Clear();
            reports = 0;
            nextScanIn = 2;
            __instance.onEachDayChange -= OnDay;
            __instance.onEachDayChange += OnDay;
        }

        static void Warn(string where, Exception e) { if (errors++ < 5) Plugin.Log.LogWarning(where + ": " + e); }

        static void OnDay(double _)
        {
            if (!Plugin.Enabled.Value) return;
            if (--nextScanIn <= 0) { nextScanIn = ScanDays; Scan(); }
            if (watched.Count > 0) Follow();
        }

        static string Key(ObjectInfo oi, ResourceDefinition rd) { return oi.id + "|" + rd.ID; }

        static double DaysLeft(double stock, double change) { return change < -1e-9 ? Math.Max(0, stock) / -change : double.PositiveInfinity; }

        // Every place the player owns: which stocks are close enough to follow?
        static void Scan()
        {
            try
            {
                var player = MonoBehaviourSingleton<GameManager>.Instance.Player;
                if (player == null) return;
                var clock = Stopwatch.StartNew();
                int places = 0, stocks = 0;
                double soonest = double.PositiveInfinity;
                string soonestText = "";
                foreach (var oi in new List<ObjectInfo>(MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos))
                {
                    try
                    {
                        if (!Measure(oi, player)) continue;
                        places++;
                        foreach (var n in needs)
                        {
                            stocks++;
                            double days = DaysLeft(n.Stock, n.Change);
                            if (days < soonest) { soonest = days; soonestText = Plain(n.Rd) + " at " + oi.ObjectName + " in " + Whole(days) + " days"; }
                            if (days <= Plugin.WarnDays.Value * Near && !watched.ContainsKey(Key(oi, n.Rd)))
                                watched[Key(oi, n.Rd)] = new Watch { Oi = oi, Rd = n.Rd, Supplies = n.Supplies };
                        }
                    }
                    catch (Exception e) { Warn("place skipped", e); }
                }
                if (reports++ < 4)
                    Plugin.Log.LogInfo("Check: " + places + " places, " + stocks + " stocks in use, " + watched.Count + " followed daily, " +
                        (double.IsInfinity(soonest) ? "none running out" : "first to run out: " + soonestText) +
                        " (" + clock.Elapsed.TotalMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + " ms)");
            }
            catch (Exception e) { Warn("check", e); }
        }

        // The few stocks that are close: average the daily change and warn when that average says WarnDays or less.
        static void Follow()
        {
            try
            {
                var player = MonoBehaviourSingleton<GameManager>.Instance.Player;
                keys.Clear();
                keys.AddRange(watched.Keys);
                foreach (var key in keys)
                {
                    var w = watched[key];
                    try
                    {
                        if (!Measure(w.Oi, player)) { watched.Remove(key); continue; }
                        double change = 0; // nothing uses it today
                        foreach (var n in needs)
                            if (n.Rd == w.Rd) { change = n.Change; w.Stock = n.Stock; }
                        w.Days++;
                        w.Average += (change - w.Average) / Math.Min(w.Days, AverageDays);
                        double days = DaysLeft(w.Stock, w.Average);
                        if (w.Days < MinDays && (w.Days < 2 || days > UrgentDays || DaysLeft(w.Stock, change) > UrgentDays)) continue;
                        if (days > Plugin.WarnDays.Value * Near) { watched.Remove(key); continue; }
                        if (w.Warned || days > Plugin.WarnDays.Value) continue;
                        w.Warned = true;
                        Show(w.Oi, w.Rd, w.Stock, w.Average, days, w.Supplies);
                    }
                    catch (Exception e) { watched.Remove(key); Warn("stock skipped", e); }
                }
            }
            catch (Exception e) { Warn("daily check", e); }
        }

        // Fills "needs" with the stocks people and power plants use at this place. False if the player has nothing here.
        static bool Measure(ObjectInfo oi, Company player)
        {
            needs.Clear();
            if (oi == null || oi.IsInGameDestroy || oi.IsUseInSpaceElevator) return false;
            var d = oi.GetObjectInfoData(player);
            if (d == null || d.ObjectInfo != oi || d.ListFacility == null) return false;
            if (d.ListFacility.Count == 0 && (d.CrewResource == null || d.CrewResource.Value < 1)) return false;
            fullUse.Clear();
            net.Clear();
            // What each building made and used on the last day, per full day. Shipments are not part of it. The game's own
            // in/out numbers are not used: they count people's use per clock tick, and ticks are not all one day long.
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
                needs.Add(new Need { Rd = fuel.Key, Stock = empty ? 0 : stock, Change = empty ? -fuel.Value : change });
            }

            double eaten = Plugin.Supplies.Value ? d.GetSupplyDemandPerDay() : 0;
            if (eaten <= 0) return true;
            var supply = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResourceDefinitions.GetByID(SupplyId);
            if (supply == null) return true;
            double made;
            net.TryGetValue(supply, out made);
            needs.Add(new Need { Rd = supply, Supplies = true, Stock = d.CheckResources(supply), Change = made - eaten });
            return true;
        }

        static void Add(Dictionary<ResourceDefinition, double> to, ResourceDefinition rd, double amount)
        {
            double had;
            to.TryGetValue(rd, out had);
            to[rd] = had + amount;
        }

        // Resource names carry size and font tags meant for tooltips.
        static string Plain(ResourceDefinition rd) { return Regex.Replace(rd.Name, "<[^>]*>", ""); }

        static string Whole(double v) { return v.ToString("0", CultureInfo.InvariantCulture); }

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
                new object[] { oi.ObjectNameHighLight, Plain(rd), Span(days), Num(stock), Num(-change) });
            if (saved != null && saved.Count == before + 1) saved.RemoveAt(before);
            Plugin.Log.LogInfo("Warned: " + Plain(rd) + " at " + oi.ObjectName + ", " + Num(stock) + " t left, -" + Num(-change) + " t a day, " + Whole(days) + " days");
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
