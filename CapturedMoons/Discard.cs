// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Moons 1.8.0: the game's own trash button (planet window, next to the name) also works for
//   - small moons that are mined out (any planet; cfg [Delete] SmallMoons, LargestMoonKm);
//   - asteroids the game keeps for a contract (its objectToNotForotObject / push-target marks), once no contract needs them;
//   - comets.
// The game's rule is ObjectInfo::CanPlayerForgotObject: ordinary asteroids only. Everything after the click is the game's own
// ObjectInfo::VirtualDestroy, which it saves per body (isInGameDestroy) and replays on load, so a save stays good without this mod.
// What stops a deletion is said in a window instead of hiding the button: an unfinished contract that names the body (or "a moon
// of this planet"), a route or flight to or from it, something still circling it.
// A moon's buildings are scrapped at the game's normal return first; that, the stock, people, ships and space modules go to the
// planet's low orbit (the game would lose them). Asteroids keep the game's behaviour.
// A deleted contract asteroid or comet is replaced by one ordinary asteroid; moons are not replaced.
// Never offered: a space elevator's counterweight.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Data;
using Data.ScriptableObject;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.PlanMissionElements;
using Manager;
using ScriptableObjectScripts;

namespace CapturedMoons
{
    static class Discard
    {
        static bool moons, asteroids, comets;
        static float largestKm;
        static int errs;
        static ObjectInfo clicked;   // the body whose trash window was opened last
        static string note;          // extra line for the game's own question, while it is being built
        static readonly FieldInfo fCurrent = AccessTools.Field(typeof(UIObjectName), "objectInfoCurrent");
        static readonly FieldInfo fButton = AccessTools.Field(typeof(UIObjectName), "trashObjectInfo");
        static readonly FieldInfo fKeep = AccessTools.Field(typeof(ObjectInfo), "objectToNotForotObject");
        static readonly FieldInfo fPushTo = AccessTools.Field(typeof(ObjectInfo), "pushOnlyToOrbitAsteroidToTargetID");

