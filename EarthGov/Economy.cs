// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// EarthGov's buildings, deposits and storage. Begin() runs once per load, Day() once per game day, Review() once a year.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;

namespace EarthGov
{
    static class Economy
    {
        internal static bool Ready;
        internal static Company Gov;
        internal static ObjectInfo Earth;
        internal static ObjectInfoData Data;
        internal static Plan Plan;
        static Dictionary<string, int> goal;                                 // the layout of the latest review
        internal static readonly Dictionary<string, double> UsePerDay = new Dictionary<string, double>();
        internal static readonly Dictionary<string, double> MadePerDay = new Dictionary<string, double>();
        static readonly Dictionary<string, FacilityBaseDescriptor> kinds = new Dictionary<string, FacilityBaseDescriptor>();
        static int counted;

        // plants and wells the plan has no place for
        static readonly string[] Gone = { "build_power_hydrogen", "build_power_fuel_big", "build_fuelmine" };

        // ---- memory, kept in the save ----
        internal static int Recall(string key, int none) { int v; return Gov.CountSN.TryGetValue("earthgov." + key, out v) ? v : none; }
        internal static void Remember(string key, int v) { Gov.CountSN["earthgov." + key] = v; }
        internal static void Forget(string key) { Gov.CountSN.Remove("earthgov." + key); }

        internal static DateTime Now { get { return MonoBehaviourSingleton<TimeController>.Instance.CurrentTime; } }
        internal static int Today { get { return (int)(Now - new DateTime(1900, 1, 1)).TotalDays; } }
        internal static double Year { get { var t = Now; return t.Year + (t.DayOfYear - 1) / 365.25; } }

        internal static ResourceDefinition Res(string id) { return AllScriptableObjectManager.Instance.AllResourceDefinitions.GetByID(id); }
        internal static double Stock(string id) { var rd = Res(id); return rd == null ? 0 : Data.CheckResources(rd) + Market.OnSale(rd); }

        internal static void Begin(bool fresh)
        {
            var gm = MonoBehaviourSingleton<GameManager>.Instance;
            Gov = gm != null ? gm.WorldGovernmentCompany : null;
            Earth = Gov != null ? Gov.mainObjectInfo : null;
            Data = Earth != null ? Earth.GetObjectInfoData(Gov) : null;
            if (Data == null || Gov.CountSN == null || Data.ListFacility == null || !Data.ListFacility.Any(f => f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == Plan.City))
            { Plugin.Log.LogInfo("no EarthGov with cities in this game; nothing to do"); return; }

            kinds.Clear();
            var specs = new Dictionary<string, Spec>();
            foreach (var id in Plan.Factories.Keys.Concat(Plan.Mines.Keys).Concat(new[] { Plan.Solar, Plan.Wind, Plan.Nuke, Plan.Coal, Plan.Fusion }).Concat(Gone))
            {
                var d = AllScriptableObjectManager.Instance.AllFacility.GetByID(id);
                if (d == null) { Plugin.Log.LogWarning("the game has no building " + id); continue; }
                kinds[id] = d; specs[id] = Describe(d);
            }
            Plan = new Plan(specs)
            {
                Early = Plugin.Early.Value, Late = Plugin.Late.Value, Alloys = Plugin.Alloys.Value, Goods = Plugin.Goods.Value, Electronics = Plugin.Electronics.Value, Farms = Plugin.Farms.Value, CoalCap = Plugin.CoalCap.Value
            };
            Market.Load();
            bool first = Recall("aligned", 0) == 0;
            Research(first);
            if (first && (fresh || Plugin.AlignSaves.Value)) Align(fresh);
            else
            {
                if (first) { Remember("aligned", Today); Remember("review", Now.Year); }
                goal = Plan.Layout(Moment(), Quality());
            }
            Count();
            EarthQuest.AfterLoad();
            if (Recall("prices2", 0) == 0)            // also once when a version of the mod brings new normal prices
            {
                Remember("prices2", Today); Forget("priced");
                if (fresh || Plugin.AlignSaves.Value) try { Market.Reset(); } catch (Exception e) { Plugin.Warn("prices", e); }
            }
            Ready = true;
            if (fresh) try { Market.Open(); } catch (Exception e) { Plugin.Warn("first offers", e); }     // so that the first launch can buy fuel before a day has passed
            Plugin.Log.LogInfo(Now.ToString("yyyy-MM-dd") + (first ? fresh ? " new game: " : " first load of this save: " : " loaded: ") + Summary());
        }

