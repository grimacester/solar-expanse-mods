// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Cyclic Fastest Fix
// Cyclic routes set to FASTEST fly fast only on the leg you plan by hand. Every later leg is planned in the
// background, and the game's Fastest pick there is limited by the planner's "effective delta-v", which the
// background planner never updates (PlanMissionWindow.Update skips it for code planning). The value left
// over is tiny, so no fast cell qualifies and the leg falls back to the slow minimum-energy path
// (seen: Earth -> Titan orbit taking 6 years on a Fusion Large ship set to Fastest).
// This sets that delta-v before the background Fastest pick, the same way the planner does on screen,
// using the ship's full fuel tank. Hand planning is untouched.
// 1.1.0: solar sails on very short legs. The planner forces a minimum fuel load of 1 t (CalculateCostInFuel),
// and for a sail the fuel "need" it reports is whatever of that load is left after the leg. On a leg with
// almost no delta-v (a station to an asteroid captured around the same planet: the asteroid's gravity is ~0)
// nothing is burnt, so the sail "needs" 1 t but has no tank, and CheckSCNoLVFuelOk (unlike its sibling
// CheckMaxCapacityFuelOk) has no sail exemption: the background leg fails every time with WrongScNoLVFuelOk.
// For a ship with no fuel tank at all, the fuel need, leftover and fuel load are set to 0 after the game works
// them out, so the leg plans and no propellant is taken from the start's storage.
// 1.2.0: the background Fastest search tests every plot cell with the full launch check, which includes
// "is the cargo still in the start's storage". When two routes leave the same body on the same day, both pass
// the cargo check when they are queued, the first one launches and takes the stock, and every cell of the second
// then fails on cargo alone. The game finds no cell ("fail to find" in Player.log), falls back to its slow
// first pick and launches anyway (seen: CYC TITAN ORBIT-MARS H2O, 1,799 days instead of ~1 year). The search now
// runs with the game's own DontCheckRemoveResources switch on, so the trajectory is chosen on fuel, thrust and
// life support only; the switch is put back right after. A leg that hits this is logged.
// 1.3.0: such a leg is no longer launched with cargo that was never taken from storage (the game's
// "RemoveResource not remove resource"). Its creation is skipped and the route re-plans the next day from the real
// stock, so the route's own cargo setting decides: Wait for cargo waits, Fly with what is available takes what is there
// (design choice, 2026-12-10).
// 1.4.0: cargo queue for Wait-for-cargo routes at one body: the longest-waiting route loads first (see CargoQueue).
// 1.4.1: the 5-day re-check only for routes really sharing stock with another waiting route (lag fix).
// 1.5.0: background Fastest is limited to the delta-v the start's stored propellant can give each ship (fleet shares it),
// so a leg is not planned to burn more fuel than the start holds.
// 1.5.1: the real MARS -> LUNA cause: the leg asked to LOAD 1,224 t (burn ~51 t + leftover) from 1,072 t in storage. A cyclic
// leg now loads what the storage holds when that covers the burn (see TrimToStock).
// 1.5.2: near-zero legs no longer fail the tank check on a rounding of the minimum fuel (see TinyLegPatch).
// 1.6.0: cargo reserve. A cyclic route leaves CargoReserve.ReserveTonnes (10 t) of each of its cargo resources at the
// pickup body, so industry there that uses the same resource is not starved. While the game works out a route's load
// (ObjectInfoData.CreatedCargoToTakeNormal) the start's stock reads ReserveTonnes lower, so the game's own rules do the
// rest: Fly with what is available takes stock minus the reserve; Wait for cargo waits until the load plus the reserve
// is there. Propellant and life-support supplies are not held back (the near-zero legs' 1 t minimum is propellant).
// 1.7.4: a leg held back because its cargo was gone no longer counts as flown for routes that end after N flights or X tonnes
// (the game counts when it queues the leg, before this fix sees it; see Booking). The last leg of such a route is held too: the game
// ended the route when it queued that leg, so nothing was left to hold; now the route ends when the leg is really planned.
// 1.7.5: after a load the notices about a route's launcher no longer come back with the words of the game's own.
// 1.7.2: a launcher that Airless Launcher Fix has switched off because of the air counts as gone here: once there is another
// working launcher on that body (magnetic rails), the route moves to it.
// 1.7.1: the switch below is written to the save too. The game saves its own copy of each route, made when the route was planned,
// so every load brought the old launcher back and the switch and its notification came again.
// 1.7.0: a surface-to-orbit route whose launch building is gone (rails demolished after an elevator was built) waited forever
// without a word: it asks for one launcher type, and the game never picks another. It now switches to the launcher that is
// there and says so in a notification (see LostLauncherPatch; cfg [LostLauncher] SwitchLauncher).
// 1.6.1: log only real changes: a route that keeps cycling through the same states (every catapult launch) writes each state once per
// 180 game days, plus one line when it has sat in one waiting state for 60 days.
// 1.5.9: less log noise: 'Route tick' per ship (fleets no longer flip-flop), repeated fuel lines once per game day.
// 1.5.8: a background cyclic leg whose picked cell has no transfer tries the next workable cell (see NoTransferRescuePatch).
// 1.5.7: queue keeps a waiting route's place across the game's 30-day re-check (stale after 45 days, was 20); MaxHoldDays default 180; diagnostics log on change.
// 1.5.6: route diagnostics: 'Cargo check' (game vs queue verdict, planned load) and 'Route tick' (status, ship location) lines.
// 1.5.5: cargo queue holds a later route back for at most MaxHoldDays (60); queue re-check fixed (cyclic tick passes sc = null).
// 1.5.4: near-zero legs load the game's forced 1 t minimum when the start has it (TinyLegPatch).
// 1.5.3: a near-zero leg (< 1 t) from a start with no propellant of the ship's type flies on the fuel aboard (TinyLegPatch).
using System;
using System.Collections.Generic;
using System.Linq;
using Game;
using Game.Info;
using Manager;
using Game.ObjectInfoDataScripts;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI.Windows.Elements.CycleMissionElements.CyclicalMissionNew;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements;

