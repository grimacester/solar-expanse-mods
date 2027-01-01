// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 2.4.6: a route in the background is planned with the fuel the ship can load, so its flights are the Balanced ones the planner shows.
// 2.4.7: background plans never go above the game's own pick unless the fuel check passes, and count the fuel of several ships right.
// 2.4.5: a new route set to Balanced is remembered (the game fills in the two ends only inside the click, so they were empty here).
// The choice is kept per route and per game: before, all routes between the same two bodies shared it, in every save.
// Later legs are capped at the delta-v of the game's own pick, not of the cheapest window, and never arrive later than it.
// The move of Optimal routes to Balanced that 2.0.0 did for 1.x players is gone: it also caught new players' first routes.
// 2.4.3: the Optimal / Balanced / Current lines are there as soon as step 5 opens. The game opens step 5 with its
// "leave soon" flag on, and those plans were skipped, so the lines stayed empty (and the plan stayed on the game's
// own pick) until you clicked BALANCED. The first plan now gets the Balanced pick too, in regular missions as well.
// Also: the plot stores speeds in the solver's units, not km/s (about 3.5 times the real figure). The dV shown was too
// high, and the fuel cap and the ship's delta-v limit were too strict; all three now use the game's own conversion.
// 2.4.1: a Fastest route never gets the Balanced pick, even when a Balanced route links the same two bodies.
// 2.4.0: moon <-> planet (moon case) and orbit legs show one Flight line; no Optimal/Balanced pick (the plot doesn't apply there).
// 2.3.0: sails and constant-thrust ships (no transfer plot) show one Flight line with their real plan, and no Optimal/Balanced pick is applied to them.
// Balanced Transfer 2.1.6 - BepInEx 5 plugin for Solar Expanse.
// 2.1.6: diagnostic only: logs each background route re-plan ("[diag]") with the flags the game passes.
// 2.1.5: the cyclic BALANCED toggle and readout are built when step 5 opens (no click needed), and
// Balanced stays the default there (the game's own setup calls wiped it to Optimal). The Current line
// shows dV and fuel too, read from the plot cell at the plan's dates (works after Fastest).
// 2.1.4: the cyclic BALANCED option and readout appear as soon as step 5 opens (2.1.3 waited for a
// click), and the option keeps its BALANCED label (the game's translation reset it to OPTIMAL).
// 2.1.3: no readout or BALANCED button in regular missions; Balanced is still their default pick.
// 2.1.2: Balanced never goes past the ship's effective delta-v; the planner readout and BALANCED
// button are a dark panel across the top of the plot (2.1.1 tried an extra row that stayed blank);
// logs the plot layout and the game's Fastest button state.
// 2.1.1: no longer calls the planner's fuel-cost function at all; it has side effects (it moves the
// propellant slider), so the readout kept snapping your slider back to max.
// 2.1.0: fuel cap by the rocket equation on the plot's delta-v (the planner's fuel readout lags while
// the pointer moves, so 2.0 compared wrong numbers); readout and BALANCED button now sit in their
// own row under the plot instead of over the date rows.
// Adds BALANCED as a third transfer choice next to the game's Optimal (least fuel, often a long wait)
// and Fastest (huge fuel):
//   Balanced = the earliest ARRIVAL (launch wait + travel) whose burned fuel is at most
//              MaxFuelMultiplier x the optimal pick's fuel (default 4x).
// - Mission planner (porkchop plot): a BALANCED button beside the Optimal / Fastest buttons.
// - Cyclic-route planner: a BALANCED toggle beside FASTEST / OPTIMAL. A route saved with Balanced is
//   remembered and every later leg the game plans for it uses the Balanced pick.
//   The list lives in BepInEx\config\com.grimacester.solarexpanse.balancedtransfer.routes.txt.
// - Optimal and Fastest behave exactly as in the base game.
// - A readout under the plot (or under OK on the cyclic page) shows Optimal / Balanced / Current.
// 2.0.0 replaces 1.x, which swapped Optimal for Balanced.
// Config: BepInEx\config\com.grimacester.solarexpanse.balancedtransfer.cfg. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Data;
using Game;
using Game.Info;
using Manager;
using Game.UI.Windows.Windows;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements;