        static Spec Describe(FacilityBaseDescriptor d)
        {
            var s = new Spec { Use = d.EnergyConsumption };
            // Every power plant in the game's data carries a battery recipe (metal and carbon) it never runs: only the abilities count.
            if (d.refinerData != null && (d.specialAbilityFacilityNew & ESpecialAbilityFacilityNew.Refiner) != 0)
            {
                foreach (var i in d.refinerData.Input ?? new RefinerData.RefineryDataItem[0]) if (i.resource != null) s.In[i.resource.ID] = i.ratePerDay;
                foreach (var o in d.refinerData.GetOutput(Gov, d) ?? new RefinerData.RefineryDataItem[0]) if (o.resource != null) s.Out[o.resource.ID] = o.ratePerDay;
            }
            var e = d.energyProductionData;
            if (e != null && e.energyProduction > 0 && (d.specialAbilityFacilityNew & ESpecialAbilityFacilityNew.EnergyProduction) != 0)
            {
                double au = Earth.DistanceToSunInAU;
                s.Make = e.energyProduction * (e.solarPanels && au > 0 ? 1 / (au * au) : 1);
                foreach (var i in e.input ?? new EnergyProductionData.ConsumptionDataItem[0]) if (i.resource != null) { double was; s.In.TryGetValue(i.resource.ID, out was); s.In[i.resource.ID] = was + i.ratePerDay; }
            }
            var mined = d.GetResourcesToMine(Gov);
            if (mined != null && mined.Count > 0 && Plan.Mines.ContainsKey(d.ID))
            {
                s.Mines = mined.First().ID;
                s.Rate = d.specialAbilityParameter > 0 ? d.specialAbilityParameter : 1;
            }
            return s;
        }

        static Moment Moment()
        {
            return new Moment
            {
                Year = Year,
                Extra = r => Recall("x." + Short(r), 1000000) / 1e6,
                Sales = r => r == Plan.P + "water" ? Market.Sales(r) : 0,
                Rivals = Rival,
                Fusion = Have(Plan.Fusion),
                CoalMax = Recall("coal", int.MaxValue),
            };
        }

        internal static string Short(string id) { return id.StartsWith(Plan.P) ? id.Substring(Plan.P.Length) : id; }

        // Quality of the best deposit that still has something in it; the plan's own figure where there is none.
        static Dictionary<string, double> Quality()
        {
            var q = new Dictionary<string, double>(Plan.Quality);
            var best = new Dictionary<string, double>();
            foreach (var row in Earth.ListRowResourcesData)
            {
                if (row == null || row.ResourcesType == null || row.Value < 1000 || !row.MiningFactor.HasValue) continue;
                double had; best.TryGetValue(row.ResourcesType.ID, out had);
                best[row.ResourcesType.ID] = Math.Max(had, row.MiningFactor.Value);
            }
            foreach (var b in best) if (b.Value > 0) q[b.Key] = b.Value;
            return q;
        }

        // ---- buildings ----
        static Facility Find(string id)
        {
            foreach (var f in Data.ListFacility) if (f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == id && f.BuildProgress >= 1) return f;
            return null;
        }
        internal static int Have(string id) { var f = Find(id); return f == null ? 0 : (int)f.Quantity; }

        internal static void Set(string id, int want)
        {
            FacilityBaseDescriptor d; if (!kinds.TryGetValue(id, out d)) return;
            var f = Find(id); int have = f == null ? 0 : (int)f.Quantity;
            if (want < 0) want = 0;
            if (want == have) return;
            if (want < have) { f.Scrap(have - want, false); return; }
            if (f == null)
            {
                Data.AddFacility(d, true, 1, false, null);
                f = Find(id); if (f == null) { Plugin.Log.LogWarning("could not build " + id); return; }
                have = (int)f.Quantity;
            }
            if (want > have) f.StackAndSetup(want - have, true);
            f.Enabled = f.Quantity;
        }

