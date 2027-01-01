// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Launch windows: looks for the cheapest and the quickest flight with the game's own Lambert solver over the same dates the
// mission planner looks at. The search runs on a worker thread.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using Data;
using Data.ScriptableObject;
using Game;
using Game.Info;
using Game.UI;
using Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements;
using Game.UI.Windows.Windows;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace ColonyInfo
{
    enum Kind { Optimal, Next, Fastest, Return }

    struct Trip { public bool Ok, Weak; public double Dep, Arr, Dv; }

    // What the chosen craft can do.
    class Craft
    {
        public SpacecraftType Type;
        public string Id, Name;
        public bool Sail;
        public double Dry, Fuel, Cargo, Exhaust, MaxDv, Accel, SailRange;

        internal static string Plain(string s) { return Regex.Replace(s ?? "", "<[^>]*>", "").Trim(); }

        internal static List<Craft> All(Company p)
        {
            var types = new HashSet<SpacecraftType>();
            foreach (var t in SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllSpacecraftType.GetUnlockRocketType(p)) types.Add(t);
            foreach (var s in MonoBehaviourSingleton<ShipManager>.Instance.ListAllSpaceShip)
                if (s != null && s.GetCompany() == p && s.GetTypeSpaceCraft() != null) types.Add(s.GetTypeSpaceCraft());
            var list = new List<Craft>();
            foreach (var t in types)
            {
                try
                {
                    if (t == null || t.LowOrbitContainer || t.MagneticCatapult || t.IsInterstellarShipOrAsteroidPullingShipFromFacility || t.InterstellarProbeSC || t.NotUsePorkchope) continue; // the last ones have no launch windows in the planner
                    var c = new Craft { Type = t, Id = t.ID, Name = Plain(t.Name), Sail = t.SolarSC, Dry = t.GetMass(p), Cargo = t.GetCargoCapacity(p) };
                    if (c.Sail) { c.SailRange = t.GetSolarRange(p); c.MaxDv = double.PositiveInfinity; }
                    else
                    {
                        c.Fuel = t.GetFuelCapacity(p);
                        c.Exhaust = t.GetExhaustV(p);
                        if (!(c.Dry > 0) || !(c.Fuel > 0) || !(c.Exhaust > 0)) continue;
                        c.MaxDv = c.Exhaust * Math.Log((c.Dry + c.Fuel) / c.Dry);
                        if (!t.ConstanceAcceleration) c.Accel = t.GetThrust(p) / ((c.Dry + c.Fuel) * 1000);
                    }
                    list.Add(c);
                }
                catch (Exception e) { Plugin.Warn("craft skipped", e); }
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        internal double FuelFor(double dv, double cargo) { return (Dry + cargo) * (Math.Exp(dv / Exhaust) - 1); }
    }

    // One destination, searched as seen from one origin.
    class Search
    {
        public ObjectInfo To;
        public Trip[] Trips = new Trip[4];
        public volatile bool Done;
        public Search Before; // the last result, shown until this one is done
        public DateTime NowDate;
        public double Now, SecPerUnit;
        OrbitPropagator a, b;
        double mu, t1, t2, dvToKm, first, span, minFlight, maxFlight, budget, accel, thrustFactor, later, soon;


        delegate ValueTuple<int, Vector3d, Vector3d> Solver(Vector3d r1, Vector3d r2, double mu, double dt, Vector3d v1);
        static readonly Solver solve = AccessTools.MethodDelegate<Solver>(AccessTools.Method(typeof(LambertPorkchop), "ComputeLambert2"));

        internal DateTime Date(double t) { return NowDate.AddSeconds((t - Now) * SecPerUnit); }

        // The body that circles the star: a moon, a station or an orbit is reached through its planet.
        internal static ObjectInfo Root(ObjectInfo oi)
        {
            for (int i = 0; i < 6 && oi != null; i++)
            {
                var up = oi.ParentObjectInfo;
                if (up == null || up == oi || Orbit(up) == null) break;
                oi = up;
            }
            return oi;
        }

        internal static OrbitUniversal Orbit(ObjectInfo oi)
        {
            var n = oi == null ? null : oi.NBody;
            return n == null ? null : n.GetComponent<OrbitUniversal>();
        }

        // Reads everything the search needs from the game. Main thread only.
        internal static Search Prepare(ObjectInfo from, ObjectInfo to, Craft craft)
        {
            var o1 = Orbit(from);
            var o2 = Orbit(to);
            var s = new Search { To = to, NowDate = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime };
            s.Now = GravityEngine.instance.GetPhysicalTimeDouble();
            s.SecPerUnit = GravityScaler.GetGameSecondPerPhysicsSecond();
            if (o1 == null || o2 == null || o1 == o2 || o1.centerNbody != o2.centerNbody) { s.Done = true; return s; }
            s.t1 = o1.GetPeriod();
            s.t2 = o2.GetPeriod();
            if (!(s.t1 > 0) || !(s.t2 > 0) || double.IsInfinity(s.t1) || double.IsInfinity(s.t2)) { s.Done = true; return s; }
            s.mu = o1.GetMu();
            s.a = OrbitPropagator.GetPropagator(o1);
            s.b = OrbitPropagator.GetPropagator(o2);
            var ge = GravityEngine.instance;
            s.dvToKm = GravityScaler.PositionScaletoSIUnits() / ge.lengthScale / s.SecPerUnit;
            if (ge.units != 0) s.dvToKm /= 1000;
            s.budget = craft == null ? double.PositiveInfinity : craft.MaxDv;
            s.accel = craft == null ? 0 : craft.Accel;
            var eco = MonoBehaviourSingleton<GameManager>.Instance.Economic;
            s.later = eco.DeltaVPickerButtonOptimalRoundResult;
            if (!(s.later > 0) || s.later > 1) s.later = 1;
            s.thrustFactor = eco.DeltaVMultiplayerCheckingThrust;

            // the dates the planner's chart covers (LambertPorkchop.ConvertReltoAbsolute)
            var plan = UIManager.Instance.GetWindow<PlanMissionWindow>();
            var chart = plan == null ? null : plan.lambertPorkchop;
            double orbits = chart == null ? 1 : chart.departNumOrbits, factor = chart == null ? 1 : chart.multiplayerSyndonicznyOkresObiegu;
            double lo = chart == null ? 0.1 : chart.minFlightTimeHohRel, hi = chart == null ? 2 : chart.maxFlightTimeHohRel;
            double longT = Math.Max(s.t1, s.t2), shortT = Math.Min(s.t1, s.t2);
            double period = factor * Math.Abs(1 / (1 / s.t1 - 1 / s.t2));
            if (!(period > 0) || period > 3 * longT) period = longT;
            double scale = 0.5 * (s.t2 + period);
            if (scale * hi > 600) scale = 600 / hi;
            s.span = Math.Max(orbits, 0.1) * period;
            // for a sail the planner shows no chart and flies on its opening pick, which adds a little for every day of waiting
            var picker = plan == null || craft == null || !craft.Sail ? null : plan.GetComponentInChildren<DeltaVPicker>(true);
            if (picker != null) s.soon = picker.dataGridToValueToSortPrecent;
            s.minFlight = scale * lo;
            s.maxFlight = scale * hi;
            // Far Transfer Window lets the planner fly longer to and from far bodies
            double hohmann = 0.5 * Math.Pow((Math.Pow(s.t1, 2.0 / 3) + Math.Pow(s.t2, 2.0 / 3)) / 2, 1.5);
            if (longT >= 6000 && longT / shortT >= 20 && s.span + s.maxFlight < 0.5 * hohmann
                && BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey("com.grimacester.solarexpanse.fartransferwindow"))
                s.maxFlight = 1.2 * hohmann;
            s.first = s.Now + eco.TimeAddToPlanMissionDays * 86400 / s.SecPerUnit;
            return s;
        }

        // Worker thread.
        internal void Run(bool next, bool fastest, bool back)
        {
            try
            {
                Trip best, fast;
                Scan(a, b, first, first + span, later, out best, out fast);
                Trips[(int)Kind.Optimal] = best;
                if (fastest) Trips[(int)Kind.Fastest] = fast;
                double synodic = Math.Abs(1 / (1 / t1 - 1 / t2));
                if (!(synodic > 0) || synodic > 3 * Math.Max(t1, t2)) synodic = Math.Max(t1, t2);
                if (best.Ok && next)
                {
                    Trip t;
                    Scan(a, b, best.Dep + 0.5 * synodic, best.Dep + 1.5 * synodic, 1, out t, out fast);
                    Trips[(int)Kind.Next] = t;
                }
                if (best.Ok && back)
                {
                    Trip t;
                    Scan(b, a, best.Arr, best.Arr + Math.Max(span, synodic), later, out t, out fast);
                    Trips[(int)Kind.Return] = t;
                }
            }
            catch (Exception e) { Plugin.Warn("window search", e); }
            Done = true;
        }

        double Cost(ref ValueTuple<Vector3d, Vector3d> p, ref ValueTuple<Vector3d, Vector3d> q, double dt)
        {
            var r = solve(p.Item1, q.Item1, mu, dt, p.Item2);
            return r.Item1 != 0 ? double.NaN : ((r.Item2 - p.Item2).magnitude + (r.Item3 - q.Item2).magnitude) * dvToKm;
        }

        bool Strong(double dv, double flight) { return accel <= 0 || dv * 1000 * thrustFactor / accel <= flight * SecPerUnit; }

        void Scan(OrbitPropagator from, OrbitPropagator to, double d0, double d1, double later, out Trip best, out Trip fast)
        {
            const int Nd = 100, Na = 160, near = 3; // 5 of the planner's 200 columns
            int bestI = 0;
            double bestSoon = double.MaxValue;
            best = new Trip { Dv = double.MaxValue };
            fast = new Trip();
            double quickest = double.MaxValue, a0 = d0 + minFlight, a1 = d1 + maxFlight, stepD = (d1 - d0) / Nd, stepA = (a1 - a0) / Na;
            var arrive = new ValueTuple<Vector3d, Vector3d>[Na + 1];
            for (int j = 0; j <= Na; j++) arrive[j] = to.PropagateToTime(a0 + j * stepA);
            for (int i = 0; i <= Nd; i++)
            {
                double d = d0 + i * stepD;
                var leave = from.PropagateToTime(d);
                for (int j = 0; j <= Na; j++)
                {
                    double t = a0 + j * stepA, flight = t - d;
                    if (flight <= minFlight) continue;
                    double dv = Cost(ref leave, ref arrive[j], flight);
                    // like the planner's Optimal button (DeltaVPicker.PreInit): a clearly later date has to be clearly cheaper
                    double wait = dv * (1 + soon * i / (Nd + 1));
                    if (soon > 0 ? wait < bestSoon : dv < (i - bestI < near ? best.Dv : best.Dv * later)) { bestSoon = wait; best = new Trip { Ok = true, Dep = d, Arr = t, Dv = dv }; bestI = i; }
                    if (dv <= budget && flight < quickest && Strong(dv, flight)) { quickest = flight; fast = new Trip { Ok = true, Dep = d, Arr = t, Dv = dv }; }
                }
            }
            // closer look around the cheapest point
            for (int round = 0; round < 3 && best.Ok; round++)
            {
                var c = best;
                stepD /= 4; stepA /= 4;
                for (int i = -4; i <= 4; i++)
                {
                    double d = c.Dep + i * stepD;
                    if (d < d0) continue;
                    var leave = from.PropagateToTime(d);
                    for (int j = -4; j <= 4; j++)
                    {
                        double t = c.Arr + j * stepA;
                        if (t - d <= minFlight) continue;
                        var land = to.PropagateToTime(t);
                        double dv = Cost(ref leave, ref land, t - d);
                        if (dv < best.Dv) best = new Trip { Ok = true, Dep = d, Arr = t, Dv = dv };
                    }
                }
            }
            if (!best.Ok) best.Dv = 0;
            best.Weak = best.Ok && !Strong(best.Dv, best.Arr - best.Dep);
        }
    }

    // The searches for the chosen origin, craft and options. One worker at a time.
    static class Finder
    {
        static readonly Dictionary<int, Search> found = new Dictionary<int, Search>();
        static string key = "";
        static int generation;
        static volatile bool busy;
        internal static volatile bool Fresh;

        // Runs when a game starts and on every load.
        internal static void NewGame() { Clear(); Recycling.Clear(); }

        internal static void Clear() { found.Clear(); key = ""; generation++; }

        internal static Search Get(int id) { Search s; return !found.TryGetValue(id, out s) ? null : s.Done ? s : s.Before; }

        static bool Past(Search s, double now) { foreach (var t in s.Trips) if (t.Ok && t.Dep < now) return true; return false; }

        // Starts the searches that are missing or out of date. Returns true while something is still being worked out.
        internal static bool Want(ObjectInfo from, List<ObjectInfo> to, Craft craft)
        {
            string k = from.id + "|" + (craft == null ? "" : craft.Id + craft.MaxDv.ToString("R", CultureInfo.InvariantCulture)) + "|" + Plugin.ShowNext.Value + Plugin.ShowFastest.Value + Plugin.ShowReturn.Value;
            if (k != key) { Clear(); key = k; }
            if (busy) return true;
            double now = GravityEngine.instance.GetPhysicalTimeDouble();
            var work = new List<Search>();
            foreach (var oi in to)
            {
                Search s;
                if (found.TryGetValue(oi.id, out s))
                {
                    bool old = now < s.Now || Past(s, now) || (now - s.Now) * s.SecPerUnit > 365.25 * 86400;
                    if (!old) continue;
                }
                try { work.Add(Search.Prepare(from, oi, craft)); }
                catch (Exception e) { Plugin.Warn("window search", e); work.Add(new Search { To = oi, Now = now, SecPerUnit = 1, Done = true }); }
            }
            if (work.Count == 0) return false;
            foreach (var s in work)
            {
                Search was;
                if (found.TryGetValue(s.To.id, out was)) { s.Before = was.Done ? was : was.Before; was.Before = null; }
                found[s.To.id] = s;
            }
            work.RemoveAll(s => s.Done);
            Fresh = true;
            if (work.Count == 0) return false;
            int mine = generation;
            bool next = Plugin.ShowNext.Value, fast = Plugin.ShowFastest.Value, back = Plugin.ShowReturn.Value;
            busy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { foreach (var s in work) { if (mine != generation) break; s.Run(next, fast, back); Fresh = true; } }
                finally { busy = false; Fresh = true; }
            });
            return true;
        }
    }

    // Whole numbers kept in the player's company, which the game saves: destinations, origin and craft travel with the save.
    static class Memo
    {
        const string Pre = "overview.";
        static Dictionary<string, int> Store { get { return MonoBehaviourSingleton<GameManager>.Instance.Player.CountSN; } }

        internal static int Get(string k, int none) { int v; return Store.TryGetValue(Pre + k, out v) ? v : none; }
        internal static void Set(string k, int v) { Store[Pre + k] = v; }
        internal static void Remove(string k) { Store.Remove(Pre + k); }

        internal static System.Reflection.MethodBase Saver()
        {
            foreach (var m in typeof(DictionaryStringInt).GetMethods())
                if (m.Name == "op_Implicit" && m.ReturnType == typeof(DictionaryStringInt)) return m;
            throw new MissingMethodException("DictionaryStringInt.op_Implicit");
        }

        // The game makes the entries for the save but never puts them in the list, so it saves an empty one.
        // Only our own are added. Runs last: Workable World Government adds its entries only to an empty list.
        internal static void OnSave(Dictionary<string, int> __0, DictionaryStringInt __result)
        {
            try
            {
                var list = AccessTools.Field(typeof(DictionaryStringInt), "stringInt").GetValue(__result) as List<StringInt>;
                if (list == null || __0 == null) return;
                foreach (var kv in __0)
                    if (kv.Key.StartsWith(Pre, StringComparison.Ordinal) && !list.Exists(x => x.key == kv.Key)) list.Add(new StringInt { key = kv.Key, val = kv.Value });
            }
            catch (Exception e) { Plugin.Warn("save", e); }
        }

        internal static List<KeyValuePair<string, int>> All(string start)
        {
            var list = new List<KeyValuePair<string, int>>();
            foreach (var kv in Store)
                if (kv.Key.StartsWith(Pre + start, StringComparison.Ordinal)) list.Add(new KeyValuePair<string, int>(kv.Key.Substring(Pre.Length), kv.Value));
            return list;
        }
    }

    // What people give back from the supplies they eat: Teddit's life_support.yaml (Habitability Rework returns water). Nothing without Teddit.
    static class Recycling
    {
        static List<KeyValuePair<ResourceDefinition, double>> rates;

        internal static List<KeyValuePair<ResourceDefinition, double>> Rates
        {
            get
            {
                if (rates != null) return rates;
                rates = new List<KeyValuePair<ResourceDefinition, double>>();
                try
                {
                    var t = AccessTools.TypeByName("Teddit.LifeSupportPatcher");
                    if (t == null) return rates;
                    var on = AccessTools.Property(t, "HasConfig");
                    if (on == null || !(bool)on.GetValue(null, null)) return rates;
                    foreach (var b in (IEnumerable)AccessTools.Field(t, "_byproducts").GetValue(null))
                    {
                        var x = Traverse.Create(b);
                        var rd = x.Field("Resource").GetValue<ResourceDefinition>();
                        if (rd != null && x.Field("Target").GetValue().ToString() == "Storage") rates.Add(new KeyValuePair<ResourceDefinition, double>(rd, x.Field("Rate").GetValue<double>()));
                    }
                }
                catch (Exception e) { Plugin.Warn("recycling", e); }
                return rates;
            }
        }

        internal static void Clear() { rates = null; }
    }
}
