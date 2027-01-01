// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Fleet Launch Fix 1.4.5 - BepInEx 5 plugin for Solar Expanse.
// A mission sometimes never departs: it launches, then sits at the start forever while its progress climbs
// past 100% and its planned intercept drifts into the past. It happens to a ship that once flew as an
// extra member of a multi-ship mission (one beyond the formation slots the game draws): the game switches
// that ship's update script off for the flight and never switches it back on after landing. If that ship
// later leads a mission, nothing moves it from "Launch" to "Fly". Reloading the save clears it, but a
// mission whose arrival date has passed is not saved, so it is lost.
// This switches the lead ship back on at launch. Ships still in a flight formation are left alone.
// 1.1.0: the game links only a cyclic route's LEAD ship to the route (CycleMissionManager keys the lead).
// Between legs the other fleet members have no route, so the planner lists offer them as free ships and
// they can be sent elsewhere, which breaks the route's next leg. Now a ship in a route's ship list is not
// offered for planning, except in that route's own edit window (so it can be taken out of the route there).
// 1.2.0: ships pulled off their route by an old fleet landing. When a fleet leg lands, the game moves every ship in the
// lead's fleet list to the landing site (Spacecraft::SetCurrentlyOnThisObjectSendingMultiAndClearmultiMission), even a
// ship that has since been taken out of that route and given another route (seen 2026-12-10: Zeus 314 and 315 left at Mars
// orbit while leading Titan orbit routes; the game then raised its own "288 cycele mission can start" bug report).
// Now: (a) a ship flying in another lead's fleet is not offered for planning, not even in the route edit window;
// (b) at landing, a fleet-list ship that no longer belongs to that flight (different fleet parent, its own route, or
// its own mission under way) is dropped from the list and left where it is; (c) a route lead that sits idle at neither
// end of its route (the state that triggers the game's 288 report) is put back at the route's start A, and the route plans again.
// 1.3.0: routes are no longer deleted on load when a route ship sits away from both ends (the game's loader drops such a
// route without a word); they load with their ships wherever they are, and the off-route repair takes over from there.
// 1.4.2: such a route is ended (as its Delete button does) with a notice, and the ship is free where it landed.
// 1.4.0: a route that ends at a space elevator's counterweight is paused instead of put back at its start. The game lands any
//        ship sent to a counterweight in the parent body's low orbit (TrajectoryObject.EndObjectInfo), so the ship never
//        arrives and the 1.2.0 repair sent it off again, empty, for ever (seen 2026-12-21: SAIL VT-GWEN, since 2267).
//        The ship stays where it landed, and a notification says why.
// 1.3.1: the off-route repair now finds the route's ship (the game's tick passes none; it was never firing).
// 1.4.4: the ships of all routes are looked up once per frame instead of once for every idle ship.
// 1.4.5: after a load its notice no longer comes back with the words of the game's own.
// To remove: delete the plugin folder.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using CustomUpdate;
using Game.Info;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace FleetLaunchFix
{
    [BepInPlugin("com.grimacester.solarexpanse.fleetlaunchfix", "Fleet Launch Fix", "1.4.5")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.fleetlaunchfix";
        static bool started;
        static ManualLogSource Log;
        static int fixedLogs, hiddenLogs, warned;
        static readonly AccessTools.FieldRef<Spacecraft, Spacecraft> fParent =
            AccessTools.FieldRefAccess<Spacecraft, Spacecraft>("multiMissionParent");
        static readonly AccessTools.FieldRef<Spacecraft, UnityEngine.Transform[]> fSlots =
            AccessTools.FieldRefAccess<Spacecraft, UnityEngine.Transform[]>("multiMissionPosition");

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Fix fleet ships that never depart, and cyclic route ships that are lent out, dragged along or stranded. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Fleet Launch Fix is switched off in its config"); return; }
            var h = new Harmony(HarmonyId);
            int n = 0;
            try
            {
                var launch = AccessTools.Method(typeof(Spacecraft), "Launch", Type.EmptyTypes);
                if (launch != null) { h.Patch(launch, postfix: new HarmonyMethod(typeof(Plugin), nameof(LaunchPost))); n++; }
                else Log.LogWarning("Spacecraft.Launch not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("Launch hook failed: " + e.Message); }
            try
            {
                var set = AccessTools.Method(typeof(Spacecraft), "SetMultiMission", new[] { typeof(Spacecraft), typeof(int) });
                if (set != null) { h.Patch(set, postfix: new HarmonyMethod(typeof(Plugin), nameof(SetMultiPost))); n++; }
                else Log.LogWarning("Spacecraft.SetMultiMission not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("SetMultiMission hook failed: " + e.Message); }
            try
            {
                var ready = AccessTools.Method(typeof(Spacecraft), "IsReadyToPlan", Type.EmptyTypes);
                if (ready != null) { h.Patch(ready, postfix: new HarmonyMethod(typeof(Plugin), nameof(ReadyPost))); n++; }
                else Log.LogWarning("Spacecraft.IsReadyToPlan not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("IsReadyToPlan hook failed: " + e.Message); }
            try
            {
                var land = AccessTools.Method(typeof(Spacecraft), "SetCurrentlyOnThisObjectSendingMultiAndClearmultiMission");
                if (land != null) { h.Patch(land, prefix: new HarmonyMethod(typeof(Plugin), nameof(LandPre))); n++; }
                else Log.LogWarning("Spacecraft.SetCurrentlyOnThisObjectSendingMultiAndClearmultiMission not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("Landing hook failed: " + e.Message); }
            try
            {
                var plan = AccessTools.Method(typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission");
                var err = AccessTools.Method(typeof(UnityEngine.Debug), "LogError", new[] { typeof(object) });
                var bugType = AccessTools.TypeByName("DevConsoleCommands");
                var bug = bugType != null ? AccessTools.Method(bugType, "OpenReportBugCode", new[] { typeof(string) }) : null;
                if (plan != null && err != null)
                {
                    h.Patch(plan, prefix: new HarmonyMethod(typeof(Plugin), nameof(PlanPre)), postfix: new HarmonyMethod(typeof(Plugin), nameof(PlanPost)));
                    h.Patch(err, prefix: new HarmonyMethod(typeof(Plugin), nameof(LogErrorPre)));
                    n++;
                }
                else Log.LogWarning("Off-route repair hooks not found (game updated?)");
                if (bug != null) h.Patch(bug, prefix: new HarmonyMethod(typeof(Plugin), nameof(BugReportPre)));
            }
            catch (Exception e) { Log.LogWarning("Off-route repair hook failed: " + e.Message); }
            try
            {
                var load = AccessTools.Method(typeof(Game.Company), "LoadCyclicalMission");
                tData = AccessTools.Inner(typeof(CycleMissionManager), "PMMissionParameterCyclicalDataSave");
                if (load != null && tData != null)
                {
                    h.Patch(load, prefix: new HarmonyMethod(typeof(Plugin), nameof(LoadPre)), postfix: new HarmonyMethod(typeof(Plugin), nameof(LoadPost)),
                        finalizer: new HarmonyMethod(typeof(Plugin), nameof(LoadFin)));
                    n++;
                }
                else Log.LogWarning("Route load hook not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("Route load hook failed: " + e.Message); }
            Log.LogInfo("Fleet Launch Fix 1.4.5 active: " + n + "/6 hooks");
        }

        static string Name(Spacecraft sc)
        {
            try { return "ship " + sc.ID + " (" + (sc.spacecraftType != null ? sc.spacecraftType.name : "?") + ")"; }
            catch { return "ship ?"; }
        }

        static bool IsPlayer(Spacecraft sc)
        {
            try { var c = sc.GetCompany(); return c != null && c.IsPlayer; } catch { return false; }
        }

        // The lead ship of a mission has no fleet parent. If its script is off, FixedUpdate never runs and the
        // ship never changes from Launch to Fly. Switch it on right after the game's Launch().
        static void LaunchPost(Spacecraft __instance)
        {
            try
            {
                if (__instance == null || __instance.enabled || fParent(__instance) != null) return;
                __instance.enabled = true;
                if (IsPlayer(__instance) && fixedLogs++ < 50)
                    Log.LogInfo(Name(__instance) + " was still switched off from an earlier fleet mission; switched on so it departs");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("LaunchPost: " + e.Message); }
        }

        // Diagnostic only: note when the game switches an extra fleet member off.
        static void SetMultiPost(Spacecraft __instance, Spacecraft __0, int __1)
        {
            try
            {
                if (__instance == null || __instance.enabled || __0 == null || !IsPlayer(__instance) || hiddenLogs++ >= 20) return;
                var slots = fSlots(__instance);
                Log.LogInfo(Name(__instance) + " flies as fleet member " + __1 + " behind " + Name(__0) + " (formation slots " +
                    (slots != null ? slots.Length.ToString() : "none") + "); the game switches it off for the flight");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("SetMultiPost: " + e.Message); }
        }

        // --- 1.1.0: keep cyclic fleet members out of the planner lists ---
        static CycleMissionManager manager;
        static System.Reflection.PropertyInfo uiInstance, uiCurrent;
        static int keptLogs;
        static readonly System.Collections.Generic.HashSet<int> keptIds = new System.Collections.Generic.HashSet<int>();

        static CycleMissionManager Manager()
        {
            if (manager != null) return manager;
            var p = AccessTools.Property(typeof(CycleMissionManager).BaseType, "Instance");
            manager = p != null ? p.GetValue(null, null) as CycleMissionManager : null;
            return manager;
        }

        static object CurrentWindow()
        {
            if (uiInstance == null)
            {
                var t = AccessTools.TypeByName("Game.UI.UIManager");
                if (t == null) return null;
                uiInstance = AccessTools.Property(t.BaseType, "Instance");
                uiCurrent = AccessTools.Property(t, "Current");
            }
            if (uiInstance == null || uiCurrent == null) return null;
            var ui = uiInstance.GetValue(null, null);
            return ui != null ? uiCurrent.GetValue(ui, null) : null;
        }

        // Which ship belongs to which route or flying fleet, built at most once per frame. A hit is checked again by the caller.
        static int frame, mapFrame = -1, mapRoutes;
        static System.Collections.Generic.Dictionary<Spacecraft, Spacecraft> flyingWith;
        static System.Collections.Generic.Dictionary<Spacecraft, CycleMissionsData> memberOf;
        static void Map(CycleMissionManager m)
        {
            var have = fRoutes(m);
            int routes = have == null ? 0 : have.Count;
            if (mapFrame == frame && mapRoutes == routes && memberOf != null) return;
            mapRoutes = routes;
            var fly = new System.Collections.Generic.Dictionary<Spacecraft, Spacecraft>();
            var of = new System.Collections.Generic.Dictionary<Spacecraft, CycleMissionsData>();
            var dict = fRoutes(m);
            if (dict != null)
                foreach (var kv in dict)
                {
                    var lead = kv.Key;
                    if (lead == null || Convert.ToInt32(lead.CurrentPhase) == 0) continue;
                    var fl = lead.ListMultiMissionSC;
                    if (fl != null) foreach (var i in fl) if (i is Spacecraft s && !ReferenceEquals(s, lead) && !fly.ContainsKey(s)) fly[s] = lead;
                }
            foreach (var cd in m.GetAllCycleMission())
            {
                var list = cd != null ? cd.ListSC : null;
                if (list == null) continue;
                foreach (var i in list) { var s = i as Spacecraft; if ((object)s != null && !of.ContainsKey(s)) of[s] = cd; }
            }
            flyingWith = fly; memberOf = of; mapFrame = frame;
        }

        // The game's IsReadyToPlan already says no for the lead (it holds the route) and for members in flight
        // (they reach the route through their fleet parent). Idle members between legs slip through; stop them.
        static void ReadyPost(Spacecraft __instance, ref bool __result)
        {
            try
            {
                if (!__result || __instance == null || __instance.scFromFacility || fParent(__instance) != null) return;
                var type = __instance.spacecraftType;
                if (type == null || type.MagneticCatapult || type.LowOrbitContainer) return;
                if (__instance.CycleMissionsData != null) return;
                var m = Manager();
                if (m == null) return;
                // 1.2.0: still listed in the fleet of a route lead that is flying a leg: it is on that flight.
                Map(m);
                Spacecraft lead;
                if (flyingWith.TryGetValue(__instance, out lead) && lead != null && Convert.ToInt32(lead.CurrentPhase) != 0
                    && lead.ListMultiMissionSC != null && lead.ListMultiMissionSC.Contains(__instance))
                {
                    __result = false;
                    if (IsPlayer(__instance) && keptIds.Add(__instance.ID) && keptLogs++ < 50)
                        Log.LogInfo(Name(__instance) + " is flying in the fleet of " + Name(lead) + "; not offered for other missions");
                    return;
                }
                CycleMissionsData route;
                if (!memberOf.TryGetValue(__instance, out route) || route.ListSC == null || !route.ListSC.Contains(__instance)) return;
                var w = CurrentWindow() as PlanCyclicalMissionWindow;
                if (w != null && Convert.ToInt32(w.CurrentMode) == 1 && ReferenceEquals(w.ToEdit, route)) return;   // editing this route: may be removed
                __result = false;
                if (IsPlayer(__instance) && keptIds.Add(__instance.ID) && keptLogs++ < 50)
                    Log.LogInfo(Name(__instance) + " is a fleet member of route " +
                        (string.IsNullOrEmpty(route.customNameFromPlanMission) ? "?" : route.customNameFromPlanMission) + "; not offered for other missions");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("ReadyPost: " + e.Message); }
        }

        // --- 1.2.0: landing guard and off-route repair ---
        static readonly AccessTools.FieldRef<CycleMissionManager, System.Collections.Generic.Dictionary<Spacecraft, CycleMissionsData>> fRoutes =
            AccessTools.FieldRefAccess<CycleMissionManager, System.Collections.Generic.Dictionary<Spacecraft, CycleMissionsData>>("SCtoCycleMissionsData");
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, DateTime?> fLastTry =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, DateTime?>("lastTryCycleMission");
        static int landLogs, repairLogs;
        static readonly AccessTools.FieldRef<Spacecraft, System.Collections.Generic.List<Spacecraft>> fFleet =
            AccessTools.FieldRefAccess<Spacecraft, System.Collections.Generic.List<Spacecraft>>("listMultiMissionSC");

        // Before the game moves the landing lead's fleet list to the landing site, drop ships that are no longer on this flight.
        static void LandPre(Spacecraft __instance)
        {
            try
            {
                var list = __instance != null ? fFleet(__instance) : null;
                if (list == null || list.Count == 0) return;
                var myRoute = __instance.CycleMissionsData;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var s = list[i];
                    if (s == null) continue;
                    string why = null;
                    var p = fParent(s);
                    if (p != null && !ReferenceEquals(p, __instance)) why = "it flies in the fleet of " + Name(p);
                    else
                    {
                        var ctrl = s.CraftCyclicalMissionController;
                        CycleMissionsData own = null;
                        try { var m = Manager(); own = m != null ? m.GetCycleMission(s) : null; } catch { }
                        if (own != null && !ReferenceEquals(own, myRoute)) why = "it now leads route " + own.customNameFromPlanMission;
                    }
                    if (why == null) continue;
                    list.RemoveAt(i);
                    if (landLogs++ < 50)
                        Log.LogInfo(Name(__instance) + " landed; " + Name(s) + " was still in its fleet list but " + why + ": left where it is");
                }
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("LandPre: " + e.Message); }
        }

        static bool AtEnd(ObjectInfo cur, ObjectInfo end)
        {
            if (cur == null || end == null) return false;
            if (ReferenceEquals(cur, end)) return true;
            try { var lo = end.LowOrbitCustom; return lo != null && ReferenceEquals(lo.GetObjectInfo(), cur); } catch { return false; }
        }

        // Repair only what the game itself calls off-route: TryPlanCycleMission logs "288 cycele mission can start" when the
        // route's ship is at neither end (nor their low orbits). That ship is put back at the route's start A next frame,
        // and the game's bug-report popup for it is skipped.
        [ThreadStatic] static Spacecraft planning;
        static readonly System.Collections.Generic.List<Spacecraft> toRepair = new System.Collections.Generic.List<Spacecraft>();
        // 1.3.1: the cyclic tick calls TryPlanCycleMission with sc = null and the method falls back to its own "sc" field,
        // so in 1.2.0-1.3.0 "planning" stayed null and neither the repair nor the popup guard ever fired (seen 2026-12-10).
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, Spacecraft> fCtrlSc =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, Spacecraft>("sc");
        static void PlanPre(SpaceCraftCyclicalMissionController __instance, Spacecraft __2)
        {
            planning = __2;
            try { if (planning == null && __instance != null) planning = fCtrlSc(__instance); } catch { }
        }
        static void PlanPost() { planning = null; }
        static void LogErrorPre(object message)
        {
            try
            {
                var sc = planning;
                var text = message as string;
                if (sc == null || text == null || !text.StartsWith("288 cycele mission can start")) return;
                lock (toRepair) if (!toRepair.Contains(sc)) toRepair.Add(sc);
            }
            catch { }
        }
        static bool BugReportPre(string title)
        {
            try
            {
                if (title != null && title.StartsWith("88b addCycleMissionArgumentNullException") && loadingPlayer) return false;   // handled by LoadPost
                return !(title != null && title.StartsWith("288 cycele mission can start") && planning != null && IsPlayer(planning));
            }
            catch { return true; }
        }

        // --- 1.3.0: routes silently deleted on load ---
        // Company.LoadCyclicalMission matches each saved route ship only if it sits at end A or B (or an orbit whose parent is
        // A or B). A ship anywhere else is not found: a missing fleet member leaves a hole in the route's ship list, and a
        // missing LEAD makes the game call AddCycleMission(null), which quietly drops the whole route (and once raises its
        // "88b" bug report). Seen 2026-12-10: CYC TITAN ORBIT-VENUS H2O and CYC TITAN ORBIT-LUNA H2O vanished at the load
        // after an old fleet landing had dragged their Zeus 314/315 to Mars orbit. Now, after the game's load, every saved
        // route whose ships exist is loaded with its ships wherever they are; the off-route repair above then puts an idle
        // lead back at the route's start when the route next plans.
        static Type tData;
        static bool loadingPlayer;
        static int loadLogs;

        static void LoadPre(Game.Company __instance)
        {
            try { loadingPlayer = __instance != null && __instance.IsPlayer; } catch { loadingPlayer = false; }
        }

        static Exception LoadFin(Exception __exception) { loadingPlayer = false; return __exception; }

        static void LoadPost(Game.Company __instance, Game.CompanyDataSave __0, System.Collections.Generic.List<Spacecraft> __2)
        {
            try
            {
                if (__instance == null || !__instance.IsPlayer || __0 == null || __2 == null || tData == null) return;
                var saved = Traverse.Create(__0).Field("listMissionCyclical").GetValue() as System.Collections.IEnumerable;
                var m = Manager();
                var dict = m != null ? fRoutes(m) : null;
                if (saved == null || dict == null) return;
                var byId = new System.Collections.Generic.Dictionary<int, Spacecraft>();
                foreach (var s in __2) if (s != null && !byId.ContainsKey(s.ID)) byId[s.ID] = s;
                var ctor = AccessTools.Constructor(typeof(CycleMissionsData), new[] { tData });
                foreach (var d in saved)
                {
                    if (d == null) continue;
                    var tr = Traverse.Create(d);
                    int scID = tr.Field("scID").GetValue<int>();
                    var ids = tr.Field("scIDList").GetValue() as System.Collections.Generic.List<int>;
                    string name = tr.Field("customNameFromPlanMission").GetValue<string>();
                    if (scID < 0 || scID == 253 || ids == null || ids.Count == 0) continue;           // facility / orbital container routes: game's own path
                    bool special = false;
                    foreach (var id in ids) if (id < 0 || id == 253) special = true;
                    if (special) continue;
                    Spacecraft lead;
                    if (!byId.TryGetValue(scID, out lead)) continue;                                   // ship really gone: nothing to restore
                    var ships = new System.Collections.Generic.List<ISpacecraftInfo>();
                    bool all = true;
                    foreach (var id in ids) { Spacecraft s; if (byId.TryGetValue(id, out s)) ships.Add(s); else { all = false; break; } }
                    if (!all) continue;
                    CycleMissionsData cd;
                    if (dict.TryGetValue(lead, out cd) && cd != null)
                    {
                        if (cd.customNameFromPlanMission != name) continue;                            // the ship now leads another route
                        if (cd.A == null || cd.A.id != tr.Field("A").GetValue<int>() || cd.B == null || cd.B.id != tr.Field("B").GetValue<int>()) continue;
                        // Route loaded; fill holes left by members that sat elsewhere.
                        var list = cd.ListSC;
                        if (list == null) continue;
                        int filled = 0;
                        for (int i = 0; i < list.Count && i < ships.Count; i++) if (list[i] == null) { list[i] = ships[i]; filled++; }
                        if (filled > 0 && loadLogs++ < 50)
                            Log.LogInfo("Route " + name + ": " + filled + " fleet ship(s) sat away from both ends at load; kept in the route (the game would leave them out)");
                        continue;
                    }
                    if (ctor == null) continue;
                    cd = ctor.Invoke(new[] { d }) as CycleMissionsData;
                    if (cd == null) continue;
                    cd.ListSC = ships;
                    m.AddCycleMission(lead, cd, cd.ListSC);
                    if (loadLogs++ < 50)
                        Log.LogInfo("Route " + name + ": lead " + Name(lead) + " sat at " + (lead.CurrentlyOnThisObject != null ? lead.CurrentlyOnThisObject.ObjectName : "?") +
                            ", at neither end; the game dropped the route on load, restored it");
                }
            }
            catch (Exception e) { if (warned++ < 6) Log.LogWarning("Route load guard: " + e.Message); }
            finally { loadingPlayer = false; }
        }

        // 1.4.0: true when this route end is an elevator counterweight and the ship was landed in its parent's low orbit instead.
        static bool Counterweight(ObjectInfo end, ObjectInfo cur)
        {
            try { return end.IsUseInSpaceElevator && end.parentObjectInfo != null && AtEnd(cur, end.parentObjectInfo); } catch { return false; }
        }

        // 1.4.2: end the route the way its Delete button does (1.4.0 paused it, and a paused route is hard to find). The ship is
        // free afterwards and stays where it landed, with anything still aboard.
        static void EndForCounterweight(CycleMissionManager m, CycleMissionsData cd, ObjectInfo weight, ObjectInfo cur, Spacecraft lead)
        {
            string route = string.IsNullOrEmpty(cd.customNameFromPlanMission) ? cd.A.ObjectName + " <-> " + cd.B.ObjectName : cd.customNameFromPlanMission;
            string body = weight.parentObjectInfo.ObjectName;
            m.RemoveCycleMission(cd);
            bool ended = m.GetCycleMission(lead) == null;
            if (!ended) cd.Pause = true;   // the game kept it: at least stop it looping
            Log.LogInfo("Route " + route + (ended ? " ended: " : " could not be ended, paused: ") + weight.ObjectName + " is the counterweight of " + body + "'s space elevator, so ships sent there land at " +
                cur.ObjectName + ". " + Name(lead) + " stays there.");
            try
            {
                var nm = MonoBehaviourSingleton<Manager.NotificationManager>.Instance;
                var src = nm != null ? nm.GetNotification((ScriptableObjectScripts.ENotificationActionAfterClick)26) : null;   // the game's own cyclic mission warning: its icon and sound
                if (src == null) return;
                var note = UnityEngine.Object.Instantiate(src);
                var text = AccessTools.Field(typeof(ScriptableObjectScripts.NotificationData), "notification");
                if (text == null) return;
                text.SetValue(note, ("Route " + route + (ended ? " has ended. " : " is paused. ") + weight.ObjectName + " is the counterweight of " + body + "'s space elevator, and ships can't dock there: they end up at " +
                    cur.ObjectName + ". " + (ended ? "The ship is free there; plan a new route to " + body + " if you want one." : "Delete the route or change it to " + body + ".")).Replace("{", "(").Replace("}", ")"));
                note.addExtraText = false;
                UnsavedNotice.Show(nm, note, lead.GetCompany(), cur);
            }
            catch (Exception e) { if (warned++ < 6) Log.LogWarning("Counterweight notice: " + e.Message); }
        }

        void Update()
        {
            frame++;
            if (toRepair.Count == 0) return;
            Spacecraft[] items;
            lock (toRepair) { items = toRepair.ToArray(); toRepair.Clear(); }
            foreach (var lead in items)
            {
                try
                {
                    if (lead == null || !IsPlayer(lead) || fParent(lead) != null || Convert.ToInt32(lead.CurrentPhase) != 0) continue;
                    var m = Manager();
                    var cd = m != null ? m.GetCycleMission(lead) : null;
                    if (cd == null || cd.A == null || cd.B == null) continue;
                    var cur = lead.CurrentlyOnThisObject;
                    if (cur == null || AtEnd(cur, cd.A) || AtEnd(cur, cd.B)) continue;
                    var weight = Counterweight(cd.A, cur) ? cd.A : Counterweight(cd.B, cur) ? cd.B : null;
                    if (weight != null) { EndForCounterweight(m, cd, weight, cur, lead); continue; }
                    string was = cur.ObjectName;
                    lead.SetCurrentlyOnThisObject(cd.A);
                    var ctrl = lead.CraftCyclicalMissionController;
                    if (ctrl != null) { ctrl.CycleMissionPlanFlyWas = false; fLastTry(ctrl) = null; }
                    if (repairLogs++ < 50)
                        Log.LogInfo("Route " + cd.customNameFromPlanMission + ": lead " + Name(lead) + " sat at " + was +
                            ", at neither end of the route (left there by an old fleet landing); put back at " + cd.A.ObjectName + " so the route runs again");
                }
                catch (Exception e) { if (warned++ < 6) Log.LogWarning("Route repair: " + e.Message); }
            }
        }
    }
}