namespace CyclicFastestFix
{
    [BepInPlugin("com.grimacester.solarexpanse.cyclicfastestfix", "Cyclic Fastest Fix", "1.7.5")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> LogPicks, QueueOn, SwitchLauncher;
        internal static ConfigEntry<int> RecheckDays, MaxHoldDays;
        internal static ConfigEntry<double> ReserveTonnes;

        void Update() { HoldShortLegPatch.Tick(); }

        // 1.5.9: the same line (same leg, same numbers) is written at most once per game day. The planner runs its fuel
        // checks several times per plan, which wrote 4-10 identical lines in a row.
        static readonly Dictionary<string, DateTime> lastLine = new Dictionary<string, DateTime>();
        internal static bool Fresh(string line)
        {
            try
            {
                var tc = MonoBehaviourSingleton<TimeController>.Instance;
                var now = tc != null ? tc.CurrentTime : DateTime.MinValue;
                lock (lastLine)
                {
                    DateTime t;
                    if (lastLine.TryGetValue(line, out t) && (now - t).TotalDays < 1 && now >= t) return false;
                    if (lastLine.Count > 2000) lastLine.Clear();
                    lastLine[line] = now;
                }
            }
            catch { }
            return true;
        }

        // 1.6.1: true when this route has not written this state in the last <days> game days (or an earlier save was loaded).
        static readonly Dictionary<string, DateTime> stateAt = new Dictionary<string, DateTime>();
        internal static bool NewState(string kind, CycleMissionsData route, string state, DateTime now, double days)
        {
            string key = kind + "|" + route.customNameFromPlanMission + "|" + (route.A != null ? route.A.ObjectName : "") + "|" + (route.B != null ? route.B.ObjectName : "") + "|" + state;
            lock (stateAt)
            {
                DateTime t;
                if (stateAt.TryGetValue(key, out t) && now >= t && (now - t).TotalDays < days) return false;
                if (stateAt.Count > 5000) stateAt.Clear();
                stateAt[key] = now;
                return true;
            }
        }

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Fix the background legs of cyclic routes (Fastest, cargo queue, cargo reserve, fuel checks). This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Cyclic Fastest Fix is switched off in its config"); return; }
            LogPicks = Config.Bind("Debug", "LogPicks", true, "Log the delta-v used for the first background Fastest picks.");
            QueueOn = Config.Bind("CargoQueue", "Enabled", true, "Wait-for-cargo routes at the same body load in the order they started waiting.");
            RecheckDays = Config.Bind("CargoQueue", "RecheckDays", 5, "How often a waiting route re-checks the stock (the game alone waits 30 days).");
            MaxHoldDays = Config.Bind("CargoQueue", "MaxHoldDays", 180, "A waiting route holds later routes back for at most this many game days; after that, routes whose cargo is there load without it.");
            ReserveTonnes = Config.Bind("CargoReserve", "ReserveTonnes", 10.0, "Tonnes of each cargo resource a cyclic route always leaves at its pickup body, so local industry using it keeps running (0 = off). Propellant and life-support supplies are not held back.");
            SwitchLauncher = Config.Bind("LostLauncher", "SwitchLauncher", true, "When the launch building a surface-to-orbit route uses no longer exists on that body, switch the route to the best launcher that is there, and say so in a notification. Off = the route waits forever, as in the base game.");
            new Harmony("com.grimacester.solarexpanse.cyclicfastestfix").PatchAll();
            Log.LogInfo("Cyclic Fastest Fix 1.7.5 active (lost launcher switch " + (SwitchLauncher.Value ? "on" : "off") + ", cargo reserve " + ReserveTonnes.Value.ToString("0.#") + " t, no-transfer rescue, near-zero legs fly on fuel aboard, Fastest delta-v within fuel on hand, propellant load trimmed to stock, tankless sail fuel, cargo race, cargo queue)");
        }
    }

    [HarmonyPatch(typeof(PMTabSchedule), "ButtonFastestClickButton")]
    static class FastestPatch
    {
        static readonly AccessTools.FieldRef<PMTabSchedule, PMPorkchop> fPork = AccessTools.FieldRefAccess<PMTabSchedule, PMPorkchop>("porkchop");
        static int logged, capLogged;
        static readonly System.Reflection.MethodInfo mHermes = AccessTools.PropertyGetter(typeof(PMMissionParameter), "StartHermesCase");
        static readonly System.Reflection.MethodInfo mFuelType = AccessTools.PropertyGetter(typeof(PMMissionParameter), "FuelNeedToStart");

        // Propellant of the ship's fuel type in the storage the game takes it from (the same place CheckCanRemoveFuel looks).
        // -1 = unknown or unlimited (the company's home body can buy fuel).
        internal static double FuelOnHand(PMMissionParameter par)
        {
            try
            {
                var company = par.FlyCompany;
                var at = mHermes != null ? mHermes.Invoke(par, null) as ObjectInfo : null;
                if (at == null) at = par.Start;
                var fuel = mFuelType != null ? mFuelType.Invoke(par, null) as ScriptableObjectScripts.ResourceDefinition : null;
                if (company == null || at == null || fuel == null) return -1;
                if (ReferenceEquals(par.Start, company.mainObjectInfo) || ReferenceEquals(at, company.mainObjectInfo)) return -1;
                var data = at.GetObjectInfoData(company);
                if (data == null) return -1;
                return Convert.ToDouble(data.CheckResources(fuel));
            }
            catch { return -1; }
        }

        static void Prefix(PMTabSchedule __instance)
        {
            try
            {
                var w = __instance.PlanMissionWindow;
                if (w == null || !w.ForCode) return;   // on screen the game keeps it current itself
                var par = w.PMMissionParameter;
                var pork = fPork(__instance);
                if (par == null || par.SC == null || par.CargoAll == null || pork == null) return;
                var type = par.SC.GetTypeSpaceCraft();
                if (type == null || type.SolarSC) return;
                double ve = type.GetExhaustV(par.FlyCompany);
                double dry = (double)par.SC.GetMass() + par.CargoAll.CargoCurrent;
                double tank = type.GetFuelCapacity(par.FlyCompany);
                if (!(ve > 0) || !(dry > 0) || !(tank > 0)) return;
                int eff = (int)(ve * Math.Log((dry + tank) / dry));   // same formula as the planner window
                float old = pork.EffectiveDeltaVOld;
                // 1.5.0: a cyclic leg takes its propellant from the start's storage. Fastest with a full tank can need far more
                // than the storage holds (seen: MARS -> LUNA, 2 Zeus, Mars orbit 1.07 kt: WrongRemoveFuel every try). Limit the
                // delta-v to what the stored propellant can give each ship, so Fastest means "fastest the fuel on hand allows".
                double stock = -1; int ships = 1;
                if (par.ForCyclicalMission) { stock = FuelOnHand(par); try { ships = Math.Max(1, par.SCCount); } catch { } }
                string why = "full tank " + tank.ToString("N0") + " t";
                if (stock >= 0 && stock / ships < tank)
                {
                    double per = stock / ships;
                    int capEff = per > 0 ? (int)(ve * Math.Log((dry + per) / dry)) : 0;
                    if (capEff < eff)
                    {
                        eff = capEff;
                        why = "fuel on hand " + stock.ToString("N0") + " t for " + ships + " ship(s), full tank " + tank.ToString("N0") + " t";
                        pork.SetEffectiveDeltaV(eff);
                        if (Plugin.LogPicks.Value && capLogged++ < 50)
                            Plugin.Log.LogInfo(string.Format("Background Fastest {0} -> {1}: delta-v limit {2:N0} -> {3:N0} ({4})",
                                par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, old, eff, why));
                        return;
                    }
                }
                if (eff <= old) return;
                pork.SetEffectiveDeltaV(eff);
                if (Plugin.LogPicks.Value && logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Background Fastest {0} -> {1}: delta-v limit {2:N0} -> {3:N0} ({4})",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, old, eff, why));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Cyclic Fastest Fix skipped: " + e.Message); }
        }
    }

    // 1.2.0: background Fastest search picks the trajectory without the cargo-in-storage test (see header).
    [HarmonyPatch(typeof(PMTabSchedule), "ButtonFastestClickButton")]
    static class CargoRacePatch
    {
        static int logged;
        static readonly System.Reflection.MethodInfo mCargo = AccessTools.Method(typeof(PMMissionParameter), "CheckCanRemoveResourcesCargo");

        static void Prefix(PMTabSchedule __instance, out PMMissionParameter __state)
        {
            __state = null;
            try
            {
                var w = __instance.PlanMissionWindow;
                if (w == null || !w.ForCode) return;
                var par = w.PMMissionParameter;
                if (par == null || !par.ForCyclicalMission || par.DontCheckRemoveResources) return;
                bool cargoThere = true;
                try { if (mCargo != null) cargoThere = (bool)mCargo.Invoke(par, null); } catch { }
                par.DontCheckRemoveResources = true;
                __state = par;
                if (!cargoThere && logged++ < 30)
                    Plugin.Log.LogWarning(string.Format("Background Fastest {0} -> {1}: the cargo is no longer all in the start's storage (another leg took it); trajectory picked without that check",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Cargo race fix skipped: " + e.Message); }
        }

        static void Finalizer(PMMissionParameter __state)
        {
            try
            {
                if (__state == null) return;
                __state.DontCheckRemoveResources = false;
                if (Plugin.LogPicks.Value && logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Background Fastest {0} -> {1}: {2:N0} days",
                        __state.Start == null ? "?" : __state.Start.ObjectName, __state.Target == null ? "?" : __state.Target.ObjectName,
                        (__state.Arrival - __state.DepartureTimeDate).TotalDays));
            }
            catch { }
        }
    }

    // 1.3.0: a background cyclic leg whose cargo is no longer in the start's storage is not created; the route
    // re-plans from the real stock the next day (Wait for cargo waits, Fly with what is available takes what is there).
    [HarmonyPatch(typeof(PMTabSchedule), "OnClickScheduleButtonForCode")]
    static class HoldShortLegPatch
    {
        static int logged;
        static readonly System.Reflection.MethodInfo mCargo = AccessTools.Method(typeof(PMMissionParameter), "CheckCanRemoveResourcesCargo");
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
        static readonly System.Collections.Generic.List<KeyValuePair> pending = new System.Collections.Generic.List<KeyValuePair>();
        internal class KeyValuePair { public SpaceCraftCyclicalMissionController ctrl; public CycleMissionsData cd; }

        static bool Prefix(PMTabSchedule __instance, ref Game.Info.MissionInfo __result)
        {
            Booking.Entry booked = null;
            try { booked = Booking.Take(__instance); } catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("Count of a leg not found: " + e.Message); }
            bool go = Decide(__instance, ref __result, booked);
            if (go && booked != null && booked.ends)
            {
                // What the game does when it queues the last leg, done just before that leg is planned.
                try { MonoBehaviourSingleton<CycleMissionManager>.Instance.RemoveCycleMission(booked.cd); }
                catch (Exception e) { Plugin.Log.LogWarning("Finished route not ended: " + e.Message); }
            }
            return go;
        }

        static bool Decide(PMTabSchedule __instance, ref Game.Info.MissionInfo __result, Booking.Entry booked)
        {
            try
            {
                var w = __instance.PlanMissionWindow;
                if (w == null || !w.ForCode) return true;
                var par = w.PMMissionParameter;
                if (par == null || !par.ForCyclicalMission || par.LoadingFromSave || par.DontCheckRemoveResources || mCargo == null) return true;
                var gm = Manager.GameManager.Instance;
                if (gm == null || par.FlyCompany == null || par.FlyCompany != gm.Player) return true;
                if ((bool)mCargo.Invoke(par, null)) return true;
                var sp = par.SC as CustomUpdate.Spacecraft;
                var ctrl = sp != null ? sp.CraftCyclicalMissionController : null;
                var cd = sp != null ? sp.CycleMissionsData : null;
                if (ctrl == null || cd == null) return true;   // can't hand it back to the route: leave it to the game
                bool fromA = par.Start == cd.A;
                var setting = fromA ? cd.CargoStart : cd.CargoEnd;
                lock (pending) pending.Add(new KeyValuePair { ctrl = ctrl, cd = cd });
                if (booked != null && booked.cd == cd) booked.TakeBack(ctrl);
                __result = null;
                if (logged++ < 40)
                    Plugin.Log.LogWarning(string.Format("Cyclic leg {0} -> {1} ({2}) held back: its cargo was taken by another leg before launch. The route re-plans from the real stock ({3}).",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName,
                        cd.customNameFromPlanMission, setting == ECargoStart.WaitForCargoToFill ? "waits for cargo" : "flies with what is there"));
                return false;
            }
            catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("Short-cargo hold skipped: " + e.Message); return true; }
        }

        // Next frame, after the game has marked the route as "plan made": clear that so the route plans again.
        internal static void Tick()
        {
            if (pending.Count == 0) return;
            KeyValuePair[] items;
            lock (pending) { items = pending.ToArray(); pending.Clear(); }
            foreach (var it in items)
            {
                try
                {
                    it.ctrl.CycleMissionPlanFlyWas = false;
                    fLastTry(it.ctrl) = null;
                    it.cd.wasSetPMParameterForCodeJobSystem = false;
                }
                catch (Exception e) { Plugin.Log.LogWarning("Route re-plan reset failed: " + e.Message); }
            }
        }
    }

    // 1.7.4: what the game counted for a leg (flights, tonnes) when it queued it, until the leg is really planned.
    static class Booking
    {
        internal class Entry
        {
            internal CycleMissionsData cd; internal int flights, times; internal bool ends; internal float at;
            internal readonly List<System.Collections.Generic.KeyValuePair<EndsResourceCountData, double[]>> sums = new List<System.Collections.Generic.KeyValuePair<EndsResourceCountData, double[]>>();

            internal Entry(CycleMissionsData r)
            {
                cd = r; flights = fFlights(r);
                var t = r.EndsData as EndsDataThisManyTimes; if (t != null) times = fTimes(t);
                var sum = r.EndsData as EndsDataResourceCount;
                if (sum == null) return;
                foreach (var side in new[] { sum.EndsResourceCountDataA, sum.EndsResourceCountDataB })
                    if (side != null && side.listData != null)
                        sums.Add(new System.Collections.Generic.KeyValuePair<EndsResourceCountData, double[]>(side, side.listData.Select(d => (double)d.count).ToArray()));
            }

            // Back to what it was before the leg was queued.
            internal void TakeBack(SpaceCraftCyclicalMissionController ctrl)
            {
                fLater(ctrl) = null;
                fFlights(cd) = flights;
                var t = cd.EndsData as EndsDataThisManyTimes; if (t != null) fTimes(t) = times;
                foreach (var kv in sums)
                {
                    var l = kv.Key.listData;   // the first load of a resource adds its own line
                    if (l.Count > kv.Value.Length) l.RemoveRange(kv.Value.Length, l.Count - kv.Value.Length);
                    for (int i = 0; i < kv.Value.Length && i < l.Count; i++) l[i].count = kv.Value[i];
                }
            }
        }

        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLater =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("cycleMissionPlanFlyWasCancelAndCreatedLaterDate");
        static readonly AccessTools.FieldRef<CycleMissionsData, int> fFlights = AccessTools.FieldRefAccess<CycleMissionsData, int>("countMission");
        static readonly AccessTools.FieldRef<EndsDataThisManyTimes, int> fTimes = AccessTools.FieldRefAccess<EndsDataThisManyTimes, int>("count");
        static readonly Dictionary<SpaceCraftCyclicalMissionController, Entry> open = new Dictionary<SpaceCraftCyclicalMissionController, Entry>();
        static Entry now;   // while the game queues a leg

        internal static Entry Take(PMTabSchedule tab)
        {
            var w = tab.PlanMissionWindow;
            var par = w == null ? null : w.PMMissionParameter;
            if (par == null || !par.ForCyclicalMission || par.LoadingFromSave) return null;
            var sp = par.SC as CustomUpdate.Spacecraft;
            var ctrl = sp == null ? null : sp.CraftCyclicalMissionController;
            Entry e;
            if (ctrl == null || !open.TryGetValue(ctrl, out e)) return null;
            open.Remove(ctrl);
            return e.cd == sp.CycleMissionsData ? e : null;
        }

        [HarmonyPatch]
        static class QueuePatch
        {
            static readonly System.Reflection.MethodInfo target = typeof(SpaceCraftCyclicalMissionController).GetNestedTypes(AccessTools.all)
                .Select(t => t.GetMethod("<TryPlanCycleMission>b__0", AccessTools.all)).FirstOrDefault(m => m != null);
            static readonly System.Reflection.FieldInfo fRoute = target == null ? null : AccessTools.Field(target.DeclaringType, "cycleMissionsData");
            static readonly System.Reflection.FieldInfo fCtrl = target == null ? null : AccessTools.Field(target.DeclaringType, "<>4__this");

            static bool Prepare() { return fRoute != null && fCtrl != null; }
            static System.Reflection.MethodBase TargetMethod() { return target; }

            static void Prefix(object __instance)
            {
                now = null;
                try
                {
                    var r = fRoute.GetValue(__instance) as CycleMissionsData;
                    if (r != null && r.Company != null && r.Company == GameManager.Instance.Player) now = new Entry(r);
                }
                catch { now = null; }
            }

            static Exception Finalizer(object __instance, Exception __exception)
            {
                var e = now; now = null;
                var ctrl = fCtrl.GetValue(__instance) as SpaceCraftCyclicalMissionController;
                if (e != null && ctrl != null)
                {
                    if (open.Count > 2000) open.Clear();
                    open[ctrl] = e;
                }
                return __exception;
            }
        }

        [HarmonyPatch(typeof(CycleMissionManager), "RemoveCycleMission", new[] { typeof(CycleMissionsData) })]
        static class EndPatch
        {
            static bool Prefix(CycleMissionsData __0)
            {
                if (__0 == null) return true;
                if (now != null && now.cd == __0) { now.ends = true; now.at = UnityEngine.Time.realtimeSinceStartup; return false; }
                // The daily clean-up of finished routes waits for the last leg, which is planned some frames after it was queued.
                return !sweep || !open.Values.Any(e => e.ends && e.cd == __0 && UnityEngine.Time.realtimeSinceStartup - e.at < 60);
            }
        }

        static bool sweep;
        [HarmonyPatch(typeof(CycleMissionManager), "ONEachDayChange")]
        static class SweepPatch
        {
            static void Prefix() { sweep = true; }
            static Exception Finalizer(Exception __exception) { sweep = false; return __exception; }
        }
    }

    // 1.4.0: cargo queue. Vanilla has none: each "Wait for cargo" route checks the stock on its own about every 30 days
    // and loads only when the stock covers its whole fleet, so small routes keep taking the stock and big fleets starve.
    // Now, at one start body, a Wait-for-cargo route that shares a cargo resource with a route that has waited longer
    // is told "not all there" and waits too, so the longest-waiting route loads first. Waiting routes re-check every
    // RecheckDays instead of 30. Fly-with-what-is-available routes are not queued. The queue lives in memory and is
    // rebuilt after a load as routes find the stock short again.
    static class CargoQueue
    {
        internal class Waiter { public ObjectInfo start; public HashSet<string> res; public DateTime since, lastSeen; }
        static readonly Dictionary<CycleMissionsData, Waiter> waiters = new Dictionary<CycleMissionsData, Waiter>();
        static int logged, behindLogged;
        static readonly AccessTools.FieldRef<CycleMissionsData, InfoCargoCyclicalMission> fAllStart = AccessTools.FieldRefAccess<CycleMissionsData, InfoCargoCyclicalMission>("cargoAllStart");
        static readonly AccessTools.FieldRef<CycleMissionsData, InfoCargoCyclicalMission> fAllEnd = AccessTools.FieldRefAccess<CycleMissionsData, InfoCargoCyclicalMission>("cargoAllEnd");

        static DateTime Now() { var tc = MonoBehaviourSingleton<TimeController>.Instance; return tc != null ? tc.CurrentTime : DateTime.MinValue; }

        static HashSet<string> Resources(CycleMissionsData cd, ObjectInfo start)
        {
            var set = new HashSet<string>();
            var info = start == cd.A ? fAllStart(cd) : fAllEnd(cd);
            if (info != null && info.Tab != null) foreach (var r in info.Tab) if (r != null && r.ID != null) set.Add(r.ID);
            return set;
        }

        internal static bool IsWaiting(CycleMissionsData cd) { lock (waiters) return cd != null && waiters.ContainsKey(cd); }

        // 1.4.1: only a route that shares its start body and a cargo resource with another waiting route is in a real
        // queue. A route waiting alone keeps the game's 30-day re-check (1.4.0 re-checked ~40 lone routes every 5 days).
        internal static bool IsContested(CycleMissionsData cd)
        {
            lock (waiters)
            {
                Waiter me;
                if (cd == null || !waiters.TryGetValue(cd, out me)) return false;
                foreach (var kv in waiters)
                    if (kv.Key != cd && kv.Value.start == me.start && kv.Value.res.Overlaps(me.res)) return true;
                return false;
            }
        }

        // CreatedCargoToTakeNormal(cargoStart, cycleMissionsData, start, sc, lv, out allResourceOnPlanet, loadLimit, countSC, ...)
        [HarmonyPatch(typeof(ObjectInfoData), "CreatedCargoToTakeNormal")]
        static class CheckPatch
        {
            // 1.5.6: one line per route per 30 game days: what the game's own cargo check said and what the queue made of it.
            static int diagLogged;
            static void Postfix(ECargoStart __0, CycleMissionsData __1, ObjectInfo __2, ref bool __5, CargoAll __result)
            {
                bool game = __5;
                Core(__0, __1, __2, ref __5);
                try
                {
                    if (__1 == null || __2 == null || __1.Company == null || !__1.Company.IsPlayer || diagLogged >= 3000) return;
                    // 1.5.7: log when the verdict changes, or at most every 180 days if it doesn't (400 lines ran out in ~1 game year).
                    // 1.6.1: each verdict once per 180 days, so short / all there / short does not write a line every time.
                    if (!Plugin.NewState("cargo", __1, __2.ObjectName + (game ? "1" : "0") + (__5 ? "1" : "0"), Now(), 180)) return;
                    string load = "";
                    if (__result != null && __result.listCargo != null)
                        foreach (var c in __result.listCargo) if (c != null && c.resourceType != null) load += string.Format("{0} {1:N0} t, ", c.resourceType.ID, c.cargoMass);
                    diagLogged++;
                    Plugin.Log.LogInfo(string.Format("Cargo check {0} at {1} ({2}): game says {3}, queue says {4}; load {5}",
                        __1.customNameFromPlanMission, __2.ObjectName, __0 == ECargoStart.WaitForCargoToFill ? "wait for cargo" : "fly with what is there",
                        game ? "all there" : "short", __5 ? "go" : "wait", load.Length > 0 ? load.TrimEnd(',', ' ') : "nothing"));
                }
                catch { }
            }

            static void Core(ECargoStart __0, CycleMissionsData __1, ObjectInfo __2, ref bool __5)
            {
                try
                {
                    if (!Plugin.QueueOn.Value || __1 == null || __2 == null || __1.Company == null || !__1.Company.IsPlayer) return;
                    if (__0 != ECargoStart.WaitForCargoToFill) return;
                    var now = Now();
                    var res = Resources(__1, __2);
                    if (res.Count == 0) return;
                    lock (waiters)
                    {
                        Waiter me; waiters.TryGetValue(__1, out me);
                        if (me != null && me.start != __2) { waiters.Remove(__1); me = null; }   // other end of the route now
                        if (__5)
                        {
                            DateTime mySince = me != null ? me.since : now;
                            CycleMissionsData ahead = null; Waiter aw = null;
                            var stale = new List<CycleMissionsData>();
                            foreach (var kv in waiters)
                            {
                                if (kv.Key == __1) continue;
                                // 1.5.7: stale only after 45+ days. The game re-checks a waiting route every 30 days, and the old
                                // 20-day limit dropped such routes from the line, so they re-joined at the back (seen: CYC TITAN
                                // ORBIT-MARS H2O first in line since 2192-04, yet Mercury and Venus loaded ahead of it for 2 years).
                                if ((now - kv.Value.lastSeen).TotalDays > Math.Max(45, Plugin.RecheckDays.Value * 3 + 5)) { stale.Add(kv.Key); continue; }
                                if (kv.Value.start != __2 || !kv.Value.res.Overlaps(res)) continue;
                                // 1.5.5: a route that has waited longer than MaxHoldDays no longer holds others back. Seen: the Titan
                                // orbit water routes (60 kt water in stock, one Zeus each) sat unplanned for 2+ game years behind a
                                // route whose own cargo never filled; head-of-line blocking with no end.
                                if ((now - kv.Value.since).TotalDays > Plugin.MaxHoldDays.Value) continue;
                                if (kv.Value.since < mySince && (aw == null || kv.Value.since < aw.since)) { ahead = kv.Key; aw = kv.Value; }
                            }
                            foreach (var s in stale) waiters.Remove(s);
                            if (ahead == null) { waiters.Remove(__1); return; }   // my turn: load
                            __5 = false;
                            if (me == null) waiters[__1] = me = new Waiter { start = __2, res = res, since = now };
                            me.lastSeen = now;
                            if (behindLogged++ < 60)
                                Plugin.Log.LogInfo(string.Format("Cargo queue at {0}: {1} waits behind {2} (waiting since {3:yyyy-MM-dd})",
                                    __2.ObjectName, __1.customNameFromPlanMission, ahead.customNameFromPlanMission, aw.since));
                        }
                        else
                        {
                            if (me == null)
                            {
                                waiters[__1] = me = new Waiter { start = __2, res = res, since = now };
                                if (logged++ < 40) Plugin.Log.LogInfo(string.Format("Cargo queue at {0}: {1} joins the queue (stock short)", __2.ObjectName, __1.customNameFromPlanMission));
                            }
                            me.lastSeen = now;
                        }
                    }
                }
                catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("Cargo queue skipped: " + e.Message); }
            }
        }

        // A waiting route re-checks every RecheckDays (the game waits 30 days after a failed check).
        [HarmonyPatch(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission")]
        static class RecheckPatch
        {
            static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry =
                AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
            static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, SpaceCraftCyclicalMissionController.CyclicalMissionStatus> fStatus =
                AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, SpaceCraftCyclicalMissionController.CyclicalMissionStatus>("cyclicalMissionStatus");

            // 1.5.9: keyed by the ship's controller, not the route. Keyed by route, a fleet's controllers (one flying, one
            // idle) took turns and every tick looked like a change: 4,000 'Route tick' lines in 2 game years.
            // 1.6.1: a catapult makes a new controller for every pod, so keyed by controller each launch wrote its lines again
            // (UPLIFT VENUS: ~157 lines in 43 minutes). Now per route and state (Plugin.NewState). since = when the controller
            // entered its present state; stuckLogged = the 60-day line for it is written.
            static readonly Dictionary<SpaceCraftCyclicalMissionController, KeyValuePair<string, DateTime>> since = new Dictionary<SpaceCraftCyclicalMissionController, KeyValuePair<string, DateTime>>();
            static readonly HashSet<SpaceCraftCyclicalMissionController> stuckLogged = new HashSet<SpaceCraftCyclicalMissionController>();
            static int tickLogged;

            static void Postfix(SpaceCraftCyclicalMissionController __instance, CustomUpdate.Spacecraft __2)
            {
                try
                {
                    if (__instance == null) return;
                    // 1.5.5: the cyclic tick passes sc = null; the controller's own field "sc" is the ship.
                    var sc = __2 ?? Traverse.Create(__instance).Field("sc").GetValue() as CustomUpdate.Spacecraft;
                    if (sc == null) return;
                    // 1.5.6: one line per route per 60 game days: the route's state after the game tried to plan it.
                    try
                    {
                        var cdx = sc.CycleMissionsData;
                        if (cdx != null && cdx.Company != null && cdx.Company.IsPlayer && tickLogged < 3000)
                        {
                            var nowx = Now(); string sx = fStatus(__instance).ToString() + __instance.CycleMissionPlanFlyWas;
                            int stuckDays = 0;
                            lock (since)
                            {
                                KeyValuePair<string, DateTime> cur;
                                if (!since.TryGetValue(__instance, out cur) || cur.Key != sx || nowx < cur.Value)
                                {
                                    if (since.Count > 5000) { since.Clear(); stuckLogged.Clear(); }   // pods leave their controllers behind
                                    since[__instance] = new KeyValuePair<string, DateTime>(sx, nowx); stuckLogged.Remove(__instance);
                                }
                                else if ((nowx - cur.Value).TotalDays >= 60 && fStatus(__instance) == SpaceCraftCyclicalMissionController.CyclicalMissionStatus.W8ForResource && stuckLogged.Add(__instance))
                                    stuckDays = (int)(nowx - cur.Value).TotalDays;
                            }
                            if (stuckDays > 0 || Plugin.NewState("tick", cdx, sx, nowx, 180))
                            {
                                tickLogged++;
                                var lt = fLastTry(__instance);
                                Plugin.Log.LogInfo(string.Format("Route tick {0} (ship {5}): status {1}, ship's last stop {2}, last try {3}, plan-made flag {4}{6}",
                                    cdx.customNameFromPlanMission, fStatus(__instance), sc.CurrentlyOnThisObject == null ? "none" : sc.CurrentlyOnThisObject.ObjectName,
                                    lt.HasValue ? lt.Value.ToString("yyyy-MM-dd") : "none", __instance.CycleMissionPlanFlyWas, sc.ID,
                                    stuckDays > 0 ? "; waiting like this for " + stuckDays + " days" : ""));
                            }
                        }
                    }
                    catch { }
                    if (!Plugin.QueueOn.Value) return;
                    if (fStatus(__instance) != SpaceCraftCyclicalMissionController.CyclicalMissionStatus.W8ForResource) return;
                    if (!IsContested(sc.CycleMissionsData)) return;
                    var last = fLastTry(__instance);
                    if (!last.HasValue) return;
                    var now = Now();
                    if ((now - last.Value).TotalDays > 1) return;   // only right after a failed check
                    fLastTry(__instance) = now.AddDays(-30 + Math.Max(1, Plugin.RecheckDays.Value));
                }
                catch { }
            }
        }
    }

    // 1.5.2: near-zero legs (seen: VARDA, captured as a moon of Mars, -> MARS on a Sirius). CheckMaxCapacityFuelOk rounds
    // minFuelCost to 2 decimals and then demands fuel load >= minFuelCost. A leg burning e.g. 0.006 t loads 0.006 t but the
    // rounded minimum is 0.01 t, so the leg fails as "needs more fuel than the tanks hold" (Fail Reason: needs 0, tanks 3000).
    // For a cyclic leg whose minimum is under 1 t and fits the tank, the load is raised to that minimum and the check passes.
    [HarmonyPatch(typeof(PMMissionParameter), "CheckMaxCapacityFuelOk")]
    static class TinyLegPatch
    {
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fMin = AccessTools.FieldRefAccess<PMMissionParameter, double>("minFuelCost");
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fNeed = AccessTools.FieldRefAccess<PMMissionParameter, double>("fuelNeed");
        static readonly System.Reflection.MethodInfo mMax = AccessTools.Method(typeof(PMMissionParameter), "MaxValueSliderFuel", new Type[0]);
        static int logged, diag;

        static void Postfix(PMMissionParameter __instance, ref bool __result)
        {
            try
            {
                var par = __instance;
                if (__result || par == null || !par.ForCyclicalMission || par.SC == null || par.CargoAll == null || par.CargoAll.cargoFuel == null) return;
                double min = fMin(par), load = par.CargoAll.cargoFuel.cargoMassPotencjal;
                var type = par.SC.GetTypeSpaceCraft();
                double tank = type != null ? type.GetFuelCapacity(par.FlyCompany) * Math.Max(1, par.SCCount) : 0;
                if (double.IsNaN(min) || double.IsNaN(load) || double.IsInfinity(min))
                {
                    if (logged++ < 30) Plugin.Log.LogWarning(string.Format("Cyclic {0} -> {1}: fuel check got NaN (min {2}, load {3}); the trajectory itself is broken, left to the game",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, min, load));
                    return;
                }
                double max = Math.Ceiling(mMax == null ? double.MaxValue : (double)mMax.Invoke(par, null));
                // 1.5.4: the game forces a 1 t minimum load; a near-zero leg (need 0) asks to load 0 t and fails the
                // "load >= minimum" half of the check (seen: VARDA -> MARS, load 0, min 1, start holds 1,334 t).
                // Load the minimum when the start can supply it and it fits the tanks.
                if (min <= 1 && fNeed(par) < 1 && min > load && min <= max && min <= tank)
                {
                    par.CargoAll.cargoFuel.cargoMassPotencjal = (float)min;
                    if (fNeed(par) < min) fNeed(par) = min;
                    __result = true;
                    if (logged++ < 30)
                        Plugin.Log.LogInfo(string.Format("Cyclic {0} -> {1}: near-zero leg, loading the game's minimum {2:0.##} t (start holds {3:0} t)",
                            par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, min, max));
                    return;
                }
                if (min > 1 || fNeed(par) >= 1)                               // only near-zero legs
                {
                    string line = string.Format("Cyclic {0} -> {1}: fuel capacity check failed (load {2:0.###} t, min {3:0.###} t, need {4:0.###} t, start max {5:0.##} t, tank {6:0} t); left to the game",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, load, min, fNeed(par), max, tank);
                    if (diag < 30 && Plugin.Fresh(line)) { diag++; Plugin.Log.LogInfo(line); }
                    return;
                }
                // 1.5.3: the start holds no (or too little) propellant of the ship's type, so the slider maximum is 0 and
                // any load at all fails. A burn under 1 t comes out of the reserve already in the ship's tanks (it arrived
                // with leftover from the previous leg), so nothing is taken from the start's storage.
                if (load > max || min > max)
                {
                    par.CargoAll.cargoFuel.cargoMassPotencjal = 0f;
                    fNeed(par) = 0; fMin(par) = 0;
                    __result = true;
                    if (logged++ < 30)
                        Plugin.Log.LogInfo(string.Format("Cyclic {0} -> {1}: near-zero leg (burn {2:0.####} t), start has {3:0.##} t of the ship's propellant; flying on the fuel aboard",
                            par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, min, max));
                    return;
                }
                if (!(min > load) || min > tank) return;          // the rounding case on a tiny leg
                par.CargoAll.cargoFuel.cargoMassPotencjal = (float)min;
                if (fNeed(par) < min) fNeed(par) = min;
                __result = true;
                if (logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Cyclic {0} -> {1}: near-zero leg, fuel load {2:0.####} t below the rounded minimum {3:0.##} t; loading {3:0.##} t",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, load, min));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Tiny leg fix skipped: " + e.Message); }
        }
    }

    // SetFuelNeed(fuelNeed, minFuelCost, leftOverFuel, flightCost, fuelNeedToGetFuelToOrbit, costLv) is the one
    // place the planner stores its fuel result (FunctionCalculateFuel, ActiveTab, OnClickScheduleButton).
    [HarmonyPatch(typeof(PMMissionParameter), "SetFuelNeed")]
    static class TanklessSailPatch
    {
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fNeed = AccessTools.FieldRefAccess<PMMissionParameter, double>("fuelNeed");
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fLeft = AccessTools.FieldRefAccess<PMMissionParameter, double>("leftOverFuel");
        static int logged;

        static readonly AccessTools.FieldRef<PMMissionParameter, double> fCost = AccessTools.FieldRefAccess<PMMissionParameter, double>("flightCost");
        static int trimLogged;

        // 1.5.1: a cyclic leg asks to load burn + leftover propellant (the planner's slider sits at max). When the start's
        // storage can't cover that load but easily covers the burn itself, the game refused the leg (WrongRemoveFuel) instead of
        // loading what is there. Seen: MARS -> LUNA, 2 Zeus, burn 2 x ~25 t, load asked 1,224 t, Mars orbit 1,072 t.
        // Now the load is cut to the stock; the burn is unchanged and only the leftover shrinks.
        static void TrimToStock(PMMissionParameter par)
        {
            if (!par.ForCyclicalMission) return;
            double need = fNeed(par), cost = fCost(par);
            if (need <= 0 || cost <= 0) return;
            double stock = FastestPatch.FuelOnHand(par);
            if (stock < 0 || need <= stock || cost > stock) return;
            double cut = need - stock;
            fNeed(par) = stock;
            fLeft(par) = Math.Max(0, fLeft(par) - cut);
            if (par.CargoAll != null && par.CargoAll.cargoFuel != null && need > 0)
                par.CargoAll.cargoFuel.cargoMassPotencjal = par.CargoAll.cargoFuel.cargoMassPotencjal * (float)(stock / need);
            string line = string.Format("Cyclic {0} -> {1}: propellant load {2:N0} t > {3:N0} t in storage; burn is {4:N0} t, so loading {3:N0} t (less leftover)",
                par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, need, stock, cost);
            if (trimLogged < 50 && Plugin.Fresh(line)) { trimLogged++; Plugin.Log.LogInfo(line); }
        }

        static void Postfix(PMMissionParameter __instance)
        {
            try { TrimToStock(__instance); }
            catch (Exception e) { if (trimLogged++ < 50) Plugin.Log.LogWarning("Propellant trim skipped: " + e.Message); }
            try
            {
                var par = __instance;
                if (fNeed(par) <= 0 || par.SC == null) return;
                var type = par.SC.GetTypeSpaceCraft();
                if (type == null || !type.SolarSC) return;
                if (type.GetFuelCapacity(par.FlyCompany) > 0) return;   // only ships with no tank at all
                double was = fNeed(par);
                fNeed(par) = 0;
                fLeft(par) = 0;
                if (par.CargoAll != null && par.CargoAll.cargoFuel != null) par.CargoAll.cargoFuel.cargoMassPotencjal = 0;
                string line = string.Format("Sail {0} -> {1}: no fuel tank, fuel need {2:0.##} t set to 0",
                    par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, was);
                if (logged < 30 && Plugin.Fresh(line)) { logged++; Plugin.Log.LogInfo(line); }
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Tankless sail fix skipped: " + e.Message); }
        }
    }

    // 1.5.8: a background cyclic leg whose picked porkchop cell has no Lambert solution ("No transfer at that point",
    // the game's own "Pluton->Mercury case") gets delta-v 99999999999 and fails with WrongTransferLambertOK every 30 days
    // (seen: PLUTO [ORBIT] -> LUNA [ORBIT]). The planner's grid usually still has workable cells: this tries them through
    // the game's own picker (DeltaVPicker.SetPosition), Fastest routes by earliest arrival within the delta-v limit,
    // others by lowest delta-v, departures from today on, and keeps the first one the game accepts.
    [HarmonyPatch(typeof(DeltaVPicker), "SetPosition")]
    static class NoTransferRescuePatch
    {
        static bool busy;
        static int logged;
        static readonly AccessTools.FieldRef<DeltaVPicker, PMTabSchedule> fTab = AccessTools.FieldRefAccess<DeltaVPicker, PMTabSchedule>("_tabSchedule");
        static readonly AccessTools.FieldRef<DeltaVPicker, DataGrid> fGrid = AccessTools.FieldRefAccess<DeltaVPicker, DataGrid>("dataGrid");
        static readonly AccessTools.FieldRef<PMTabSchedule, PMPorkchop> fPork = AccessTools.FieldRefAccess<PMTabSchedule, PMPorkchop>("porkchop");
        static readonly System.Reflection.MethodInfo mLambert = AccessTools.PropertyGetter(typeof(PMTabSchedule), "LambertPorkchop");
        static readonly System.Reflection.MethodInfo mTimes = AccessTools.Method(typeof(LambertPorkchop), "GetTimeGridClickedCustom");

        struct Cell { public int x, y; public double dv; public DateTime dep, arr; }

        static void Postfix(DeltaVPicker __instance, float __0, float __1)
        {
            if (busy) return;
            try
            {
                var tab = fTab(__instance);
                if (tab == null) return;
                var w = tab.PlanMissionWindow;
                if (w == null || !w.ForCode) return;
                var par = w.PMMissionParameter;
                if (par == null || !par.ForCyclicalMission) return;
                var lp = mLambert.Invoke(tab, null) as LambertPorkchop;
                if (lp == null || !lp.NoTransfer) return;
                var grid = lp.vinfTotalDataGrid ?? fGrid(__instance);
                string leg = (par.Start == null ? "?" : par.Start.ObjectName) + " -> " + (par.Target == null ? "?" : par.Target.ObjectName);
                if (grid == null) { if (logged++ < 40) Plugin.Log.LogWarning("No-transfer rescue " + leg + ": no porkchop grid"); return; }

                var pork = fPork(tab);
                double limit = pork != null ? pork.EffectiveDeltaVOld : 0;
                bool fastest = par.ClickFastestButton;
                var tcNow = MonoBehaviourSingleton<TimeController>.Instance; DateTime now = tcNow != null ? tcNow.CurrentTime : DateTime.MinValue;
                int bad = 0, past = 0;
                var all = new List<Cell>();
                for (int x = 0; x < grid.xIntervals; x++)
                    for (int y = 0; y < grid.yIntervals; y++)
                    {
                        if (x == (int)__0 && y == (int)__1) continue;
                        double v = grid.GetData(x, y);
                        if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) { bad++; continue; }
                        var c = new Cell { x = x, y = y, dv = lp.ConvertVelocity(v) };
                        if (double.IsNaN(c.dv) || double.IsInfinity(c.dv) || c.dv <= 0) { bad++; continue; }
                        var args = new object[] { x, y, DateTime.MinValue, DateTime.MinValue };
                        mTimes.Invoke(lp, args);
                        c.dep = (DateTime)args[2]; c.arr = (DateTime)args[3];
                        if (c.dep < now || c.arr <= c.dep) { past++; continue; }
                        all.Add(c);
                    }
                var pick = all;
                if (fastest && limit > 0)
                {
                    pick = all.FindAll(c => c.dv <= limit);
                    if (pick.Count == 0) pick = all;
                    pick.Sort((a, b) => a.arr != b.arr ? a.arr.CompareTo(b.arr) : a.dv.CompareTo(b.dv));
                }
                else pick.Sort((a, b) => a.dv.CompareTo(b.dv));

                if (logged++ < 40)
                    Plugin.Log.LogInfo(string.Format("No-transfer rescue {0}: picked cell ({1},{2}) has no transfer; grid {3}x{4}, {5} workable-looking cells, {6} empty, {7} in the past; {8}, delta-v limit {9:N0}",
                        leg, (int)__0, (int)__1, grid.xIntervals, grid.yIntervals, all.Count, bad, past, fastest ? "Fastest" : "lowest delta-v", limit));

                busy = true;
                int tries = 0;
                foreach (var c in pick)
                {
                    if (tries++ >= 40) break;
                    lp.ResetNoTransfer();
                    __instance.SetPosition(c.x, c.y);
                    if (!lp.NoTransfer)
                    {
                        if (logged++ < 40)
                            Plugin.Log.LogInfo(string.Format("No-transfer rescue {0}: using cell ({1},{2}) after {3} tries: depart {4:yyyy-MM-dd}, arrive {5:yyyy-MM-dd} ({6:N0} days), delta-v {7:N0}",
                                leg, c.x, c.y, tries, c.dep, c.arr, (c.arr - c.dep).TotalDays, c.dv));
                        return;
                    }
                }
                if (logged++ < 40)
                    Plugin.Log.LogWarning(string.Format("No-transfer rescue {0}: no workable cell in {1} tries; the game will retry later", leg, tries));
            }
            catch (Exception e) { if (logged++ < 40) Plugin.Log.LogWarning("No-transfer rescue skipped: " + e.Message); }
            finally { busy = false; }
        }
    }

    // 1.6.0: cargo reserve. ObjectInfoData.CreatedCargoToTakeNormal (only caller: SpaceCraftCyclicalMissionController
    // .TryPlanCycleMission) builds a cyclic leg's cargo from ObjectInfoData.CheckResources(ResourceDefinition) at the start:
    // ResourcePriceToLoad splits the hold between the route's resources (min of stock and share, shortfall moved onto the
    // others), each cargo is min(share, stock, hold), and Wait-for-cargo routes wait while any stock < its share. While that
    // call runs, the start's stock of every resource except life-support supplies reads ReserveTonnes lower, so the game's
    // own rules then leave the reserve behind. Propellant is loaded elsewhere and is not touched.
    [HarmonyPatch(typeof(ObjectInfoData), "CreatedCargoToTakeNormal")]
    static class CargoReservePatch
    {
        [ThreadStatic] static ObjectInfoData active;
        [ThreadStatic] static Dictionary<ScriptableObjectScripts.ResourceDefinition, double> raw;
        static int logged;

        static void Prefix(CycleMissionsData __1, ObjectInfo __2, CustomUpdate.Spacecraft __3)
        {
            active = null;
            try
            {
                if (Plugin.ReserveTonnes.Value <= 0 || __1 == null || __2 == null || __3 == null) return;
                var company = __3.GetCompany();
                if (company == null || !company.IsPlayer) return;
                active = __2.GetObjectInfoData(company);
                if (raw == null) raw = new Dictionary<ScriptableObjectScripts.ResourceDefinition, double>(); else raw.Clear();
            }
            catch { active = null; }
        }

        static void Postfix(CycleMissionsData __1, ObjectInfo __2, CargoAll __result)
        {
            try
            {
                if (active == null || raw == null || __result == null || __result.listCargo == null || logged >= 200) return;
                double R = Plugin.ReserveTonnes.Value;
                string held = "", kinds = "";
                foreach (var c in __result.listCargo)
                {
                    double stock;
                    if (c == null || c.resourceType == null || !raw.TryGetValue(c.resourceType, out stock) || stock <= 0) continue;
                    if (stock - c.cargoMass < R + 1) { held += string.Format("{0} {1:N0} of {2:N0} t, ", c.resourceType.ID, c.cargoMass, stock); kinds += c.resourceType.ID + ","; }
                }
                if (held.Length == 0) return;
                // 1.6.1: the tonnes differ at nearly every check; a line only when other resources are held back.
                if (!Plugin.NewState("reserve", __1, __2.ObjectName + kinds, MonoBehaviourSingleton<TimeController>.Instance.CurrentTime, 180)) return;
                logged++;
                Plugin.Log.LogInfo(string.Format("Cargo reserve {0} at {1}: leaves {2:0.#} t of each resource; load {3}",
                    __1.customNameFromPlanMission, __2.ObjectName, R, held.TrimEnd(',', ' ')));
            }
            catch { }
        }

        static Exception Finalizer(Exception __exception) { active = null; return __exception; }

        [HarmonyPatch(typeof(ObjectInfoData), "CheckResources", new Type[] { typeof(ScriptableObjectScripts.ResourceDefinition) })]
        static class StockPatch
        {
            static void Postfix(ObjectInfoData __instance, ScriptableObjectScripts.ResourceDefinition __0, ref double __result)
            {
                if (active == null || !ReferenceEquals(__instance, active) || __0 == null) return;
                if (__0.ID == "id_resource_supply") return;   // life support for the crew, not industry stock
                if (raw != null && !raw.ContainsKey(__0)) raw[__0] = __result;
                __result = Math.Max(0, __result - Plugin.ReserveTonnes.Value);
            }
        }
    }

    // 1.7.0. A route keeps the launcher TYPE it was planned with (CycleMissionsData.lvTypeA / lvTypeB). GetLV looks for launchers of
    // exactly that type on the body; when the building is gone it finds none, the load is then sized from the bare container
    // (more than 179,000 t on Earth), and Wait for cargo waits forever. Seen: UPLIFT EARTH, set to magnetic rails that were replaced
    // by a space elevator, idle for about 30 game years with 108,000 t of oxygen in stock.
    // Only orbital container routes (mass driver, rails, rotary, elevator): a ship route may depend on its launcher in other ways.
    // The test is whether the BUILDING exists, in any state. The game's launcher list also drops one that is short of power,
    // switched off or busy launching, and none of those may change a route.
    [HarmonyPatch(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission")]
    static class LostLauncherPatch
    {
        const double CheckDays = 5;
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, CustomUpdate.Spacecraft> fSc =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, CustomUpdate.Spacecraft>("sc");
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CycleMissionsData, State> states =
            new System.Runtime.CompilerServices.ConditionalWeakTable<CycleMissionsData, State>();
        class State { public DateTime last = DateTime.MinValue; public bool told; }
        static int warned;

        static void Prefix(SpaceCraftCyclicalMissionController __instance)
        {
            try
            {
                if (!Plugin.SwitchLauncher.Value || __instance == null) return;
                var sc = fSc(__instance);
                if (sc == null) return;
                var cd = sc.CycleMissionsData;
                if (cd == null || cd.lvTypeA == null || cd.Pause || cd.Company == null || !cd.Company.IsPlayer) return;
                var type = sc.GetTypeSpaceCraft();
                if (type == null || !type.LowOrbitContainer) return;
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                var st = states.GetOrCreateValue(cd);
                if (now >= st.last && (now - st.last).TotalDays < CheckDays) return;
                st.last = now;
                Check(__instance, cd, st);
            }
            catch (Exception e) { if (warned++ < 6) Plugin.Log.LogWarning("Lost launcher check skipped: " + e.Message); }
        }

        // The launcher type a building stands in for (null: not a launch building).
        static string LauncherOf(Facility f)
        {
            var b = f as Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus;
            var data = b != null ? b.BonusData : null;
            return data != null && (int)data.bonus == 19 && !string.IsNullOrEmpty(data.fakeLVId) ? data.fakeLVId : null;   // 19: what GetListLaunchFacility asks for
        }

        static bool airLooked;
        static Func<Facility, bool> airStopped;
        // Airless Launcher Fix, when it is installed.
        static bool StoppedByAir(Facility f)
        {
            if (!airLooked)
            {
                airLooked = true;
                var t = AccessTools.TypeByName("AirlessLauncherFix.Plugin");
                var m = t == null ? null : AccessTools.Method(t, "Stopped", new[] { typeof(Facility) });
                if (m != null) airStopped = (Func<Facility, bool>)Delegate.CreateDelegate(typeof(Func<Facility, bool>), m);
            }
            return airStopped != null && airStopped(f);
        }

        static void Check(SpaceCraftCyclicalMissionController ctrl, CycleMissionsData cd, State st)
        {
            var old = cd.lvTypeA;
            if (old.ID == null || !old.ID.EndsWith("_Fake", StringComparison.Ordinal)) return;   // a real rocket: may simply be away
            var data = cd.A != null ? cd.A.GetObjectInfoData(cd.Company) : null;
            if (data == null || data.ListFacility == null || data.ListFacility.Count == 0) return;
            var all = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllLaunchVehicleType;
            Data.ScriptableObject.LaunchVehicleType best = null; Facility bestAt = null; double bestLoad = 0; bool coming = false, air = false;
            foreach (var f in data.ListFacility)
            {
                string id = f != null ? LauncherOf(f) : null;
                if (id == null) continue;
                if (id == old.ID)
                {
                    if (!StoppedByAir(f)) { st.told = false; return; }   // the building is there, whatever its state
                    air = coming = true;   // it can't work in this air; that fix tells the player
                    continue;
                }
                if (f.BuildProgress < 1f || f.Enabled < 1) { coming = true; continue; }
                var t = all.GetByID(id);
                if (t == null) continue;
                double load = t.MaxPayloadOnThisObject(cd.A, cd.Company);
                if (load > bestLoad) { best = t; bestAt = f; bestLoad = load; }
            }
            string route = string.IsNullOrEmpty(cd.customNameFromPlanMission) ? cd.A.ObjectName + " <-> " + (cd.B != null ? cd.B.ObjectName : "?") : cd.customNameFromPlanMission;
            if (best == null)
            {
                if (coming || st.told) return;   // one is being built or switched off: look again later
                st.told = true;
                Plugin.Log.LogInfo("Lost launcher: route " + route + " needs " + old.ID + " at " + cd.A.ObjectName + ", which is gone, and there is no other launcher to switch to");
                Notice(cd, "Route " + route + " can't launch: " + old.Name + " is no longer on " + cd.A.ObjectName + ", and there is no other launcher there.");
                return;
            }
            cd.lvTypeA = best;
            bool saved = KeepInSave(cd, best.ID);
            fLastTry(ctrl) = null;   // plan now instead of up to 30 days later
            st.told = false;
            Plugin.Log.LogInfo(string.Format("Lost launcher: route {0} switched from {1} to {2} at {3} (up to {4:N0} t a launch){5}", route, old.ID, best.ID, cd.A.ObjectName, bestLoad, saved ? "" : "; its save entry was not found, so this comes back on the next load"));
            Notice(cd, "Route " + route + " now launches with " + bestAt.Name + ": " + old.Name + (air ? " can't work in the air of " : " is no longer on ") + cd.A.ObjectName + ".");
        }

        // 1.7.1: CycleMissionManager.dictionaryMission holds what is saved: one entry per route, linked to the live route.
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Company, List<CycleMissionManager.PMMissionParameterCyclicalDataSave>>> fSaved =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Company, List<CycleMissionManager.PMMissionParameterCyclicalDataSave>>>("dictionaryMission");
        static bool KeepInSave(CycleMissionsData cd, string launcher)
        {
            bool found = false;
            try
            {
                var all = fSaved(MonoBehaviourSingleton<CycleMissionManager>.Instance);
                List<CycleMissionManager.PMMissionParameterCyclicalDataSave> list;
                if (all == null || !all.TryGetValue(cd.Company, out list) || list == null) return false;
                foreach (var e in list)
                    if (e != null && ReferenceEquals(e.cycleMissionsData, cd)) { e.lvIDTypeA = launcher; found = true; }
            }
            catch (Exception e) { if (warned++ < 6) Plugin.Log.LogWarning("Lost launcher save entry: " + e.Message); }
            return found;
        }

        static void Notice(CycleMissionsData cd, string words)
        {
            try
            {
                var nm = MonoBehaviourSingleton<Manager.NotificationManager>.Instance;
                var src = nm != null ? nm.GetNotification((ScriptableObjectScripts.ENotificationActionAfterClick)26) : null;   // the game's own cyclic mission warning: its icon and sound
                var text = AccessTools.Field(typeof(ScriptableObjectScripts.NotificationData), "notification");
                if (src == null || text == null) return;
                var note = UnityEngine.Object.Instantiate(src);
                text.SetValue(note, words.Replace("{", "(").Replace("}", ")"));
                note.addExtraText = false;
                UnsavedNotice.Show(nm, note, cd.Company, cd.A);
            }
            catch (Exception e) { if (warned++ < 6) Plugin.Log.LogWarning("Lost launcher notice: " + e.Message); }
        }
    }
}
