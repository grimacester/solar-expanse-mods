// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Route Edit Fix 1.0.2 - BepInEx 5 plugin for Solar Expanse.
// Base-game bugs when an existing cyclical route is edited (read in build 0.26.12.2.15):
// 1. PMTabSelectSC.GetListLaunchSpacecraft2 lists the company's shared orbital pod next to the route's own pod: "2 pods".
//    The window looks for the route's ship only at the front of a stack, so with the shared pod (or idle ships of the same
//    type) in front nothing is selected, and the ship "changes". That marks the cargo list for a reset: it comes up empty.
//    Fix: a route that has its own pod only sees that one, and the route's own ships are put at the front of their stack.
// 2. CycleMissionManager.RefreshAfterEdit looks up the saved copy of the route by ship ID. All orbital pods have ID -3, so
//    an edit that keeps the route's pod (what fix 1 makes possible) would overwrite the saved copy of the FIRST such route.
//    Fix: find the saved copy by its link to the route itself.
// 3. The launchers of both legs come up unselected, and opening their tab wrote "none". Fix: select the route's own type.
// 4. The route's name was thrown away. Fix: keep the name in the name box.
// 5. Modules of the return leg were handed back at the origin. Fix: at the destination, where they were taken.
// 6. (1.0.1) A mass driver, rail or elevator that is booked for a launch was left out of the launcher list, so with one such
//    building the list was empty and the edit could not go on. A route only stores the launcher's type. Fix: list it.
// 7. (1.0.1) Confirming an edit put the route's ship into the launcher picked in the window, even when the route was only
//    waiting for cargo; nothing took it out again, so the launcher stayed busy. Every planned flight does this itself.
// 8. (1.0.2) The new-route window hides transfer type and extra fuel for a surface-to-orbit route; the edit window forgot to.
//    The extra fuel boxes never showed the route's real setting (they kept the last click from any route), and a change made
//    while editing was thrown away. Fix: hide both for these routes, show the real setting, lock it in edit mode.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CustomUpdate;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using Data;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Windows;
using HarmonyLib;
using UnityEngine.UI;
using Data.ScriptableObject;
using Entry = Game.UI.Windows.Elements.PlanMissionElements.CycleMissionManager.PMMissionParameterCyclicalDataSave;

