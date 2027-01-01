// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.6.0, 1.6.1: no 100,000 t limit when you drag a resource between stations.
// Game (build 27091798, same in 27460885): dropping a resource on another station, low orbit or captured body around the
// same planet, or on the planet below, asks "how much" and moves it at once, without ship, fuel or time
// (ObjectInfo.OnDragAndDrop). The amount is the smaller of the stock and a fixed 100000, so big stocks take a hundred
// drags. Here the two fixed numbers are lifted and only the stock counts. Dragging UP from the surface is untouched: that
// limit is the real payload of the launchers there (ObjectInfo.HowMuchCanDragToOrbit).
// 1.6.1: other mods. Our hook runs last, so a mod that puts its own number in the same place wins and ours stays out.
// Solar Expanse Multiplayer: its host refuses a move above 100,000 t, so during a session the game's limit applies.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Game.Info;

namespace NoQueuePopup
{
    static class DragLimit
    {
        const double GameLimit = 100000.0;
        static ConfigEntry<bool> enabled;
        const string MultiplayerGuid = "com.solo-ship.solarexpansemultiplayer";
        static int replaced;
        static bool sessionLooked;
        static MethodInfo inSession;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            enabled = cfg.Bind("Delivery", "NoDragLimit", true, "Dragging a resource from one station to another around the same planet, or down to the planet, can move the whole stock at once. false: 100,000 t per drag, as in the base game.");
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(ObjectInfo), "OnDragAndDrop");
                if (target == null) { log.LogWarning("Drag limit: ObjectInfo.OnDragAndDrop not found (game updated?)"); return; }
                h.Patch(target, transpiler: new HarmonyMethod(typeof(DragLimit), "Transpiler") { priority = Priority.Last });
                string line = "Drag limit: " + replaced + "/2 hooks; whole stock at once " + enabled.Value;
                var others = new List<string>();
                var info = Harmony.GetPatchInfo(target);
                if (info != null) foreach (var p in info.Transpilers) if (p.owner != h.Id && !others.Contains(p.owner)) others.Add(p.owner);
                if (others.Count > 0) log.LogInfo(line + "; also changed by " + string.Join(", ", others.ToArray()) + ", whose limit comes first");
                else if (replaced == 2) log.LogInfo(line);
                else log.LogWarning(line + " (game updated?)");
            }
            catch (Exception e) { log.LogError("Drag limit failed to hook: " + e); }
        }

        // The game takes Math.Min(stock, limit) right after, so the stock is always the upper end.
        static double Limit() { return enabled.Value && !MultiplayerSession() ? double.MaxValue : GameLimit; }

        // The second number is for two places with the same parent. Around a star those are far apart (two dwarf planets), so the game's limit stays.
        static double SideLimit(ObjectInfo to)
        {
            var parent = to != null ? to.parentObjectInfo : null;
            bool body = false;
            if (parent != null)
                switch (parent.objectTypes)
                {
                    case EObjectTypes.Planet: case EObjectTypes.Moons: case EObjectTypes.DwarfPlanet:
                    case EObjectTypes.Protoplanet: case EObjectTypes.Asteroid: case EObjectTypes.Comet: body = true; break;
                }
            return body ? Limit() : GameLimit;
        }

        // True while a session of Solar Expanse Multiplayer is on, or when that mod is there but no longer says so.
        static bool MultiplayerSession()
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
            replaced = 0;
            var limit = AccessTools.Method(typeof(DragLimit), "Limit");
            var side = AccessTools.Method(typeof(DragLimit), "SideLimit");
            foreach (var ins in instructions)
            {
                if (ins.opcode == OpCodes.Ldc_R8 && ins.operand is double d && d == GameLimit)
                {
                    replaced++;
                    if (replaced == 2) yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(ins);
                    ins.opcode = OpCodes.Call;
                    ins.operand = replaced == 2 ? side : limit;
                }
                yield return ins;
            }
        }
    }
}