        internal static void Setup(Harmony h, ConfigFile cfg)
        {
            moons = cfg.Bind("Delete", "SmallMoons", true, "The trash button in the planet window also works for small moons with no deposits left. What you still have there goes to the planet's low orbit.").Value;
            largestKm = cfg.Bind("Delete", "LargestMoonKm", 600f, "Largest moon that can be deleted (diameter in km). Phobos is 23 km across, Mimas 400, Luna 3475.").Value;
            asteroids = cfg.Bind("Delete", "ContractAsteroids", true, "The trash button also works for asteroids the game keeps for a contract, once no contract needs them. An ordinary asteroid takes their place.").Value;
            comets = cfg.Bind("Delete", "Comets", true, "The trash button also works for comets. An ordinary asteroid takes their place in the belts.").Value;
            if (!moons && !asteroids && !comets) return;
            try
            {
                if (fCurrent == null || fButton == null || fKeep == null || fPushTo == null) throw new Exception("fields not found");
                h.Patch(Need(typeof(ObjectInfo), "CanPlayerForgotObject"), postfix: new HarmonyMethod(typeof(Discard), nameof(CanPost)));
                h.Patch(Need(typeof(ObjectInfo), "VirtualDestroy"), prefix: new HarmonyMethod(typeof(Discard), nameof(DestroyPre)), postfix: new HarmonyMethod(typeof(Discard), nameof(DestroyPost)));
                h.Patch(Need(typeof(UIObjectName), "EnableDisableTrashButton"), postfix: new HarmonyMethod(typeof(Discard), nameof(ButtonPost)));
                h.Patch(Need(typeof(UIObjectName), "OnClickTrashObjectInfo"), prefix: new HarmonyMethod(typeof(Discard), nameof(ClickPre)), finalizer: new HarmonyMethod(typeof(Discard), nameof(ClickFin)));
                var ask = typeof(Game.UI.UIManager).GetMethods().Where(m => m.Name == "ShowPopUP" && m.GetParameters().Length > 10).ToList();
                if (ask.Count == 1) h.Patch(ask[0], prefix: new HarmonyMethod(typeof(Discard), nameof(AskPre)));
                Plugin.Log.LogInfo("Captured Moons: trash button also for" + (moons ? " mined-out moons up to " + largestKm + " km;" : "") + (asteroids ? " contract asteroids;" : "") + (comets ? " comets;" : ""));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Captured Moons: trash button hooks failed (game updated?): " + e.Message); }
        }
        static MethodInfo Need(Type t, string name) { var m = AccessTools.Method(t, name); if (m == null) throw new Exception(name + " not found"); return m; }
        static void Warn(string what, Exception e) { if (errs++ < 5) Plugin.Log.LogWarning("Captured Moons: " + what + ": " + e); }

        static Game.Company Player { get { return MonoBehaviourSingleton<GameManager>.Instance.Player; } }
        static ObjectInfo OrbitOf(ObjectInfo o) { var nb = o == null ? null : o.LowOrbitCustom; return nb == null ? null : nb.GetObjectInfo(); }

        // Bodies this adds to the game's rule, whatever may still stand in the way.
        static bool Covered(ObjectInfo o)
        {
            if (o == null || o.IsInGameDestroy || o.IsUseInSpaceElevator || o.SpaceElevatorConnection != null) return false;
            if (o.objectTypes == EObjectTypes.Moons)
                return moons && o.parentObjectInfo != null && o.RadiusKM > 0f && 2f * o.RadiusKM <= largestKm
                    && (o.ListRowResourcesData == null || !o.ListRowResourcesData.Any(r => r != null && r.Value > 0));
            if (!o.PushableAsteroid2) return false;   // as in the game: only once asteroids can be pushed
            if (o.GetComponentInParent<CustomUpdate.Spacecraft>() != null) return false;
            if (o.objectTypes == EObjectTypes.Comet) return comets;
            return asteroids && o.objectTypes == EObjectTypes.Asteroid && ((bool)fKeep.GetValue(o) || (int)fPushTo.GetValue(o) != -1);
        }

        // Why a covered body can't go yet, or null.
        static string Blocked(ObjectInfo o)
        {
            string name = o.ObjectName;
            var orbit = OrbitOf(o);
            var c = ContractFor(o, orbit);
            if (c != null) return name + " is needed for the contract \"" + c + "\".";
            var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
            bool moon = o.objectTypes == EObjectTypes.Moons;
            foreach (var m in MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo)
            {
                if (m == null || m.cancel || m.complete || m.DateArrive <= now) continue;
                bool here = m.start == o || (orbit != null && m.start == orbit), to = m.target == o || (orbit != null && m.target == orbit);
                if (moon ? here || to : m.start == o && m.cargoAll != null && m.cargoAll.entireAsteroid) return "A flight to or from " + name + " is planned or under way.";
            }
            foreach (var d in o.ObjectsInfoData)
                if (d != null && d.company != null && d.company != Player && d.company.gameObject.activeSelf
                    && ((d.ListFacility != null && d.ListFacility.Count > 0) || (d.ListRowResourcesData != null && d.ListRowResourcesData.Any(r => r != null && r.Value > 0))))
                    return "Another company is on " + name + ".";
            if (!moon) return null;
            int routes = MonoBehaviourSingleton<CycleMissionManager>.Instance.GetAllCycleMission().Count(r => r != null && (r.A == o || r.B == o || (orbit != null && (r.A == orbit || r.B == orbit))));
            if (routes > 0) return (routes == 1 ? "A route still uses " : routes + " routes still use ") + name + ".";
            foreach (var host in new[] { o, orbit })
                if (host != null && host.mounsObjectInfo != null)
                    foreach (var x in host.mounsObjectInfo)
                        if (x != null && x != orbit && !x.IsInGameDestroy) return x.ObjectName + " still circles " + name + ".";
            return null;
        }

        static string ContractFor(ObjectInfo o, ObjectInfo orbit)
        {
            foreach (var c in MonoBehaviourSingleton<ContractManager>.Instance.allContracts)
            {
                if (c == null || c.ContractDefinition == null || c.Objectives == null) continue;
                Game.ContractsObjectives.CompanyContractData cd;
                if (c.PerCompanyContractData != null && c.PerCompanyContractData.TryGetValue(Player, out cd) && cd != null
                    && (cd.currentState == ContractManager.EContractState.Completed || cd.currentState == ContractManager.EContractState.Expire)) continue;
                foreach (var j in c.Objectives)
                {
                    if (j == null) continue;
                    bool named = j.fromID == o.id || j.toID == o.id || (orbit != null && (j.fromID == orbit.id || j.toID == orbit.id));
                    if (named || (o.objectTypes == EObjectTypes.Moons && j.moonOfID > 0 && j.moonOfID == o.parentObjectInfo.id)) return c.ContractDefinition.TextNameMission;
                }
            }
            return null;
        }

        static void CanPost(ObjectInfo __instance, ref bool __result)
        {
            if (__result) return;
            try { if (Covered(__instance) && Blocked(__instance) == null) __result = true; }
            catch (Exception e) { Warn("trash check skipped", e); }
        }

        static void ButtonPost(UIObjectName __instance)
        {
            try
            {
                var o = fCurrent.GetValue(__instance) as ObjectInfo; var b = fButton.GetValue(__instance) as UnityEngine.Component;
                if (b != null && Covered(o)) b.gameObject.SetActive(true);
            }
            catch (Exception e) { Warn("trash button skipped", e); }
        }

        static bool ClickPre(UIObjectName __instance)
        {
            clicked = null; note = null;
            try
            {
                var o = fCurrent.GetValue(__instance) as ObjectInfo;
                if (!Covered(o)) return true;
                var why = Blocked(o);
                if (why != null)
                {
                    SerializedMonoBehaviourSingleton<Game.UI.UIManager>.Instance.ShowPopUP(why, new Action(() => { }), true, "", true, false);
                    return false;
                }
                clicked = o;
                if (o.objectTypes == EObjectTypes.Moons)
                {
                    var to = OrbitOf(o.parentObjectInfo) ?? o.parentObjectInfo;
                    if (HasThings(o) || HasThings(OrbitOf(o))) note = "Buildings are scrapped. Everything left there goes to " + to.ObjectName + ".";
                }
            }
            catch (Exception e) { Warn("trash click", e); }
            return true;
        }
        static Exception ClickFin(Exception __exception) { note = null; return __exception; }
        static void AskPre(ref string __0) { if (note == null) return; __0 += "\n\n" + note; note = null; }

        static bool HasThings(ObjectInfo o)
        {
            var d = o == null ? null : o.GetObjectInfoData(Player);
            return d != null && (d.ListFacility.Any(f => f != null) || d.ListSpaceCrafts.Any(s => s != null) || d.ListRowResourcesData.Any(r => r != null && r.Value > 0));
        }

        class State { public bool replace; public int before; }
        static void DestroyPre(ObjectInfo __instance, ObjectInfo __0, out State __state)
        {
            __state = null;
            try
            {
                if (__instance == null || __instance != clicked || __0 != null || __instance.IsInGameDestroy || LoadSaveManager.OnExtractAllFromSaveData) return;
                clicked = null;
                if (__instance.objectTypes == EObjectTypes.Moons)
                {
                    var to = OrbitOf(__instance.parentObjectInfo) ?? __instance.parentObjectInfo;
                    Move(OrbitOf(__instance), to); Move(__instance, to);
                    Plugin.Log.LogInfo("Moon " + __instance.ObjectName + " deleted by the player");
                }
                // a body captured out of its belt was replaced then (BeltSlots)
                else __state = new State { replace = __instance.parentObjectInfo == null, before = Count() };
            }
            catch (Exception e) { Warn("before deleting", e); }
        }

        static int Count() { return MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos.Count; }

        // Everything the player has at a place goes to the planet's low orbit.
        static void Move(ObjectInfo from, ObjectInfo to)
        {
            var a = from == null ? null : from.GetObjectInfoData(Player); var b = to == null ? null : to.GetObjectInfoData(Player);
            if (a == null || b == null || a == b) return;
            int buildings = 0, modules = 0, ships = 0;
            foreach (var lv in from.ListLaunchVehicle.Where(x => x != null && x.company == Player).ToList()) lv.Scrap(true);
            foreach (var s in a.ListSpaceCrafts.Where(x => x != null && !x.scFromFacility).ToList()) { s.SetCurrentlyOnThisObject(to); ships++; }
            foreach (var f in a.ListFacility.Where(x => x != null).ToList())
            {
                if (f.Quantity == 0) { if (f.StartBuild && f.BuildProgress < 1f) f.CancelBuild(); continue; }
                var md = f is SpaceModule ? f.ProductionItemType as SpaceModuleDescriptor : null;
                if (md != null) for (long i = 0; i < f.Quantity; i++) { b.AddSpaceModuleWithValidityCheck(md); modules++; }
                else buildings += (int)f.Quantity;
                f.Scrap(f.Quantity, md == null);
            }
            double t = a.ListRowResourcesData.Where(r => r != null && r.ResourcesType != null && r.ResourcesType.ResourceType == ResourceDefinition.EResourceType.Normal).Sum(r => r.Value);
            a.TransferResourcesTo(b);
            Plugin.Log.LogInfo(string.Format("{0}: {1} buildings scrapped, {2} modules, {3} ships and {4:N0} t moved to {5}", from.ObjectName, buildings, modules, ships, t, to.ObjectName));
        }

        static readonly MethodInfo mCreate = AccessTools.Method(typeof(ObjectInfoManager), "CreateDynamicAsteroid");
        static void DestroyPost(ObjectInfo __instance, State __state)
        {
            if (__state == null || !__state.replace) return;
            try
            {
                if (Count() > __state.before) return;   // the game has just made one itself (fewer than 10 left of a type)
                var mgr = MonoBehaviourSingleton<ObjectInfoManager>.Instance; var tm = Traverse.Create(mgr);
                var types = (tm.Field("asteroidSubTypeNeedIfNotSpawn").GetValue() as System.Collections.IEnumerable).Cast<object>().OfType<ObjectSubType>().Where(x => x != null).ToList();
                var g = __instance.parentObjectInfoGropup;
                if (g == null || !g.ISParentSpawnRandomAsteroid)
                    g = tm.Field("allObjectInfosGroups").GetValue<List<ObjectInfoGroups>>().Where(x => x != null && x.ISParentSpawnRandomAsteroid).OrderBy(x => x.GetChildrensCount()).FirstOrDefault();
                if (g == null || types.Count == 0) return;
                var st = types.FirstOrDefault(x => x == __instance.ObjectSubType) ?? types[UnityEngine.Random.Range(0, types.Count)];
                var made = mCreate.Invoke(mgr, new object[] { g, st, null, null, -1 }) as ObjectInfo;
                if (made != null) Plugin.Log.LogInfo("Captured Moons: new asteroid " + made.ObjectName + " in " + g.ObjectName + " replaces " + __instance.ObjectName + " (deleted by the player)");
            }
            catch (Exception e) { Warn("replacement for " + __instance.ObjectName, e); }
        }
    }
}
