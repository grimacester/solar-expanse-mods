// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Moon Freight
// In the base game you can drag goods between a planet's orbit, its stations and the asteroids captured around it and they are there
// at once, but the planet's own moons always need a ship. So Venus with four captured moons is less work than Earth with Luna.
// Here every moon follows one rule. At first all of them, natural or captured, need a ship or a route. A tech that follows the first
// fusion ship (Local Tug Fleets, a Teddit tech in this mod's folder) then lets you drag goods between everything around one
// planet: moons, moons of moons, captured bodies, orbits and stations.
// Goods leave a surface, of a planet or any moon, only with a working space elevator or magnetic catapult there (one load per drag), before and after the
// tech; without one they are launched as always (mass driver, launch vehicle, ship). Coming down needs nothing. (1.3.0)
// A body without an orbit of its own (captured asteroids) has too little gravity for that: it counts as an orbit
// itself, so after the tech goods leave it as freely as a station. (1.4.0)
// The catapult counts because the game gives it the same free lift to orbit (bonusData.freOrbitalFly). (1.3.1 and 1.4.1 left it out.)
// What stays as it is: a planet's orbit and its stations trade freely from the start. Ships, routes and flights under way are not touched.
// A moon and its own orbit and stations work like a planet and its orbit, before and after the tech.
// Shift-click on a waiting project follows the same rule, without any other mod (1.2.0): it brings all missing goods at once from the
// places they could be dragged from, each from the one that has the most of it. Before the tech that is a body, its low orbit and
// the stations there, after it everything around the planet. The game itself only knew a container from the low orbit and the
// planet's space elevator, on moons too, and did nothing when the planet lacked something.
// How: ObjectInfo.OnDragAndDrop works out three flags: up from a planet (needs an elevator or catapult), down to it, and sideways. They are
// corrected right after that. With none set the game opens its mission planner, as it always did for natural moons.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI;
using Game.UI.DragAndDropSystem;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Game.UI.Windows.Windows;
using Manager;
using ScriptableObjectScripts;

namespace MoonFreight
{
    [BepInPlugin("com.grimacester.solarexpanse.moonfreight", "Moon Freight", "1.4.2")]
    public class Plugin : BaseUnityPlugin
    {
        internal const string Tech = "research_moonfreight";
        internal static ManualLogSource Log;
        static ConfigEntry<bool> needTech, capturedNeedShips;
        static bool saidMissing;
        static int logged, warned;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            needTech = Config.Bind("General", "NeedsTech", true, "Dragging goods between moons has to be researched first (Local Tug Fleets). false: it works from the start.");
            capturedNeedShips = Config.Bind("General", "CapturedMoonsNeedShips", true, "Until the tech is done, moons you captured need a ship like natural moons do. false: goods can be dragged to them from the start, as in the base game.");
            var h = new Harmony("com.grimacester.solarexpanse.moonfreight");
            int ok = 0;
            try
            {
                h.Patch(AccessTools.DeclaredMethod(typeof(ObjectInfo), "OnDragAndDrop"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(Transpiler)));
                if (hooked) ok++;
            }
            catch (Exception e) { Log.LogError("Drag hook failed: " + e); }
            try
            {
                h.Patch(AccessTools.DeclaredMethod(typeof(ObjectInfoPanelsDropTarget), "OnDragAndDrop"), prefix: new HarmonyMethod(typeof(Plugin), nameof(PanelsPre)));
                ok++;
            }
            catch (Exception e) { Log.LogError("Two-window hook failed: " + e); }
            foreach (var t in new[] { typeof(UIRowFacility), typeof(UIRowRocket) })
            {
                try
                {
                    h.Patch(AccessTools.DeclaredMethod(t, "SpaceElevatorInstanceDragAndDropEnable"), postfix: new HarmonyMethod(typeof(Shift), nameof(Shift.EnablePost)) { priority = Priority.Last });
                    h.Patch(AccessTools.DeclaredMethod(t, "SpaceElevatorInstanceDragAndDrop"), prefix: new HarmonyMethod(typeof(Shift), nameof(Shift.MovePre)));
                    h.Patch(AccessTools.GetDeclaredMethods(t).Find(m => m.Name == "CreatedFlyToOrbitEnable" && m.GetParameters().Length == 11), postfix: new HarmonyMethod(typeof(Shift), nameof(Shift.FlyPost)) { priority = Priority.Last });
                    h.Patch(AccessTools.DeclaredMethod(t, "GetTooltip"), postfix: new HarmonyMethod(typeof(Shift), nameof(Shift.TipPost)));
                    ok++;
                }
                catch (Exception e) { Log.LogError("Shift-click hook failed on " + t.Name + ": " + e); }
            }
            string line = "Moon Freight: " + ok + "/4 hooks; needs tech " + needTech.Value + ", captured moons need ships " + capturedNeedShips.Value;
            if (ok == 4) Log.LogInfo(line); else Log.LogWarning(line + " (game updated?)");
        }

