// No Queue Popup 1.2.0: construction queue skip-ahead.
// Game (build 27091798): ObjectInfoData.OnEachDayUpdate calls AddToProductionFromQuery(true) once a day, and that
// method only looks at listProductionQuery[0]: it builds the largest k <= countToBuild it can pay for (HaveResources
// on price x k), else returns. So a waiting head item blocks every item behind it.
// Here, after the game's daily try, the queue is walked in order. Each item that cannot start holds back the
// cost of one unit (cfg ReserveWholeOrder: its whole order) from the stock seen by the items behind it; the first
// later item that fits in what is left is moved to the front, the game's own method builds it (so prices, bonuses,
// 3D models and the not-yet-paid entry are handled by the game), and the item goes back to its place if part of
// it is still queued. While that call runs, HaveResources for this body answers against stock minus the held-back
// amounts, so the game cannot take what an earlier item is waiting for. Player company only.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Data.ScriptableObject;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Game.UI.Windows.Elements.ObjectInfoElements;
using ScriptableObjectScripts;

namespace NoQueuePopup
{
    static class QueueSkipAhead
    {
        static ManualLogSource Log;
        static ConfigEntry<bool> enabled, reserveWhole, tooltip;
        static ConfigEntry<int> maxStarts;
        static bool inSkip;
        static ObjectInfoData skipData;
        static Dictionary<ResourceDefinition, double> skipHeld;
        static int startLogs, failLogs;
        static FieldInfo fCompany, fObjectInfo, fRowValue, fFacility;
        static MethodInfo mRowType;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            Log = log;
            enabled = cfg.Bind("Queue", "SkipAhead", true, "A queued building whose resources are on hand starts even when items ahead of it are still waiting for theirs.");
            reserveWhole = cfg.Bind("Queue", "ReserveWholeOrder", false, "false: each waiting item holds back what ONE unit of it costs from the items behind it. true: it holds back its whole remaining order.");
            maxStarts = cfg.Bind("Queue", "MaxStartsPerDay", 10, "Most queued items started ahead of their turn per body per day.");
            tooltip = cfg.Bind("Queue", "TooltipLine", true, "Add a line to a waiting item's tooltip when its resources are on hand (starts next day, or held for an earlier item).");
            int ok = 0;
            try
            {
                fCompany = AccessTools.Field(typeof(ObjectInfoData), "company");
                fObjectInfo = AccessTools.Field(typeof(ObjectInfoData), "objectInfo");
                fRowValue = AccessTools.Field(typeof(RowResourcesData), "value");
                mRowType = AccessTools.PropertyGetter(typeof(RowResourcesData), "ResourcesType");
                fFacility = AccessTools.Field(typeof(UIRowFacility), "facility");
                var daily = AccessTools.Method(typeof(ObjectInfoData), "AddToProductionFromQuery", new[] { typeof(bool) });
                if (daily != null) { h.Patch(daily, postfix: new HarmonyMethod(typeof(QueueSkipAhead), "DailyPost")); ok++; }
                var have = AccessTools.Method(typeof(ObjectInfoData), "HaveResources", new[] { typeof(ResourcePrice) });
                if (have != null) { h.Patch(have, prefix: new HarmonyMethod(typeof(QueueSkipAhead), "HavePre")); ok++; }
                var tip = AccessTools.Method(typeof(UIRowFacility), "GetTooltip");
                if (tip != null) { h.Patch(tip, postfix: new HarmonyMethod(typeof(QueueSkipAhead), "TipPost")); ok++; }
                var shipTip = AccessTools.Method(typeof(UIRowRocket), "GetTooltip");
                if (shipTip != null) { h.Patch(shipTip, postfix: new HarmonyMethod(typeof(QueueSkipAhead), "ShipTipPost")); ok++; }
            }
            catch (Exception e) { Log.LogError("Queue skip-ahead failed to hook: " + e); }
            if (fCompany == null || fObjectInfo == null || fRowValue == null || mRowType == null) Log.LogWarning("Queue skip-ahead: a game field was not found (game updated?)");
            Log.LogInfo(string.Format("Queue skip-ahead: {0}/4 hooks; enabled {1}, waiting items hold back {2}", ok, enabled.Value, reserveWhole.Value ? "their whole order" : "one unit"));
        }

        static T As<T>(object o, T sample) where T : class { return o as T; }

        static object Player() { return MonoBehaviourSingleton<Manager.GameManager>.Instance.Player; }

        static bool IsPlayer(ObjectInfoData d)
        {
            try { return d != null && ReferenceEquals(fCompany.GetValue(d), Player()); } catch { return false; }
        }

