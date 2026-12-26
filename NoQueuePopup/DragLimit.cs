// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.6.0: no 100,000 t limit when you drag a resource between stations.
// Game (build 27091798, same in 27460885): dropping a resource on another station, low orbit or captured body around the
// same planet, or on the planet below, asks "how much" and moves it at once, without ship, fuel or time
// (ObjectInfo.OnDragAndDrop). The amount is the smaller of the stock and a fixed 100000, so big stocks take a hundred
// drags. Here the two fixed numbers are lifted and only the stock counts. Dragging UP from the surface is untouched: that
// limit is the real payload of the launchers there (ObjectInfo.HowMuchCanDragToOrbit).
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;

namespace NoQueuePopup
{
    static class DragLimit
    {
        const double GameLimit = 100000.0;
        static ConfigEntry<bool> enabled;
        static int replaced;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            enabled = cfg.Bind("Delivery", "NoDragLimit", true, "Dragging a resource from one station to another around the same planet, or down to the planet, can move the whole stock at once. false: 100,000 t per drag, as in the base game.");
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(ObjectInfo), "OnDragAndDrop");
                if (target == null) { log.LogWarning("Drag limit: ObjectInfo.OnDragAndDrop not found (game updated?)"); return; }
                h.Patch(target, transpiler: new HarmonyMethod(typeof(DragLimit), "Transpiler"));
                string line = "Drag limit: " + replaced + "/2 hooks; whole stock at once " + enabled.Value;
                if (replaced == 2) log.LogInfo(line); else log.LogWarning(line + " (game updated?)");
            }
            catch (Exception e) { log.LogError("Drag limit failed to hook: " + e); }
        }

        // The game takes Math.Min(stock, limit) right after, so the stock is always the upper end.
        static double Limit() { return enabled.Value ? double.MaxValue : GameLimit; }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            replaced = 0;
            var limit = AccessTools.Method(typeof(DragLimit), "Limit");
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldc_R8 && ins.operand is double d && d == GameLimit)
                {
                    replaced++;
                    ins.opcode = OpCodes.Call;
                    ins.operand = limit;
                }
                yield return ins;
            }
        }
    }
}