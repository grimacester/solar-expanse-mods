// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// EarthGov's prices, offers and shortages.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Data.ScriptableObject;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;

namespace EarthGov
{
    static class Market
    {
        // A comfortable stock on top of five years of use and sales, in 2020: what Earth has for sale at the start. Grows with the industry.
        static readonly Dictionary<string, double> start = new Dictionary<string, double>
        {
            { "alloy", 11000 }, { "chips", 1200 }, { "human", 8000000 },
            { "nitrogen", 200000 }, { "noblegas", 1200 }, { "oxygen", 600000 }, { "plastic", 15000 }, { "raremetal", 1800 },
            { "steel", 14000 },
        };
        static readonly Dictionary<string, double> sales = new Dictionary<string, double>();
        static readonly Random dice = new Random();
        static int last, shown;

        internal static bool Cheap(string id) { return id == Plan.P + "water" || id == Plan.P + "volatile" || id == Plan.P + "co2"; }
        static bool Quiet(string id) { return Cheap(id) || id == Plan.P + "oxygen"; }
        static bool NeverSold(string id) { return id == Plan.P + "oxygen" || id == Plan.P + "nitrogen"; }

        static MarketOfferManager Mom { get { return MonoBehaviourSingleton<MarketOfferManager>.Instance; } }
        static List<ResourceDefinition> Goods { get { return AllScriptableObjectManager.Instance.AllResourceDefinitions.ListResourceDefinitionInMarketPlaceOffer; } }

        internal static void Load()
        {
            sales.Clear(); bought.Clear();
            foreach (var kv in Economy.Gov.CountSN) if (kv.Key.StartsWith("earthgov.s.")) sales[Plan.P + kv.Key.Substring(11)] = kv.Value / 100.0;
            last = Economy.Today; shown = -1;
        }

        internal static double Sales(string id) { return Plan.Get(sales, id); }

        internal static void Sold(Offer o, double count)
        {
            if (!Economy.Ready || o == null || o.BuySell || o.Company != Economy.Gov || o.Rd == null) return;
            if (ForLaunch(o.Rd.ID)) bought.Add(o.Rd);
            sales[o.Rd.ID] = Sales(o.Rd.ID) + count / 2;                     // fades over two years, so this settles at tonnes per year
        }

        static Offer Find(ResourceDefinition rd, bool buy)
        {
            foreach (var o in Mom.Offerts) if (o != null && o.BuySell == buy && !o.OfferDone && o.Company == Economy.Gov && o.Rd == rd && o.WhereOffer == Economy.Earth) return o;
            return null;
        }

        // Storage at the start of a new game. The game's own first offer goes back into storage before it is counted.
        internal static void SetStock(string id, double want)
        {
            var rd = Economy.Res(id); if (rd == null) return;
            var sell = Find(rd, false); if (sell != null) Cancel(sell);
            double more = want - Economy.Data.CheckResources(rd);
            if (more > 0) Economy.Data.AddResources(rd, more); else if (more < 0) Economy.Data.RemoveResource(rd, -more);
        }

        internal static double OnSale(ResourceDefinition rd) { var o = Mom != null ? Find(rd, false) : null; return o == null ? 0 : o.CountLeft; }

        static MarketOfferManager.ResourceMarketPriceDataPerObjectPerRD Price(ResourceDefinition rd)
        {
            Mom.GetMarketClearingPrice(rd, Economy.Earth);                   // makes the table and the row when they are missing
            var table = prices.GetValue(Mom);
            return (MarketOfferManager.ResourceMarketPriceDataPerObjectPerRD)row.Invoke(table, new object[] { rd, Economy.Earth });
        }

        // Price now as a share of normal.
        internal static double Level(string id)
        {
            var rd = Economy.Res(id);
            return rd == null || rd.MarketClearingPriceBase <= 0 ? 1 : Mom.GetMarketClearingPrice(rd, Economy.Earth) / rd.MarketClearingPriceBase;
        }

        static double Floor(string id) { return id == Plan.P + "raremetal" ? .8 : .5; }

