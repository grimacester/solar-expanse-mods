// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Tiny Moon Orbit Remover 1.0.2 - BepInEx 5 plugin for Solar Expanse.
// Vanilla: every natural moon has a low orbit of its own, even a rock with almost no gravity. Goods and ships for it stop up
// there and need a second trip down, while an asteroid of the same size is simply landed on.
// This plugin: moons with less surface gravity than the limit work like asteroids. Ships land on them and leave without a launch
// vehicle, and their orbit is gone from the lists.
//   - They stay moons for the game (contracts, names, system view). The orbit object itself stays in the save, unlisted, so saves
//     keep loading without this plugin.
//   - The first time a game runs with it, everything in those orbits is brought down once: goods, crew, modules, ships. Routes are
//     pointed to the surface, routes between a moon and its own orbit end. Flights under way land on the surface.
//   - A moon whose orbit holds something that can't be moved (satellites, a station, things being built), or that has a space
//     elevator, keeps its orbit until that is gone.
// Moons are picked by gravity, never by name.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using CustomUpdate;
using Data;
using Data.ScriptableObject;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Manager;
using ScriptableObjectScripts;

namespace TinyMoonOrbitRemover
{
    [BepInPlugin("com.grimacester.solarexpanse.tinymoonsnoorbit", "Tiny Moon Orbit Remover", "1.0.3")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.tinymoonsnoorbit";
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        static ManualLogSource Log;
        static bool started;
        static int warned, infos;
        static ConfigEntry<bool> on;
        static ConfigEntry<float> limit;

        // Moons treated as rocks right now, and their hidden orbits. Replaced as a whole, never changed in place.
        static HashSet<ObjectInfo> tiny = new HashSet<ObjectInfo>();
        static Dictionary<ObjectInfo, ObjectInfo> down = new Dictionary<ObjectInfo, ObjectInfo>();
        static readonly Dictionary<ObjectInfo, string> keeps = new Dictionary<ObjectInfo, string>();

        static readonly FieldInfo fType = AccessTools.Field(typeof(ObjectInfo), "objectTypes");
        static readonly FieldInfo fLow = AccessTools.Field(typeof(ObjectInfo), "lowOrbitCustom");
        static readonly MethodInfo mLow = AccessTools.PropertyGetter(typeof(ObjectInfo), "LowOrbitCustom");
        static readonly FieldInfo fRoutes = AccessTools.Field(typeof(CycleMissionManager), "SCtoCycleMissionsData");
        static readonly FieldInfo fPending = AccessTools.Field(typeof(CycleMissionManager), "toAddAfterBuild");
        static readonly FieldInfo fSaved = AccessTools.Field(typeof(CycleMissionManager), "dictionaryMission");
        static readonly FieldInfo fA = AccessTools.Field(typeof(CycleMissionsData), "a");
        static readonly FieldInfo fB = AccessTools.Field(typeof(CycleMissionsData), "b");
        static readonly FieldInfo fOnShip = AccessTools.Field(typeof(Spacecraft), "facilityOnShip");
        static readonly FieldInfo fStartLast = AccessTools.Field(typeof(SpaceCraftCyclicalMissionController), "startLast");
        static readonly FieldInfo fTargetLast = AccessTools.Field(typeof(SpaceCraftCyclicalMissionController), "targetLast");

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            Log.LogInfo(ModCredit.Line);
            on = Config.Bind("General", "Enabled", true, "Tiny moons have no orbit of their own: ships land on them and leave as from an asteroid.");
            limit = Config.Bind("General", "GravityLimit", 0.08f, "Moons with less surface gravity than this (m/s2) lose their orbit. Our Moon has 1.62, Enceladus 0.11, Mimas 0.06.");
            if (!on.Value) { Log.LogInfo("Switched off in the settings"); return; }
            if (fType == null || fLow == null || mLow == null || fRoutes == null || fA == null || fB == null || fSaved == null)
            {
                Log.LogWarning("Game code not found (game updated?); not active");
                return;
            }
            // Without these ships or goods would end up in an orbit nobody can see, so the plugin needs all of them.
            var h = new Harmony(Id);
            bool ok = Swap(h, "CustomUpdate.Spacecraft", "SetCurrentlyOnThisObject", -1, false, true)
                & Swap(h, "CustomUpdate.Spacecraft", "GiveResourcesWhenLand", -1, false, true)
                & Swap(h, "ShipManager", "ConstructShipOnPlanet", 4, false, true)
                & Hook(h, "CustomUpdate.Spacecraft", "SetCurrentlyOnThisObject", -1, "PlacePre", null)
                & Hook(h, "CustomUpdate.Spacecraft", "GiveResourcesWhenLand", -1, "UnloadPre", "UnloadPost")
                & Hook(h, "ShipManager", "ConstructShipOnPlanet", 4, "PlacePre", null);
            if (!ok) { h.UnpatchSelf(); Log.LogWarning("Not active: a needed hook is missing"); return; }

            const string plan = "Game.UI.Windows.Elements.PlanMissionElements.", info = "Game.UI.Windows.Elements.ObjectInfoElements.", win = "Game.UI.Windows.Windows.";
            // The orbit is not there
            Swap(h, plan + "PMMissionParameter", "get_StartHermesCase", -1, false, true);
            Swap(h, plan + "PMMissionParameter", "BeforeCheckFuel", -1, false, true);
            Swap(h, plan + "PMMissionParameter", "AfterCheckFuel", -1, false, true);
            Swap(h, plan + "PMMissionParameter", "AddFuelTryLeveLeftOver", -1, false, true);
            Swap(h, plan + "MissionPresetController", "IsSpacecraftAtOrigin", -1, false, true);
            Swap(h, plan + "CycleMissionManager", "RemoveCycleMission", -1, false, true);
            Swap(h, "SpacecraftInfoFake", ".ctor", -1, false, true);
            Swap(h, win + "ObjectInfoWindow", "CheckCanBuildSpacecraftsAndLVs", -1, false, true);
            Swap(h, win + "SpaceCraftConstructionWindow", "OnClickAcceptPart1", -1, false, true);
            Swap(h, win + "SpaceCraftConstructionWindow", "AddToConstruction", -1, false, true);
            Swap(h, info + "UIRowRocket", "CreatedFlyToOrbitEnable", -1, false, true);
            Swap(h, info + "UIRowFacility", "CreatedFlyToOrbitEnable", -1, false, true);
            Swap(h, "Game.Info.ObjectInfo", "ShowOrbitDragAndDropHighlight", -1, false, true);
            Swap(h, "ObjectLabel2Element", "SetTarget", -1, false, true);
            Swap(h, "ObjectLabel2Element", "TargetOnRefresh", -1, false, true);
            // The moon counts as an asteroid: no launch vehicle, no launch fuel, no orbit in the search list
            Swap(h, plan + "PMMissionParameter", "CheckLV", -1, true, false);
            Swap(h, plan + "PMMissionParameter", "CheckLVFullListOrNone", -1, true, false);
            Swap(h, plan + "PMTabSchedule", "CalculateCostStart", 3, true, false);
            Swap(h, "Game.UI.Windows.Elements.ObjectSearchInputField", "OnInputValueChange", -1, true, false);
            // Whatever still points at a hidden orbit
            Hook(h, plan + "PMMissionParameter", "SetTabDestination", -1, "TripPre", null);
            Hook(h, win + "ObjectInfoWindow", "SetData", 2, "WindowPre", null);
            Hook(h, "AI.CompanyBehaviour", "AllOtherObjectInfosFilter", -1, null, "ChoicePost");
            foreach (var m in Find("CustomUpdate.Spacecraft", "FixedUpdate", -1))
                Try(m, () => h.Patch(m, transpiler: new HarmonyMethod(typeof(Plugin).GetMethod("LandIL", Any))));
            try { LoadSaveManager.StaticOnSaveStateLoaded += OnLoaded; } catch (Exception e) { Warn("Load hook not set: " + e.Message); }
            Log.LogInfo("Active: moons below " + limit.Value.ToString("0.###") + " m/s2 have no orbit");
        }

