// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.9.0: orders for ships and launch vehicles.
// Game (build 27091798, same in 27460885): these go through SpaceCraftConstructionWindow.OnClickAcceptPart1, not through the
// buildings' method. With nothing affordable it asks whether to put the order in the queue (its only popup). With part of
// the order affordable (Shift+click = 10) it builds that part and drops the rest. Here the question is answered with Yes
// and the rest goes into the queue, by the game's own Yes action.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI;
using Game.UI.Windows.Windows;

namespace NoQueuePopup
{
    static class ShipOrders
    {
        static ManualLogSource Log;
        static int asked, rest;

        public static void Init(ManualLogSource log, Harmony h)
        {
            Log = log;
            try
            {
                var target = AccessTools.Method(typeof(SpaceCraftConstructionWindow), "OnClickAcceptPart1");
                if (target == null) { log.LogWarning("Ship orders: OnClickAcceptPart1 not found (game updated?)"); return; }
                h.Patch(target, transpiler: new HarmonyMethod(typeof(ShipOrders), "Transpiler"));
                string line = "Ship orders: " + asked + "/1 question answered, " + rest + "/1 partial-order hook";
                if (asked == 1 && rest == 1) log.LogInfo(line); else log.LogWarning(line + " (game updated?)");
            }
            catch (Exception e) { log.LogError("Ship orders failed to hook: " + e); }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            asked = rest = 0;
            var yes = AccessTools.Method(typeof(Plugin), "AutoYes");
            var queue = AccessTools.Method(typeof(ShipOrders), "QueueRest");
            CodeInstruction before = null;
            foreach (var ins in instructions)
            {
                var m = ins.operand as MethodInfo;
                if (m != null && m.Name == "ShowPopUP" && m.DeclaringType == typeof(UIManager) && m.GetParameters().Length == 15)
                {
                    asked++;
                    yield return new CodeInstruction(OpCodes.Call, yes).MoveLabelsFrom(ins);
                }
                else if (m != null && m.Name == "AddToConstruction" && before != null && before.IsLdloc())
                {
                    // the number that can be built now was pushed right before the call
                    rest++;
                    yield return ins;
                    yield return new CodeInstruction(OpCodes.Ldloc_0);
                    yield return new CodeInstruction(before.opcode, before.operand);
                    yield return new CodeInstruction(OpCodes.Call, queue);
                }
                else yield return ins;
                before = ins;
            }
        }

        // order: the method's own holder of count, data and place, which also carries the Yes action.
        static void QueueRest(object order, int built)
        {
            try
            {
                var t = order.GetType();
                var fCount = AccessTools.Field(t, "count");
                int left = (int)fCount.GetValue(order) - built;
                if (left <= 0) return;
                var yes = AccessTools.GetDeclaredMethods(t).Single(x => x.ReturnType == typeof(void) && x.GetParameters().Length == 0 && x.Name.Contains("OnClickAcceptPart1"));
                fCount.SetValue(order, left);
                yes.Invoke(order, null);
                Log.LogInfo("Ships: " + built + " started now, queued " + left + " more");
            }
            catch (Exception e) { Log.LogWarning("Queueing the rest of a ship order failed: " + e.Message); }
        }
    }
}