namespace BalancedTransfer
{
    [BepInPlugin("com.grimacester.solarexpanse.balancedtransfer", "Balanced Transfer", "2.4.7")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.balancedtransfer";
        internal static ManualLogSource Log;
        static bool started, busy;
        internal static bool uiBalanced, invoking;
        static ConfigEntry<bool> cfgReadout, cfgDefault, cfgAuto;
        const double MinExhaust = 10;   // km/s; sails report 1 and mass drivers 3
        static ConfigEntry<double> cfgMult;
        static int logged, logAuto;
        static string routesFile;
        static readonly HashSet<string> routes = new HashSet<string>();

        static readonly AccessTools.FieldRef<DeltaVPicker, DataGrid> fGrid = AccessTools.FieldRefAccess<DeltaVPicker, DataGrid>("dataGrid");
        static readonly AccessTools.FieldRef<DeltaVPicker, PMTabSchedule> fTab = AccessTools.FieldRefAccess<DeltaVPicker, PMTabSchedule>("_tabSchedule");
        static readonly AccessTools.FieldRef<DeltaVPicker, PMPorkchop> fPork = AccessTools.FieldRefAccess<DeltaVPicker, PMPorkchop>("pmPorkchop");
        static FieldInfo fObjId;

        internal class Pick { public DateTime dep, arr; public double fuel, loaded, dv, ratio; public bool ok, capOk; }
        internal static readonly Dictionary<DeltaVPicker, Pick[]> lastPicks = new Dictionary<DeltaVPicker, Pick[]>(); // [optimal, balanced]

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgMult = Config.Bind("Transfer", "MaxFuelMultiplier", 4.0, "Balanced = earliest arrival using at most this many times the Optimal fuel");
            cfgDefault = Config.Bind("Transfer", "BalancedIsDefault", true, "New plans start on Balanced (false: they start on the game's Optimal)");
            cfgAuto = Config.Bind("Routes", "BalancedOnEveryLeg", true, "Balanced routes also use Balanced when the game re-plans each later leg (otherwise only the first, hand-planned leg)");
            cfgReadout = Config.Bind("Display", "ShowReadout", true, "Show Optimal / Balanced / Current numbers under the transfer plot");
            fObjId = AccessTools.Field(typeof(ObjectInfo), "id");
            routesFile = Path.Combine(Paths.ConfigPath, "com.grimacester.solarexpanse.balancedtransfer.routes.txt");
            LoadRoutes();

            var h = new Harmony(HarmonyId);
            int n = 0;
            n += Hook(h, AccessTools.Method(typeof(DeltaVPicker), "MyInit"), "MyInitPost", false);
            n += Hook(h, AccessTools.Method(typeof(PMPorkchop), "ButtonResetClickButton"), "ResetPre", true);
            n += Hook(h, AccessTools.Method(typeof(PMPorkchop), "ButtonFastestClickButton"), "FastestPre", true);
            n += Hook(h, AccessTools.Method(typeof(PlanMissionWindow), "ChangeStage"), "StagePost", false);
            n += Hook(h, AccessTools.Method(typeof(PlanCyclicalMissionWindow), "SetMode"), "SetModePost", false);
            n += Hook(h, AccessTools.Method(typeof(PlanCyclicalMissionWindow), "OnClickSchedule"), "SchedulePre", true);
            n += Hook(h, AccessTools.Method(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission"), "ReplanPre", true);
            n += Hook(h, AccessTools.Method(typeof(CycleMissionManager), "AddCycleMission", new[] { typeof(SpacecraftConstructData), typeof(CycleMissionsData), typeof(List<ISpacecraftInfo>) }), "AddBuildingPost", false);
            n += Hook(h, AccessTools.Method(typeof(CycleMissionManager), "AddCycleMission", new[] { typeof(CustomUpdate.Spacecraft), typeof(CycleMissionsData), typeof(List<ISpacecraftInfo>) }), "AddShipPost", false);
            Log.LogInfo("Balanced Transfer 2.4.7 active: " + n + "/9 hooks, fuel cap " + cfgMult.Value + "x, " + (routes.Count + own.Count(x => x.Value)) + " Balanced routes");
        }

        int Hook(Harmony h, MethodBase target, string name, bool prefix)
        {
            if (target == null) { Log.LogWarning(name + ": game method not found (game updated?)"); return 0; }
            var hm = new HarmonyMethod(typeof(Plugin).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
            try { if (prefix) h.Patch(target, prefix: hm); else h.Patch(target, postfix: hm); return 1; }
            catch (Exception e) { Log.LogWarning(name + " hook failed: " + e.Message); return 0; }
        }

        // ---------- route memory ----------
        static int Id(ObjectInfo o) { try { return o == null || fObjId == null ? int.MinValue : (int)fObjId.GetValue(o); } catch { return int.MinValue; } }
        internal static string Key(ObjectInfo a, ObjectInfo b)
        {
            int x = Id(a), y = Id(b);
            if (x == int.MinValue || y == int.MinValue) return null;
            return Math.Min(x, y) + "|" + Math.Max(x, y);
        }
        // One record per route: game id | ship id | its two ends, 1 = Balanced, 0 = not. The ship id is what the game itself knows a
        // route by; "c" + id is a ship still under construction. Lines with only two ends are from before 2.4.5: they count for
        // routes without a record of their own.
        static readonly Dictionary<string, bool> own = new Dictionary<string, bool>();
        static string Own(ISpacecraftInfo ship, string ends)
        {
            if (ends == null) return null;
            string id = ship is CustomUpdate.Spacecraft sc ? sc.ID.ToString() : ship is SpacecraftConstructData b ? "c" + b.ID : null;
            return id == null ? null : GameId() + "|" + id + "|" + ends;
        }
        static string GameId()
        {
            try { var c = MonoBehaviourSingleton<GameManager>.Instance.StartGameConfig; return c == null || c.gameplayID == null ? "" : c.gameplayID.Replace("|", "").Trim(); }
            catch { return ""; }
        }
        static bool Remembered(ISpacecraftInfo ship, string ends)
        {
            if (ends == null) return false;
            var k = Own(ship, ends);
            return k != null && own.TryGetValue(k, out bool b) ? b : routes.Contains(ends);
        }
        static void Remember(string key, bool balanced)
        {
            if (key == null || own.TryGetValue(key, out bool b) && b == balanced) return;
            own[key] = balanced;
            SaveRoutes();
        }

        // A route for a ship still under construction gets its real ship when that is built.
        static readonly Dictionary<CycleMissionsData, string> waiting = new Dictionary<CycleMissionsData, string>();
        static void AddBuildingPost(SpacecraftConstructData __0, CycleMissionsData __1)
        {
            try { var k = __1 == null ? null : Own(__0, Key(__1.A, __1.B)); if (k != null && own.ContainsKey(k)) waiting[__1] = k; }
            catch (Exception e) { Log.LogWarning("Route of a ship under construction: " + e.Message); }
        }
        static void AddShipPost(CustomUpdate.Spacecraft __0, CycleMissionsData __1)
        {
            try
            {
                if (__1 == null || !waiting.TryGetValue(__1, out string k)) return;
                waiting.Remove(__1);
                if (own.TryGetValue(k, out bool b)) { /* the old line stays, for a save from before the ship was finished */ Remember(Own(__0, Key(__1.A, __1.B)), b); }
            }
            catch (Exception e) { Log.LogWarning("Route of a finished ship: " + e.Message); }
        }

        static void LoadRoutes()
        {
            try
            {
                if (!File.Exists(routesFile)) return;
                foreach (var l in File.ReadAllLines(routesFile))
                {
                    var s = l.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    int eq = s.LastIndexOf('=');
                    if (eq > 0) own[s.Substring(0, eq)] = s.Substring(eq + 1) == "1"; else routes.Add(s);
                }
            }
            catch (Exception e) { Log.LogWarning("Could not read route list: " + e.Message); }
        }
        static void SaveRoutes()
        {
            try
            {
                var tmp = routesFile + ".new";
                var lines = new List<string> { "# Cyclic routes that use the Balanced transfer. Written by Balanced Transfer. game|ship|body|body=1 Balanced, =0 not. body|body: routes from before 2.4.5." };
                lines.AddRange(routes.OrderBy(s => s));
                lines.AddRange(own.OrderBy(x => x.Key).Select(x => x.Key + "=" + (x.Value ? "1" : "0")));
                File.WriteAllLines(tmp, lines.ToArray());
                if (File.Exists(routesFile)) File.Delete(routesFile);
                File.Move(tmp, routesFile);
            }
            catch (Exception e) { Log.LogWarning("Could not write route list: " + e.Message); }
        }

        // ---------- choice tracking ----------
        // Game's Optimal / Fastest porkchop buttons (regular missions). On the cyclic page the game calls
        // these itself while opening step 5, which wiped the Balanced default; there the toggles decide.
        static void ResetPre(PMPorkchop __instance) { if (!invoking && !InCyclic(__instance)) uiBalanced = false; }
        static void FastestPre(PMPorkchop __instance) { if (!InCyclic(__instance)) uiBalanced = false; }
        static bool InCyclic(Component c)
        {
            try { for (var t = c != null ? c.transform : null; t != null; t = t.parent) if (t.GetComponent<PlanCyclicalMissionWindow>() != null) return true; }
            catch { }
            return false;
        }

        // Build the cyclic BALANCED toggle and readout as step 5 opens instead of after the first click.
        static System.Collections.IEnumerator SetupLater(PlanCyclicalMissionWindow cyc)
        {
            float until = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                if (cyc == null || cyc.CurrentStageWindow != PlanMissionWindow.EStageWindow.Schedule) yield break;
                DeltaVPicker picker = null; PMTabSchedule tab = null;
                try
                {
                    foreach (var p in cyc.GetComponentsInChildren<DeltaVPicker>(true)) { var tb = fTab(p); if (tb != null) { picker = p; tab = tb; break; } }
                }
                catch { }
                if (picker == null || !tab.gameObject.activeInHierarchy) continue;
                try
                {
                    Readout.Attach(picker, fPork(picker), cyc.PMMissionParameter, tab);
                    Readout.Relayout(cyc);
                    if (logSetup++ < 5) Log.LogInfo("Step 5 opened: BALANCED option ready (" + (uiBalanced ? "Balanced" : "Optimal/Fastest") + " selected)");
                }
                catch (Exception e) { Log.LogWarning("Step 5 setup: " + e.Message); }
                yield break;
            }
        }
        static int logSetup;

        static void StagePost(PlanMissionWindow __instance, PlanMissionWindow.EStageWindow __0)
        {
            try
            {
                if (__instance == null || __instance.ForCode) return;
                if (__0 == PlanMissionWindow.EStageWindow.OriginDestination)
                {
                    var cyc = __instance as PlanCyclicalMissionWindow;
                    if (cyc == null || (int)cyc.CurrentMode == 0) uiBalanced = cfgDefault.Value;
                }
                var c5 = __instance as PlanCyclicalMissionWindow;
                if (c5 != null && __0 == PlanMissionWindow.EStageWindow.Schedule && cfgReadout.Value && (int)c5.CurrentMode != 1)
                    c5.StartCoroutine(SetupLater(c5));
            }
            catch { }
        }

        static void SetModePost(PlanCyclicalMissionWindow __instance, CycleMissionsData __1)
        {
            try
            {
                if ((int)__instance.CurrentMode == 1 && __1 != null)
                {
                    var k = Key(__1.A, __1.B);
                    uiBalanced = Remembered(MonoBehaviourSingleton<CycleMissionManager>.Instance.GetSC(__1), k) && __1.TransferType == ETransferType.Optimal;
                }
                else uiBalanced = cfgDefault.Value;
            }
            catch { }
        }

        static void SchedulePre(PlanCyclicalMissionWindow __instance)
        {
            try
            {
                var dd = __instance.CycleMissionsDataData;
                if (dd == null) return;
                var par = __instance.PMMissionParameter;
                var k = Key(dd.A, dd.B) ?? (par != null ? Key(par.Start, par.Target) : null);   // a new route has no ends yet
                if (k == null) { Log.LogWarning("Route choice not saved: its two ends are unknown"); return; }
                bool bal = uiBalanced && dd.TransferType == ETransferType.Optimal;
                if (par == null || par.Hypothetical) return;
                var key = Own(par.SC, k);
                if (key == null) { Log.LogWarning("Route choice not saved: no ship"); return; }
                Remember(key, bal);
                Log.LogInfo("Route " + key + " saved as " + (bal ? "Balanced" : dd.TransferType.ToString()));
            }
            catch (Exception e) { Log.LogWarning("Route choice not saved: " + e.Message); }
        }

        static void ReplanPre(CustomUpdate.Spacecraft __2)
        {
            try
            {
                if (logAuto >= 40 || __2 == null) return;
                var cd = __2.CycleMissionsData;
                if (cd == null) return;
                var k = Key(cd.A, cd.B);
                Log.LogInfo("[auto] leg replan for route " + k + " (" + cd.customNameFromPlanMission + "): " + (Remembered(__2, k) ? "Balanced" : cd.TransferType.ToString()));
                logAuto++;
            }
            catch { }
        }

        // ---------- the pick ----------
        // __0 isPlayer, __1 randomBestOption, __2 tryFastAsPossible, __3 tryFixWrongThrust, __4 parameter
        static void MyInitPost(DeltaVPicker __instance, bool __0, bool __1, bool __2, bool __3, PMMissionParameter __4)
        {
            // 2.2.0: the game re-plans every later cyclic leg in the background with TryFastAsPossible = true
            // (its "leave soon, cheapest" pick), whatever the route's transfer type; 2.1.6's log showed
            // fast=True on every background plan, which is why Balanced never applied after the first leg.
            // Background plans of Balanced routes now get the Balanced pick too.
            // 2.4.3: in the planner fast=True only means "step 5 was just opened" (ActiveTabNew sets it; the Optimal
            // button clears it; the Fastest button never comes through here), so the first plan is handled as well.
            if (busy || __instance == null || __4 == null || !__0 || __1) return;
            bool fc = false;
            try { var t0 = fTab(__instance); fc = t0 != null && t0.PlanMissionWindow != null && t0.PlanMissionWindow.ForCode; } catch { }
            if (__2 && fc && !(cfgAuto.Value && RouteIsBalanced(__4))) return;
            bool fast = __2 && fc, opening = __2 && !fc, placed = false;
            // The game also plans during the earlier steps (cargo limits use it): those keep its own pick.
            if (opening && !OnFlightPlan(__instance)) return;
            if (!fc) lastPicks.Remove(__instance);   // never show the previous plan's numbers
            busy = true;
            try
            {
                if (__4.OrbitCase) return;
                if (NoPorkchop(__4)) { if (!fc && cfgReadout.Value) Readout.Attach(__instance, fPork(__instance), __4, fTab(__instance)); return; }   // 2.3.0
                var grid = fGrid(__instance);
                if (grid == null) return;
                var tab = fTab(__instance);
                bool forCode = fc;
                bool use = forCode ? RouteIsBalanced(__4) : uiBalanced && !CyclicFastest(tab);

                // Fuel comparison by the rocket equation on the plot's delta-v: fuel ~ e^(dv/ve) - 1 for the
                // same ship and cargo, so the ratio to the optimal pick needs only dv and the exhaust speed.
                // (2.0.0 read the planner's fuel readout while moving the pointer; it lags, so it was wrong.)
                double ve = 0;
                try { ve = __4.SC.GetTypeSpaceCraft().GetExhaustV(__4.FlyCompany); } catch { }
                int nx = grid.xIntervals + 1, ny = grid.yIntervals + 1;
                float mi = __instance.MinI, mj = __instance.MinJ;
                // The first plan sits on the game's "leave soon" cell: measure from the cheapest cell, as the Optimal button does.
                if (opening) { __instance.SetPosition(mi, mj); placed = true; }
                var DV = Kms(__4, tab, grid);
                if (DV == null) return;
                // In the background the game sits on its "leave soon" cell.
                double gamePickDv = fast ? DV((int)Math.Round(__3 ? fI3(__instance) : fI2(__instance)), (int)Math.Round(__3 ? fJ3(__instance) : fJ2(__instance))) : DV((int)Math.Round(mi), (int)Math.Round(mj));
                double dv0 = gamePickDv;
                var opt = Read(__4, tab); opt.dv = gamePickDv; opt.ratio = 1;
                // Sails (exhaust 1) and mass drivers (3) burn no propellant worth balancing: leave them to the game.
                if (!opt.ok || double.IsNaN(dv0) || dv0 <= 0 || ve < MinExhaust) return;
                double maxV = 0, minV = double.MaxValue;
                var cells = new List<int>();
                for (int i = 0; i < nx; i++)
                    for (int j = 0; j < ny; j++)
                    {
                        double v = DV(i, j);
                        if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) continue;
                        cells.Add(i * ny + j); if (v > maxV) maxV = v; if (v < minV) minV = v;
                    }
                if (cells.Count < 2) return;
                // With fast=True the game's cell is its "leave soon" pick, not the cheapest; measure fuel
                // against the cheapest cell on the plot instead.
                if (fast) { dv0 = minV; opt.ratio = Math.Exp(Math.Min(700, gamePickDv / ve)) - 1; }
                double vE = ve;   // km/s, like DV
                Func<double, double> fuel = v => Math.Exp(Math.Min(700, v / vE)) - 1;
                double f0 = fuel(dv0), k = Math.Max(1.0, cfgMult.Value);
                if (fast && f0 > 0) opt.ratio = opt.ratio / f0;
                fuelRef[__instance] = new[] { vE, f0 };
                if (logged < 3) Log.LogInfo("Units: optimal dv " + dv0.ToString("0.0") + " km/s, exhaust " + ve + " km/s");

                // Within the fuel cap: earliest arrival (grid y), then earliest departure, then least dv.
                // Never past what the ship can do with the propellant on the slider (2.1.1 picked 105 km/s
                // for a Nike with 72 km/s effective delta-v).
                double eff = 0;
                try { var pk = fPork(__instance); if (pk != null) eff = pk.EffectiveDeltaVOld; } catch { }
                // The game sets the fuel to 0 as step 5 opens, so its figure is 0 or the previous ship's here.
                // In the background nothing refreshes it at all, so it can be another ship's.
                if (opening || forCode) eff = LoadedDeltaV(__4, ve, opening);
                // The fuel on board then also holds what the way home needs, so it is no measure for this leg (2.4.7).
                if (forCode && __4.ReduceFuelToMinimum) eff = 0;
                double dvCap = eff > dv0 ? eff * 0.98 : double.MaxValue;
                if (forCode && dvCap < gamePickDv) dvCap = gamePickDv;
                // In the background the ship's delta-v must be known, or the game's own pick is kept:
                // a leg the ship cannot fly would stall the route.
                // 2.2.1: background plans report only the propellant on board at planning time (5 km/s seen in
                // the log), so 2.2.0 always skipped. Instead cap at the game's own pick: the game was about
                // to fly that delta-v, so anything at or below it is flyable too.
                if (forCode && !(eff > dv0))
                {
                    if (!(gamePickDv > 0)) { if (logAuto++ < 40) Log.LogInfo("[auto] Balanced skipped (no game pick), game's pick kept"); return; }
                    dvCap = gamePickDv;
                    if (logAuto++ < 40) Log.LogInfo("[auto] ship delta-v on board " + eff + " km/s; Balanced capped at the game's pick " + gamePickDv.ToString("0.0") + " km/s");
                }
                // In the background never later than the game's own pick.
                int last = fast ? (int)Math.Round(__3 ? fJ3(__instance) : fJ2(__instance)) : int.MaxValue;
                var order = cells.Where(c => { if (c % ny > last) return false; double v = DV(c / ny, c % ny); return v <= dvCap && fuel(v) <= k * f0; })
                                 .OrderBy(c => c % ny).ThenBy(c => c / ny).ThenBy(c => DV(c / ny, c % ny)).Take(12).ToList();
                int oi = -1, oj = -1;
                Pick bal = null;
                // 2.4.6: the later passes of one background plan load only what the game's own pick needs, so the cap above is
                // always that pick, and a route flew slower than the planner had shown. The fuel follows the chosen cell
                // there: look at what can be loaded, and take a faster cell only when the game's own check passes it.
                double top = forCode && use && __4.ReduceFuelToMinimum ? LoadableDeltaV(__4, ve) * 0.98 : 0;
                int tried = -1;
                for (int s = 0; s < Steps.Length && bal == null && top > dvCap; s++)
                {
                    double cap = dvCap + (top - dvCap) * Steps[s];
                    int c = cells.Where(x => { double v = DV(x / ny, x % ny); return x % ny <= last && v <= cap && fuel(v) <= k * f0; })
                                 .OrderBy(x => x % ny).ThenBy(x => x / ny).DefaultIfEmpty(-1).First();
                    if (c < 0) break;
                    if (c == tried) continue;
                    tried = c;
                    __instance.SetPosition(c / ny, c % ny);
                    var p = Read(__4, tab);
                    if (!p.ok || !__4.CheckScheduleFly(true) || !FitsBrought(__4)) continue;
                    p.dv = DV(c / ny, c % ny); p.ratio = fuel(p.dv) / f0;
                    bal = p; oi = c / ny; oj = c % ny;
                }
                if (bal == null)
                foreach (var c in order)
                {
                    __instance.SetPosition(c / ny, c % ny);
                    var p = Read(__4, tab);
                    if (!p.ok) continue;
                    p.dv = DV(c / ny, c % ny); p.ratio = fuel(p.dv) / f0;
                    bal = p; oi = c / ny; oj = c % ny; break;
                }
                if (bal == null) bal = opt;

                lastPicks[__instance] = new[] { opt, bal };
                if (use && oi >= 0) __instance.SetPosition(oi, oj);
                else if (opening || fast) GamePick(__instance, __3);
                else __instance.SetPosition(mi, mj);   // the game's own optimal cell
                placed = false;
                if (forCode ? logAuto++ < 40 : logged++ < 30)
                    Log.LogInfo((forCode ? "[auto] " : opening ? "[step 5 opened, ship " + eff.ToString("0") + " km/s] " : "") + "Optimal: " + Describe(opt) + " | Balanced: " + Describe(bal) + (use ? " (Balanced used)" : " (Optimal used)"));
                if (!forCode && cfgReadout.Value) Readout.Attach(__instance, fPork(__instance), __4, tab);
            }
            catch (Exception e) { Log.LogWarning("Balanced pick skipped: " + e.Message); }
            finally
            {
                if (placed) try { GamePick(__instance, __3); } catch { }   // nothing picked: back to where the game was
                busy = false;
            }
        }

        // The cell the game itself picks when step 5 opens (the end of DeltaVPicker.MyInit).
        static readonly AccessTools.FieldRef<DeltaVPicker, float> fI2 = AccessTools.FieldRefAccess<DeltaVPicker, float>("minI2");
        static readonly AccessTools.FieldRef<DeltaVPicker, float> fJ2 = AccessTools.FieldRefAccess<DeltaVPicker, float>("minJ2");
        static readonly AccessTools.FieldRef<DeltaVPicker, float> fI3 = AccessTools.FieldRefAccess<DeltaVPicker, float>("minI3");
        static readonly AccessTools.FieldRef<DeltaVPicker, float> fJ3 = AccessTools.FieldRefAccess<DeltaVPicker, float>("minJ3");
        static void GamePick(DeltaVPicker p, bool thrust) { if (thrust) p.SetPosition(fI3(p), fJ3(p)); else p.SetPosition(fI2(p), fJ2(p)); }

        // Delta-v of the ship as loaded (the fuel is that of all ships on the flight, so the mass is too); a full tank while no fuel is set yet.
        static double LoadedDeltaV(PMMissionParameter par, double ve, bool orFull)
        {
            try
            {
                double dry = par.GetMassToCalculateFuel(), fuel = par.CargoAll.cargoFuel.cargoMassPotencjal;
                if (!(fuel > 0) && orFull) fuel = par.SC.GetTypeSpaceCraft().GetFuelCapacity(par.FlyCompany) * (double)par.SCCount;
                return dry > 0 && fuel > 0 ? (int)(ve * Math.Log((dry + fuel) / dry)) : 0;
            }
            catch { return 0; }
        }

        static readonly double[] Steps = { 1, 0.8, 0.62, 0.45, 0.3, 0.17, 0.08 };

        // On the way home the game's check passes whatever the ship burns, so compare with the fuel it brought: the same sum the game
        // used to set that amount (a ship that lifts off by itself needs more than the flight itself).
        static bool FitsBrought(PMMissionParameter par)
        {
            if (!par.UseVirtualStorageForFuel) return true;
            var sp = par.SC as CustomUpdate.Spacecraft;
            var cd = sp != null ? sp.CycleMissionsData : null;
            if (cd == null || !cd.BtoAFuelUse.HasValue) return false;
            double need = par.AllFuelNeed;
            if (par.LV == null && !par.NeedLvHermesCaseCargo() && par.FuelNeedToStartLV == par.FuelNeedToStart) need += par.AllFuelNeedLV;
            return need <= Math.Min(par.SC.GetTypeSpaceCraft().GetFuelCapacity(par.FlyCompany) * (double)par.SCCount, cd.BtoAFuelUse.Value);
        }

        // The most a background plan can load: the tank and the fuel at the start. A ship coming home on fuel it brought
        // along has just that; until the game has set that amount (its first trip), the plan is left alone.
        static double LoadableDeltaV(PMMissionParameter par, double ve)
        {
            try
            {
                double fuel = par.MaxValueSliderFuel(), dry = par.GetMassToCalculateFuel();
                if (par.UseVirtualStorageForFuel)
                {
                    var sp = par.SC as CustomUpdate.Spacecraft;
                    var cd = sp != null ? sp.CycleMissionsData : null;
                    if (cd == null || !cd.BtoAFuelUse.HasValue) return 0;
                    fuel = Math.Min(par.SC.GetTypeSpaceCraft().GetFuelCapacity(par.FlyCompany) * (double)par.SCCount, cd.BtoAFuelUse.Value);
                }
                return dry > 0 && fuel > 0 ? ve * Math.Log((dry + fuel) / dry) : 0;
            }
            catch { return 0; }
        }

        // A plot cell's delta-v in km/s, the way the planner shows it (GridClickedCustom, and gravity assist on the first column).
        static Func<int, int, double> Kms(PMMissionParameter par, PMTabSchedule tab, DataGrid grid)
        {
            var lam = tab != null ? tab.LambertPorkchop : null;
            if (lam == null) return null;
            double one = lam.ConvertVelocity(1);
            if (!(one > 0)) return null;
            double first = 1;
            try { if (par.GravityAssist) first = PMTabSchedule.ChangeDeltaVByGravityAssist(1, par.Start); } catch { }
            return (i, j) => grid.GetData(i, j) * one * (i == 0 ? first : 1);
        }

        static bool OnFlightPlan(DeltaVPicker p)
        {
            try { var t = fTab(p); return t != null && t.PlanMissionWindow != null && t.PlanMissionWindow.CurrentStageWindow == PlanMissionWindow.EStageWindow.Schedule; }
            catch { return false; }
        }

        static bool CyclicFastest(PMTabSchedule tab)
        {
            try { var c = tab != null ? tab.PlanMissionWindow as PlanCyclicalMissionWindow : null; var dd = c != null ? c.CycleMissionsDataData : null; return dd != null && dd.TransferType == ETransferType.Fastest; }
            catch { return false; }
        }

        // Solar sails, ships flagged to skip the plot, and constant-thrust ships not set to burst fly a
        // timed powered flight, not a transfer from the plot, so Optimal / Balanced mean nothing for them.
        internal static bool NoPorkchop(PMMissionParameter par)
        {
            try
            {
                var t = par.SC != null ? par.SC.GetTypeSpaceCraft() : null;
                if (t == null) return false;
                // 2.4.1: a Fastest route never gets the Balanced pick, even when a Balanced route links the same two bodies.
// 2.4.0: moon <-> planet and orbit-to-orbit legs are costed by the game's own moon formula,
                // not the plot (the plot's numbers there were nonsense: arrive before departure, 494 km/s).
                if (par.MoonCase || par.OrbitCase) return true;
                return t.SolarSC || t.NotUsePorkchope || (t.ConstanceAcceleration && !par.Burst);
            }
            catch { return false; }
        }

        static bool RouteIsBalanced(PMMissionParameter par)
        {
            try
            {
                var dd = par.CycleMissionsDataData;
                // Only routes set to Optimal can be Balanced.
                if (dd != null && dd.TransferType != ETransferType.Optimal) return false;
                string k = dd != null ? Key(dd.A, dd.B) : null;
                // Background re-plans carry no route data; the ship knows its route.
                if (k == null) { try { var sp = par.SC as CustomUpdate.Spacecraft; var cd = sp != null ? sp.CycleMissionsData : null; if (cd != null) { if (cd.TransferType != ETransferType.Optimal) return false; k = Key(cd.A, cd.B); } } catch { } }
                if (k == null) k = Key(par.Start, par.Target);
                return Remembered(par.SC, k);
            }
            catch { return false; }
        }

        static Pick Eval(DeltaVPicker picker, PMMissionParameter par, PMTabSchedule tab, int packed, int ny)
        {
            picker.SetPosition(packed / ny, packed % ny);
            return Read(par, tab);
        }

        // Exhaust speed and optimal fuel per plot, so the Current line can show dV and fuel too.
        internal static readonly Dictionary<DeltaVPicker, double[]> fuelRef = new Dictionary<DeltaVPicker, double[]>();
        static readonly AccessTools.FieldRef<DeltaVPicker, DateTime> fDepS = AccessTools.FieldRefAccess<DeltaVPicker, DateTime>("_dateDepartureStart");
        static readonly AccessTools.FieldRef<DeltaVPicker, DateTime> fDepE = AccessTools.FieldRefAccess<DeltaVPicker, DateTime>("_dateDepartureEnd");
        static readonly AccessTools.FieldRef<DeltaVPicker, DateTime> fArrS = AccessTools.FieldRefAccess<DeltaVPicker, DateTime>("_dateArrivalStart");
        static readonly AccessTools.FieldRef<DeltaVPicker, DateTime> fArrE = AccessTools.FieldRefAccess<DeltaVPicker, DateTime>("_dateArrivalEnd");

        // The plan the planner holds now (whatever picked it: Optimal, Fastest, Balanced or a click).
        // Its cell is found from its dates on the plot's axes; nothing in the planner is moved.
        internal static Pick ReadCurrent(DeltaVPicker picker, PMMissionParameter par, PMTabSchedule tab)
        {
            var p = Read(par, tab);
            if (!p.ok || picker == null) return p;
            try
            {
                double[] r; var grid = fGrid(picker);
                if (grid == null || !fuelRef.TryGetValue(picker, out r)) return p;
                int nx = grid.xIntervals, ny = grid.yIntervals;
                double ds = (fDepE(picker) - fDepS(picker)).TotalDays, as_ = (fArrE(picker) - fArrS(picker)).TotalDays;
                if (ds <= 0 || as_ <= 0) return p;
                int i = (int)Math.Round((p.dep - fDepS(picker)).TotalDays / ds * nx);
                int j = (int)Math.Round((p.arr - fArrS(picker)).TotalDays / as_ * ny);
                if (i < 0 || j < 0 || i > nx || j > ny) return p;
                var DV = Kms(par, tab, grid);
                if (DV == null) return p;
                double v = DV(i, j);
                if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) return p;
                p.dv = v;
                p.ratio = (Math.Exp(Math.Min(700, v / r[0])) - 1) / r[1];
            }
            catch { }
            return p;
        }