        // ---- first load ----
        static void Align(bool fresh)
        {
            double year = Year;
            Count();
            var before = Summary();
            var mined = Plan.Mined(year, new Dictionary<string, double>(Plan.Quality));
            Deposits(mined);
            goal = Plan.Layout(Moment(), Quality());
            foreach (var id in Gone) Set(id, 0);
            foreach (var kv in goal) if (kv.Key != Plan.Fusion) Set(kv.Key, kv.Value);
            if (Plan.Specs.Values.Any(s => s.Bonus > 1) || Have(Plan.Fusion) > 0) Remember("coal", goal[Plan.Coal]);
            Count();
            var oxygen = Res(Plan.P + "oxygen");
            if (fresh && oxygen != null) Data.AddResources(oxygen, Math.Max(0, Plugin.OxygenStock.Value - Data.CheckResources(oxygen)));
            if (fresh) foreach (var g in Plan.ForSale) Market.SetStock(g.Key, Math.Floor(g.Value * Rival * Plan.StartScale(g.Key, year) + Plan.Get(UsePerDay, g.Key) * 365 * Plugin.KeepYears.Value));
            var filled = new List<string>();
            foreach (var u in UsePerDay)
            {
                var rd = Res(u.Key); if (rd == null || u.Value <= 0 || u.Key == Plan.P + "energy") continue;
                if (Stock(u.Key) >= u.Value * 365 / 2) continue;
                double add = u.Value * 365 * Plugin.RefillYears.Value - Stock(u.Key);
                Data.AddResources(rd, add);
                if (u.Key == Plan.P + "raremetal") { Remember("last.raremetal", Today); Market.SetPrice(u.Key, 1.25); }      // expensive until the players have sold Earth enough
                filled.Add(Short(u.Key) + " " + add.ToString("N0") + " t");
            }
            if (fresh) Rares();
            Remember("aligned", Today); Remember("review", Now.Year);
            Plugin.Log.LogInfo("Earth before: " + before);
            Plugin.Log.LogInfo("last resort filled: " + (filled.Count == 0 ? "nothing" : string.Join(", ", filled.ToArray())));
            if (!fresh) Plugin.Notice(Earth, "EarthGov has modernized its industry. Its factories, power plants and mines, and Earth's deposits, now match the year " + Now.Year + ".");
        }

        static void Rares()
        {
            var rd = Res(Plan.P + "raremetal"); if (rd == null) return;
            foreach (var c in MonoBehaviourSingleton<GameManager>.Instance.Companies)
            {
                if (c == null || c == Gov || c.mainObjectInfo != Earth) continue;
                var d = Earth.GetObjectInfoData(c); if (d == null) continue;
                double more = Plugin.PlayerRares.Value - d.CheckResources(rd);
                if (more > 0) d.AddResources(rd, more);
            }
        }

        // Earth's deposits as the plan has them, less what was mined since 2020. Poorer deposits of the same good stay.
        static void Deposits(Dictionary<string, double> mined)
        {
            Func<string, double> gone = r => Plan.Get(mined, Plan.P + r);
            Lay("metal", 50e6 - gone("metal"), .5f);
            Lay("volatile", 30e6 - gone("volatile"), 1f);
            Lay("silicon", 30e6 - gone("silicon"), .4f);
            Lay("uran", 1e6 - gone("uran"), .05f);
            Lay("fuel", 0, 0);
            Lay("water", 500e6 - gone("water"), .605f, true);                 // just above the ice caps' 0.6, so mines never touch ice or sea
            double rare = gone("raremetal");
            Lay("raremetal", Plan.RichRare - rare, .1f);
            foreach (var row in Rows("raremetal").Where(x => (x.MiningFactor ?? 0) < .1f).ToList()) Earth.RemoveDeposit(row);
            Add("raremetal", Plan.MidRare - Math.Max(0, rare - Plan.RichRare), .05f, EState("raremetal"));
            Add("raremetal", Plan.PoorRare, .01f, EState("raremetal"));
            Data.ClearResourceDepositsCaches();
        }

        static List<RowResourcesData> Rows(string res)
        {
            return Earth.ListRowResourcesData.Where(x => x != null && x.ResourcesType != null && x.ResourcesType.ID == Plan.P + res && x.ResourceState != RowResourcesData.EResourceState.Gas).ToList();
        }

        static readonly Dictionary<string, RowResourcesData.EResourceState> states = new Dictionary<string, RowResourcesData.EResourceState>();
        static RowResourcesData.EResourceState EState(string res) { RowResourcesData.EResourceState s; return states.TryGetValue(res, out s) ? s : RowResourcesData.EResourceState.Underground; }

        static void Lay(string res, double amount, float quality, bool keepOthers = false)
        {
            var rows = Rows(res);
            // the new deposit lies where the old ones do (silicon on the surface, ores underground); water goes underground, so the sea stays as it is
            if (!keepOthers && rows.Count > 0) states[res] = rows.OrderByDescending(x => x.MiningFactor ?? 0).First().ResourceState;
            foreach (var r in rows) if ((r.MiningFactor ?? 0) >= quality - .01f && (!keepOthers || r.ResourceState == RowResourcesData.EResourceState.Underground)) Earth.RemoveDeposit(r);
            Add(res, amount, quality, keepOthers ? RowResourcesData.EResourceState.Underground : EState(res));
        }

