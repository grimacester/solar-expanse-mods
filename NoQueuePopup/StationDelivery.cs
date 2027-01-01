// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// No Queue Popup 1.5.0: shift-click delivery from the stations in orbit.
// Game (build 27091798): a waiting building, ship or launch vehicle on a planet or moon offers "Hold Shift and Click to
// create a mission delivering ..." when the planet's LOW ORBIT holds everything that is missing
// (UIRowFacility / UIRowRocket.CreatedFlyToOrbitEnable). The mission is a low-orbit container, which costs no fuel
// (SpaceCraftConstructionWindow.CreateMissionOnPlanetFromOrbit). Stations are never looked at, although the game's own
// planner allows the same free container from a station to the body it orbits (ObjectInfo.CheckOrbitCase).
// Here: the low orbit alone still comes first and is left to the game. Otherwise the fewest sources (low orbit, stations)
// that together hold everything missing are used, one container mission per source, planned one after the other because
// the game hands out the same free container until its mission exists.
// 1.8.0: the same for a moon captured into orbit, and for a station or low orbit. The game sees such a place as part of the
// planet's low orbit (dragging goods between them is free and instant), but shift-click there only offers a launch from the
// planet's surface (CheckMissionOnOrbit), so it says no launch vehicle can carry enough. That launch still comes first when it
// is possible. Otherwise the low orbit and the stations around the same planet are used. The planner turns a container from
// one of them down because it has no launch vehicle (PMMissionParameter.CheckLV), so that one answer is corrected.
// 1.8.1: with Moon Freight installed, captured moons need a ship until its tech is done. Until then these containers are not
// offered there and only the game's own launch from the surface is. Containers already planned or flying still arrive.
// With a space elevator on the planet below, the game's shift-click takes the goods from there and does nothing at all when the
// planet lacks something. Then the containers get their turn.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Data;
using Data.ScriptableObject;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Manager;
using ScriptableObjectScripts;

namespace NoQueuePopup
{
    static class StationDelivery
    {
        const int MaxSources = 10, MaxTrips = 20;
        const float PlanTimeout = 30f; // real seconds

        class Trip
        {
            public object Item;
            public ObjectInfo From, To;
            public List<KeyValuePair<ResourceDefinition, double>> Cargo = new List<KeyValuePair<ResourceDefinition, double>>();
        }

        static ManualLogSource Log;
        static ConfigEntry<bool> enabled;
        static readonly Queue<Trip> waiting = new Queue<Trip>();
        static Trip current;
        static float startedAt;
        static int warnings;
        static bool sideways; // the planner accepts a container between two places in one low orbit

        public static bool Enabled { get { return enabled != null && enabled.Value; } }

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            Log = log;
            enabled = cfg.Bind("Delivery", "FromStations", true, "Shift-click on a waiting building or ship also brings the missing resources down from the stations in orbit, from several of them if needed. false: low orbit only, as in the base game.");
            int ok = 0;
            foreach (var t in new[] { typeof(UIRowFacility), typeof(UIRowRocket) })
            {
                try
                {
                    var enable = AccessTools.GetDeclaredMethods(t).FirstOrDefault(m => m.Name == "CreatedFlyToOrbitEnable" && m.GetParameters().Length == 11);
                    if (enable != null) { h.Patch(enable, postfix: new HarmonyMethod(typeof(StationDelivery), "EnablePost")); ok++; }
                    var fly = AccessTools.Method(t, "CreatedFlyToPlanet");
                    if (fly != null) { h.Patch(fly, prefix: new HarmonyMethod(typeof(StationDelivery), "FlyPre")); ok++; }
                }
                catch (Exception e) { Log.LogError("Delivery from stations failed to hook " + t.Name + ": " + e); }
            }
            try
            {
                var lv = AccessTools.Method(typeof(PMMissionParameter), "CheckLV");
                if (lv != null) { h.Patch(lv, postfix: new HarmonyMethod(typeof(StationDelivery), "CheckLvPost")); ok++; sideways = true; }
            }
            catch (Exception e) { Log.LogError("Delivery to captured moons failed to hook: " + e); }
            foreach (var t in new[] { typeof(UIRowFacility), typeof(UIRowRocket) })
            {
                try
                {
                    h.Patch(AccessTools.DeclaredMethod(t, "SpaceElevatorInstanceDragAndDropEnable"), postfix: new HarmonyMethod(typeof(StationDelivery), "ElevatorPost"));
                    ok++;
                }
                catch (Exception e) { Log.LogError("Elevator check failed to hook " + t.Name + ": " + e); }
            }
            string line = "Delivery from stations: " + ok + "/7 hooks; enabled " + enabled.Value;
            if (ok == 7) Log.LogInfo(line); else Log.LogWarning(line + " (game updated?)");
        }