        // Cost of one unit, as the game works it out in AddToProductionFromQuery. null = unknown type.
        static ResourcePrice UnitPrice(ObjectInfoData d, MyIDScriptableObjectProductionItemCountToBuild q)
        {
            var player = MonoBehaviourSingleton<Manager.GameManager>.Instance.Player;
            var p = q.MyIDScriptableObjectProductionItem;
            if (p is SpacecraftType sc)
            {
                ResourcePrice b = sc.PriceBase;
                var hull = sc.Hull;
                if (hull.HasValue) b = hull.Value.Price;
                if (b == null) return null;
                var sp = b * (double)player.BonusController.GetBonus(EBonus.BuildCost, sc, null);
                sp.CeilToInt();
                return sp;
            }
            if (p is LaunchVehicleType lv)
            {
                var company = As(fCompany.GetValue(d), player);
                if (lv.PriceBase == null || company == null) return null;
                var lp = lv.PriceBase * (double)company.BonusController.GetBonus(EBonus.BuildCost, lv, null);
                lp.CeilToInt();
                return lp;
            }
            if (p is FacilityBaseDescriptor fd)
                return fd.Price == null ? null : fd.Price * (double)player.BonusController.GetBonus(EBonus.BuildCost, fd, fObjectInfo.GetValue(d));
            return null;
        }

        static string ItemName(MyIDScriptableObjectProductionItemCountToBuild q)
        {
            try
            {
                var p = q.MyIDScriptableObjectProductionItem;
                if (p is FacilityBaseDescriptor fd) return (fd.Name ?? fd.ID).ToUpperInvariant();
                if (p is SpacecraftType sc) return sc.NameRocketType.ToUpperInvariant();
                if (p is LaunchVehicleType lv) return lv.Name.ToUpperInvariant();
                return p == null ? "?" : p.ID;
            }
            catch { return "?"; }
        }

        // Best stock row per resource (the game's HaveResources accepts any one row that covers the price).
        internal static Dictionary<ResourceDefinition, double> Stock(ObjectInfoData d)
        {
            var s = new Dictionary<ResourceDefinition, double>();
            var rows = d.ListRowResourcesData;
            if (rows == null) return s;
            foreach (var r in rows)
            {
                if (r == null) continue;
                var def = mRowType.Invoke(r, null) as ResourceDefinition;
                if (def == null) continue;
                double v = Convert.ToDouble(fRowValue.GetValue(r));
                if (!s.TryGetValue(def, out double old) || v > old) s[def] = v;
            }
            return s;
        }

        // Same test as RowResourcesData.HaveResources (value - price > -1e-7), on stock minus what is held back.
        static bool Fits(Dictionary<ResourceDefinition, double> stock, Dictionary<ResourceDefinition, double> held, ResourcePrice price, out ResourceDefinition shortOf)
        {
            shortOf = null;
            foreach (var one in price.ListResources)
            {
                var def = one.ResourceDefinition;
                if (def == null) continue;
                if (!stock.TryGetValue(def, out double have)) { shortOf = def; return false; }
                held.TryGetValue(def, out double h);
                if (have - h - one.Price <= -1e-7) { shortOf = def; return false; }
            }
            return true;
        }

        static void Hold(Dictionary<ResourceDefinition, double> held, Dictionary<ResourceDefinition, MyIDScriptableObjectProductionItemCountToBuild> by,
            ResourcePrice price, MyIDScriptableObjectProductionItemCountToBuild q)
        {
            double n = reserveWhole.Value ? Math.Max(1, q.countToBuild) : 1;
            foreach (var one in price.ListResources)
            {
                var def = one.ResourceDefinition;
                if (def == null || one.Price <= 0) continue;
                held.TryGetValue(def, out double h);
                held[def] = h + one.Price * n;
                if (!by.ContainsKey(def)) by[def] = q;
            }
        }

        // Walk the queue in order. Returns the index of the first item that fits (or -1); held = what the items
        // before it hold back. stop = index (exclusive) to walk to, for the tooltip.
        static int Walk(ObjectInfoData d, List<MyIDScriptableObjectProductionItemCountToBuild> q, int stop,
            out Dictionary<ResourceDefinition, double> held, out Dictionary<ResourceDefinition, MyIDScriptableObjectProductionItemCountToBuild> by,
            Dictionary<ResourceDefinition, double> stock, HashSet<MyIDScriptableObjectProductionItemCountToBuild> skip = null)
        {
            held = new Dictionary<ResourceDefinition, double>();
            by = new Dictionary<ResourceDefinition, MyIDScriptableObjectProductionItemCountToBuild>();
            for (int i = 0; i < q.Count && i < stop; i++)
            {
                var item = q[i];
                if (item == null || item.countToBuild <= 0) continue;
                var price = UnitPrice(d, item);
                if (price == null) return -2; // unknown item: keep the game's strict order from here
                if (stop == int.MaxValue && (skip == null || !skip.Contains(item)) && Fits(stock, held, price, out _)) return i;
                Hold(held, by, price, item);
            }
            return -1;
        }

