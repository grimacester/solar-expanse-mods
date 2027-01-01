// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Planner Auto Select 1.3.0 - BepInEx 5 plugin for Solar Expanse.
// 1.3.1: a route never waits longer than the game's own 30 days for a one-off mission, and the launcher step stays open when
// the only launcher is one a route has booked.
// 1.3.0: a one-off mission can take a launch building that a cyclic route has booked; the route's shipment follows after it
// (ManualFirst.cs; cfg [Missions] ManualBeforeRoutes).
// 1.2.1: keeps a ship you dragged onto a body selected (1.2.0 replaced it with the first ship).
// 1.2.0: spacecraft step selects the first ship whenever no row is ticked (not only when the mission
// has no ship yet: a cyclic route can carry a ship that is not in the list, leaving nothing ticked and
// Next greyed out). Selection and the one-ship skip are re-checked every frame for 3 s.
// 1.1.2: logs each step decision (stage, forward, ship count) to find why cyclic step 2 does not skip.
// 1.1.1: cyclic routes show 3A, 3B, then 4A, 4B; 1.1.0 ranked 4A before 3B, so reaching 4A from 3B
// counted as going back and never skipped (e.g. 4A with only NONE).
// 1.1.0: auto-Next only when there is exactly one ship in total. A single row holding a stack of
// several ships of one type no longer skips (you may want to send more than one); it is still
// selected for you.
// Mission planner, step 2 (spacecraft) and step 4 (launch vehicle, also the return-leg LV on
// cyclical routes):
//   - when nothing is selected yet, the first row is selected for you;
//   - when the list has exactly one row and you arrived by moving forward, it also presses Next.
// Going back (Back button or clicking an earlier step header) never auto-advances, so you can
// always stop on a step and change it. View-only cyclical routes and the game's own background
// planning are left alone. Delete the folder to undo.
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Game.UI.Windows.Windows;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.ObjectInfoElements;
using EStage = Game.UI.Windows.Windows.PlanMissionWindow.EStageWindow;

namespace PlannerAutoSelect
{
    [BepInPlugin("com.grimacester.solarexpanse.plannerautoselect", "Planner Auto Select", "1.3.1")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.plannerautoselect";
        static ManualLogSource Log;
        static bool started;
        static ConfigEntry<bool> cfgSelect, cfgAdvance;

        static readonly AccessTools.FieldRef<PMTab, PlanMissionWindow> fWindow = AccessTools.FieldRefAccess<PMTab, PlanMissionWindow>("planMissionWindow");
        static readonly AccessTools.FieldRef<PMTab, Button> fNext = AccessTools.FieldRefAccess<PMTab, Button>("buttonNext");
        static readonly AccessTools.FieldRef<PMTab, EStage> fStage = AccessTools.FieldRefAccess<PMTab, EStage>("stage");
        static readonly AccessTools.FieldRef<PMTab, bool> fActive = AccessTools.FieldRefAccess<PMTab, bool>("active");
        static readonly AccessTools.FieldRef<PMTabSelectSC, LaunchSpacecraftList> fScList = AccessTools.FieldRefAccess<PMTabSelectSC, LaunchSpacecraftList>("launchSpacecraft");
        static readonly AccessTools.FieldRef<PMTabSelectLV, LaunchVehicleList> fLvList = AccessTools.FieldRefAccess<PMTabSelectLV, LaunchVehicleList>("launchLV");
        static readonly AccessTools.FieldRef<PMTabSelectLV, bool> fLvPublic = AccessTools.FieldRefAccess<PMTabSelectLV, bool>("activeTabPublic");
        static readonly AccessTools.FieldRef<LaunchVehicleList, UIRowRocket> fNone = AccessTools.FieldRefAccess<LaunchVehicleList, UIRowRocket>("noneRocket");
        static PropertyInfo pForCode;

        // Stage reached by moving forward; cleared by any backward move. Consumed on use.
        static EStage forwardStage = EStage.None;
        static int dbg;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgSelect = Config.Bind("Planner", "SelectFirstOption", true, "Select the first spacecraft / launch vehicle when none is selected");
            cfgAdvance = Config.Bind("Planner", "AdvanceWhenOnlyOne", true, "Press Next for you when there is exactly one spacecraft / launch vehicle (only when moving forward)");
            pForCode = AccessTools.Property(typeof(PlanMissionWindow), "ForCode");
            var h = new Harmony(HarmonyId);
            int n = 0;
            n += Hook(h, AccessTools.Method(typeof(PlanMissionWindow), "ChangeStage"), "ChangeStagePre", true);
            n += Hook(h, AccessTools.Method(typeof(PMTabSelectSC), "ActiveTab"), "ScActivePost", false);
            n += Hook(h, AccessTools.Method(typeof(PMTabSelectLV), "ActiveTab"), "LvActivePost", false);
            Log.LogInfo("Planner Auto Select 1.3.1: select=" + cfgSelect.Value + ", advance=" + cfgAdvance.Value + ", " + n + "/3 hooks");
            ManualFirst.Init(Config, Log, new Harmony(HarmonyId + ".manualfirst"));
        }