        // ---- the rule ----

        internal enum Rule { Game, Ships, Free }

        // Game: leave everything as it is (the tech is not in the game, e.g. Teddit is missing: nobody gets locked out).
        internal static Rule Current()
        {
            if (!needTech.Value) return Rule.Free;
            var rd = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResearchDefinition.GetByID(Tech);
            if (rd == null)
            {
                if (!saidMissing) { saidMissing = true; Log.LogWarning("Tech " + Tech + " not found (is Teddit installed?): the base game's rules apply"); }
                return Rule.Game;
            }
            return MonoBehaviourSingleton<GameManager>.Instance.Player.ResearchManager.IsComplete(rd) ? Rule.Free : Rule.Ships;
        }

        // Any body that circles another one, natural or pushed there. The end weight of a space elevator is part of the elevator.
        internal static bool Moon(ObjectInfo o)
        {
            if (o.objectTypes == EObjectTypes.Orbit || o.IsUseInSpaceElevator) return false;
            return o.AsteroidFromPush || o.parentObjectInfo != null && Host(o.parentObjectInfo);
        }

        // A moon that needs a ship before the tech.
        internal static bool Closed(ObjectInfo o) { return Moon(o) && (capturedNeedShips.Value || !o.AsteroidFromPush); }

        // A body and its own low orbit or a station there.
        static bool OwnOrbit(ObjectInfo a, ObjectInfo b)
        {
            return a.objectTypes == EObjectTypes.Orbit && a.parentObjectInfo == b || b.objectTypes == EObjectTypes.Orbit && b.parentObjectInfo == a;
        }

        // Does the game list a low orbit among the things around this body? Every captured asteroid gets an orbit object too, but it is
        // not in that list (bottom bar, arrows in the body's window), so for players it has none.
        static bool HasOrbit(ObjectInfo o)
        {
            if (o.mounsObjectInfo == null) return false;
            foreach (var k in o.mounsObjectInfo)
                if (k != null && k.objectTypes == EObjectTypes.Orbit && !k.InterstellarConstructionFacilityOrSpaceStationConstructionFacility) return true;
            return false;
        }

        // Ground that goods can leave only by space elevator or magnetic catapult. The end weight of an elevator hangs in orbit already.
        internal static bool Surface(ObjectInfo o) { return o.objectTypes != EObjectTypes.Orbit && !o.IsUseInSpaceElevator && !o.InterstellarConstructionFacility && HasOrbit(o); }

        // Can goods leave here at once?
        internal static bool Leaves(ObjectInfo o) { return !Surface(o) || Lift(o); }

        // A working space elevator or magnetic catapult: the game marks both as lifting goods to orbit at once.
        static bool Lift(ObjectInfo o)
        {
            var d = o.GetObjectInfoData(MonoBehaviourSingleton<GameManager>.Instance.Player);
            if (d == null) return false;
            foreach (var f in d.ListFacility)
            {
                if (f.Enabled <= 0) continue;
                var g = f.facilityDescriptor as Data.ScriptableObject.GroundFacilityDescriptor;
                if (g != null && g.bonusData != null && g.bonusData.freOrbitalFly) return true;
            }
            return false;
        }

        // Something other things can circle. Anything else above a body is a star, a star system or a belt (the Sun is of type Other).
        static bool Host(ObjectInfo o)
        {
            switch (o.objectTypes)
            {
                case EObjectTypes.Planet: case EObjectTypes.Moons: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet:
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.Orbit: return true;
                default: return false;
            }
        }