        static void DailyPost(ObjectInfoData __instance, bool __0)
        {
            if (inSkip || !enabled.Value) return;
            try
            {
                var q = __instance.ListProductionQuery;
                if (q == null || q.Count == 0 || !IsPlayer(__instance)) return;
                HashSet<MyIDScriptableObjectProductionItemCountToBuild> failed = null;
                for (int n = 0; n < maxStarts.Value; n++)
                {
                    int idx = Walk(__instance, q, int.MaxValue, out var held, out var by, Stock(__instance), failed);
                    if (idx < 0) return;
                    var item = q[idx];
                    var head = q[0];
                    int before = item.countToBuild;
                    if (idx > 0) { q.RemoveAt(idx); q.Insert(0, item); }
                    inSkip = true; skipData = __instance; skipHeld = held;
                    try { __instance.AddToProductionFromQuery(__0); }
                    finally { inSkip = false; skipData = null; skipHeld = null; }
                    int pos = q.IndexOf(item);
                    if (pos >= 0 && idx > 0) { q.RemoveAt(pos); q.Insert(Math.Min(idx, q.Count), item); }
                    int built = before - (pos >= 0 ? item.countToBuild : 0);
                    if (built <= 0)
                    {
                        // Our cost estimate and the game's disagree (rounding?): treat it as waiting for today.
                        if (failLogs++ < 20) Log.LogWarning("Queue skip-ahead at " + BodyName(__instance) + ": " + ItemName(item) + " looked affordable but the game did not start it; treated as waiting today");
                        (failed = failed ?? new HashSet<MyIDScriptableObjectProductionItemCountToBuild>()).Add(item);
                        continue;
                    }
                    if (idx > 0 && startLogs++ < 200)
                        Log.LogInfo(string.Format("Construction queue at {0}: started {1} x {2} (queue place {3}) ahead of {4}, which is waiting for resources",
                            BodyName(__instance), built, ItemName(item), idx + 1, ItemName(head)));
                }
            }
            catch (Exception e) { inSkip = false; if (failLogs++ < 20) Log.LogWarning("Queue skip-ahead failed: " + e.Message); }
        }

        static bool HavePre(ObjectInfoData __instance, ResourcePrice __0, ref bool __result)
        {
            if (!inSkip || !ReferenceEquals(__instance, skipData) || skipHeld == null || __0 == null) return true;
            try { __result = Fits(Stock(__instance), skipHeld, __0, out _); return false; }
            catch { return true; }
        }

        static string BodyName(ObjectInfoData d)
        {
            try { var o = fObjectInfo.GetValue(d) as Game.Info.ObjectInfo; return o == null ? "?" : o.ObjectName; } catch { return "?"; }
        }

        internal static string ResName(ResourceDefinition def)
        {
            try { return def.Name; } catch { return def == null ? "?" : def.ToString(); }
        }

        const string ResFormat = "<nobr><link=\"ResourceDefinition:{2}\">{0} <sprite index={1} color=white></link></nobr>";
        static FieldInfo fBuildCost;

        // Copy of price x n with each resource set by f(def, amount); money left out. null when all zero.
        static ResourcePrice Derive(ResourcePrice unit, double n, Func<ResourceDefinition, double, double> f)
        {
            var p = unit * n;
            bool any = false;
            foreach (var one in p.ListResources)
            {
                double v = one.ResourceDefinition == null ? 0 : Math.Max(0, f(one.ResourceDefinition, one.Price));
                one.Price = v;
                if (v > 1e-7) any = true;
            }
            try { (fBuildCost = fBuildCost ?? AccessTools.Field(typeof(ResourcePrice), "buildCost"))?.SetValue(p, 0d); } catch { }
            return any ? p : null;
        }

        static string Fmt(ResourcePrice p) { try { return p.ToStringTranslation("  ", ResFormat, true); } catch { return ""; } }