        static void Add(string res, double amount, float quality, RowResourcesData.EResourceState state)
        {
            var rd = Res(Plan.P + res); if (rd == null || amount < 1) return;
            Earth.AddDeposit(new RowResourcesData
            {
                ResourcesType = rd, ResourceState = state, MiningFactor = quality, Value = amount,
                resourceTypeIDSave = new ResourceDefinitionIDSave { id = rd.ID },
            }, true);
        }

        // ---- running ----
        // What Earth's buildings use and make per day.
        internal static void Count()
        {
            var n = new Dictionary<string, int>();
            foreach (var f in Data.ListFacility)
            {
                if (f == null || f.facilityDescriptor == null || f.Quantity <= 0) continue;
                string id = f.facilityDescriptor.ID;
                if (!Plan.Specs.ContainsKey(id)) Plan.Specs[id] = Describe(f.facilityDescriptor);
                n[id] = Plan.Get(n, id) + (int)f.Quantity;
            }
            UsePerDay.Clear(); MadePerDay.Clear();
            Plan.Totals(n, Quality(), MadePerDay, UsePerDay, out powerUse, out powerMade);
            // A reactor being built already needs its fuel kept.
            Spec next;
            if (Recall("reactor", -1) > 0 && Have(Plan.Fusion) == 0 && Plan.Specs.TryGetValue(Plan.Fusion, out next))
                foreach (var e in next.In) UsePerDay[e.Key] = Plan.Get(UsePerDay, e.Key) + e.Value;
            counted = Today;
        }
        // The reactor has fuel in storage, not just on paper.
        static bool Fuelled()
        {
            Spec s; if (!Plan.Specs.TryGetValue(Plan.Fusion, out s)) return false;
            foreach (var e in s.In) { var rd = Res(e.Key); if (rd != null && e.Key != Plan.P + "energy" && Data.CheckResources(rd) <= 0) return false; }
            return true;
        }
        static double powerUse, powerMade;

        internal static void Day()
        {
            if (Gov == null || Data == null) return;
            if (Gov.MoneyController.CurrentMoney < Plugin.Funds.Value / 2) Gov.MoneyController.AddMoney(Plugin.Funds.Value - Gov.MoneyController.CurrentMoney, false);
            int today = Today;
            if (Recall("review", 0) != Now.Year) { Review(); Remember("review", Now.Year); }
            else if (today - counted >= 30 || today < counted) Count();
            Reactor(today);
            Retire(today);
            Ocean(today);
            Market.Day(today);
            EarthQuest.Day();
        }

        static void Review()
        {
            string before = Summary();
            Extra();
            Research(false);
            goal = Plan.Layout(Moment(), Quality());
            foreach (var kv in goal)
            {
                int have = Have(kv.Key);
                if (kv.Key == Plan.Fusion) continue;
                if (kv.Key == Plan.Coal) { if (kv.Value > have && Recall("coal", int.MaxValue) == int.MaxValue) Set(kv.Key, kv.Value); continue; }   // Retire() closes plants
                if (kv.Key == Plan.Nuke) { if (kv.Value > have && Have(Plan.Fusion) == 0) Set(kv.Key, kv.Value); continue; }
                if (kv.Key == Plan.Solar || kv.Key == Plan.Wind) { if (kv.Value > have) Set(kv.Key, kv.Value); continue; }
                Set(kv.Key, kv.Value);
            }
            Count();
            Plugin.Log.LogInfo(Now.Year + " review: " + Summary() + " (was: " + before + ")");
        }

        // Faster growth where prices are high, and in electronics and exotic alloys when rare metals are cheap and plentiful and the
        // good itself isn't cheap.
        // The price is the only signal: a factory without enough input still gets built, and Earth asks the players for the rest.
        // Rare metals and fissiles get no extra mines.
        static void Extra()
        {
            var done = new HashSet<string>();
            foreach (var f in Plan.Factories)
            {
                string good = f.Value.Value; Spec s;
                if (good == null || !done.Add(good) || !Plan.Specs.TryGetValue(f.Key, out s)) continue;
                double more = High(good), rare = Market.Level(Plan.P + "raremetal");
                if (s.In.ContainsKey(Plan.P + "raremetal") && rare < .95 && Years(Plan.P + "raremetal") >= 5 && Market.Level(good) >= .98) more = Math.Max(more, Math.Min(1, (1 - rare) / .2));
                Raise(good, more);
            }
            foreach (var m in Plan.Mines.Keys)
            {
                Spec s; if (m == Plan.Rare || m == Plan.Uran || !Plan.Specs.TryGetValue(m, out s) || s.Mines == null || Market.Cheap(s.Mines)) continue;
                if (done.Add(s.Mines)) Raise(s.Mines, High(s.Mines));
            }
        }

