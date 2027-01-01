// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.9.0 - BepInEx 5 plugin for Solar Expanse.
// 1.9.0: ships and launch vehicles too: no question when you can't afford one, the rest of a Shift+click order waits in the
// queue, and a waiting one lists what it needs (ShipOrders.cs, QueueSkipAhead.cs).
// 1.8.3: no free delivery to captured moons when Captured Freight Fix (Bug Fixes, Captured Moons) says they need a ship.
// 1.8.2: shorter tooltip when Moon Freight already lists where the missing goods are.
// 1.8.1: with Moon Freight installed, those deliveries to captured moons wait for its tech, like dragging goods there does.
// Shift-click also works when the planet has a space elevator but not all the goods (the game did nothing then).
// 1.8.0: shift-click deliveries from low orbit and stations also for projects on a moon captured into orbit, and on a station
// or in low orbit. The base game only offers a launch from the planet's surface there (StationDelivery.cs).
// 1.6.1: the drag limit gives way to other mods that change it, and keeps the game's 100,000 t in a multiplayer session.
// 1.6.0: dragging a resource between stations of one planet, or down to it, moves any amount at once instead of at
// most 100,000 t (DragLimit.cs; cfg [Delivery] NoDragLimit).
// 1.5.0: shift-click on a waiting building or ship also brings the missing resources down from the stations in orbit,
// combining low orbit and several stations when needed (StationDelivery.cs; cfg [Delivery] FromStations).
// 1.4.0: one construction notice per body when nothing is under construction there any more, listing everything
// finished since (BuildSummary.cs; cfg [Notifications] ConstructionSummary, false = the game's notice per building).
// 1.3.0: a waiting item's tooltip always lists what it needs, what is missing here, and how much of that the
// surface below (for an orbit) or the low orbit above (for a planet) holds. The game shows no resources in some cases.
// 1.2.0: the construction queue no longer waits in strict order. The game only ever tries the FIRST
// queued item each day (ObjectInfoData.AddToProductionFromQuery), so one item waiting for a resource
// blocked everything behind it, even items whose resources were in stock (e.g. solar panels waiting
// for glass in front of the glass kilns that make it). Now a later item whose resources are on hand
// starts. Items that wait keep first claim: each one holds back what one unit of it costs, so a later
// item can never take the resource an earlier one is short of. Queue order is unchanged. The
// "awaiting resources" tooltip says when an item's resources are here and what holds them.
// Code: QueueSkipAhead.cs; cfg [Queue].
// 1.1.0: base-game gap fixed. When you order several (Shift+click = 10) and can afford only some,
// the game builds the affordable ones and silently drops the rest. The rest now go into the
// construction queue too. Space-station buildings and the space elevator keep the game's behaviour
// (station module limits are applied in that path).
// When you add a facility/module without enough resources, the game asks
// "add building to the resource queue?" (PopUp.AddBuildingToResourceQuery). This answers Yes
// for you: the building goes straight into the game's own construction queue and starts when
// the resources arrive. Only that one popup is touched; every other popup in the method
// (planet/station limits, plan-mission blocks) still shows. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI;
using Game.UI.Windows.Windows;