        // "Needs for 3: ..." / "Missing here: ..." / "On MERCURY: ..." (the surface below an orbit or captured moon, the low orbit, the stations).
        static string NeedsText(ObjectInfoData d, MyIDScriptableObjectProductionItemCountToBuild item, ResourcePrice unit, Dictionary<ResourceDefinition, double> stock, bool shortList)
        {
            int n = Math.Max(1, item.countToBuild);
            var lines = new List<string>();
            var all = Derive(unit, n, (def, v) => v);
            if (all != null) lines.Add("Needs" + (n > 1 ? " for " + n : "") + ": " + Fmt(all));
            Func<ResourceDefinition, double, double> missing = (def, v) => stock.TryGetValue(def, out double h) ? v - h : v;
            var miss = Derive(unit, n, missing);
            if (miss == null) return lines.Count == 0 ? null : "<color=#FFD24D>" + string.Join(Environment.NewLine, lines) + "</color>";
            if (shortList) return "<color=#FFD24D>" + string.Join(Environment.NewLine, lines) + "</color>"; // Moon Freight lists what is missing and where
            lines.Add("Missing here: " + Fmt(miss));
            if (n > 1)
            {
                var miss1 = Derive(unit, 1, missing);
                if (miss1 == null) lines.Add("Enough here to start part of the order");
            }
            try
            {
                var oi = fObjectInfo.GetValue(d) as Game.Info.ObjectInfo;
                var others = new List<Game.Info.ObjectInfo>();
                if (oi != null)
                {
                    if ((int)oi.objectTypes == 4 || oi.AsteroidFromPush) others.Add(oi.parentObjectInfo);
                    if (StationDelivery.Enabled) others.AddRange(StationDelivery.Sources(oi));
                    if (others.Count == 0 && oi.LowOrbitCustom != null) others.Add(oi.LowOrbitCustom.GetObjectInfo());
                }
                for (int i = 0; i < others.Count; i++)
                {
                    var other = others[i];
                    var od = other == null ? null : other.GetObjectInfoData(As(fCompany.GetValue(d), MonoBehaviourSingleton<Manager.GameManager>.Instance.Player));
                    if (od == null) continue;
                    var os = Stock(od);
                    var there = Derive(unit, n, (def, v) => Math.Min(missing(def, v), os.TryGetValue(def, out double h) ? h : 0));
                    if (there == null && i > 0) continue; // stations are listed only when they have some of it
                    lines.Add("On " + other.ObjectName + ": " + (there == null ? "none of it" : Fmt(there)));
                }
            }
            catch { }
            return "<color=#FFD24D>" + string.Join(Environment.NewLine, lines) + "</color>";
        }

        static void TipPost(UIRowFacility __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result)
        {
            if (!tooltip.Value) return;
            try
            {
                var f = fFacility.GetValue(__instance) as FacilityToConstructNotYetPay;
                if (f != null) AddLines(__instance, f.MyIDScriptableObjectProductionItemCountToBuild, f.ObjectInfoData, ref __result);
            }
            catch { }
        }

        static void ShipTipPost(UIRowRocket __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result)
        {
            if (!tooltip.Value) return;
            try
            {
                var row = __instance.CurrentRowRocketData;
                var c = row == null ? null : row.rConstruct;
                if (c is SpacecraftToConstructNotYetPay s) AddLines(__instance, s.MyIDScriptableObjectProductionItemCountToBuild, s.ObjectInfoData, ref __result);
                else if (c is LaunchVehicleToConstructNotYetPay l) AddLines(__instance, l.MyIDScriptableObjectProductionItemCountToBuild, l.ObjectInfoData, ref __result);
            }
            catch { }
        }

        static void AddLines(object row, MyIDScriptableObjectProductionItemCountToBuild item, ObjectInfoData d, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result)
        {
            try
            {
                if (item == null || d == null || !IsPlayer(d)) return;
                var q = d.ListProductionQuery;
                int idx = q == null ? -1 : q.IndexOf(item);
                if (idx < 0) return;
                var price = UnitPrice(d, item);
                if (price == null) return;
                var stock = Stock(d);
                var none = new Dictionary<ResourceDefinition, double>();
                if (!Fits(stock, none, price, out _))
                {
                    // 1.3.0: the game names no resources in several branches (e.g. only "Launch Vehicle lacks ...").
                    string needs = NeedsText(d, item, price, stock, StationDelivery.ListedByMoonFreight(row));
                    if (!string.IsNullOrEmpty(needs)) __result.Item1 = (__result.Item1 ?? "") + Environment.NewLine + needs;
                    return;
                }
                string line;
                if (!enabled.Value)     // the game's strict order
                {
                    line = idx == 0 ? "Resources are on hand: construction starts at the next daily check" : "Resources are on hand, but " + ItemName(q[0]) + " is first in the queue";
                    __result.Item1 = (__result.Item1 ?? "") + Environment.NewLine + "<color=#FFD24D>" + line + "</color>";
                    return;
                }
                if (Walk(d, q, idx, out var held, out var by, stock) == -2) return;
                if (Fits(stock, held, price, out _))
                    line = "Resources are on hand: construction starts at the next daily check";
                else
                {
                    Fits(stock, held, price, out var res);
                    string who = res != null && by.TryGetValue(res, out var blocker) ? ItemName(blocker) : "an earlier item";
                    line = "Resources are on hand, but " + (res != null ? ResName(res) : "some") + " is held for " + who + " ahead in the queue";
                }
                __result.Item1 = (__result.Item1 ?? "") + Environment.NewLine + "<color=#FFD24D>" + line + "</color>";
            }
            catch { }
        }
    }
}
