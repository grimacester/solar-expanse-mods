// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The numbers behind EarthGov's industry, with no game types: what Earth has in a given year, how many mines and power plants
// that takes, and how much of each deposit is already gone. Counts for 2020 are the starting layout; everything else follows
// from growth. Building inputs, outputs and power come from the game's own data (Spec), so other mods' changes are respected.
using System;
using System.Collections.Generic;

namespace EarthGov
{
    // What one building does per day.
    class Spec
    {
        public double Use;                                                   // power used
        public double Make;                                                  // power made, without research
        public double Bonus = 1;                                             // power multiplier from research
        public Dictionary<string, double> In = new Dictionary<string, double>();
        public Dictionary<string, double> Out = new Dictionary<string, double>();
        public string Mines;                                                 // resource, for mines
        public double Rate;                                                  // t/day at quality 1, for mines
    }

    // What the save remembers that changes the plan.
    class Moment
    {
        public double Year;
        public Func<string, double> Extra = r => 1;                          // growth on top of the baseline, by good
        public Func<string, double> Sales = r => 0;                          // t/year sold lately, for goods Earth always covers
        public double Rivals = 1;                                            // more of everything for sale when rival companies buy too
        public int Fusion;                                                   // reactors online
        public int CoalMax = int.MaxValue;                                   // retired coal plants never come back
    }

    class Plan
    {
        internal const string
            Solar = "build_power_solar", Wind = "build_power_wind", Nuke = "build_power_nuke", Coal = "build_power_carbon", Fusion = "build_power_fusion",
            City = "build_habitatcity", Farm = "build_earthfarm", Steel = "build_alloysmelting", Glass = "build_glass", Plastic = "build_polymerproduction",
            Alloy = "build_exoticalloy", Chips = "build_electronicsfactory", Refinery = "build_fuel", Electro = "build_electrolysis",
            Water = "build_icemine", Metal = "build_metalmine", Silicon = "build_siliconmine", Carbon = "build_carbonmine", Rare = "build_raremine",
            Uran = "build_uranmine", Noble = "build_noblegasmine", Nitrogen = "build_nitrogenmine";

        internal const string P = "id_resource_";

        // The game's "Alloys" are id_resource_steel here, its "Exotic Alloys" are id_resource_alloy.
        // factories of 2020 and the good that decides their extra growth
        internal static readonly Dictionary<string, KeyValuePair<int, string>> Factories = new Dictionary<string, KeyValuePair<int, string>>
        {
            { City, new KeyValuePair<int, string>(27, null) }, { Farm, new KeyValuePair<int, string>(2, null) },
            { Steel, new KeyValuePair<int, string>(9, P + "steel") }, { Glass, new KeyValuePair<int, string>(9, P + "glass") },
            { Plastic, new KeyValuePair<int, string>(18, P + "plastic") }, { Alloy, new KeyValuePair<int, string>(3, P + "alloy") },
            { Chips, new KeyValuePair<int, string>(3, P + "chips") }, { Electro, new KeyValuePair<int, string>(137, P + "hydrogen") },     // 500 t of hydrogen a year
            { Refinery, new KeyValuePair<int, string>(143, P + "fuel") },
        };

        // mines, and the surplus per day Earth offers to space in 2020
        internal static readonly Dictionary<string, double> Mines = new Dictionary<string, double>
        {
            { Water, 5 }, { Metal, 9.25 }, { Silicon, 5.3 }, { Carbon, 5 }, { Uran, .25 }, { Nitrogen, 0 }, { Noble, .04 }, { Rare, 0 },
        };
        // the surplus grows with the industry up to this much per day; nitrogen is never sold, so Earth only makes what it uses
        static readonly Dictionary<string, double> Most = new Dictionary<string, double> { { Water, 20 }, { Metal, 10 }, { Silicon, 10 }, { Carbon, 20 }, { Uran, 2 } };
        double Surplus(string mine, double y) { double v = Mines[mine] * Growth(y), most; return Most.TryGetValue(mine, out most) ? Math.Min(most, v) : v; }
        internal const int RareMines = 6;

