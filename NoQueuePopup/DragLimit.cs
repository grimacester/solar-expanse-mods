// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.6.0, 1.6.1: no 100,000 t limit when you drag a resource between stations.
// Game (build 27091798, same in 27460885): dropping a resource on another station, low orbit or captured body around the
// same planet, or on the planet below, asks "how much" and moves it at once, without ship, fuel or time
// (ObjectInfo.OnDragAndDrop). The amount is the smaller of the stock and a fixed 100000, so big stocks take a hundred
// drags. Here the two fixed numbers are lifted and only the stock counts.
// 1.7.0: dragging UP from the surface too. The game offers it only with a working space elevator (ObjectInfo.CanDragToOrbit,
// unchanged) and takes one load of it as the limit (HowMuchCanDragToOrbit), but the move is free, instant and can be repeated
// at once, even while the elevator is booked: 57 million t on Venus were 2,600 drags of 22,120 t.
// 1.6.1: other mods. Our hook runs last, so a mod that puts its own number in the same place wins and ours stays out.
// Solar Expanse Multiplayer: its host refuses a move above 100,000 t, so during a session the game's limit applies.
using System;
using System.Collections.Generic;
using System.Reflection;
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
        const string MultiplayerGuid = "com.solo-ship.solarexpansemultiplayer";
        static int replaced, up;
        static bool sessionLooked;
        static MethodInfo inSession;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            enabled = cfg.Bind("Delivery", "NoDragLimit", true, "Dragging a resource from one station to another around the same planet, down to the planet, or up from it with a space elevator can move the whole stock at once. false: 100,000 t per drag, or one elevator load on the way up, as in the base game.");
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(ObjectInfo), "OnDragAndDrop");
                if (target == null) { log.LogWarning("Drag limit: ObjectInfo.OnDragAndDrop not found (game updated?)"); return; }
                h.Patch(target, transpiler: new HarmonyMethod(typeof(DragLimit), "Transpiler") { priority = Priority.Last });
                string line = "Drag limit: " + (replaced + up) + "/3 hooks; whole stock at once " + enabled.Value;
                var others = new List<string>();
                var info = Harmony.GetPatchInfo(target);
                if (info != null) foreach (var p in info.Transpilers) if (p.owner != h.Id && !others.Contains(p.owner)) others.Add(p.owner);
                if (others.Count > 0) log.LogInfo(line + "; also changed by " + string.Join(", ", others.ToArray()) + ", whose limit comes first");
                else if (replaced == 2 && up == 1) log.LogInfo(line);
                else log.LogWarning(line + " (game updated?)");
            }
            catch (Exception e) { log.LogError("Drag limit failed to hook: " + e); }
        }

        // The game takes Math.Min(stock, limit) right after, so the stock is always the upper end.
        static double Limit() { return enabled.Value && !MultiplayerSession() ? double.MaxValue : GameLimit; }

        // From the surface: the game's number is one load of the space elevators there, 0 without one.
        static double UpLimit(double load) { return load > 0 && enabled.Value && !MultiplayerSession() ? double.MaxValue : load; }

        // True while a session of Solar Expanse Multiplayer is on, or when that mod is there but no longer says so.
        internal static bool MultiplayerSession()
        {
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(MultiplayerGuid)) return false;
            try
            {
                if (!sessionLooked)
                {
                    sessionLooked = true;
                    var type = AccessTools.TypeByName("SolarExpanseMultiplayer.Session");
                    if (type != null) inSession = AccessTools.PropertyGetter(type, "InSession");
                }
                return inSession == null || (bool)inSession.Invoke(null, null);
            }
            catch (Exception) { return true; }
        }

        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            replaced = up = 0;
            var limit = AccessTools.Method(typeof(DragLimit), "Limit");
            var upLimit = AccessTools.Method(typeof(DragLimit), "UpLimit");
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldc_R8 && ins.operand is double d && d == GameLimit)
                {
                    replaced++;
                    ins.opcode = OpCodes.Call;
                    ins.operand = limit;
                }
                yield return ins;
                if ((ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt) && ins.operand is MethodInfo m && m.Name == "HowMuchCanDragToOrbit")
                {
                    up++;
                    yield return new CodeInstruction(OpCodes.Call, upLimit);
                }
            }
        }
    }
}