        static void Warn(string s) { if (warned++ < 40) Log.LogWarning(s); }
        static void Say(string s) { if (infos++ < 300) Log.LogInfo(s); }

        // ---- patching ----
        static List<MethodBase> Find(string type, string name, int args)
        {
            var t = AccessTools.TypeByName(type);
            var l = t == null ? new List<MethodBase>() : t.GetMembers(Any).OfType<MethodBase>()
                .Where(m => m.Name == name && !m.IsAbstract && !(m.IsStatic && m.IsConstructor) && (args < 0 || m.GetParameters().Length == args)).ToList();
            if (l.Count == 0) Warn("Hook not found (game updated?): " + type + "." + name);
            return l;
        }

        static bool Try(MethodBase m, Action a)
        {
            try { a(); return true; }
            catch (Exception e) { Warn("Hook failed: " + m.DeclaringType.Name + "." + m.Name + ": " + (e.InnerException ?? e).Message); return false; }
        }

        static int swapped;

        static bool Swap(Harmony h, string type, string name, int args, bool types, bool orbit)
        {
            var l = Find(type, name, args);
            if (l.Count == 0) return false;
            int n = 0;
            bool ok = true;
            foreach (var m in l)
            {
                swapped = 0;
                // Overloads that only call the real one have nothing to swap
                if (!Reads(m, types, orbit)) continue;
                ok &= Try(m, () => h.Patch(m, transpiler: new HarmonyMethod(typeof(Plugin).GetMethod(types ? "TypeIL" : "OrbitIL", Any))));
                n += swapped;
            }
            if (n == 0) { Warn("Nothing to change in " + type + "." + name + " (game updated?)"); return false; }
            return ok;
        }