        // Where the price is heading, as a share of normal.
        static double Target(string id, int today)
        {
            double stock = Economy.Stock(id), use = Plan.Get(Economy.UsePerDay, id) * 365, comfy;
            string s = Economy.Short(id);
            if (Economy.Recall("short." + s, 0) != 0) return ShortPrice(Economy.Years(id));
            int refill = Economy.Recall("last." + s, 0);
            if (!start.TryGetValue(s, out comfy) && !Plan.ForSale.TryGetValue(id, out comfy)) comfy = 5 * Economy.Res(id).StartingSummedPreviousTradesQuantity;
            comfy = comfy * Economy.Plan.StartScale(id, Economy.Year) + 5 * (use + Sales(id));
            double byStock = Plan.PriceTarget(stock, use, Sales(id), comfy, Floor(id), Cheap(id));
            if (refill != 0 && id == Plan.P + "raremetal")
            {
                // Earth lives on emergency rare metals until the players have sold it five years' worth: the price stays high that long
                if (Economy.Years(id) < 5) return Math.Max(1.25, byStock);
                Economy.Forget("last." + s);
            }
            else if (refill != 0)
            {
                double span = Plugin.RefillYears.Value * 365, age = today - refill;
                if (age < span) return Cheap(id) ? 1 : Math.Max(byStock, 1 + .1 * (1 - age / span));
                Economy.Forget("last." + s);
            }
            return byStock;
        }
        static double ShortPrice(double years) { return 1.25 + .25 * Math.Max(0, Math.Min(1, (1 - years) / .75)); }

        internal static void Day(int today)
        {
            int days = Math.Max(0, today - last); last = today;
            if (days > 0)
            {
                double fade = Math.Exp(-days / 730.0);
                foreach (var k in sales.Keys.ToList())
                {
                    sales[k] *= fade;
                    string key = "s." + Economy.Short(k);
                    if (sales[k] < .5) { sales.Remove(k); Economy.Forget(key); } else Economy.Remember(key, (int)Math.Min(2e9, sales[k] * 100));
                }
            }
            // Goods on offer can't be used. When a factory or reactor is about to run dry, the offer goes back into storage first.
            foreach (var u in Economy.UsePerDay.ToList())
            {
                var rd = Economy.Res(u.Key);
                if (rd == null || u.Value <= 0 || u.Key == Plan.P + "energy" || Economy.Data.CheckResources(rd) >= u.Value * 30 || Find(rd, false) == null) continue;
                Offers(rd);
                Plugin.Log.LogInfo(Economy.Now.ToString("yyyy-MM-dd") + " took " + Economy.Short(u.Key) + " off the market for Earth's own use: " + Economy.Data.CheckResources(rd).ToString("N0") + " t in storage");
            }
            Shortages(today);
            double step = 1 - Math.Pow(.5, days / 365.0 / Math.Max(.01, Plugin.HalfLife.Value));
            foreach (var rd in Goods)
            {
                if (rd == null || rd.ID == Plan.P + "energy" || rd.MarketClearingPriceBase <= 0) continue;
                var p = Price(rd); if (p == null) continue;
                double normal = rd.MarketClearingPriceBase, now = p.marketClearingPrice;
                now += (Target(rd.ID, today) * normal - now) * step;
                if (Cheap(rd.ID)) now = Math.Min(now, normal);
                p.marketClearingPrice = now;
            }
            if (shown < 0) Open();     // the first day after loading: replace offers made before the mod
            foreach (var rd in bought.ToList()) { bought.Remove(rd); Offers(rd); }     // filled up again the day after a launch
        }

        static readonly HashSet<ResourceDefinition> bought = new HashSet<ResourceDefinition>();
        static bool ForLaunch(string id) { return id == Plan.P + "fuel" || id == Plan.P + "hydrogen"; }

        internal static void Open() { shown = Economy.Today; NoPower(); foreach (var rd in Goods.ToList()) Offers(rd); }

        // Power is no longer traded: offers already in the save go back to whoever made them.
        static void NoPower()
        {
            if (Plugin.TradePower.Value) return;
            foreach (var o in Mom.Offerts.Where(x => x != null && !x.OfferDone && x.Rd != null && x.Rd.ID == Plan.P + "energy").ToList())
                Cancel(o);
        }

        // EarthGov's own normal prices, set in the game's definition of the good before a save is read.
        internal static void Normal()
        {
            var field = AccessTools.Field(typeof(ResourceDefinition), "marketClearingPriceBase");
            foreach (var p in Plugin.Prices)
            {
                var rd = Economy.Res(Plan.P + p.Key);
                if (rd == null || p.Value.Value <= 0) continue;
                field.SetValue(rd, p.Value.Value);
            }
        }

        // Once per save from before the mod: years of the game's own price climbing are undone, every price goes straight to what storage calls for.
        internal static void Reset()
        {
            var told = new List<string>();
            foreach (var rd in Goods)
            {
                if (rd == null || rd.ID == Plan.P + "energy" || rd.MarketClearingPriceBase <= 0) continue;
                double was = Level(rd.ID), now = Target(rd.ID, Economy.Today);
                SetPrice(rd.ID, now);
                if (Math.Abs(was - now) > .1) told.Add(Economy.Short(rd.ID) + " " + (was * rd.MarketClearingPriceBase).ToString("N0") + " to " + (now * rd.MarketClearingPriceBase).ToString("N0"));
            }
            Plugin.Log.LogInfo("prices reset: " + (told.Count == 0 ? "nothing to do" : string.Join(", ", told.ToArray())));
        }