        // The body everything here circles, below the star.
        internal static ObjectInfo Root(ObjectInfo o)
        {
            for (int i = 0; i < 10; i++)
            {
                var p = o.parentObjectInfo;
                if (p == null || p == o || !Host(p)) return o;
                o = p;
            }
            return o;
        }

        // For other mods (Smart Build Queue asks before it offers a delivery without a ship): true while goods between these two need one.
        public static bool NeedsShip(ObjectInfo from, ObjectInfo to)
        {
            return from != null && to != null && (Closed(from) || Closed(to)) && !OwnOrbit(from, to) && Current() == Rule.Ships;
        }

        // For Smart Build Queue: true when the tooltip of this waiting project already lists where its goods are.
        public static bool ListsSources(object row) { return Shift.Lists(row); }

        static void Adjust(ObjectInfo to, DragAndDropTransactItem item, ref bool up, ref bool down, ref bool sideways)
        {
            try
            {
                var data = item as DragAndDropScriptableObjectTransactItem;
                var from = data == null || data.objectInfoData == null ? null : data.objectInfoData.ObjectInfo;
                if (from == null || to == null || from == to) return;
                bool any = up || down || sideways;
                Decide(Current(), from, to, ref up, ref down, ref sideways);
                if (any != (up || down || sideways)) Say(any ? "needs a ship" : "allowed", from, to);
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Drag check skipped: " + e.Message); }
        }

        static void Decide(Rule rule, ObjectInfo from, ObjectInfo to, ref bool up, ref bool down, ref bool sideways)
        {
            if (rule == Rule.Game) return;
            bool near = Root(from) == Root(to);
            if (rule == Rule.Ships && (Closed(from) || Closed(to)) && !OwnOrbit(from, to)) { up = down = sideways = false; return; }
            if (rule == Rule.Free && near && !down) { up = false; sideways = true; }
            // "up" makes the game ask for an elevator or catapult and cap the load
            if (Surface(from) && (up || down || sideways)) { up = near && Leaves(from); down = sideways = false; }
        }
        static void Say(string what, ObjectInfo from, ObjectInfo to)
        {
            if (logged++ < 40) Log.LogInfo("Drag " + from.ObjectName + " -> " + to.ObjectName + ": " + what);
        }

        // ---- hooks ----

        static bool hooked;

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

        static readonly FieldInfo fBegin = AccessTools.Field(typeof(ObjectInfoPanelsDropTarget), "beginDragForThis"),
            fWindow = AccessTools.Field(typeof(ObjectInfoPanelsDropTarget), "window");

        // Two planet windows side by side: the game moves goods at once only between two orbits and opens the planner for the rest.
        static bool PanelsPre(ObjectInfoPanelsDropTarget __instance, DragAndDropTransactItem __0, ref bool __result)
        {
            try
            {
                var data = __0 as DragAndDropScriptableObjectTransactItem;
                if (data == null || data.objectInfoData == null || !(bool)fBegin.GetValue(__instance)) return true;
                var rd = data.item as ResourceDefinition;
                if (rd != null ? (int)rd.ResourceType != 0 : !(data.helpObj is SpaceModule)) return true; // crews and ships: the planner
                var ui = SerializedMonoBehaviourSingleton<UIManager>.Instance;
                var second = ui.GetSecondWindow<ObjectInfoWindow>();
                var first = ui.GetWindow<ObjectInfoWindow>();
                if (second == null || !second.Open || first == null || !first.Open) return true;
                var win = fWindow.GetValue(__instance) as ObjectInfoWindow;
                var to = win == null ? null : win.ObjectInfoCurrent;
                var from = data.objectInfoData.ObjectInfo;
                if (to == null || from == null || from == to) return true;
                var rule = Current();
                if (rule == Rule.Game || rule == Rule.Ships && !OwnOrbit(from, to)) return true;
                var root = Root(from);
                if (root != Root(to)) return true;
                if (!Leaves(from)) return true;
                to.OnDragAndDrop(__0);
                __result = true;
                return false;
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Two-window drag skipped: " + e.Message); return true; }
        }
    }
}