        static void Warn(string s) { if (warnings++ < 30) Log.LogWarning(s); }

        static Game.Company Player() { return MonoBehaviourSingleton<GameManager>.Instance.Player; }

        // The waiting item behind a row: FacilityToConstructNotYetPay, or a ship / launch vehicle not yet paid for.
        static object Item(object row)
        {
            if (row is UIRowFacility f) return f.Facility as FacilityToConstructNotYetPay;
            if (row is UIRowRocket r)
            {
                var c = r.CurrentRowRocketData == null ? null : r.CurrentRowRocketData.rConstruct;
                return c is SpacecraftToConstructNotYetPay || c is LaunchVehicleToConstructNotYetPay ? c : null;
            }
            return null;
        }

        static ObjectInfoData DataOf(object item)
        {
            if (item is FacilityToConstructNotYetPay f) return f.ObjectInfoData;
            return item is SpacecraftConstructData s ? s.ObjectInfoData : null;
        }

        static MissionInfo Mission(object item)
        {
            if (item is FacilityToConstructNotYetPay f) return f.MissionInfoToBuild;
            return item is SpacecraftConstructData s ? s.MissionInfoToBuild : null;
        }

        static void SetMission(object item, MissionInfo m)
        {
            if (item is FacilityToConstructNotYetPay f) f.MissionInfoToBuild = m;
            else if (item is SpacecraftConstructData s) s.MissionInfoToBuild = m;
            if (!deliveries.TryGetValue(item, out var all)) deliveries.Add(item, all = new List<MissionInfo>());
            all.Add(m);
        }

        // All flights for one item: the game remembers only the last one.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, List<MissionInfo>> deliveries = new System.Runtime.CompilerServices.ConditionalWeakTable<object, List<MissionInfo>>();

        static bool UnderWay(object item)
        {
            if (current != null && ReferenceEquals(current.Item, item)) return true;
            foreach (var t in waiting) if (ReferenceEquals(t.Item, item)) return true;
            if (deliveries.TryGetValue(item, out var all) && all.Exists(x => x != null && !x.cancel && !x.complete)) return true;
            var m = Mission(item);
            return m != null && !m.cancel && !m.complete;
        }

        // The body below when this place is part of its low orbit: a captured moon, a station or the low orbit itself. Else null.
        public static ObjectInfo Below(ObjectInfo o)
        {
            if (o == null || o.parentObjectInfo == null || o.parentObjectInfo.LowOrbitCustom == null) return null;
            if (o.AsteroidFromPush) return o.IsUseInSpaceElevator || o.IsInGameDestroy ? null : o.parentObjectInfo;
            if (o.objectTypes != EObjectTypes.Orbit) return null;
            return o.SpaceStationConstructionFacility || o == o.parentObjectInfo.LowOrbitCustom.GetObjectInfo() ? o.parentObjectInfo : null;
        }

        const string MoonFreightGuid = "com.grimacester.solarexpanse.moonfreight", FreightFixGuid = "com.grimacester.solarexpanse.capturedfreightfix";
        static bool moonLooked;
        static Func<ObjectInfo, ObjectInfo, bool> needsShip;
        static Func<object, bool> listsSources;

        // True when Moon Freight, or without it Captured Freight Fix, says goods need a ship to get to this place.
        static bool WaitsForTech(ObjectInfo place)
        {
            Look();
            var from = needsShip == null ? null : Sources(place).FirstOrDefault();
            return from != null && needsShip(from, place);
        }

        // True when Moon Freight's own lines in the tooltip say where the missing goods are.
        public static bool ListedByMoonFreight(object row) { Look(); return listsSources != null && listsSources(row); }