        internal static void SetPrice(string id, double level) { var rd = Economy.Res(id); var p = rd != null ? Price(rd) : null; if (p != null) p.marketClearingPrice = level * rd.MarketClearingPriceBase; }

        // Only goods Earth's own industry uses can run short.
        static void Shortages(int today)
        {
            foreach (var u in Economy.UsePerDay.ToList())
            {
                string id = u.Key, s = Economy.Short(id);
                var rd = Economy.Res(id);
                if (rd == null || u.Value <= 0 || id == Plan.P + "energy" || id == Plan.P + "human") continue;
                double years = Economy.Years(id), year = u.Value * 365;
                bool asked = Economy.Recall("short." + s, 0) != 0;
                if (years < .25)
                {
                    double add = year * Plugin.RefillYears.Value - Economy.Stock(id);
                    Economy.Data.AddResources(rd, add);
                    Economy.Forget("short." + s); Economy.Remember("last." + s, today);
                    SetPrice(id, Cheap(id) ? 1 : id == Plan.P + "raremetal" ? 1.25 : 1.1);
                    Offers(rd);
                    Plugin.Log.LogInfo(Economy.Now.ToString("yyyy-MM-dd") + " last resort: " + add.ToString("N0") + " t of " + s);
                }
                else if (asked && years >= 1)
                {
                    Economy.Forget("short." + s); if (id != Plan.P + "raremetal") Economy.Forget("last." + s);
                    SetPrice(id, Target(id, today));
                    Offers(rd);
                    Plugin.Log.LogInfo(Economy.Now.ToString("yyyy-MM-dd") + " shortage of " + s + " is over");
                }
                else if (!asked && years < 1 && !Quiet(id) && Plan.Get(Economy.MadePerDay, id) < u.Value)
                {
                    Economy.Remember("short." + s, today);
                    Offers(rd);
                    var o = Find(rd, true);
                    Plugin.Log.LogInfo(Economy.Now.ToString("yyyy-MM-dd") + " Earth is short of " + s + ": " + years.ToString("0.00") + " years left");
                    if (o != null && Plugin.Alerts.Value)
                        Plugin.Notice(Economy.Earth, "Earth is running low on " + rd.IconString + rd.Name + ". EarthGov is buying up to " + o.CountToBuySell.ToString("N0") + " t at $" + o.PricePerUnit.ToString("N0") + " a tonne.");
                }
            }
        }

        // EarthGov's sell and buy offer for one good. Called by the game's own price cycle and the day after an offer is filled.
        internal static void Offers(ResourceDefinition rd)
        {
            if (rd == null || rd.ID == Plan.P + "energy" || rd.MarketClearingPriceBase <= 0 || !Goods.Contains(rd)) return;
            string id = rd.ID;
            double price = Mom.GetMarketClearingPrice(rd, Economy.Earth), normal = rd.MarketClearingPriceBase, use = Plan.Get(Economy.UsePerDay, id) * 365;
            double size = Math.Max(100, rd.StartingSummedPreviousTradesQuantity * Plugin.OfferSize.Value) * (id == Plan.P + "human" ? 1 : Economy.Plan.StartScale(id, Economy.Year));

            if (ForLaunch(id)) size = Math.Max(size, 25000);     // one offer fills the biggest launch: Launch Fuel Fix buys from it

            var sell = Find(rd, false);
            double spare = NeverSold(id) ? 0 : Economy.Stock(id) - use * Plugin.KeepYears.Value;
            bool keep = sell != null && sell.CountLeft <= spare && (sell.CountLeft >= size * (ForLaunch(id) ? .79 : .4) || sell.CountLeft >= spare * .9) && Near(sell.PricePerUnit, price);
            if (!keep)
            {
                bool had = sell != null;
                if (had) Cancel(sell);
                double count = Math.Floor(Math.Min(Math.Min(size * Roll(.8, 1.2), spare), Economy.Data.CheckResources(rd)));
                if (count >= 1)
                {
                    double ask = price * Roll(1, 1.04);
                    Post(rd, count, false, Cheap(id) ? Math.Min(ask, normal) : ask, had);
                }
            }

            var buy = Find(rd, true);
            bool shortage = Economy.Recall("short." + Economy.Short(id), 0) != 0;
            double want = shortage ? Math.Max(1, use * Plugin.RefillYears.Value - Economy.Stock(id)) : size * Roll(.8, 1.2), bid = shortage ? normal * ShortPrice(Economy.Years(id)) : price * Roll(.96, 1);
            if (buy != null && (shortage ? Math.Abs(buy.PricePerUnit / bid - 1) < .02 && buy.CountLeft <= want * 1.1 : buy.CountLeft >= size * .4 && buy.CountLeft <= size * 1.3 && Near(buy.PricePerUnit, price))) return;
            bool hadBuy = buy != null;
            if (hadBuy) Cancel(buy);
            Post(rd, want, true, bid, hadBuy || shortage);
        }