        static bool Reads(MethodBase m, bool types, bool orbit)
        {
            try { return PatchProcessor.GetOriginalInstructions(m).Any(c => types && IsType(c) || orbit && IsOrbit(c)); }
            catch { return true; }
        }

        static bool Hook(Harmony h, string type, string name, int args, string pre, string post)
        {
            var l = Find(type, name, args);
            bool ok = l.Count > 0;
            foreach (var m in l)
                ok &= Try(m, () => h.Patch(m, pre == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(pre, Any)), post == null ? null : new HarmonyMethod(typeof(Plugin).GetMethod(post, Any))));
            return ok;
        }

        static bool IsType(CodeInstruction c) { return c.opcode == OpCodes.Ldfld && Equals(c.operand, fType); }
        static bool IsOrbit(CodeInstruction c)
        {
            return c.opcode == OpCodes.Ldfld && Equals(c.operand, fLow) || (c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt) && Equals(c.operand, mLow);
        }

        static readonly MethodInfo mTypeOf = typeof(Plugin).GetMethod("TypeOf", Any), mOrbitOf = typeof(Plugin).GetMethod("OrbitOf", Any), mLandType = typeof(Plugin).GetMethod("LandType", Any);

        // Harmony drops the last "leave" in front of a catch block and jumps behind the block instead. Where the game leaves to another
        // place (CheckLVFullListOrNone: "return the answer"), that changes the result. A second one in front of the block takes the loss.
        static IEnumerable<CodeInstruction> KeepLeaves(IEnumerable<CodeInstruction> code)
        {
            CodeInstruction last = null;
            foreach (var c in code)
            {
                if (last != null && (last.opcode == OpCodes.Leave || last.opcode == OpCodes.Leave_S) && c.blocks.Any(b => b.blockType != ExceptionBlockType.BeginExceptionBlock && b.blockType != ExceptionBlockType.EndExceptionBlock))
                    yield return new CodeInstruction(OpCodes.Leave, last.operand);
                last = c;
                yield return c;
            }
        }

        // Harmony runs these again whenever another mod patches the same method, so they depend on nothing but the code.
        static IEnumerable<CodeInstruction> TypeIL(IEnumerable<CodeInstruction> code)
        {
            foreach (var c in KeepLeaves(code))
            {
                if (IsType(c)) { c.opcode = OpCodes.Call; c.operand = mTypeOf; swapped++; }
                yield return c;
            }
        }

        static IEnumerable<CodeInstruction> OrbitIL(IEnumerable<CodeInstruction> code)
        {
            foreach (var c in KeepLeaves(code))
            {
                if (IsOrbit(c)) { c.opcode = OpCodes.Call; c.operand = mOrbitOf; swapped++; }
                yield return c;
            }
        }

        // Some ships survive a trip to an orbit but are used up by a landing. On a route they must survive the tiny moon too.
        static IEnumerable<CodeInstruction> LandIL(IEnumerable<CodeInstruction> code)
        {
            var l = KeepLeaves(code).ToList();
            int stop = l.FindIndex(c => (c.operand as MethodInfo)?.Name == "get_DestroyOnLand"), n = 0;
            for (int i = 0; i < stop; i++)
            {
                if (!IsType(l[i])) continue;
                var self = new CodeInstruction(OpCodes.Ldarg_0);
                self.labels.AddRange(l[i].labels);
                l[i].labels.Clear();
                l[i].opcode = OpCodes.Call;
                l[i].operand = mLandType;
                l.Insert(i++, self);
                stop++;
                n++;
            }
            if (n == 0) Warn("Landing check not found (game updated?)");
            return l;
        }

        static bool Loading() { try { return LoadSaveManager.OnExtractAllFromSaveData; } catch { return false; } }
        static bool Tiny(ObjectInfo o) { return tiny.Count > 0 && !ReferenceEquals(o, null) && tiny.Contains(o) && !Loading(); }

        public static EObjectTypes TypeOf(ObjectInfo o) { return Tiny(o) ? EObjectTypes.Asteroid : o.objectTypes; }
        public static NBody OrbitOf(ObjectInfo o) { return Tiny(o) ? null : o.LowOrbitCustom; }
        public static EObjectTypes LandType(ObjectInfo o, Spacecraft s) { return Tiny(o) && s.CycleMissionsData != null ? EObjectTypes.Orbit : o.objectTypes; }

        // For other mods: the moon below when this orbit is hidden, else the place itself.
        public static ObjectInfo Surface(ObjectInfo o)
        {
            ObjectInfo s;
            return down.Count > 0 && !ReferenceEquals(o, null) && !Loading() && down.TryGetValue(o, out s) && s != null ? s : o;
        }

        static void PlacePre(ref ObjectInfo __0) { __0 = Surface(__0); }

        static void TripPre(ref ObjectInfo __0, ref ObjectInfo __1)
        {
            ObjectInfo a = Surface(__0), b = Surface(__1);
            if (a == b && a != null) return; // a moon and its own hidden orbit: a trip from a place to itself would confuse the planner
            __0 = a;
            __1 = b;
        }

        static void WindowPre(ref ObjectInfoData __0)
        {
            try
            {
                if (__0 == null || __0.ObjectInfo == null) return;
                var s = Surface(__0.ObjectInfo);
                if (s != __0.ObjectInfo) __0 = s.GetObjectInfoData(__0.company) ?? __0;
            }
            catch (Exception e) { Warn("Window: " + e.Message); }
        }

        static void ChoicePost(ObjectInfo __1, ref bool __result) { if (__result && Surface(__1) != __1) __result = false; }

        static void UnloadPre(Spacecraft __instance, out ObjectInfo __state)
        {
            __state = null;
            try { var t = __instance.TrajectoryObject; if (t != null) __state = t.EndObjectInfo; } catch { }
        }

        // A flight that was already heading for the orbit unloads there; bring its cargo down at once.
        static void UnloadPost(ObjectInfo __state)
        {
            try
            {
                var s = Surface(__state);
                if (s == __state || s == null) return;
                var t = new Tally();
                Goods(__state, s, t);
                if (t.Any) Say("Landed on " + s.ObjectName + " instead of its orbit: " + t);
            }
            catch (Exception e) { Warn("Unloading: " + e); }
        }

        // ---- the move from orbit to surface ----
        static bool dirty = true;
        static int wait, day = -1;
        static float next;
        static ObjectInfoManager lastWorld;

        static void OnLoaded(bool ok) { dirty = true; wait = Time.frameCount + 2; next = 0; }

        void Update()
        {
            if (!started || Log == null || on == null || !on.Value || down == null) return;
            if (Time.realtimeSinceStartup < next || Time.frameCount < wait) return;
            next = Time.realtimeSinceStartup + 1f;
            try
            {
                if (MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull || MonoBehaviourSingleton<GameManager>.InstanceIsNull || MonoBehaviourSingleton<TimeController>.InstanceIsNull
                    || MonoBehaviourSingleton<CycleMissionManager>.InstanceIsNull || Loading()) return;
                var w = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
                if (w.allObjectInfos == null || w.allObjectInfos.Count == 0 || MonoBehaviourSingleton<GameManager>.Instance.Player == null) return;
                int d = (int)(MonoBehaviourSingleton<TimeController>.Instance.CurrentTime.Ticks / TimeSpan.TicksPerDay);
                if (w != lastWorld) { lastWorld = w; dirty = true; keeps.Clear(); }
                if (!dirty && d == day) return;
                bool first = dirty;
                dirty = false;
                day = d;
                Sweep(w, first);
            }
            catch (Exception e) { Warn("Check failed: " + e); }
        }

        class Tally
        {
            public double Tons;
            public int Kinds, Modules, Ships, Ends, Closed;
            public bool Any { get { return Tons > 1e-6 || Modules + Ships + Ends + Closed > 0; } }
            public override string ToString()
            {
                return Tons.ToString("0.##") + " of goods (" + Kinds + " stocks), " + Modules + " modules, " + Ships + " ships, " + Ends + " route ends, " + Closed + " routes to its own orbit ended";
            }
        }

        static void Sweep(ObjectInfoManager w, bool first)
        {
            var t2 = new HashSet<ObjectInfo>();
            var d2 = new Dictionary<ObjectInfo, ObjectInfo>();
            foreach (var o in w.allObjectInfos)
            {
                if (o == null || o.objectTypes != EObjectTypes.Moons || o.AsteroidFromPush || o.IsInGameDestroy) continue;
                double g = o.PlanetGravity;
                if (g <= 0 || g >= limit.Value || o.LowOrbitCustom == null) continue;
                var orbit = o.LowOrbitCustom.GetObjectInfo();
                if (orbit == null || orbit == o) continue;
                string why = Holds(o, orbit), was;
                keeps.TryGetValue(o, out was);
                if (why != was)
                {
                    Say(why != null ? o.ObjectName + " keeps its orbit for now: " + why : o.ObjectName + ": orbit free, it goes away now");
                    if (why != null) keeps[o] = why; else keeps.Remove(o);
                }
                List(o, orbit, why != null);
                if (why != null) continue;
                t2.Add(o);
                d2[orbit] = o;
            }
            bool changed = !t2.SetEquals(tiny);
            tiny = t2;
            down = d2;
            if (first || changed) Say("Without orbit: " + (t2.Count == 0 ? "none" : string.Join(", ", t2.Select(o => o.ObjectName + " (" + o.PlanetGravity.ToString("0.000") + ")").ToArray())));
            if (t2.Count == 0) return;

            var tally = d2.ToDictionary(k => k.Key, k => new Tally());
            Routes(d2, tally);
            foreach (var kv in d2)
            {
                try { Ships(kv.Key, kv.Value, tally[kv.Key]); } catch (Exception e) { Warn("Ships at " + kv.Value.ObjectName + ": " + e); }
                try { Goods(kv.Key, kv.Value, tally[kv.Key]); } catch (Exception e) { Warn("Goods at " + kv.Value.ObjectName + ": " + e); }
                if (tally[kv.Key].Any) Say("Brought down to " + kv.Value.ObjectName + ": " + tally[kv.Key]);
            }
        }

        // Takes the orbit out of the moon's list (bottom bar, arrows, search window) or puts it back.
        static void List(ObjectInfo moon, ObjectInfo orbit, bool show)
        {
            var l = moon.mounsObjectInfo;
            if (l == null) return;
            if (show) { if (!l.Contains(orbit)) l.Insert(0, orbit); }
            else l.RemoveAll(x => ReferenceEquals(x, orbit));
        }

        // Why this orbit has to stay, or null.
        static string Holds(ObjectInfo moon, ObjectInfo orbit)
        {
            // The game notes an elevator on its counterweight asteroid, not on the moon, so look at the moon's buildings.
            if (moon.ObjectsInfoData != null)
                foreach (var d in moon.ObjectsInfoData)
                    if (d != null && d.ListFacility != null)
                        foreach (var f in d.ListFacility)
                        {
                            var g = f == null ? null : f.ProductionItemType as GroundFacilityDescriptor;
                            if (g != null && g.bonusData != null && g.bonusData.spaceElevatorPrefab3dView != null) return "space elevator";
                        }
            if (orbit.InterstellarConstructionFacilityOrSpaceStationConstructionFacility) return "station";
            if (orbit.ObjectsInfoData == null) return null;
            List<Facility> aboard = null;
            foreach (var d in orbit.ObjectsInfoData)
            {
                if (d == null) continue;
                if (d.GetListRocketConstruct().Any()) return "a ship is being built there";
                if (d.ListProductionQuery != null && d.ListProductionQuery.Count > 0) return "things are waiting to be built there";
                if (d.ListFacility == null) continue;
                foreach (var f in d.ListFacility)
                {
                    if (f == null) continue;
                    if (f is SpaceModule && f.ProductionItemType is SpaceModuleDescriptor && f.Quantity > 0 && !Building(f)) continue;
                    if (aboard == null) aboard = AboardListed();
                    if (aboard.Contains(f)) continue;
                    return f.ProductionItemType != null ? f.ProductionItemType.ID : "a building";
                }
            }
            return null;
        }

        static bool Building(Facility f) { return f.StartBuild && f.CountBuild < f.CountToBuild && f.BuildProgress < 1; }

        // Equipment that belongs to a ship; the game removes and rebuilds it when the ship moves.
        static List<Facility> Aboard()
        {
            var l = new List<Facility>();
            if (fOnShip == null) return l;
            foreach (var s in Resources.FindObjectsOfTypeAll<Spacecraft>())
                if (s != null && s.gameObject.scene.IsValid() && fOnShip.GetValue(s) is List<Facility> f) l.AddRange(f);
            return l;
        }

        // The same from the game's list of ships: for the check that runs every day and only decides whether the orbit has to stay.
        static List<Facility> AboardListed()
        {
            var l = new List<Facility>();
            if (fOnShip == null || MonoBehaviourSingleton<ShipManager>.InstanceIsNull) return l;
            foreach (var s in MonoBehaviourSingleton<ShipManager>.Instance.ListAllSpaceShip)
                if (s != null && fOnShip.GetValue(s) is List<Facility> f) l.AddRange(f);
            return l;
        }

        static void Goods(ObjectInfo orbit, ObjectInfo moon, Tally t)
        {
            if (orbit.ObjectsInfoData == null) return;
            foreach (var from in orbit.ObjectsInfoData.ToList())
            {
                if (from == null || from.company == null) continue;
                var to = moon.GetObjectInfoData(from.company);
                if (to == null) { Warn("No stock on " + moon.ObjectName + " for a company; its goods stay in orbit"); continue; }
                foreach (var r in from.ListRowResourcesData.ToList())
                {
                    if (r == null || r.ResourcesType == null || r.ResourcesType.ResourceType == ResourceDefinition.EResourceType.Energy) continue;
                    double v = r.Value;
                    if (!(v > 0) || double.IsInfinity(v)) continue;
                    if (!to.AddResources(new ResourcePriceOne(r.ResourcesType, v))) { Warn(r.ResourcesType.ID + " could not be moved to " + moon.ObjectName); continue; }
                    from.RemoveResource(new ResourcePriceOne(r.ResourcesType, v));
                    if (r.Value > 0) r.Value = 0;
                    t.Tons += v;
                    t.Kinds++;
                }
                if (from.ListFacility == null || from.ListFacility.Count == 0) continue;
                List<Facility> aboard = null, listed = null;
                foreach (var f in from.ListFacility.ToList())
                {
                    var m = f as SpaceModule;
                    var what = m == null ? null : m.ProductionItemType as SpaceModuleDescriptor;
                    if (what == null || m.Quantity <= 0 || Building(m)) continue;
                    if (listed == null) listed = AboardListed();     // the usual case, without the full search
                    if (listed.Contains(m)) continue;
                    if (aboard == null) aboard = Aboard();
                    if (aboard.Contains(m)) continue;
                    long n = m.Quantity;
                    for (long i = 0; i < n; i++) to.AddSpaceModuleWithValidityCheck(what);
                    m.Scrap(n, false);
                    t.Modules += (int)n;
                }
            }
        }

        // Ships with a mission waiting or starting are left until it is over: the game returns a cancelled mission's cargo by where
        // the ship is.
        static void Ships(ObjectInfo orbit, ObjectInfo moon, Tally t)
        {
            if (orbit.ObjectsInfoData == null) return;
            foreach (var d in orbit.ObjectsInfoData.ToList())
            {
                if (d == null || d.ListSpaceCrafts == null) continue;
                foreach (var s in d.ListSpaceCrafts.ToList())
                {
                    if (s == null || s.CurrentlyOnThisObject != orbit || (int)s.CurrentPhase != 0 || s.HaveQueuedMissions() || s.HaveMultiMissionParent() || s.listMultiMissionSCCount > 0) continue;
                    s.SetCurrentlyOnThisObject(moon);
                    if (s.CurrentlyOnThisObject != moon) continue; // the game refuses for some special ships
                    t.Ships++;
                    try { d.Delete3dModelIfNeed(s.spacecraftType, 1); } catch { }
                }
            }
        }

        static void Routes(Dictionary<ObjectInfo, ObjectInfo> d, Dictionary<ObjectInfo, Tally> tally)
        {
            var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
            var end = new List<KeyValuePair<CycleMissionsData, ObjectInfo>>();
            foreach (var fi in new[] { fRoutes, fPending })
            {
                var dict = fi == null ? null : fi.GetValue(mgr) as IDictionary;
                if (dict == null) continue;
                foreach (DictionaryEntry kv in dict)
                {
                    var c = kv.Value as CycleMissionsData;
                    if (c == null) continue;
                    ObjectInfo a = c.A, b = c.B, a2, b2;
                    bool ma = a != null && d.TryGetValue(a, out a2), mb = b != null && d.TryGetValue(b, out b2);
                    var ship = kv.Key as Spacecraft;
                    if (ship != null && ship.CraftCyclicalMissionController != null)
                        foreach (var f in new[] { fStartLast, fTargetLast })
                        {
                            var o = f == null ? null : f.GetValue(ship.CraftCyclicalMissionController) as ObjectInfo;
                            if (o != null && d.ContainsKey(o) && !((ma ? d[a] : a) == (mb ? d[b] : b))) f.SetValue(ship.CraftCyclicalMissionController, d[o]);
                        }
                    if (!ma && !mb) continue;
                    if ((ma ? d[a] : a) == (mb ? d[b] : b))
                    {
                        // Nothing left to carry. A trip under way ends first.
                        if (ship == null || (int)ship.CurrentPhase == 0) end.Add(new KeyValuePair<CycleMissionsData, ObjectInfo>(c, ma ? a : b));
                        else if (!c.Pause) c.Pause = true;
                        continue;
                    }
                    if (ma) { fA.SetValue(c, d[a]); tally[a].Ends++; }
                    if (mb) { fB.SetValue(c, d[b]); tally[b].Ends++; }
                    Save(mgr, c);
                }
            }
            foreach (var kv in end)
            {
                try { mgr.RemoveCycleMission(kv.Key); tally[kv.Value].Closed++; }
                catch (Exception e) { Warn("Route could not be ended: " + e); }
            }
        }

        // The game writes the ends of a route into the save from a copy made when the route was planned.
        static void Save(CycleMissionManager mgr, CycleMissionsData c)
        {
            var all = fSaved.GetValue(mgr) as IDictionary;
            if (all == null) return;
            foreach (var v in all.Values)
                if (v is IEnumerable l)
                    foreach (var x in l)
                        if (x is CycleMissionManager.PMMissionParameterCyclicalDataSave s && s.cycleMissionsData == c) { s.A = c.A.id; s.B = c.B.id; }
        }
    }
}