namespace NoQueuePopup
{
    [BepInPlugin("com.grimacester.solarexpanse.noqueuepopup", "No Queue Popup", "1.9.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.noqueuepopup";
        const string PopupKey = "PopUp.AddBuildingToResourceQuery";
        static ManualLogSource Log;
        static bool started;
        bool active;
        void Update() { if (active) { BuildSummary.Tick(); StationDelivery.Tick(); } }
        static int replaced, rest;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            QueueSkipAhead.Init(Config, Log, new Harmony(HarmonyId + ".queue"));
            BuildSummary.Init(Config, Log, new Harmony(HarmonyId + ".summary"));
            StationDelivery.Init(Config, Log, new Harmony(HarmonyId + ".delivery"));
            DragLimit.Init(Config, Log, new Harmony(HarmonyId + ".draglimit"));
            ShipOrders.Init(Log, new Harmony(HarmonyId + ".ships"));
            active = true;
            try
            {
                var target = AccessTools.Method(typeof(ObjectInfoWindow), "FacilityListOnOnClickCreateFacilityPart1");
                if (target == null) { Log.LogWarning("FacilityListOnOnClickCreateFacilityPart1 not found (game updated?); popup left on"); return; }
                new Harmony(HarmonyId).Patch(target, transpiler: new HarmonyMethod(typeof(Plugin).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.NonPublic)));
                if (replaced == 1 && rest == 1) Log.LogInfo("No Queue Popup 1.9.0 active: confirmation skipped, " + rest + "/1 partial-order hook");
                else Log.LogWarning("No Queue Popup: expected 1 popup call and 1 partial hook, got " + replaced + "/" + rest + " (game updated?)");
            }
            catch (Exception e) { Log.LogError("No Queue Popup failed to hook: " + e); }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var skip = typeof(Plugin).GetMethod("AutoYes", BindingFlags.Static | BindingFlags.NonPublic);
            bool armed = false;
            var queueRest = typeof(Plugin).GetMethod("QueueRest", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (var ins in instructions)
            {
                // Partial path: game builds the affordable part via SetupFacilityIfNeeded(build now), then jumps out.
                if (rest == 0 && ins.opcode == OpCodes.Callvirt && ins.operand is MethodInfo sm && sm.Name.Contains("SetupFacilityIfNeeded"))
                {
                    rest++;
                    yield return ins;
                    yield return new CodeInstruction(OpCodes.Ldloc_0);
                    yield return new CodeInstruction(OpCodes.Call, queueRest);
                    continue;
                }
                if (ins.opcode == OpCodes.Ldstr && (ins.operand as string) == PopupKey) armed = true;
                if (armed && (ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call)
                    && ins.operand is MethodInfo mi && mi.Name == "ShowPopUP" && mi.DeclaringType == typeof(UIManager)
                    && mi.GetParameters().Length == 15)
                {
                    armed = false;
                    replaced++;
                    yield return new CodeInstruction(OpCodes.Call, skip).MoveLabelsFrom(ins);
                    continue;
                }
                yield return ins;
            }
        }

        // After the game built the affordable part of an order, queue what it would otherwise drop.
        static void QueueRest(object dc)
        {
            try
            {
                if (dc == null) return;
                var t = dc.GetType();
                int count = (int)AccessTools.Field(t, "count").GetValue(dc);
                int have = (int)AccessTools.Field(t, "countHaveResourcestoBuy").GetValue(dc);
                var obj = AccessTools.Field(t, "obj").GetValue(dc) as Data.ScriptableObject.FacilityBaseDescriptor;
                var win = AccessTools.Field(t, "<>4__this").GetValue(dc) as ObjectInfoWindow;
                int left = count - have;
                if (left <= 0 || have <= 0 || obj == null || win == null) return;
                if (obj.SpaceStationBuilding || (int)obj.CanBuildParameter.canBuildBy == 7) return;
                var player = MonoBehaviourSingleton<Manager.GameManager>.Instance.Player;
                var data = win.ObjectInfoCurrent.GetObjectInfoData(player);
                var item = new Data.ScriptableObject.MyIDScriptableObjectProductionItemCountToBuild();
                item.MyIDScriptableObjectProductionItem = obj;
                item.countToBuild = left;
                item.initParameter = null;
                data.AddProductItemToQuery(item, false);
                win.RefreshFacilityList();
                Log.LogInfo("Built " + have + " now, queued " + left + " more: " + obj.ID);
            }
            catch (Exception e) { Log.LogWarning("Queueing the rest failed: " + e.Message); }
        }

        // Same arguments as UIManager.ShowPopUP (instance first); runs the Yes action instead of asking.
        internal static void AutoYes(UIManager self, string text, Action onOK, Action onNo, bool btnOkEnable, bool btnNoEnable,
            bool blockerOn, bool yesNoMenu, bool pauseTime, string tooltipBtnYes, Action onOK2, bool btnOk2Enable,
            string tooltipBtnYes2, string yesKey, string noKey, string yes2Key)
        {
            try { onOK?.Invoke(); }
            catch (Exception e)
            {
                Log.LogWarning("Auto-queue failed, showing the game's popup instead: " + e.Message);
                self.ShowPopUP(text, onOK, onNo, btnOkEnable, btnNoEnable, blockerOn, yesNoMenu, pauseTime, tooltipBtnYes, onOK2, btnOk2Enable, tooltipBtnYes2, yesKey, noKey, yes2Key);
            }
        }
    }
}