        static bool Near(double offer, double price) { return Math.Abs(offer / price - 1) < .06 || Math.Abs(offer - price) <= 1; }
        static double Roll(double a, double b) { return a + (b - a) * dice.NextDouble(); }

        static void Post(ResourceDefinition rd, double count, bool buy, double price, bool silent)
        {
            int n = (int)Math.Min(1e9, Math.Floor(count)); if (n < 1) return;
            int each = (int)Math.Max(1, Math.Min(2e9, Math.Round(price)));
            Mom.AddOffer(new Offer(new OfferData(Economy.Earth, Economy.Now, Economy.Gov, rd, n, buy, each)), silent);
        }

        // The game hands back the whole offer when one is cancelled, also the part already traded: take that part out again.
        static void Cancel(Offer o)
        {
            double done = o.CountCompleted;
            Mom.CancelOffer(o, true);
            if (done <= 0) return;
            if (o.BuySell) { o.Company.MoneyController.RemoveMoney(done * o.PricePerUnit); return; }
            var at = o.WhereOffer.GetObjectInfoData(o.Company);
            at.RemoveResource(o.Rd, Math.Min(done, at.CheckResources(o.Rd)));
        }

        static readonly FieldInfo prices = AccessTools.Field(typeof(MarketOfferManager), "resourceMarketPriceData");
        static readonly MethodInfo row = AccessTools.Method(prices.FieldType, "GetResourceMarketPriceDataPerObjectPerRD", new[] { typeof(ResourceDefinition), typeof(Game.Info.ObjectInfo) });
    }

    // The game's price step for one good, a local function inside CompanyBehaviour.TriggerPriceChanges. EarthGov's goes to Market.
    [HarmonyPatch]
    static class PricePatch
    {
        static FieldInfo owner;
        static readonly FieldInfo company = AccessTools.Field(AccessTools.TypeByName("AI.CompanyBehaviour"), "company");
        static MethodBase TargetMethod()
        {
            foreach (var t in AccessTools.TypeByName("AI.CompanyBehaviour").GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                    if (m.Name.Contains("HandleResourcePriceChange")) { owner = AccessTools.Field(t, "<>4__this"); return m; }
            throw new MissingMethodException("CompanyBehaviour.TriggerPriceChanges.HandleResourcePriceChange");
        }

        static bool Prefix(object __instance, RowResourcesData __0)
        {
            try
            {
                if (!Economy.Ready || __0 == null || __0.ResourcesType == null || __0.ResourcesType.ID == Plan.P + "energy" && Plugin.TradePower.Value) return true;
                object b = owner.GetValue(__instance);
                if (b == null || !ReferenceEquals(company.GetValue(b), Economy.Gov)) return true;
                Market.Offers(__0.ResourcesType);
                return false;
            }
            catch (Exception e) { Plugin.Warn("offers", e); return true; }
        }
    }

    // The game's list of goods for the market window and its own offers, without power.
    [HarmonyPatch]
    static class GoodsPatch
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(AllResourceDefinitions), "ListResourceDefinitionInMarketPlaceOffer");
            yield return AccessTools.PropertyGetter(typeof(AllResourceDefinitions), "ListResourceDefinitionInMarketPlaceOfferAndEmpty");
        }
        static void Postfix(List<ResourceDefinition> __result) { Strip(__result); }

        internal static void Strip(List<ResourceDefinition> list)
        {
            if (list == null || Plugin.TradePower.Value) return;
            for (int i = list.Count - 1; i >= 0; i--) if (list[i] != null && list[i].ID == Plan.P + "energy") list.RemoveAt(i);
        }
    }

    [HarmonyPatch(typeof(MarketOfferManager), "InvokeOnOfferPartFullFill")]
    static class SoldPatch
    {
        static void Postfix(Offer offer, double count) { try { Market.Sold(offer, count); } catch (Exception e) { Plugin.Warn("sales", e); } }
    }
}
