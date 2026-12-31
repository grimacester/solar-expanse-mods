// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Launch windows: looks for the cheapest and the quickest flight with the game's own Lambert solver over the same dates the
// mission planner looks at. The search runs on a worker thread. Alarms are stored in the save and looked at once a game day.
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
using Game.UI.Windows.Windows;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace ColonyOverview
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
                    if (t == null || t.LowOrbitContainer || t.MagneticCatapult || t.IsInterstellarShipOrAsteroidPullingShipFromFacility || t.InterstellarProbeSC) continue;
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
        public DateTime NowDate;
        public double Now, SecPerUnit;
        OrbitPropagator a, b;
        double mu, t1, t2, dvToKm, first, span, minFlight, maxFlight, budget, accel, thrustFactor;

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
                Scan(a, b, first, first + span, out best, out fast);
                Trips[(int)Kind.Optimal] = best;
                if (fastest) Trips[(int)Kind.Fastest] = fast;
                double synodic = Math.Abs(1 / (1 / t1 - 1 / t2));
                if (!(synodic > 0) || synodic > 3 * Math.Max(t1, t2)) synodic = Math.Max(t1, t2);
                if (best.Ok && next)
                {
                    Trip t;
                    Scan(a, b, best.Dep + 0.5 * synodic, best.Dep + 1.5 * synodic, out t, out fast);
                    Trips[(int)Kind.Next] = t;
                }
                if (best.Ok && back)
                {
                    Trip t;
                    Scan(b, a, best.Arr, best.Arr + Math.Max(span, synodic), out t, out fast);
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

        void Scan(OrbitPropagator from, OrbitPropagator to, double d0, double d1, out Trip best, out Trip fast)
        {
            const int Nd = 100, Na = 160;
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
                    if (dv < best.Dv) best = new Trip { Ok = true, Dep = d, Arr = t, Dv = dv };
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

        internal static void Clear() { found.Clear(); key = ""; generation++; }

        internal static Search Get(int id) { Search s; return found.TryGetValue(id, out s) && s.Done ? s : null; }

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
                    var t = s.Trips[0];
                    bool old = now < s.Now || t.Ok && t.Dep < now || (now - s.Now) * s.SecPerUnit > 365.25 * 86400;
                    if (!old) continue;
                }
                try { work.Add(Search.Prepare(from, oi, craft)); }
                catch (Exception e) { Plugin.Warn("window search", e); work.Add(new Search { To = oi, Now = now, SecPerUnit = 1, Done = true }); }
            }
            if (work.Count == 0) return false;
            foreach (var s in work) found[s.To.id] = s;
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

    // Whole numbers kept in the player's company, which the game saves: destinations, origin, craft and alarms travel with the save.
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

    static class Alarms
    {
        static readonly System.Reflection.FieldInfo noteText = AccessTools.Field(typeof(NotificationData), "notification");
        static readonly System.Reflection.FieldInfo savedNotes = AccessTools.Field(typeof(NotificationManager), "notificationsDataSave");
        static readonly DateTime zero = new DateTime(1900, 1, 1);

        static string Key(Kind k, int from, int to) { return "alarm." + (int)k + "." + from + "." + to; }
        internal static int Day(DateTime d) { return (int)(d - zero).TotalDays; }
        internal static bool IsSet(Kind k, int from, int to) { return Memo.Get(Key(k, from, to), 0) != 0; }

        internal static void Toggle(Kind k, int from, int to, DateTime date)
        {
            if (IsSet(k, from, to)) Memo.Remove(Key(k, from, to));
            else Memo.Set(Key(k, from, to), Day(date));
        }

        // Runs when a game starts and on every load.
        internal static void Hook(TimeController __instance)
        {
            Finder.Clear();
            __instance.onEachDayChange -= OnDay;
            __instance.onEachDayChange += OnDay;
        }

        static void OnDay(double _)
        {
            try
            {
                if (MonoBehaviourSingleton<GameManager>.Instance.Player == null) return;
                List<KeyValuePair<string, int>> due = null;
                int today = Day(MonoBehaviourSingleton<TimeController>.Instance.CurrentTime) + Plugin.AlarmDays.Value;
                foreach (var kv in Memo.All("alarm."))
                    if (today >= kv.Value) (due ?? (due = new List<KeyValuePair<string, int>>())).Add(kv);
                if (due == null) return;
                foreach (var kv in due)
                {
                    Memo.Remove(kv.Key);
                    var p = kv.Key.Split('.');
                    Ring((Kind)int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]), zero.AddDays(kv.Value));
                }
            }
            catch (Exception e) { Plugin.Warn("launch alarm", e); }
        }

        static void Ring(Kind kind, int from, int to, DateTime date)
        {
            var bodies = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            var a = bodies.GetByID(from);
            var b = bodies.GetByID(to);
            if (a == null || b == null || b.IsInGameDestroy) return;
            if (kind == Kind.Return) { var x = a; a = b; b = x; }
            var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
            var src = nm.GetNotification(ENotificationActionAfterClick.Schedule);
            if (src != null && noteText != null)
            {
                var note = UnityEngine.Object.Instantiate(src);
                noteText.SetValue(note, "Launch window: {0} to {1}, {2}");
                note.addExtraText = false;
                // The game saves notices by type only; ours would come back with the original's text, so keep it out of the save.
                IList saved = null;
                var s = savedNotes == null ? null : savedNotes.GetValue(nm);
                if (s != null) saved = AccessTools.Field(s.GetType(), "listNotification").GetValue(s) as IList;
                int before = saved == null ? 0 : saved.Count;
                var go = a;
                nm.ShowNotification(note, MonoBehaviourSingleton<GameManager>.Instance.Player, b, () => go.MyOnMouseUpAsButton2(false, false),
                    new object[] { a.ObjectNameHighLight, b.ObjectNameHighLight, OverviewWindow.Date(date) });
                if (saved != null && saved.Count == before + 1) saved.RemoveAt(before);
            }
            if (Plugin.AlarmPauses.Value) MonoBehaviourSingleton<TimeController>.Instance.PauseGame();
            Plugin.Log.LogInfo("Launch alarm: " + a.ObjectName + " to " + b.ObjectName + ", " + OverviewWindow.Date(date));
        }
    }
}