        // Rival companies the game is really playing. The idle ones it always lists don't count.
        static int Rivals()
        {
            int n = 0;
            foreach (var c in MonoBehaviourSingleton<GameManager>.Instance.Companies) if (c != null && c != Gov && !c.IsPlayer && Playing(c)) n++;
            return n;
        }
        static bool Playing(Company c) { try { return c.IsAIEnabled(); } catch (NullReferenceException) { return false; } }     // no AI at all
        static double Rival { get { return 1 + Rivals() * Math.Max(0, Plugin.PerRival.Value); } }
        static double High(string good) { return Math.Max(0, Math.Min(1, (Market.Level(good) - 1.02) / .48)); }
        static void Raise(string good, double share)
        {
            if (share <= 0) return;
            double x = Recall("x." + Short(good), 1000000) / 1e6 * (1 + share * Plugin.ExtraMax.Value);
            Remember("x." + Short(good), (int)Math.Min(100e6, x * 1e6));
        }

        internal static double Years(string id)
        {
            double use = Plan.Get(UsePerDay, id) * 365;
            return use <= 0 ? double.PositiveInfinity : Stock(id) / use;
        }

        // Power research of any company, TechDelay years after it was finished. On the first load, what is already known applies at once.
        static void Research(bool first)
        {
            try
            {
                var plants = new[] { Plan.Solar, Plan.Wind, Plan.Nuke, Plan.Coal, Plan.Fusion }.Where(kinds.ContainsKey).Select(id => kinds[id]).ToList();
                var has = AccessTools.Field(typeof(BonusController), "listUnlockDataBonus").GetValue(Gov.BonusController) as List<UnlockData>;
                foreach (var rd in AllScriptableObjectManager.Instance.AllResearchDefinition.ListNotEmpty)
                {
                    if (rd == null || rd.UnlockDataList == null) continue;
                    var ups = rd.UnlockDataList.Where(u => u != null && u.actionUnlock == EActionUnlock.UnlockBonus && u.bonus == EBonus.PowerProduction && !u.AllScriptableObject
                        && u.MyIDScriptableObjectList != null && plants.Any(p => u.MyIDScriptableObjectList.Contains(p))).ToList();
                    if (ups.Count == 0) continue;
                    int since = Recall("t." + rd.ID, int.MinValue);
                    if (since == int.MinValue)
                    {
                        if (!MonoBehaviourSingleton<GameManager>.Instance.Companies.Any(c => c != null && c.ResearchManager != null && c.ResearchManager.IsComplete(rd))) continue;
                        since = first ? Today - Plugin.TechDelay.Value * 366 : Today;
                        Remember("t." + rd.ID, since);
                    }
                    if (Today - since < Plugin.TechDelay.Value * 365) continue;
                    foreach (var u in ups) if (has == null || !has.Contains(u)) { Gov.BonusController.UpdateUnlock(u); if (Ready) Plugin.Log.LogInfo("Earth's power plants get " + rd.ID); }
                }
                foreach (var p in plants) Plan.Specs[p.ID].Bonus = Gov.BonusController.GetBonus(EBonus.PowerProduction, p, null);
            }
            catch (Exception e) { Plugin.Warn("research", e); }
        }

