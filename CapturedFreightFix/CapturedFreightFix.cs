// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Freight Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Game bug: goods for or from a planet's own moons need a ship, but a body you pushed into orbit yourself is treated like a station.
// Goods dragged between it and the planet's orbit, stations or other captured bodies are there at once and for free.
// ObjectInfo.OnDragAndDrop only refuses this for objectTypes Planet and Moons; captured bodies stay Asteroid (asteroidFromPush).
// The same gap in shift-click on a waiting project: SpaceElevatorInstanceDragAndDropEnable only looks for an elevator on the parent
// body, so a planet's elevator filled projects on its moons, natural ones too.
// Fix: such a drag opens the mission planner, as it does for a natural moon, and the elevator offer is left out on moons.
// Untouched: a captured body and its own low orbit or stations, the end weight of a space elevator, stock, routes, flights under way.
// With Moon Freight installed this does nothing: that mod has its own rule for all moons. 1.0.1: except when Moon Freight itself leaves
// the base game's rules on, because its tech is missing (no Teddit).
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.DragAndDropSystem;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;

namespace CapturedFreightFix
{
    [BepInPlugin("com.grimacester.solarexpanse.capturedfreightfix", "Captured Freight Fix", "1.0.1")]
    [BepInDependency(MoonFreight, BepInDependency.DependencyFlags.SoftDependency)] // so it is loaded, and seen, first
    public class Plugin : BaseUnityPlugin
    {
        const string Guid = "com.grimacester.solarexpanse.capturedfreightfix", MoonFreight = "com.grimacester.solarexpanse.moonfreight";
        static ManualLogSource Log;
        static bool started, active, hooked;
        static int logged, warned;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(Guid)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Goods to and from a body you captured into orbit need a ship or a route, like those of a natural moon. false: they can be dragged there at once, as in the base game.").Value)
            { Log.LogInfo("Captured Freight Fix 1.0.1 disabled in config"); return; }
            BepInEx.PluginInfo other;
            if (Chainloader.PluginInfos.TryGetValue(MoonFreight, out other))
            {
                moonRule = other.Instance == null ? null : AccessTools.Method(other.Instance.GetType(), "Current");
                if (moonRule == null) { Log.LogInfo("Captured Freight Fix 1.0.1: Moon Freight is installed and has its own rule, nothing to do"); return; }
                Log.LogInfo("Captured Freight Fix 1.0.1: Moon Freight is installed; its rule counts as long as its tech is in the game");
            }
            var h = new Harmony(Guid);
            int ok = 0;
            try
            {
                h.Patch(AccessTools.DeclaredMethod(typeof(ObjectInfo), "OnDragAndDrop"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(Transpiler)));
                if (hooked) ok++;
            }
            catch (Exception e) { Log.LogError("Drag hook failed: " + e); }
            foreach (var t in new[] { typeof(UIRowFacility), typeof(UIRowRocket) })
                try
                {
                    h.Patch(AccessTools.DeclaredMethod(t, "SpaceElevatorInstanceDragAndDropEnable"), postfix: new HarmonyMethod(typeof(Plugin), nameof(ElevatorPost)));
                    ok++;
                }
                catch (Exception e) { Log.LogError("Shift-click hook failed on " + t.Name + ": " + e); }
            active = ok > 0;
            string line = "Captured Freight Fix 1.0.1: " + ok + "/3 hooks";
            if (ok == 3) Log.LogInfo(line); else Log.LogWarning(line + " (game updated?)");
        }

        static System.Reflection.MethodInfo moonRule;   // MoonFreight.Plugin.Current(): 0 = the base game's rules
        static bool MoonFreightRules()
        {
            try { return moonRule != null && Convert.ToInt32(moonRule.Invoke(null, null)) != 0; }
            catch { return true; }
        }

        static bool Captured(ObjectInfo o) { return o.AsteroidFromPush && !o.IsUseInSpaceElevator && o.objectTypes != EObjectTypes.Orbit; }

        // For Smart Build Queue, which asks before it offers a delivery without a ship.
        public static bool NeedsShip(ObjectInfo from, ObjectInfo to)
        {
            if (!active || MoonFreightRules() || from == null || to == null || !Captured(from) && !Captured(to)) return false;
            return !(from.objectTypes == EObjectTypes.Orbit && from.parentObjectInfo == to || to.objectTypes == EObjectTypes.Orbit && to.parentObjectInfo == from);
        }

        static void Adjust(ObjectInfo to, DragAndDropTransactItem item, ref bool up, ref bool down, ref bool sideways)
        {
            try
            {
                var data = item as DragAndDropScriptableObjectTransactItem;
                var from = data == null || data.objectInfoData == null ? null : data.objectInfoData.ObjectInfo;
                if (!(up || down || sideways) || !NeedsShip(from, to)) return;
                up = down = sideways = false; // none set: the game opens its mission planner
                if (logged++ < 20) Log.LogInfo("Drag " + from.ObjectName + " -> " + to.ObjectName + ": needs a ship");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Drag check skipped: " + e.Message); }
        }

        static void ElevatorPost(object __instance, ref bool __result)
        {
            if (!__result || MoonFreightRules()) return;
            try
            {
                ObjectInfoData d = null;
                if (__instance is UIRowFacility f && f.Facility is FacilityToConstructNotYetPay p) d = p.ObjectInfoData;
                else if (__instance is UIRowRocket r && r.CurrentRowRocketData != null && r.CurrentRowRocketData.rConstruct is SpacecraftConstructData s) d = s.ObjectInfoData;
                var o = d == null ? null : d.ObjectInfo;
                if (o != null && (Captured(o) || o.objectTypes == EObjectTypes.Moons)) __result = false;
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Shift-click check skipped: " + e.Message); }
        }

        static int Local(CodeInstruction c)
        {
            if (c.opcode == OpCodes.Ldloc_0) return 0;
            if (c.opcode == OpCodes.Ldloc_1) return 1;
            if (c.opcode == OpCodes.Ldloc_2) return 2;
            if (c.opcode == OpCodes.Ldloc_3) return 3;
            if (c.opcode != OpCodes.Ldloc_S && c.opcode != OpCodes.Ldloc) return -1;
            return c.operand is LocalBuilder b ? b.LocalIndex : Convert.ToInt32(c.operand);
        }

        // Before the first "if (up | down | sideways)".
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var l = new List<CodeInstruction>(instructions);
            hooked = false;
            for (int i = 0; i + 5 < l.Count; i++)
            {
                int a = Local(l[i]), b = Local(l[i + 1]), c = Local(l[i + 3]);
                if (a < 0 || b < 0 || c < 0 || l[i + 2].opcode != OpCodes.Or || l[i + 4].opcode != OpCodes.Or
                    || l[i + 5].opcode != OpCodes.Brfalse && l[i + 5].opcode != OpCodes.Brfalse_S) continue;
                var add = new List<CodeInstruction>
                {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Ldloca_S, (byte)a),
                    new CodeInstruction(OpCodes.Ldloca_S, (byte)b),
                    new CodeInstruction(OpCodes.Ldloca_S, (byte)c),
                    new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Plugin), nameof(Adjust))),
                };
                add[0].labels.AddRange(l[i].labels);
                l[i].labels.Clear();
                l.InsertRange(i, add);
                hooked = true;
                break;
            }
            return l;
        }
    }
}