namespace RouteEditFix
{
    [BepInPlugin("com.grimacester.solarexpanse.routeeditfix", "Route Edit Fix", "1.0.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.routeeditfix";
        static ManualLogSource Log;
        static ConfigEntry<bool> enabledCfg;
        static bool started;
        static int errors, notes;
        static FieldInfo fRows;
        static readonly AccessTools.FieldRef<StackedRowRocketData, List<RowRocketData>> fRockets =
            AccessTools.FieldRefAccess<StackedRowRocketData, List<RowRocketData>>("rockets");
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Company, List<Entry>>> fSaved =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Company, List<Entry>>>("dictionaryMission");

        // The ship list just built for an edited route, and the ships that belong at the front of their stack.
        static List<RowRocketData> shipList;
        static List<ISpacecraftInfo> front;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            enabledCfg = Config.Bind("General", "Enabled", true, "Editing a cyclical route keeps its ship, cargo, launchers and name, and never touches another route. This fix ships in several mods; this switches it off whichever of them you have.");
            if (!enabledCfg.Value) { enabled = false; Log.LogInfo("Route Edit Fix is switched off in its config"); return; }
            fRows = AccessTools.Field(typeof(UIRocketList), "creatRows");
            var h = new Harmony(HarmonyId);
            int n = 0;
            n += Hook(h, AccessTools.Method(typeof(PMTabSelectSC), "GetListLaunchSpacecraft2"), null, nameof(ShipsPost));
            n += Hook(h, AccessTools.Method(typeof(StackedRowRocketData), "FromList"), null, nameof(StackPost));
            n += Hook(h, AccessTools.Method(typeof(PMTabSelectLV), "GetListLaunchLV"), null, nameof(BookedPost));
            n += Hook(h, AccessTools.Method(typeof(PMTabSelectLV), "RefreshLVList"), nameof(LaunchersPre), nameof(LaunchersPost));
            n += Hook(h, AccessTools.Method(typeof(PlanCyclicalMissionWindow), "OnClickSchedule"), nameof(SchedulePre), null);
            n += Hook(h, AccessTools.Method(typeof(CycleMissionManager), "RefreshAfterEdit"), nameof(SaveEntryPre), null);
            n += Hook(h, AccessTools.Method(typeof(ScheduleCycliaclMissionUiElements), "SetData"), null, nameof(PlanPagePost));
            if (n == 7 && fRows != null) Log.LogInfo("Route Edit Fix 1.0.2 active");
            else Log.LogWarning("Route Edit Fix: only " + n + "/7 hooks found (game updated?)");
        }

        static int Hook(Harmony h, MethodInfo m, string pre, string post)
        {
            if (m == null) return 0;
            try
            {
                h.Patch(m, prefix: pre == null ? null : new HarmonyMethod(typeof(Plugin), pre) { priority = Priority.Last },
                    postfix: post == null ? null : new HarmonyMethod(typeof(Plugin), post));
                return 1;
            }
            catch (Exception e) { Log.LogError("Route Edit Fix hook failed: " + e.Message); return 0; }
        }

        static void Oops(string where, Exception e) { if (errors++ < 5) Log.LogError(where + ": " + e); }
        static void Note(string s) { if (notes++ < 60) Log.LogInfo(s); }
        static string Name(CycleMissionsData r) { return string.IsNullOrEmpty(r.customNameFromPlanMission) ? "(no name)" : r.customNameFromPlanMission; }

        // The window, if the player is editing a route in it; null for new routes and for the game's own background planning.
        static PlanCyclicalMissionWindow Editing(PlanMissionWindow win)
        {
            var w = win as PlanCyclicalMissionWindow;
            if (w == null || w.ForCode || (int)w.CurrentMode != 1 || w.ToEdit == null || w.PMMissionParameter == null) return null;
            return w.PMMissionParameter.Hypothetical ? null : w;
        }

        static bool IsPod(ISpacecraftInfo s)
        {
            var ship = s as Spacecraft;
            return ship != null && ship.spacecraftType != null && ship.spacecraftType.LowOrbitContainer;
        }

        static void ShipsPost(PMTabSelectSC __instance, List<RowRocketData> __result)
        {
            shipList = null;
            front = null;
            try
            {
                var w = Editing(__instance.PlanMissionWindow);
                if (w == null || __result == null || w.ToEdit.ListSC == null) return;
                var own = w.ToEdit.ListSC;
                int removed = 0;
                if (own.Exists(IsPod))
                {
                    removed = __result.RemoveAll(r => r != null && IsPod(r.spacecraft) && !own.Contains(r.spacecraft));
                    foreach (var s in own)
                        if (IsPod(s) && !__result.Exists(r => r != null && ReferenceEquals(r.spacecraft, s)))
                            __result.Add(new RowRocketData { spacecraft = (Spacecraft)s });
                }
                var order = new List<ISpacecraftInfo>();
                var par = w.PMMissionParameter;
                if (par.SC != null) order.AddRange(par.SCList);
                foreach (var s in own) if (s != null && !order.Contains(s)) order.Add(s);
                shipList = __result;
                front = order;
                if (removed > 0) Note("Editing " + Name(w.ToEdit) + ": the shared orbital pod is left out, the route has its own");
            }
            catch (Exception e) { Oops("Ship list", e); }
        }

        static void StackPost(List<RowRocketData> rockets, List<StackedRowRocketData> __result)
        {
            if (shipList == null || !ReferenceEquals(rockets, shipList)) return;
            var order = front;
            shipList = null;
            front = null;
            try
            {
                if (__result == null || order == null) return;
                foreach (var stack in __result)
                {
                    var rows = stack != null ? fRockets(stack) : null;
                    if (rows == null || rows.Count < 2) continue;
                    var first = new List<RowRocketData>();
                    foreach (var s in order)
                    {
                        var row = rows.Find(r => r != null && ReferenceEquals(r.GetSpacecraftInfo(), s));
                        if (row != null) first.Add(row);
                    }
                    if (first.Count == 0) continue;
                    foreach (var r in rows) if (!first.Contains(r)) first.Add(r);
                    fRockets(stack) = first;
                }
            }
            catch (Exception e) { Oops("Ship order", e); }
        }

        // Launch buildings with every launcher booked: add one, so their type can be picked.
        static readonly HashSet<string> bookedNoted = new HashSet<string>();   // the list is rebuilt often: one line per route
        static void BookedPost(PMTabSelectLV __instance, ObjectInfo objectInfo, List<RowRocketData> __result)
        {
            try
            {
                var w = Editing(__instance.PlanMissionWindow);
                if (w == null || __result == null || objectInfo == null) return;
                var data = objectInfo.GetObjectInfoData(w.PMMissionParameter.FlyCompany);
                if (data == null || data.ListFacility == null) return;
                foreach (var f in data.ListFacility)
                {
                    var b = f as FacilityBonus;
                    if (b == null || b.BonusData == null || (int)b.BonusData.bonus != 19) continue;
                    if (f.BuildProgress < 1 || f.SinglePowerProductionMultiplier != 1 || f.Enabled < 1 || f.Quantity < 1) continue;
                    var type = AllScriptableObjectManager.Instance.AllLaunchVehicleType.GetByID(b.BonusData.fakeLVId);
                    if (type == null || __result.Exists(r => r != null && r.launchVehicle != null && r.launchVehicle.launchVehicleType == type)) continue;
                    var lv = data.GetFakeLVFromFacility(new ObjectInfoData.FacilityIntTuple { facility = f, i = 0 }, type);
                    if (lv == null) continue;
                    __result.Add(new RowRocketData { launchVehicle = lv });
                    if (bookedNoted.Add(Name(w.ToEdit) + "|" + type.ID)) Note("Editing " + Name(w.ToEdit) + ": " + type.ID + " is booked for another launch, listed anyway");
                }
            }
            catch (Exception e) { Oops("Booked launchers", e); }
        }

        // The game rebuilds the launcher list, selects by rocket instead of by type, and then writes down what is selected.
        static void LaunchersPre(PMTabSelectLV __instance, out LaunchVehicleType __state)
        {
            __state = null;
            try
            {
                var w = Editing(__instance.PlanMissionWindow);
                if (w == null || w.CycleMissionsDataData == null) return;
                int stage = (int)__instance.Stage;
                __state = stage == 4 ? w.CycleMissionsDataData.LvTypeA : stage == 7 ? w.CycleMissionsDataData.LvTypeB : null;
            }
            catch (Exception e) { Oops("Launcher", e); }
        }

        static void LaunchersPost(PMTabSelectLV __instance, LaunchVehicleType __state)
        {
            if (__state == null || fRows == null) return;
            try
            {
                var list = __instance.LaunchLV;
                if (list == null || list.CurrentSelectLV() != null) return;
                var rows = fRows.GetValue(list) as IEnumerable;
                if (rows == null) return;
                foreach (UIRowRocket row in rows)
                {
                    var stack = row != null ? row.CurrentStackedRowRocketData : null;
                    if (stack == null || stack.Count == 0) continue;
                    var lv = stack[0].GetLaunchVehicleInfo();
                    if (lv == null || lv.GetLaunchVehicleType() != __state) continue;
                    row.Toggle.isOn = true;   // the tab's own listener stores it in the mission
                    return;
                }
            }
            catch (Exception e) { Oops("Launcher", e); }
        }

        static readonly AccessTools.FieldRef<ScheduleCycliaclMissionUiElements, FuelTakeToggle> fFuel =
            AccessTools.FieldRefAccess<ScheduleCycliaclMissionUiElements, FuelTakeToggle>("fuelTakeToggle");
        static readonly AccessTools.FieldRef<ScheduleCycliaclMissionUiElements, TransferToggle> fTransfer =
            AccessTools.FieldRefAccess<ScheduleCycliaclMissionUiElements, TransferToggle>("transferToggle");
        static readonly AccessTools.FieldRef<FuelTakeToggle, Toggle> fMinimum = AccessTools.FieldRefAccess<FuelTakeToggle, Toggle>("emptyToggle");
        static readonly AccessTools.FieldRef<FuelTakeToggle, Toggle> fReturn = AccessTools.FieldRefAccess<FuelTakeToggle, Toggle>("twoWayToggle");

        static void PlanPagePost(ScheduleCycliaclMissionUiElements __instance, PlanCyclicalMissionWindow pcmw)
        {
            try
            {
                if (pcmw == null || pcmw.ForCode || pcmw.CycleMissionsDataData == null || pcmw.PMMissionParameter == null) return;
                bool editing = (int)pcmw.CurrentMode == 1 && pcmw.ToEdit != null;
                var fuel = fFuel(__instance);
                if (editing && pcmw.PMMissionParameter.OrbitCase)
                {
                    fTransfer(__instance).ParentUI.SetActive(false);
                    fuel.ParentUI.SetActive(false);
                    return;
                }
                bool minimum = editing ? pcmw.ToEdit.EmptyTank : pcmw.CycleMissionsDataData.EmptyTank;
                fMinimum(fuel).SetIsOnWithoutNotify(minimum);
                fReturn(fuel).SetIsOnWithoutNotify(!minimum);
                fuel.SetToggleInteractable(!editing);
            }
            catch (Exception e) { Oops("Flight plan page", e); }
        }

        static void SchedulePre(PlanCyclicalMissionWindow __instance)
        {
            try
            {
                var w = Editing(__instance);
                if (w == null || w.CycleMissionsDataData == null) return;
                var data = w.CycleMissionsDataData;
                string name = w.PMMissionParameter.MissionName;
                data.CustomNameFromPlanMission = string.IsNullOrEmpty(name) ? w.ToEdit.customNameFromPlanMission : name;
                // The route keeps the launcher's type (in data); without this the ship would occupy the launcher itself.
                w.PMMissionParameter.SetTabLV(new List<ILaunchVehicleInfo>(), 0);
                // Empties the route's list, so the game's own call (at the origin) finds nothing left.
                if (w.ToEdit.cargoAllEnd != null && w.ToEdit.cargoAllEnd.ListSM.Count > 0)
                    w.ToEdit.cargoAllEnd.ReleaseSpaceModule(data.B.GetObjectInfoData(data.Company));
            }
            catch (Exception e) { Oops("Schedule", e); }
        }

        static bool SaveEntryPre(CycleMissionManager __instance, Spacecraft sc, CycleMissionsData cycleMissionsData, List<ISpacecraftInfo> listSC)
        {
            try
            {
                var all = fSaved(__instance);
                List<Entry> list;
                if (all == null || sc == null || cycleMissionsData == null || listSC == null || sc.GetCompany() == null || !all.TryGetValue(sc.GetCompany(), out list) || list == null) return true;
                int at = list.FindIndex(e => e != null && ReferenceEquals(e.cycleMissionsData, cycleMissionsData));
                var entry = new Entry(cycleMissionsData) { scID = sc.ID, scIDList = new List<int>(), scSpacecraftInfoIDList = new List<int>() };
                if (sc.spacecraftType != null && sc.spacecraftType.MagneticCatapult)
                {
                    entry.scTypeIDFacility = sc.spacecraftType.ID;
                    entry.scTypeFacilityQuantityIndex = sc.FacilityQuantityIndex;
                }
                foreach (var s in listSC)
                {
                    var ship = s as Spacecraft;
                    var build = s as SpacecraftConstructData;
                    entry.scIDList.Add(ship != null ? ship.ID : -1);
                    entry.scSpacecraftInfoIDList.Add(build != null ? build.ID : -1);
                }
                if (at >= 0) list[at] = entry; else list.Add(entry);
                Note("Route edited: " + Name(cycleMissionsData) + ", its own saved copy updated" + (at < 0 ? " (it had none)" : ""));
                return false;
            }
            catch (Exception e) { Oops("Saved copy", e); return true; }
        }
    }
}