        // The reactor the player paid for.
        static void Reactor(int today)
        {
            int start = Recall("reactor", int.MinValue);
            if (start == int.MinValue || start == -1) return;
            if (Have(Plan.Fusion) == 0)
            {
                // A real building site on Earth, so the player can watch it. EarthGov keeps the pace, whatever equipment it has.
                var site = Data.ListFacility.FirstOrDefault(f => f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == Plan.Fusion && f.BuildProgress < 1);
                double done = (today - start) / (double)Math.Max(1, Plugin.ReactorDays.Value);
                if (site == null && done < 1)
                {
                    site = Data.AddFacility(kinds[Plan.Fusion], false, 1, false, null);
                    Plugin.Notice(Earth, "EarthGov has started building Earth's first fusion reactor. It should be running in " + Now.AddDays(Plugin.ReactorDays.Value - (today - start)).ToString("MMMM yyyy") + ".");
                    Plugin.Log.LogInfo(Now.ToString("yyyy-MM-dd") + " reactor site " + (site != null ? "placed" : "could not be placed"));
                }
                if (done < 1) { if (site != null) site.BuildProgress = (float)Math.Min(.999, done); return; }
                if (site != null) site.Build(); else Set(Plan.Fusion, 1);
                if (Have(Plan.Fusion) == 0) return;
            }
            Remember("reactor", -1);
            goal = Plan.Layout(Moment(), Quality());
            foreach (var id in new[] { Plan.Solar, Plan.Wind }) if (goal[id] > Have(id)) Set(id, goal[id]);
            Count();
            Plugin.Notice(Earth, "Earth's first fusion reactor is running. The coal plants will close one by one.");
            Plugin.Log.LogInfo("reactor online: " + Summary());
        }

        // Groundwater is refilled from the ocean: once a month a share of what the mines dug up moves from the sea to the deposit.
        static void Ocean(int today)
        {
            int last = Recall("sea", 0);
            if (last == 0 || today < last) { Remember("sea", today); return; }
            if (today - last < 30) return;
            Remember("sea", today);
            var water = Earth.ListRowResourcesData.Where(x => x != null && x.ResourcesType != null && x.ResourcesType.ID == Plan.P + "water").ToList();
            var sea = water.Where(x => x.ResourceState == RowResourcesData.EResourceState.Liquid).OrderByDescending(x => x.Value).FirstOrDefault();
            var ground = water.Where(x => x.ResourceState == RowResourcesData.EResourceState.Underground).OrderByDescending(x => x.Value).FirstOrDefault();
            if (sea == null || ground == null) return;
            double t = Math.Min(sea.Value * .01, Plan.Get(MadePerDay, Plan.P + "water") * (today - last) * Math.Max(0, Math.Min(1, Plugin.OceanShare.Value)));
            if (t <= 0) return;
            sea.Value -= t; ground.Value += t;
        }

        // Surplus power closes one coal plant every three months; after the last one, a reactor closes nuclear plants, one a year.
        static void Retire(int today)
        {
            if (goal == null) return;
            int coal = Have(Plan.Coal), nuke = Have(Plan.Nuke), last = Recall("closed", 0);
            bool fusion = Have(Plan.Fusion) > 0;
            string id = coal > Plan.Get(goal, Plan.Coal) ? Plan.Coal : fusion && coal == 0 && nuke > Plan.Get(goal, Plan.Nuke) ? Plan.Nuke : null;
            if (id == null || today - last < (id == Plan.Coal ? 90 : 365)) return;
            if (fusion && !Fuelled()) return;                                 // no plant closes while the reactor stands still
            var s = Plan.Specs[id];
            if (powerMade - s.Make * s.Bonus < powerUse) return;
            Set(id, Have(id) - 1);
            Remember("closed", today);
            if (id == Plan.Coal) Remember("coal", coal - 1);
            Count();
            Plugin.Log.LogInfo(Now.ToString("yyyy-MM-dd") + " closed one " + id + ", " + Have(id) + " left");
            if (id == Plan.Coal && coal == 1 && fusion)
                Plugin.Notice(Earth, "The last coal plant went dark today. For the first time in three centuries, Earth's sky is getting cleaner, and it is running on fuel from space.");
        }

        internal static string Summary()
        {
            var parts = new List<string>();
            foreach (var f in Data.ListFacility) if (f != null && f.facilityDescriptor != null && f.Quantity > 0) parts.Add(f.facilityDescriptor.ID.Replace("build_", "") + " " + f.Quantity);
            return string.Join(", ", parts.ToArray()) + "; power " + powerMade.ToString("N0") + " of " + powerUse.ToString("N0") + " used; rivals " + Rivals() + "; ocean " + (Earth.ListRowResourcesData.Where(x => x != null && x.ResourcesType != null && x.ResourcesType.ID == Plan.P + "water" && x.ResourceState == RowResourcesData.EResourceState.Liquid).Sum(x => x.Value) / 1e6).ToString("0.00") + " Mt; t/day made/used: "
                + string.Join(", ", MadePerDay.Keys.Union(UsePerDay.Keys).OrderBy(x => x).Select(x => Short(x) + " " + Plan.Get(MadePerDay, x).ToString("0.##") + "/" + Plan.Get(UsePerDay, x).ToString("0.##")).ToArray());
        }
    }
}