        // deposit quality in 2020, by resource; nitrogen and noble gas come from the air and are read from the game
        internal static readonly Dictionary<string, double> Quality = new Dictionary<string, double>
        {
            { P + "water", .6 }, { P + "metal", .5 }, { P + "silicon", .4 }, { P + "volatile", 1 }, { P + "uran", .05 }, { P + "raremetal", .1 },
            { P + "nitrogen", .78 }, { P + "noblegas", .0091 },
        };

        internal readonly Dictionary<string, Spec> Specs;
        internal double Early = .015, Late = .01, GoodsEarly = .0187, ChipsEarly = .0087, GoodsLate = .006, AlloysLate = .005, ChipGrowth = .0015, Margin = 1.05;
        internal int CoalCap = 20;

        internal Plan(Dictionary<string, Spec> specs) { Specs = specs; }

        static double Grow(double y, double early, double late)
        {
            if (y < 2020) y = 2020;
            return y <= 2100 ? Math.Pow(1 + early, y - 2020) : Math.Pow(1 + early, 80) * Math.Pow(1 + late, y - 2100);
        }

        // Size of the industry compared with 2020.
        internal double Growth(double y) { return Grow(y, Early, Late); }

        internal double Growth(string building, double y)
        {
            switch (building)
            {
                case City: return 1;
                case Farm: return 1.14 * Grow(y, ChipGrowth, ChipGrowth);    // 7,500 t of supplies a year is 2.28 farms
                case Electro:   // 137 plants in 2020, 300 in 2100, 700 in 2200, then very slow growth
                    return (y <= 2100 ? 137 * Math.Pow(300 / 137.0, Math.Max(0, y - 2020) / 80) : y <= 2200 ? 300 * Math.Pow(7 / 3.0, (y - 2100) / 100) : 700 * Math.Pow(1.002, y - 2200)) / 137;
                case Steel: return Grow(y, GoodsEarly, AlloysLate);
                case Glass: case Plastic: case Alloy: return Grow(y, GoodsEarly, GoodsLate);
                case Chips: return Grow(y, ChipsEarly, ChipGrowth);
                case Refinery:
                    if (y <= 2050) return Grow(y, Early, Late);
                    double full = Grow(2050, Early, Late), rest = 39.0 / 143;           // from 2200 a trickle: 39 refineries, 1,000 t a year
                    return y <= 2100 ? full : y >= 2200 ? rest : rest + (full - rest) * (2200 - y) / 100;
                default: return Growth(y);
            }
        }

        // Tonnes for sale at the start of a 2020 game, on top of five years of Earth's own use. Later starts get more, as the industry grew.
        internal static readonly Dictionary<string, double> ForSale = new Dictionary<string, double>
        {
            { P + "volatile", 10000 }, { P + "metal", 50000 }, { P + "silicon", 10000 }, { P + "water", 100000 }, { P + "fuel", 50000 },
            { P + "hydrogen", 50000 }, { P + "supply", 15000 }, { P + "glass", 20000 }, { P + "uran", 2000 },
        };
        // How much bigger Earth's trade in a good is than in 2020: its factories, or its mines' surplus.
        internal double StartScale(string res, double y)
        {
            if (res == P + "supply") return Growth(Farm, y) / Growth(Farm, 2020);
            foreach (var f in Factories) if (f.Value.Value == res) return Growth(f.Key, y);
            foreach (var m in Most) { Spec s; if (Specs.TryGetValue(m.Key, out s) && s.Mines == res) return Surplus(m.Key, y) / Surplus(m.Key, 2020); }
            return Growth(y);
        }