        static void Look()
        {
            if (!moonLooked)
            {
                moonLooked = true;
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(MoonFreightGuid, out var info) && info.Instance != null)
                {
                    var m = info.Instance.GetType().GetMethod("NeedsShip", BindingFlags.Public | BindingFlags.Static);
                    if (m != null) needsShip = (Func<ObjectInfo, ObjectInfo, bool>)Delegate.CreateDelegate(typeof(Func<ObjectInfo, ObjectInfo, bool>), m, false);
                    var ls = info.Instance.GetType().GetMethod("ListsSources", BindingFlags.Public | BindingFlags.Static);
                    if (ls != null) listsSources = (Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>), ls, false);
                    if (needsShip != null) Log.LogInfo("Moon Freight found: deliveries to captured moons wait for its tech");
                    else Log.LogWarning("Moon Freight found, but too old to ask: deliveries to captured moons do not wait for its tech");
                }
                else if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(FreightFixGuid, out var fix) && fix.Instance != null)
                {
                    var m = fix.Instance.GetType().GetMethod("NeedsShip", BindingFlags.Public | BindingFlags.Static);
                    if (m != null) needsShip = (Func<ObjectInfo, ObjectInfo, bool>)Delegate.CreateDelegate(typeof(Func<ObjectInfo, ObjectInfo, bool>), m, false);
                    if (needsShip != null) Log.LogInfo("Captured Freight Fix found: captured moons need a ship");
                }
            }
        }

        // Low orbit first, then the stations: those around this body, or those sharing the low orbit this place is in.
        // Empty for bodies without a low orbit.
        public static List<ObjectInfo> Sources(ObjectInfo place)
        {
            var list = new List<ObjectInfo>();
            if (place == null) return list;
            var body = place;
            if (place.objectTypes == EObjectTypes.Orbit || place.AsteroidFromPush) body = sideways ? Below(place) : null;
            if (body == null || body.LowOrbitCustom == null) return list;
            var low = body.LowOrbitCustom.GetObjectInfo();
            if (low == null) return list;
            if (low != place) list.Add(low);
            var kids = body.ChildrensObjectInfo;
            if (kids != null)
                foreach (var k in kids)
                    if (k != null && k != low && k != place && k.objectTypes == EObjectTypes.Orbit && k.SpaceStationConstructionFacility
                        && k.parentObjectInfo == body && !list.Contains(k)) list.Add(k);
            return list;
        }

        static bool IsLowOrbit(ObjectInfo o)
        {
            var p = o.parentObjectInfo;
            return p != null && p.LowOrbitCustom != null && p.LowOrbitCustom.GetObjectInfo() == o;
        }

        // The game asks for a launch vehicle for any container that does not go straight down. Between two places in one low
        // orbit there is nothing to launch from. Also asked for missions read from a save.
        static void CheckLvPost(PMMissionParameter __instance, ref bool __result)
        {
            if (__result || !Enabled) return;
            try
            {
                var p = __instance;
                if (p.LV != null || p.SC == null || p.ForCyclicalMission || p.Start == null || p.Target == null || p.Start == p.Target) return;
                if (p.FlyCompany != Player() || !p.SC.GetTypeSpaceCraft().LowOrbitContainer) return;
                if (p.Start.objectTypes != EObjectTypes.Orbit) return;
                var below = Below(p.Start);
                if (below != null && below == Below(p.Target)) __result = true;
            }
            catch (Exception e) { Warn("Delivery within an orbit: check failed: " + e.Message); }
        }

        static double Capacity()
        {
            try
            {
                var c = MonoBehaviourSingleton<ShipManager>.Instance.GetLowOrbitContainer(Player());
                if (c != null) return Math.Floor(c.GetTypeSpaceCraft().GetCargoCapacity(Player()));
            }
            catch { }
            return double.MaxValue;
        }

        // Bit mask of the sources to use, 0 = not enough anywhere. Fewest sources; then one with the low orbit (first in the
        // list when lowFirst); then the one that leaves the most behind.
        static int Pick(double[] need, List<double[]> have, bool lowFirst)
        {
            int best = 0, bestCount = int.MaxValue;
            bool bestLow = false;
            double bestSpare = 0;
            for (int mask = 1; mask < 1 << have.Count; mask++)
            {
                int count = 0;
                for (int i = 0; i < have.Count; i++) if ((mask & 1 << i) != 0) count++;
                if (count > bestCount) continue;
                bool useLow = lowFirst && (mask & 1) != 0;
                double spare = double.MaxValue; // the scarcest resource: how many times over it is there
                for (int r = 0; r < need.Length; r++)
                {
                    double sum = 0;
                    for (int i = 0; i < have.Count; i++) if ((mask & 1 << i) != 0) sum += have[i][r];
                    spare = Math.Min(spare, (sum + 1e-7) / need[r]);
                }
                if (spare < 1) continue;
                if (count < bestCount || useLow && !bestLow || useLow == bestLow && spare > bestSpare)
                { best = mask; bestCount = count; bestLow = useLow; bestSpare = spare; }
            }
            return best;
        }

        // Missions that bring everything missing, or null when all sources together do not have it.
        static List<Trip> Plan(object item, ObjectInfo body, ResourcePrice missing)
        {
            if (missing == null || missing.ListResources == null) return null;
            var need = new Dictionary<ResourceDefinition, double>();
            foreach (var one in missing.ListResources)
            {
                if (one.ResourceDefinition == null || one.Price <= 1e-7) continue;
                need.TryGetValue(one.ResourceDefinition, out double n);
                need[one.ResourceDefinition] = n + one.Price;
            }
            if (need.Count == 0) return null;
            var defs = need.Keys.ToList();
            var from = new List<ObjectInfo>();
            var have = new List<double[]>();
            foreach (var s in Sources(body))
            {
                var d = s.GetObjectInfoData(Player());
                if (d == null) continue;
                var stock = QueueSkipAhead.Stock(d);
                var row = defs.Select(r => stock.TryGetValue(r, out double v) && v > 0 ? Math.Floor(v + 1e-7) : 0).ToArray();
                if (row.All(v => v <= 0)) continue;
                from.Add(s); have.Add(row);
                if (from.Count >= MaxSources) break;
            }
            if (from.Count == 0) return null;
            int best = Pick(defs.Select(d => need[d]).ToArray(), have, IsLowOrbit(from[0]));
            if (best == 0) return null;

            double cap = Capacity();
            if (cap < 1) return null;
            var trips = new List<Trip>();
            var left = defs.Select(d => need[d]).ToArray();
            for (int i = 0; i < from.Count; i++)
            {
                if ((best & 1 << i) == 0) continue;
                Trip t = null;
                double room = 0;
                for (int r = 0; r < defs.Count; r++)
                {
                    double take = Math.Min(left[r], have[i][r]);
                    left[r] -= take;
                    while (take > 1e-7)
                    {
                        if (t == null || room < 1)
                        {
                            if (trips.Count >= MaxTrips) return null;
                            t = new Trip { Item = item, From = from[i], To = body };
                            room = cap;
                            trips.Add(t);
                        }
                        double part = Math.Min(take, room);
                        t.Cargo.Add(new KeyValuePair<ResourceDefinition, double>(defs[r], part));
                        take -= part; room -= part;
                    }
                }
            }
            return trips.Count == 0 ? null : trips;
        }

        // One container from the low orbit is what the game does by itself.
        static bool GameHandles(List<Trip> trips, ObjectInfo body)
        {
            return trips.Count == 1 && IsPlanetOrMoon(body) && IsLowOrbit(trips[0].From);
        }

        static bool IsPlanetOrMoon(ObjectInfo o) { return o.objectTypes == EObjectTypes.Planet || o.objectTypes == EObjectTypes.Moons; }

        static void ElevatorPost(object __instance, ref bool __result)
        {
            if (!__result || !Enabled) return;
            try
            {
                var n = (ValueTuple<ResourcePrice, ObjectInfo>)AccessTools.DeclaredMethod(__instance is UIRowFacility ? typeof(UIRowFacility) : typeof(UIRowRocket),
                    "GetResourcePriceAndObjectInfoForSpacecraftToConstructNotYetPay").Invoke(__instance, new object[] { false, false });
                var d = n.Item2.parentObjectInfo.GetObjectInfoData(Player());
                foreach (var x in n.Item1.ListResources)
                    if (x.Price > 1e-7 && d.CheckResources(x.ResourceDefinition) + 1e-7 < x.Price) { __result = false; return; }
            }
            catch (Exception e) { Warn("Elevator check failed: " + e.Message); }
        }

        static void EnablePost(object __instance, ref string howMuchFuelNeedLVString, ref bool showStringFlyToOrbit, ref bool noResources, ref bool orbitToPlanetCase,
            ref string whereToMakeMission, ref ObjectInfo whereToMakeMissionOI, ref ResourcePrice howMuchResourcesTakeToOrbitRP, ref bool __result)
        {
            if (!Enabled) return;
            try
            {
                var item = Item(__instance);
                var data = DataOf(item);
                var body = data == null ? null : data.ObjectInfo;
                if (body == null || Sources(body).Count == 0) return;
                if (UnderWay(item))
                {
                    showStringFlyToOrbit = false;
                    __result = false;
                    return;
                }
                if (WaitsForTech(body)) return; // what the game offers by itself stays
                bool inOrbit = Below(body) != null;
                if (inOrbit && __result) return; // the game can launch it from the surface
                var trips = Plan(item, body, howMuchResourcesTakeToOrbitRP);
                if (trips == null || GameHandles(trips, body)) return;
                var names = trips.Select(t => t.From).Distinct().Select(o => o.ObjectNameHighLight);
                whereToMakeMission = string.Join(" + ", names) + (trips.Count > 1 ? " (" + trips.Count + " missions)" : "");
                if (inOrbit) howMuchFuelNeedLVString = ""; // was the surface launch's fuel; whereToMakeMissionOI is already this place
                else whereToMakeMissionOI = body.LowOrbitCustom.GetObjectInfo();
                orbitToPlanetCase = true;
                showStringFlyToOrbit = true;
                noResources = false;
                __result = true;
            }
            catch (Exception e) { Warn("Delivery from stations: check failed: " + e.Message); }
        }

        static bool FlyPre(object __instance, ResourcePrice __1)
        {
            if (!Enabled) return true;
            try
            {
                var item = Item(__instance);
                var data = DataOf(item);
                var body = data == null ? null : data.ObjectInfo;
                if (body == null || Sources(body).Count == 0) return true;
                if (UnderWay(item) || WaitsForTech(body)) return false;
                var trips = Plan(item, body, __1);
                if (trips == null && Below(body) != null) return false; // the game would send it to the planet
                if (trips == null || GameHandles(trips, body)) return true;
                foreach (var t in trips) waiting.Enqueue(t);
                return false;
            }
            catch (Exception e) { Warn("Delivery from stations failed: " + e.Message); return Below(DataOf(Item(__instance))?.ObjectInfo) == null; }
        }

        // Called every frame by the plugin: plans the waiting missions one at a time.
        public static void Tick()
        {
            if (current != null)
            {
                if (Time.realtimeSinceStartup - startedAt < PlanTimeout) return;
                Warn("Delivery from " + Name(current.From) + " to " + Name(current.To) + ": the game's planner did not answer");
                current = null;
            }
            while (current == null && waiting.Count > 0)
            {
                var t = waiting.Dequeue();
                if (t.From == null || t.To == null) continue; // another save was loaded
                current = t;
                startedAt = Time.realtimeSinceStartup;
                try { Start(t); }
                catch (Exception e) { Failed(t, e.Message); }
            }
        }

        static string Name(ObjectInfo o) { return o == null ? "?" : o.ObjectName; }

        static void Failed(Trip t, string why)
        {
            Warn("Delivery from " + Name(t.From) + " to " + Name(t.To) + " was not planned: " + why);
            if (ReferenceEquals(current, t)) current = null;
        }

        // Same steps as SpaceCraftConstructionWindow.CreatePPMForMissionOnPlanetFromOrbit + CreateMissionOnPlanetFromOrbit,
        // with any orbit or station as the start.
        static void Start(Trip t)
        {
            var gm = MonoBehaviourSingleton<GameManager>.Instance;
            var p = new PMMissionParameter();
            p.SetMissionOrigin((MissionInfo.EMissionCreator)4);
            var ship = MonoBehaviourSingleton<ShipManager>.Instance.GetFreeToUseLowOrbitContainerForPlayer();
            p.SetCompany(gm.Player);
            p.SetTabDestination(t.From, t.To);
            var ships = new List<ISpacecraftInfo> { ship };
            p.SetTabSC(ships, ships.Count);
            p.ChangeMissionName(Language.LEManager.Get("SpaceCraftConstructionWindow.CreatePPMForMissionFromOrbit"), false);
            var cargo = CargoAll.CreateCargoEmpty();
            cargo.cargoFuel.objectInfo = t.From;
            cargo.listCargo = new List<Cargo>();
            foreach (var kv in t.Cargo)
            {
                var c = new Cargo(cargo, false, false);
                cargo.listCargo.Add(c);
                c.cargoMass = kv.Value;
                c.resourceTypeType = (EResourceTypeType)0;
                c.resourceType = kv.Key;
            }
            p.SetTabCargo(cargo);
            if (!p.ChangeStage((Game.UI.Windows.Windows.PlanMissionWindow.EStageWindow)5)) { Failed(t, "the planner refused the cargo or the route"); return; }
            gm.SetPMParameterForCodeJobSystem(p, () =>
            {
                try
                {
                    var check = p.CheckCanPlanMission();
                    if ((int)check.planMissionResult != 1) { Failed(t, "check result " + check.planMissionResult); return; }
                    var r = gm.PlanFlyCode(p, true);
                    r.onEndCalculation += () =>
                    {
                        if (r.missionInfo == null) { Failed(t, "no mission was created"); return; }
                        SetMission(t.Item, r.missionInfo);
                        Log.LogInfo("Delivery planned from " + Name(t.From) + " to " + Name(t.To) + ": "
                            + string.Join(", ", t.Cargo.Select(kv => kv.Value.ToString("0") + " t " + QueueSkipAhead.ResName(kv.Key))));
                        if (ReferenceEquals(current, t)) current = null;
                    };
                }
                catch (Exception e) { Failed(t, e.Message); }
            });
        }
    }
}