        int Hook(Harmony h, MethodBase target, string name, bool prefix)
        {
            if (target == null) { Log.LogWarning(name + ": game method not found (game updated?)"); return 0; }
            var hm = new HarmonyMethod(typeof(Plugin).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
            try { if (prefix) h.Patch(target, prefix: hm); else h.Patch(target, postfix: hm); return 1; }
            catch (Exception e) { Log.LogWarning(name + " hook failed: " + e.Message); return 0; }
        }

        // Order of steps as the player sees them (the B stages are the cyclical return leg).
        static int Rank(EStage s)
        {
            switch (s)
            {
                case EStage.OriginDestination: return 1;
                case EStage.SelectSpacecraft: return 2;
                case EStage.Cargo: return 3;
                case EStage.CargoB: return 4;
                case EStage.SelectLaunchVehicle: return 5;
                case EStage.SelectLaunchVehicleB: return 6;
                case EStage.Schedule: return 7;
                default: return 0;
            }
        }

        static void ChangeStagePre(PlanMissionWindow __instance, EStage __0)
        {
            try { forwardStage = Rank(__0) > Rank(__instance.CurrentStageWindow) ? __0 : EStage.None; }
            catch { forwardStage = EStage.None; }
        }

        static bool Skip(PMTab tab, PlanMissionWindow w)
        {
            if (w == null || !fActive(tab)) return true;
            try { if (pForCode != null && (bool)pForCode.GetValue(w, null)) return true; } catch { }
            var cyc = w as PlanCyclicalMissionWindow;
            if (cyc != null && (int)cyc.CurrentMode == 1) return true;   // view-only route
            return false;
        }

        static void ScActivePost(PMTabSelectSC __instance)
        {
            try
            {
                var w = fWindow(__instance);
                if (Skip(__instance, w)) return;
                var list = fScList(__instance);
                if (list == null) return;
                if (cfgSelect.Value && list.CurrentSelectRocket() == null) PickShip(list, w);
                EStage st = fStage(__instance);
                bool forward = forwardStage == st;
                if (dbg++ < 60) Log.LogInfo("Step " + st + ": forward=" + forward + ", ships=" + Rows(list) + ", selected=" + (list.CurrentSelectRocket() != null) + ", window=" + w.GetType().Name);
                forwardStage = EStage.None;
                __instance.StartCoroutine(ScSettle(__instance, list, st, forward));
            }
            catch (Exception e) { Log.LogWarning("Spacecraft step: " + e.Message); }
        }

        // 1.2.1: a ship the player chose (dragged onto a body, or carried by the mission) is ticked if it
        // is in the list; the first ship is picked only when there is no such ship.
        static void PickShip(UIRocketList list, PlanMissionWindow w)
        {
            try
            {
                var sc = w != null && w.PMMissionParameter != null ? w.PMMissionParameter.SC : null;
                if (sc != null)
                {
                    list.SelectElement(sc);
                    if (list.CurrentSelectRocket() != null) return;
                }
            }
            catch { }
            list.SelectFirstElement();
        }

        static void LvActivePost(PMTabSelectLV __instance)
        {
            try
            {
                var w = fWindow(__instance);
                if (fLvPublic(__instance) || Skip(__instance, w)) return;   // game's background pre-plan
                var list = fLvList(__instance);
                if (list == null) return;
                if (cfgSelect.Value && w.PMMissionParameter.LV == null) list.SelectFirstElement();
                var none = fNone(list);
                int rows = Rows(list) + (none != null && none.gameObject.activeSelf ? 1 : 0);
                if (rows == 1 && ManualFirst.IsBooked(w.PMMissionParameter.LV)) rows = 2;   // taking it calls off a route's shipment: let the player see it
                MaybeAdvance(__instance, rows);
            }
            catch (Exception e) { Log.LogWarning("Launch vehicle step: " + e.Message); }
        }

        static int Rows(UIRocketList list)
        {
            var rows = list.CreateRows;
            if (rows == null) return 0;
            int ships = 0;
            foreach (var r in rows)
            {
                if (r == null || !r.gameObject.activeSelf) continue;
                int n = 1;
                try { var st = r.CurrentStackedRowRocketData; if (st != null && st.Count > 1) n = st.Count; } catch { }
                ships += n;
            }
            return ships;   // ships, not rows: a stack of 3 counts as 3
        }

        static void MaybeAdvance(PMTab tab, int rows)
        {
            EStage st = fStage(tab);
            bool forward = forwardStage == st;
            if (dbg++ < 60) Log.LogInfo("Step " + st + ": forward=" + forward + " (pending " + forwardStage + "), ships=" + rows + ", window=" + (fWindow(tab) != null ? fWindow(tab).GetType().Name : "?"));
            forwardStage = EStage.None;
            if (!cfgAdvance.Value || !forward || rows != 1) return;
            tab.StartCoroutine(AdvanceLater(tab, st));
        }

        // Spacecraft step: for 3 s keep a ship selected (first row) and, moving forward with exactly
        // one ship listed, press Next once it is enabled. Re-checked each frame because the cyclic
        // window can fill or reset the list after ActiveTab.
        static IEnumerator ScSettle(PMTabSelectSC tab, UIRocketList list, EStage st, bool forward)
        {
            float until = Time.realtimeSinceStartup + 3f;
            bool logged = false;
            yield return null;
            while (Time.realtimeSinceStartup < until)
            {
                if (tab == null || list == null) yield break;
                var w = fWindow(tab);
                var next = fNext(tab);
                if (w == null || next == null || !fActive(tab) || w.CurrentStageWindow != st) yield break;
                if (cfgSelect.Value && list.CurrentSelectRocket() == null && Rows(list) > 0)
                {
                    PickShip(list, w);
                    if (!logged && dbg++ < 60) { Log.LogInfo("Spacecraft step: nothing ticked after opening; selected " + (w.PMMissionParameter != null && w.PMMissionParameter.SC != null ? "the chosen ship (or first if not listed)" : "the first ship")); logged = true; }
                }
                if (cfgAdvance.Value && forward && Rows(list) == 1 && list.CurrentSelectRocket() != null && next.interactable && next.gameObject.activeInHierarchy)
                {
                    yield return null;   // let the selection settle one more frame
                    if (tab != null && fActive(tab) && fWindow(tab).CurrentStageWindow == st && next.interactable)
                    {
                        next.onClick.Invoke();
                        if (dbg++ < 60) Log.LogInfo("Spacecraft step: one ship, pressed Next");
                    }
                    yield break;
                }
                yield return null;
            }
            if (forward && dbg++ < 60) Log.LogInfo("Spacecraft step: no skip (ships=" + Rows(list) + ", next enabled=" + (fNext(tab) != null && fNext(tab).interactable) + ")");
        }

        // Wait for the game to finish its own selection/UI update, then press Next only if the
        // player is still on this step and Next is enabled.
        static IEnumerator AdvanceLater(PMTab tab, EStage st)
        {
            // ActiveTab runs before the step's slide-open animation; wait until Next is on screen.
            float until = Time.realtimeSinceStartup + 3f;
            yield return null;
            while (Time.realtimeSinceStartup < until)
            {
                if (tab == null) yield break;
                var w = fWindow(tab);
                var next = fNext(tab);
                if (w == null || next == null || !fActive(tab) || w.CurrentStageWindow != st) yield break;
                if (next.interactable && next.gameObject.activeInHierarchy)
                {
                    yield return null;   // let the selection settle one more frame
                    if (tab != null && fActive(tab) && fWindow(tab).CurrentStageWindow == st && next.interactable)
                        next.onClick.Invoke();
                    yield break;
                }
                yield return null;
            }
        }
    }
}