        static void Add(Dictionary<string, double> d, string k, double v) { double o; d.TryGetValue(k, out o); d[k] = o + v; }
        internal static double Get(Dictionary<string, double> d, string k) { double v; return d.TryGetValue(k, out v) ? v : 0; }
        internal static int Get(Dictionary<string, int> d, string k) { int v; return d.TryGetValue(k, out v) ? v : 0; }

        // Totals of a layout: tonnes made and used per day, power used and made.
        internal void Totals(Dictionary<string, int> n, Dictionary<string, double> quality, Dictionary<string, double> made, Dictionary<string, double> used, out double use, out double make)
        {
            use = make = 0;
            foreach (var kv in n)
            {
                Spec s; if (kv.Value <= 0 || !Specs.TryGetValue(kv.Key, out s)) continue;
                use += s.Use * kv.Value; make += s.Make * s.Bonus * kv.Value;
                foreach (var i in s.In) Add(used, i.Key, i.Value * kv.Value);
                foreach (var o in s.Out) Add(made, o.Key, o.Value * kv.Value);
                if (s.Mines != null) Add(made, s.Mines, s.Rate * Get(quality, s.Mines) * kv.Value);
            }
        }

        internal Dictionary<string, int> Layout(Moment at, Dictionary<string, double> quality)
        {
            var n = new Dictionary<string, int>();
            double unfed = 0;
            foreach (var f in Factories)
            {
                if (!Specs.ContainsKey(f.Key)) continue;
                double count = f.Value.Key * Growth(f.Key, at.Year);
                if (f.Key != City) count *= at.Rivals;
                if (f.Value.Value != null)
                {
                    // Fissiles for extra exotic alloy factories have to come from the players: Earth opens no mines for them.
                    double extra = at.Extra(f.Value.Value), i;
                    if (extra > 1 && Specs[f.Key].In.TryGetValue(P + "uran", out i)) unfed += i * (Math.Round(count * extra) - Math.Round(count));
                    count *= extra;
                }
                n[f.Key] = f.Key == Refinery ? (int)Math.Round(count) : Math.Max(1, (int)Math.Round(count));
            }
            for (int turn = 0; turn < 30; turn++)
            {
                var made = new Dictionary<string, double>(); var used = new Dictionary<string, double>(); double use, make; bool same = true;
                Totals(n, quality, made, used, out use, out make);
                foreach (var m in Mines)
                {
                    Spec s; if (!Specs.TryGetValue(m.Key, out s)) continue;
                    double rate = s.Rate * Get(quality, s.Mines);
                    int now = Get(n, m.Key), want = now;
                    if (m.Key == Rare) want = RareMines;
                    else if (rate > 0)
                    {
                        double spare = Surplus(m.Key, at.Year);
                        if (m.Key == Water) spare = Math.Min(Most[Water], spare + .15 * Get(used, s.Mines));         // keep five years of a growing use in storage
                        double goal = spare * at.Rivals * at.Extra(s.Mines) + at.Sales(s.Mines) / 365 - (m.Key == Uran ? unfed : 0);
                        want = Math.Max(0, (int)Math.Ceiling(now + (goal - Get(made, s.Mines) + Get(used, s.Mines)) / rate - 1e-6));
                    }
                    if (want != now) { n[m.Key] = want; same = false; }
                }
                if (Power(n, use, at)) same = false;
                if (same) break;
            }
            return n;
        }

        double Made(string id, bool research) { Spec s; return Specs.TryGetValue(id, out s) ? s.Make * (research ? s.Bonus : 1) : 0; }