        internal static Pick Read(PMMissionParameter par, PMTabSchedule tab)
        {
            var p = new Pick();
            try
            {
                p.dep = par.DepartureTimeDate; p.arr = par.Arrival; p.loaded = par.AllFuelNeed;
                // Never call the planner's fuel-cost function here: it moves the propellant slider
                // (SetMinSlider) and rewrites cargo masses, so the readout kept resetting your slider.
                p.capOk = true;
                p.ok = p.arr > p.dep;
            }
            catch { p.ok = false; }
            return p;
        }

        internal static string Describe(Pick p)
        {
            if (p == null || !p.ok) return "n/a";
            DateTime now;
            try { now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime; } catch { now = p.dep; }
            string s = "wait " + Days(p.dep - now) + ", fly " + Days(p.arr - p.dep) + ", arrive in " + Days(p.arr - now);
            if (p.dv > 0) s += ", dV " + p.dv.ToString("0.0") + " km/s";
            if (p.ratio > 0) s += ", fuel x" + p.ratio.ToString("0.0");
            return s;
        }

        static string Days(TimeSpan t)
        {
            double d = Math.Max(0, t.TotalDays);
            return d >= 730 ? (d / 365.25).ToString("0.0") + " y" : d.ToString("0") + " d";
        }

        // Called by the Balanced button / toggle: re-run the game's optimal pick with Balanced on.
        internal static void ChooseBalanced(PMPorkchop pork, PlanCyclicalMissionWindow cyc)
        {
            uiBalanced = true;
            invoking = true;
            try
            {
                if (cyc != null)
                {
                    var dd = cyc.CycleMissionsDataData;
                    if (dd != null) dd.TransferType = ETransferType.Optimal;
                    cyc.FasterOptimalInvoke();
                }
                else if (pork != null) pork.ButtonResetClickButton();
            }
            catch (Exception e) { Log.LogWarning("Balanced choice failed: " + e.Message); }
            finally { invoking = false; }
        }
    }

    // Readout under the plot (or under OK on the cyclic page), plus the BALANCED button / toggle.
    public class Readout : MonoBehaviour
    {
        DeltaVPicker picker;
        TextMeshProUGUI text;
        PMMissionParameter par;
        PMTabSchedule tab;
        PMPorkchop pork;
        float next;

        static readonly AccessTools.FieldRef<PMTabSchedule, Button> fOk = AccessTools.FieldRefAccess<PMTabSchedule, Button>("schedule");
        static readonly AccessTools.FieldRef<PMPorkchop, Button> fBtnOpt = AccessTools.FieldRefAccess<PMPorkchop, Button>("buttonOptimal");
        static readonly AccessTools.FieldRef<PMPorkchop, Button> fBtnFast = AccessTools.FieldRefAccess<PMPorkchop, Button>("buttonFastest");
        static readonly AccessTools.FieldRef<TransferToggle, Toggle> fTogOpt = AccessTools.FieldRefAccess<TransferToggle, Toggle>("optimal");
        static readonly AccessTools.FieldRef<TransferToggle, Toggle> fTogFast = AccessTools.FieldRefAccess<TransferToggle, Toggle>("fastest");
        static readonly AccessTools.FieldRef<TransferToggle, PlanCyclicalMissionWindow> fTogWin = AccessTools.FieldRefAccess<TransferToggle, PlanCyclicalMissionWindow>("pcmw");

        Button balButton;
        Toggle balToggle;
        TransferToggle transfer;

        internal static void Attach(DeltaVPicker picker, PMPorkchop pork, PMMissionParameter parameter, PMTabSchedule tab)
        {
            if (picker == null) return;
            Transform plot = pork != null ? pork.transform : picker.transform.parent;
            // 2.1.3: no readout in regular missions. The 2.1.2 panel
            // over the plot also covered the game's FASTEST/OPTIMAL buttons, which is why they looked locked.
            // 2.1.4: decide by window type, not by whether the plot is showing: on the cyclic page the plot
            // is briefly visible on the first pass, so 2.1.3 skipped it until you clicked a transfer type.
            bool cyclicWin = false;
            try { cyclicWin = tab != null && tab.PlanMissionWindow is PlanCyclicalMissionWindow; } catch { }
            if (!cyclicWin) return;
            bool hidden = true;
            Transform host;
            if (hidden)
            {
                // Cyclic-route page: the plot is hidden; hang the readout under the Back/OK row.
                Button ok = null;
                try { ok = fOk(tab); } catch { }
                host = ok != null ? ok.transform.parent : null;
            }
            else host = plot;   // planner: a dark panel across the top of the plot itself
            if (host == null) return;
            Readout r = null;
            foreach (Transform ch in host) { var x = ch.GetComponent<Readout>(); if (x != null) { r = x; break; } }
            if (r == null)
            {
                var go = new GameObject("BalancedTransferReadout", typeof(RectTransform));
                go.transform.SetParent(host, false);
                var le = go.AddComponent<LayoutElement>();
                le.ignoreLayout = true;
                var rt = (RectTransform)go.transform;
                if (!hidden)
                {
                    rt.anchorMin = new Vector2(0, 1); rt.anchorMax = new Vector2(1, 1);
                    rt.pivot = new Vector2(0.5f, 1);
                    rt.anchoredPosition = new Vector2(0, -4);
                    rt.sizeDelta = new Vector2(-8, 74);
                    var bg = go.AddComponent<Image>();
                    bg.color = new Color(0, 0, 0, 0.75f);
                    bg.raycastTarget = true;   // clicks on the panel do not move the plot pointer
                    go.transform.SetAsLastSibling();
                }
                else
                {
                    rt.anchorMin = new Vector2(0, 0); rt.anchorMax = new Vector2(1, 0);
                    rt.pivot = new Vector2(0, 1);
                    rt.anchoredPosition = new Vector2(0, -2);
                    rt.sizeDelta = new Vector2(0, 66);
                }
                var tgo = new GameObject("Text", typeof(RectTransform));
                tgo.transform.SetParent(go.transform, false);
                var trt = (RectTransform)tgo.transform;
                trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one;
                trt.offsetMin = new Vector2(hidden ? 0 : 6, 0); trt.offsetMax = new Vector2(hidden ? 0 : -150, 0);
                var t = tgo.AddComponent<TextMeshProUGUI>();
                var like = host.GetComponentInChildren<TextMeshProUGUI>(true);
                if (like != null) { t.font = like.font; t.fontSize = Math.Max(11f, like.fontSize * (hidden ? 0.8f : 0.55f)); }
                else t.fontSize = 13;
                t.color = like != null && hidden ? like.color : Color.white;
                t.alignment = hidden ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
                t.enableWordWrapping = false;
                t.overflowMode = TextOverflowModes.Ellipsis;
                t.raycastTarget = false;
                r = go.AddComponent<Readout>();
                r.text = t;
                r.inRow = !hidden;
                if (!hidden) DumpTree(plot);
            }
            r.picker = picker;
            r.par = parameter;
            r.tab = tab;
            r.pork = pork;
            r.next = 0;
            r.gameObject.SetActive(true);
            try { r.EnsureControls(); } catch (Exception e) { Plugin.Log.LogWarning("Balanced control not added: " + e.Message); }
        }
        bool inRow;
        Button origFast; bool lastFastOn = true;

        static bool dumped, labelLogged;

        // Make Unity place the new toggle and readout now rather than on the next click.
        internal static void Relayout(PlanCyclicalMissionWindow cyc)
        {
            try
            {
                foreach (var r in cyc.GetComponentsInChildren<Readout>(true))
                {
                    if (r.balToggle != null) { var p = r.balToggle.transform.parent as RectTransform; if (p != null) LayoutRebuilder.ForceRebuildLayoutImmediate(p); }
                    var h = r.transform.parent as RectTransform; if (h != null) LayoutRebuilder.ForceRebuildLayoutImmediate(h);
                    r.next = 0;
                }
            }
            catch { }
        }
        static void DumpTree(Transform plot)
        {
            if (dumped || plot == null) return;
            dumped = true;
            var sb = new System.Text.StringBuilder("Layout around the plot:");
            for (Transform t = plot; t != null && t.parent != null; t = t.parent)
            {
                var r = t as RectTransform;
                sb.Append("\n  ").Append(t.name).Append(" [").Append(string.Join(",", t.GetComponents<Component>().Select(x => x.GetType().Name).ToArray())).Append("] ")
                  .Append(r != null ? r.rect.size.ToString() : "").Append(" sibling ").Append(t.GetSiblingIndex()).Append("/").Append(t.parent.childCount);
                if (t.GetComponent<Canvas>() != null) break;
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
        static void Relabel(GameObject go, string label)
        {
            foreach (var c in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (c != null && c.GetType().Name.IndexOf("Locali", StringComparison.OrdinalIgnoreCase) >= 0) Destroy(c);
            foreach (var l in go.GetComponentsInChildren<TMP_Text>(true)) l.text = label;
        }

        // Place a clone one step further along the line from 'first' to 'second' when no layout group does it.
        static void PlaceAfter(RectTransform clone, RectTransform first, RectTransform second)
        {
            if (clone.parent != null && clone.parent.GetComponent<LayoutGroup>() != null) { clone.SetSiblingIndex(second.GetSiblingIndex() + 1); return; }
            clone.anchoredPosition = second.anchoredPosition + (second.anchoredPosition - first.anchoredPosition);
        }

        void EnsureControls()
        {
            var win = tab != null ? tab.PlanMissionWindow : null;
            var cyc = win as PlanCyclicalMissionWindow;
            if (cyc != null)
            {
                if (transfer == null)
                    foreach (var t in cyc.GetComponentsInChildren<TransferToggle>(true)) { if (fTogWin(t) == cyc) { transfer = t; break; } }
                if (transfer == null || balToggle != null) return;
                var opt = fTogOpt(transfer); var fast = fTogFast(transfer);
                if (opt == null || fast == null) return;
                var go = Instantiate(opt.gameObject, opt.transform.parent, false);
                go.name = "BalancedToggle";
                Relabel(go, "BALANCED");
                balToggle = go.GetComponent<Toggle>();
                balToggle.onValueChanged = new Toggle.ToggleEvent();
                balToggle.group = opt.group;
                balToggle.SetIsOnWithoutNotify(false);
                PlaceAfter((RectTransform)go.transform, (RectTransform)fast.transform, (RectTransform)opt.transform);
                var c2 = cyc;
                balToggle.onValueChanged.AddListener(on => { if (on) { fTogOpt(transfer).SetIsOnWithoutNotify(false); fTogFast(transfer).SetIsOnWithoutNotify(false); Plugin.ChooseBalanced(null, c2); } });
                // The game's own toggles now clear Balanced here (the porkchop-button hooks ignore the cyclic page).
                opt.onValueChanged.AddListener(on => { if (on && !Plugin.invoking) { Plugin.uiBalanced = false; if (balToggle != null) balToggle.SetIsOnWithoutNotify(false); } });
                fast.onValueChanged.AddListener(on => { if (on) { Plugin.uiBalanced = false; if (balToggle != null) balToggle.SetIsOnWithoutNotify(false); } });
                Relayout(cyc);
            }
            else if (pork != null && balButton == null)
            {
                var opt = fBtnOpt(pork); var fast = fBtnFast(pork);
                if (opt == null || fast == null) return;
                if (!inRow) return;
                var go = Instantiate(fast.gameObject, transform, false);
                go.name = "BalancedButton";
                Relabel(go, "BALANCED");
                foreach (var le2 in go.GetComponents<LayoutElement>()) le2.ignoreLayout = true;
                var brt = (RectTransform)go.transform;
                brt.anchorMin = new Vector2(1, 0.5f); brt.anchorMax = new Vector2(1, 0.5f);
                brt.pivot = new Vector2(1, 0.5f);
                brt.sizeDelta = new Vector2(140, 44);
                brt.anchoredPosition = new Vector2(-4, 0);
                balButton = go.GetComponent<Button>();
                balButton.onClick = new Button.ButtonClickedEvent();
                balButton.interactable = true;
                var p2 = pork;
                balButton.onClick.AddListener(() => Plugin.ChooseBalanced(p2, null));
            }
        }

        void Update()
        {
            if (Time.unscaledTime < next || text == null) return;
            next = Time.unscaledTime + 0.3f;
            // Keep the cyclic toggles showing the real choice.
            try
            {
                if (balToggle != null && transfer != null)
                {
                    var cyc = fTogWin(transfer);
                    var dd = cyc != null ? cyc.CycleMissionsDataData : null;
                    bool optimal = dd == null || dd.TransferType == ETransferType.Optimal;
                    balToggle.SetIsOnWithoutNotify(optimal && Plugin.uiBalanced);
                    fTogOpt(transfer).SetIsOnWithoutNotify(optimal && !Plugin.uiBalanced);
                    fTogFast(transfer).SetIsOnWithoutNotify(!optimal);
                }
            }
            catch { }
            // The game's translation code re-labels the cloned toggle back to OPTIMAL; keep it BALANCED.
            try
            {
                if (balToggle != null)
                    foreach (var l in balToggle.GetComponentsInChildren<TMP_Text>(true))
                        if (l.text != "BALANCED")
                        {
                            if (!labelLogged) { labelLogged = true; Plugin.Log.LogInfo("Toggle label reset by: " + string.Join(",", balToggle.GetComponentsInChildren<Component>(true).Select(x => x.GetType().Name).Distinct().ToArray())); }
                            l.text = "BALANCED";
                        }
            }
            catch { }
            // 2.3.0: sails and constant-thrust ships don't fly the transfer plot; only their real plan is shown.
            if (par != null && Plugin.NoPorkchop(par))
            {
                var real = Plugin.Read(par, tab);
                text.text = real.ok ? "<b>Flight</b>  " + Plugin.Describe(real) : "";
                return;
            }
            Plugin.Pick[] picks;
            if (picker == null || !Plugin.lastPicks.TryGetValue(picker, out picks)) { text.text = ""; return; }
            try
            {
                if (origFast == null && pork != null) origFast = fBtnFast(pork);
                if (origFast != null && origFast.interactable != lastFastOn) { lastFastOn = origFast.interactable; Plugin.Log.LogInfo("Game Fastest button interactable = " + lastFastOn); }
            }
            catch { }
            Plugin.Pick cur = par != null ? Plugin.ReadCurrent(picker, par, tab) : null;
            text.text = "<b>Optimal</b>  " + Plugin.Describe(picks[0]) + "\n<b>Balanced</b>  " + Plugin.Describe(picks[1]) + "\n<b>Current</b>  " + Plugin.Describe(cur);
        }
    }
}
