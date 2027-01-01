// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Mission Names - BepInEx 5 plugin for Solar Expanse.
// 1.4.3: RenameExistingOnLoad also switches itself off in a game without routes; the name of a route whose ship is still being
// built is saved; a route's cargo is listed in the same order before and after OK.
// 1.4.1: editing a route whose name you typed yourself keeps that name.
// 1.4.0: a plain orbit is named by its body alone (MARS ORBIT = MARS): only where a ship comes from and
// goes to matters, not ground vs orbit. Names.ShowOrbit=true brings the ORBIT word back. If both ends
// would read the same (Mars orbit to Mars surface), they keep ORBIT so the name stays clear.
// 1.2.0: the cyclic planner keeps cargo as resource types, not amounts, so new routes were named
// without cargo; after OK the stored route is now named from its saved cargo lists. Designations
// with no word in them stay as they are (GY4-1195), and the return cargo follows a bare "/".
// 1.1.0: Routes.RenameExistingOnLoad: when a save is loaded, every one of your existing cyclic routes
// is renamed to the scheme (from its stored ends, cargo lists and ship type), then the option turns
// itself off so later hand-made names are never touched. Save the game afterwards to keep the names.
// 1.0.1: an orbit that holds a station is named by the station (Mars Transfer = MT, not MARS ORBIT);
// cargo is also read from the route data when the cargo tab has none; the log shows what was found.
// Replaces the planner's default mission / route name ("<DESTINATION> <number>") with a short, readable scheme:
//   [CYC | SAIL | CATA | UPLIFT] FROM-TO CARGO        all caps, at most 25 characters
//   - UPLIFT <BODY>      surface of a body to its own orbit or a station around it (no cargo listed)
//   - SAIL               the ship is a solar sailer (cyclic or not)
//   - CATA               launched by a magnetic catapult (1.3.0; the game counts these as sailers too)
//   - CYC                any other cyclic route; one-off missions get no prefix
//   - Places: stations with a two-word name become initials (Earth Transfer = ET); an orbit is
//     "<BODY>" (or "<BODY> ORBIT" with ShowOrbit); asteroid designations are dropped ("24 Themis" = THEMIS, a bare number = AST<n>).
//     Names.Overrides in the config can set any short name by hand.
//   - Cargo: CARB volatiles, POPS crew, H2, H2O, O2, HE3, ... largest first. A cyclic route lists the
//     out cargo, then "/" and the return cargo. Cargo words are dropped from the end to fit 25.
// A name you type yourself in the planner is always kept. The game's automatic replanning is untouched.
// Config: BepInEx\config\com.grimacester.solarexpanse.missionnames.cfg. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using Data;
using UnityEngine;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Windows;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace MissionNames
{
    [BepInPlugin("com.grimacester.solarexpanse.missionnames", "Mission Names", "1.4.3")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.missionnames";
        const int MaxLen = 25;
        static ManualLogSource Log;
        static bool started, busy;
        static ConfigEntry<string> cfgOverrides, cfgCodes, cfgCycPrefix, cfgCataPrefix;
        static ConfigEntry<bool> cfgOneOff, cfgRenameAll, cfgShowOrbit;
        float nextCheck;
        int noRoutes;
        static Dictionary<string, string> overrides = new Dictionary<string, string>();
        static Dictionary<string, string> codes = new Dictionary<string, string>();
        static string lastAuto;
        static int logged;

        static readonly AccessTools.FieldRef<PlanMissionWindow, PMTabDestination> fDest = AccessTools.FieldRefAccess<PlanMissionWindow, PMTabDestination>("pmTabDestination");
        static readonly AccessTools.FieldRef<PMTabDestination, TMP_InputField> fInput = AccessTools.FieldRefAccess<PMTabDestination, TMP_InputField>("missionNameInput");
        static readonly AccessTools.FieldRef<PMTabDestination, string> fHand = AccessTools.FieldRefAccess<PMTabDestination, string>("handWriteMissionInput");
        static readonly AccessTools.FieldRef<PMTab, PlanMissionWindow> fTabWin = AccessTools.FieldRefAccess<PMTab, PlanMissionWindow>("planMissionWindow");
        static readonly AccessTools.FieldRef<PMTabCargo, CargoAll> fCargo = AccessTools.FieldRefAccess<PMTabCargo, CargoAll>("cargoAll");
        static MethodInfo mApply, mCargoB;

        const string DefaultCodes = "volatile=CARB,human=POPS,hydrogen=H2,water=H2O,oxygen=O2,hel3=HE3,co2=CO2,nitrogen=N2,noblegas=NOBLE,silicon=SI,metal=METAL,raremetal=RARE,steel=STEEL,alloy=ALLOY,glass=GLASS,plastic=PLAST,chips=CHIPS,consumergoods=GOODS,supply=FOOD,fuel=FUEL,uran=U,energy=PWR";

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgOverrides = Config.Bind("Names", "Overrides", "EARTH TRANSFER=ET,EARTH ELECTRONICS=EE,MARS TRANSFER=MT", "Place name = short name, comma separated (names in caps, as the game shows them)");
            cfgCodes = Config.Bind("Names", "CargoCodes", DefaultCodes, "Resource id (without id_resource_) = cargo code");
            cfgCycPrefix = Config.Bind("Names", "CyclicPrefix", "CYC", "Prefix for cyclic routes that are not solar sailers");
            cfgCataPrefix = Config.Bind("Names", "CatapultPrefix", "CATA", "Prefix for missions and routes launched by a magnetic catapult");
            cfgOneOff = Config.Bind("Names", "NameOneOffMissions", true, "Also name one-off (non-cyclic) missions with the scheme");
            cfgShowOrbit = Config.Bind("Names", "ShowOrbit", false, "Add ORBIT to a plain orbit (MARS ORBIT). Off: an orbit is named by its body alone (MARS); ORBIT is still kept when both ends would otherwise read the same");
            cfgRenameAll = Config.Bind("Routes", "RenameExistingOnLoad", false, "Rename all your existing cyclic routes to the scheme when a save loads, then switch this back off");
            Parse(cfgOverrides.Value, overrides, false);
            Parse(DefaultCodes, codes, true);
            Parse(cfgCodes.Value, codes, true);
            mApply = AccessTools.Method(typeof(PMTabDestination), "EndChangeNameMission2");
            mCargoB = AccessTools.PropertyGetter(typeof(PlanCyclicalMissionWindow), "PmTabCargoB");
            var h = new Harmony(HarmonyId);
            int n = 0;
            var stage = AccessTools.Method(typeof(PlanMissionWindow), "ChangeStage");
            if (stage != null) { h.Patch(stage, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("StagePost", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            var def = AccessTools.Method(typeof(PMTabDestination), "ChangeMissionName");
            if (def != null) { h.Patch(def, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("DefaultPost", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            var sched = AccessTools.Method(typeof(PlanCyclicalMissionWindow), "OnClickSchedule");
            if (sched != null) { h.Patch(sched, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("SchedulePre", BindingFlags.Static | BindingFlags.NonPublic)), postfix: new HarmonyMethod(typeof(Plugin).GetMethod("SchedulePost", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            if (n == 3 && mApply != null) Log.LogInfo("Mission Names 1.4.3 active");
            else Log.LogWarning("Mission Names: only " + n + "/3 hooks found (game updated?)");
        }

        void Update()
        {
            if (cfgRenameAll == null || !cfgRenameAll.Value || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 3f;
            try
            {
                var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
                if (mgr == null) return;
                var all = mgr.GetAllCycleMission();
                if (all == null || Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
                if (!MonoBehaviourSingleton<Manager.GameManager>.InstanceIsNull && SerializedMonoBehaviourSingleton<Manager.LoadSaveManager>.Instance.IsScheduledToLoadAfterMainSceneReload) { noRoutes = 0; return; }
                if (!all.Any(d => d != null && d.Company != null && d.Company.IsPlayer))
                {
                    var gm = MonoBehaviourSingleton<Manager.GameManager>.InstanceIsNull ? null : MonoBehaviourSingleton<Manager.GameManager>.Instance;
                    if (gm == null || gm.Player == null || ++noRoutes < 3) return;
                    Log.LogInfo("No routes to rename in this game; RenameExistingOnLoad switched off.");
                    cfgRenameAll.Value = false;
                    Config.Save();
                    return;
                }
                int done = 0, mine = 0;
                foreach (var cd in all)
                {
                    try
                    {
                        if (cd == null || cd.Company == null || !cd.Company.IsPlayer) continue;
                        mine++;
                        string name = RouteName(mgr, cd);
                        if (string.IsNullOrEmpty(name)) continue;
                        Log.LogInfo("Route renamed: \"" + cd.customNameFromPlanMission + "\" -> \"" + name + "\"");
                        string was = cd.customNameFromPlanMission;
                        cd.customNameFromPlanMission = name;
                        Saved(mgr, cd, was, name);
                        done++;
                    }
                    catch (Exception e) { Log.LogWarning("Route skipped: " + e.Message); }
                }
                if (mine == 0) return;
                Log.LogInfo("Renamed " + done + " of " + mine + " routes; RenameExistingOnLoad switched off. Save the game to keep them.");
                cfgRenameAll.Value = false;
                Config.Save();
            }
            catch (Exception e) { Log.LogWarning("Route rename failed: " + e.Message); cfgRenameAll.Value = false; }
        }

        static string RouteName(CycleMissionManager mgr, CycleMissionsData cd)
        {
            ObjectInfo a = cd.A, b = cd.B;
            if (a == null || b == null) return null;
            bool sail = false;
            bool cata = false;
            try { var t = mgr.GetSCFrom(cd); sail = t != null && t.SolarSC; cata = t != null && t.MagneticCatapult; } catch { }
            var outW = Tab(cd.cargoAllStart);
            var backW = Tab(cd.cargoAllEnd);
            try { if (cd.CargoCrew > 0 && !outW.Contains("POPS")) outW.Insert(0, "POPS"); } catch { }
            return Compose(a, b, sail, cata, true, outW, backW);
        }

        static List<string> Tab(InfoCargoCyclicalMission info)
        {
            var res = new List<string>();
            if (info == null) return res;
            try
            {
                if (info.Tab != null)
                    foreach (var r in info.Tab)
                    {
                        if (r == null) continue;
                        string id = (r.ID ?? "").ToLowerInvariant().Replace("id_resource_", ""), code;
                        if (!codes.TryGetValue(id, out code)) code = id.ToUpperInvariant();
                        if (!res.Contains(code)) res.Add(code);
                    }
                if (info.ListSM != null)
                    foreach (var m in info.ListSM)
                    {
                        bool people = m != null && (m.ID ?? "").StartsWith("module_crew", StringComparison.Ordinal);     // a route keeps people as the compartment they ride in
                        if (people && !res.Contains("POPS")) res.Insert(0, "POPS");
                        else if (!people && !res.Contains("MOD")) res.Add("MOD");
                    }
            }
            catch { }
            return res;
        }

        static string Compose(ObjectInfo a, ObjectInfo b, bool sail, bool cata, bool cyclic, List<string> outW, List<string> backW)
        {
            // Surface of a body to its own orbit, or to a station around it.
            if (Natural(a) && !Natural(b))
            {
                var p = b.ParentObjectInfo;
                if (p == a || (p != null && p.objectTypes == EObjectTypes.Orbit && p.ParentObjectInfo == a))
                    return Fit("UPLIFT " + Place(a), new List<string>(), null);
            }
            string prefix = cata ? cfgCataPrefix.Value.Trim().ToUpperInvariant() : sail ? "SAIL" : cyclic ? cfgCycPrefix.Value.Trim().ToUpperInvariant() : "";
            return Fit((prefix.Length > 0 ? prefix + " " : "") + Ends(a, b), outW, cyclic ? backW : null);
        }

        static void Parse(string s, Dictionary<string, string> d, bool lowerKey)
        {
            if (string.IsNullOrEmpty(s)) return;
            foreach (var part in s.Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var k = part.Substring(0, eq).Trim();
                d[lowerKey ? k.ToLowerInvariant() : k.ToUpperInvariant()] = part.Substring(eq + 1).Trim().ToUpperInvariant();
            }
        }

        static void StagePost(PlanMissionWindow __instance) { Apply(__instance); }
        static void DefaultPost(PMTabDestination __instance) { try { Apply(fTabWin(__instance)); } catch { } }
        static void SchedulePre(PlanCyclicalMissionWindow __instance) { Apply(__instance); }

        // The saved copy of a route whose ship is still being built is not refreshed by the game.
        static void Saved(CycleMissionManager mgr, CycleMissionsData cd, string was, string name)
        {
            if (mgr.toAddAfterBuild == null || cd.Company == null) return;
            foreach (var kv in mgr.toAddAfterBuild)
            {
                if (kv.Key == null || !ReferenceEquals(kv.Value, cd)) continue;
                var saved = mgr.GeListPMMissionParameterDataSave(cd.Company);
                if (saved != null) foreach (var s in saved) if (s != null && s.scSpacecraftInfoID == kv.Key.ID && s.customNameFromPlanMission == was) s.customNameFromPlanMission = name;
            }
        }

        // After OK the route exists with its cargo lists; rename it if it still carries our auto name.
        static void SchedulePost()
        {
            if (string.IsNullOrEmpty(lastAuto)) return;
            try
            {
                var mgr = MonoBehaviourSingleton<CycleMissionManager>.Instance;
                if (mgr == null) return;
                var list = new List<CycleMissionsData>();
                var all = mgr.GetAllCycleMission(); if (all != null) list.AddRange(all);
                if (mgr.toAddAfterBuild != null) list.AddRange(mgr.toAddAfterBuild.Values);
                foreach (var cd in list)
                {
                    if (cd == null || cd.customNameFromPlanMission != lastAuto) continue;
                    string name = RouteName(mgr, cd);
                    if (string.IsNullOrEmpty(name)) continue;
                    if (logged++ < 40) Log.LogInfo("New route named: " + name);
                    cd.customNameFromPlanMission = name;
                    Saved(mgr, cd, lastAuto, name);
                }
            }
            catch (Exception e) { Log.LogWarning("New route name skipped: " + e.Message); }
        }

        static void Apply(PlanMissionWindow win)
        {
            if (busy || win == null) return;
            busy = true;
            try
            {
                if (win.ForCode) return;
                var par = win.PMMissionParameter;
                if (par == null || par.manualChangeName) return;
                var dest = fDest(win);
                if (dest == null) return;
                var input = fInput(dest);
                if (input == null) return;
                if (!string.IsNullOrEmpty(fHand(dest)) && fHand(dest) != lastAuto) return;   // typed by hand
                var cyc = win as PlanCyclicalMissionWindow;
                if (cyc == null && !cfgOneOff.Value) return;
                if (cyc != null && (int)cyc.CurrentMode == 1 && cyc.ToEdit != null && !string.IsNullOrEmpty(cyc.ToEdit.customNameFromPlanMission)
                    && cyc.ToEdit.customNameFromPlanMission != RouteName(MonoBehaviourSingleton<CycleMissionManager>.Instance, cyc.ToEdit)) return;   // edited route with its own name
                string name = Build(win, cyc, par);
                if (string.IsNullOrEmpty(name) || name == input.text) return;
                lastAuto = name;
                input.text = name;
                mApply.Invoke(dest, new object[] { name });
                if (logged++ < 40) Log.LogInfo("Named: " + name);
            }
            catch (Exception e) { if (logged++ < 40) Log.LogWarning("Name skipped: " + e.Message); }
            finally { busy = false; }
        }

        static bool Natural(ObjectInfo o)
        {
            switch (o.objectTypes)
            {
                case EObjectTypes.Planet: case EObjectTypes.Moons: case EObjectTypes.Asteroid: case EObjectTypes.Comet:
                case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: return true;
                default: return false;
            }
        }

        static string Build(PlanMissionWindow win, PlanCyclicalMissionWindow cyc, PMMissionParameter par)
        {
            ObjectInfo a = par.Start, b = par.Target;
            if (a == null || b == null) return null;
            bool sail = false;
            bool cata = false;
            try { sail = par.SolarSC; } catch { }
            try { var st = par.SC != null ? par.SC.GetTypeSpaceCraft() : null; cata = st != null && st.MagneticCatapult; } catch { }

            // Surface of a body to its own orbit, or to a station around it.
            if (Natural(a) && !Natural(b))
            {
                var p = b.ParentObjectInfo;
                if (p == a || (p != null && p.objectTypes == EObjectTypes.Orbit && p.ParentObjectInfo == a))
                    return Fit("UPLIFT " + Place(a), new List<string>(), null);
            }

            string prefix = cata ? cfgCataPrefix.Value.Trim().ToUpperInvariant() : sail ? "SAIL" : cyc != null ? cfgCycPrefix.Value.Trim().ToUpperInvariant() : "";
            string head = (prefix.Length > 0 ? prefix + " " : "") + Ends(a, b);
            CargoAll outC = null, backC = null;
            try { if (win.PMTabCargo != null) outC = fCargo(win.PMTabCargo); } catch { }
            if (cyc != null) { try { var tb = mCargoB != null ? mCargoB.Invoke(cyc, null) as PMTabCargo : null; if (tb != null) backC = fCargo(tb); } catch { } }
            bool asListed = cyc != null;
            var outW = Codes(outC, asListed);
            if (outW.Count == 0) outW = Codes(par.CargoAll, asListed);
            List<string> backW = null;
            if (cyc != null)
            {
                backW = Codes(backC, true);
                CycleMissionsDataData dd = null;
                try { dd = cyc.CycleMissionsDataData; } catch { }
                if (dd != null)
                {
                    if (outW.Count == 0) try { outW = Codes(dd.CargoAllStart, true); } catch { }
                    if (backW.Count == 0) try { backW = Codes(dd.CargoAllEnd, true); } catch { }
                }
            }
            if (logged < 40) Log.LogInfo("Cargo found: out [" + string.Join(" ", outW.ToArray()) + "] back [" + (backW == null ? "-" : string.Join(" ", backW.ToArray())) + "] (out list " + Count(outC) + ", param list " + Count(par.CargoAll) + ", back list " + Count(backC) + ")");
            return Fit(head, outW, backW);
        }

        // Head + out cargo [+ " / " + back cargo], dropping cargo words from the end until it fits.
        static string Fit(string head, List<string> outW, List<string> backW)
        {
            outW = outW ?? new List<string>(); backW = backW ?? new List<string>();
            while (true)
            {
                var sb = new StringBuilder(head);
                if (outW.Count > 0) sb.Append(' ').Append(string.Join(" ", outW.ToArray()));
                if (backW.Count > 0) sb.Append(outW.Count > 0 ? "/" : " /").Append(string.Join(" ", backW.ToArray()));
                string s = sb.ToString();
                if (s.Length <= MaxLen) return s;
                if (backW.Count > 0 && backW.Count >= outW.Count) backW.RemoveAt(backW.Count - 1);
                else if (outW.Count > 0) outW.RemoveAt(outW.Count - 1);
                else return s.Substring(0, MaxLen).TrimEnd();
            }
        }

        static int Count(CargoAll all) { return all == null || all.listCargo == null ? -1 : all.listCargo.Count; }

        // Most first; for a route, which has no amounts, in the order of its slots: people, goods, modules (as Tab and RouteName have it).
        static List<string> Codes(CargoAll all, bool asListed = false)
        {
            var res = new List<string>();
            var order = new List<string>();
            if (all == null || all.listCargo == null) return res;
            var mass = new Dictionary<string, double>();
            foreach (var c in all.listCargo)
            {
                if (c == null) continue;
                string code = null; double m = 0;
                try
                {
                    if (c.IsCargoFuelSpecial || c.IsCargoLifeSupportSpecial) continue;
                    if (c.crew) { if (c.crewValue <= 0) continue; code = "POPS"; m = c.crewValue; }
                    else if (c.moduleData != null) { code = "MOD"; m = 0.5; }
                    else if (c.resourceType != null)
                    {
                        m = c.cargoMass;
                        if (m <= 0) continue;
                        string id = (c.resourceType.ID ?? "").ToLowerInvariant().Replace("id_resource_", "");
                        if (!codes.TryGetValue(id, out code)) code = id.ToUpperInvariant();
                    }
                }
                catch { continue; }
                if (string.IsNullOrEmpty(code)) continue;
                if (!order.Contains(code)) order.Add(code);
                double prev; mass.TryGetValue(code, out prev);
                mass[code] = prev + m;
            }
            if (asListed) return order.OrderBy(c => c == "POPS" ? 0 : c == "MOD" ? 2 : 1).ToList();
            foreach (var kv in mass.OrderByDescending(k => k.Value)) res.Add(kv.Key);
            return res;
        }

        static string Clean(string s)
        {
            s = (s ?? "").ToUpperInvariant();
            int i;
            while ((i = s.IndexOf('[')) >= 0) { int j = s.IndexOf(']', i); s = j > i ? s.Remove(i, j - i + 1) : s.Remove(i); }
            return string.Join(" ", s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }

        // "FROM-TO". Without ShowOrbit an orbit reads as its body; if that makes both ends the same
        // (Mars orbit to Mars surface), both ends are named with ORBIT so the name still says something.
        static string Ends(ObjectInfo a, ObjectInfo b)
        {
            string pa = Place(a), pb = Place(b);
            if (pa == pb) { pa = Place(a, true); pb = Place(b, true); }
            return pa + "-" + pb;
        }

        static string Place(ObjectInfo o, bool orbitWord = false)
        {
            string raw = o.ObjectName ?? "";
            string full = Clean(raw);
            if (o.objectTypes == EObjectTypes.Orbit && o.ParentObjectInfo != null)
            {
                // Plain orbits are named "<Body> [Orbit]"; an orbit with a station carries the station name.
                string parent = Clean(o.ParentObjectInfo.ObjectName);
                if (raw.Contains("[") || full.Length == 0 || full == parent || full.StartsWith(parent + " ORBIT"))
                    return Place(o.ParentObjectInfo) + (orbitWord || cfgShowOrbit.Value ? " ORBIT" : "");
            }
            string ov;
            if (overrides.TryGetValue(full, out ov)) return ov;
            var words = full.Split(' ');
            if (!Natural(o))
            {
                // Stations: two or more plain words become initials (EARTH TRANSFER = ET).
                if (words.Length >= 2 && words.All(w => w.All(char.IsLetter))) return new string(words.Select(w => w[0]).ToArray());
                return full;
            }
            // Bodies: drop numeric designations ("24 THEMIS" = THEMIS, "AM55 TERRORA" = TERRORA).
            var alpha = words.Where(w => w.Length >= 3 && w.All(char.IsLetter)).ToArray();
            if (alpha.Length > 0) return string.Join(" ", alpha);
            if (full.Replace(" ", "").All(char.IsDigit)) return "AST" + full.Replace(" ", "");
            return full.Replace(" ", "");   // designations like GY4-1195 stay as they are
        }
    }
}