        // Coal, solar and wind grow together and nuclear at half that rate, just enough for the demand. Research and fusion power
        // is on top and takes coal's place. Electrolysis plants run on solar and wind of their own, so hydrogen doesn't add coal. A reactor ends coal for good (solar and wind cover what it can't), then spare power ends nuclear.
        bool Power(Dictionary<string, int> n, double use, Moment at)
        {
            Spec el; double split = Specs.TryGetValue(Electro, out el) ? el.Use * Get(n, Electro) * Margin : 0, need = use * Margin - split;
            int coal = 0, sun = 0, nuke = 0;
            double pair = Made(Solar, false) + Made(Wind, false);
            for (double m = 1; m < 200; m += .005)
            {
                coal = Math.Min(CoalCap, (int)Math.Round(12 * m)); sun = (int)Math.Ceiling(150 * m - 1e-9); nuke = (int)Math.Round(2 * (1 + (m - 1) / 2));
                if (coal * Made(Coal, false) + sun * pair + nuke * Made(Nuke, false) >= need) break;
            }
            double each = Made(Solar, true) + Made(Wind, true), reactors = at.Fusion * Made(Fusion, true), clean = sun * each + nuke * Made(Nuke, true) + reactors;
            double perCoal = Made(Coal, true);
            int left = perCoal > 0 ? Math.Max(0, (int)Math.Ceiling((need - clean) / perCoal - 1e-9)) : 0;
            coal = at.Fusion > 0 ? 0 : Math.Min(Math.Min(coal, left), at.CoalMax);
            double missing = need - clean - coal * perCoal;
            if (missing > 0 && each > 0) sun += (int)Math.Ceiling(missing / each - 1e-9);
            if (each > 0) sun += (int)Math.Ceiling(split / each - 1e-9);
            need += split;
            if (at.Fusion > 0 && coal == 0 && Made(Nuke, true) > 0)
                nuke = Math.Min(nuke, Math.Max(0, (int)Math.Ceiling((need - sun * each - reactors) / Made(Nuke, true) - 1e-9)));
            bool changed = Get(n, Coal) != coal || Get(n, Solar) != sun || Get(n, Nuke) != nuke || Get(n, Fusion) != at.Fusion;
            n[Coal] = coal; n[Solar] = n[Wind] = sun; n[Nuke] = nuke; n[Fusion] = at.Fusion;
            return changed;
        }

        // Tonnes mined between 2020 and a year on the baseline path. Rare metals switch to the poorer deposit when the good one is empty.
        internal Dictionary<string, double> Mined(double year, Dictionary<string, double> quality)
        {
            var sum = new Dictionary<string, double>();
            var q = new Dictionary<string, double>(quality);
            for (double y = 2020; y < year; y++)
            {
                q[P + "raremetal"] = Get(sum, P + "raremetal") < RichRare ? .1 : .05;
                var n = Layout(new Moment { Year = y }, q);
                double part = Math.Min(1, year - y) * 365;
                foreach (var m in Mines)
                {
                    Spec s; if (!Specs.TryGetValue(m.Key, out s)) continue;
                    Add(sum, s.Mines, Get(n, m.Key) * s.Rate * Get(q, s.Mines) * part);
                }
            }
            return sum;
        }

        internal const double RichRare = 4400, MidRare = 292000, PoorRare = 802000;

        // Target price as a share of normal, from what is in storage.
        // use = what Earth's own industry takes per year, sales = sold per year lately, comfy = the stock Earth started with.
        internal static double PriceTarget(double stock, double use, double sales, double comfy, double floor, bool neverAbove)
        {
            double year = use + sales, comfort = Math.Max(5 * year, comfy), t = 1;
            if (comfort <= 0) return 1;
            if (stock >= comfort)
            {
                double k = stock / comfort;
                t = k <= 2 ? 1 - .25 * (k - 1) : k <= 4 ? .75 - .125 * (k - 2) : .5;
            }
            else if (year > 0)
            {
                double y = stock / year;
                t = y >= 5 ? 1 : y >= 3 ? 1.1 - .05 * (y - 3) : y >= 1 ? 1.25 - .075 * (y - 1) : y >= .25 ? 1.5 - .25 * (y - .25) / .75 : 1.5;
            }
            t = Math.Max(floor, t);
            return neverAbove ? Math.Min(1, t) : t;
        }
    }
}
