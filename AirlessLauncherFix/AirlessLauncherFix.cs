// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Airless Launcher Fix 1.0.3 - BepInEx 5 plugin for Solar Expanse.
// Game bug: the Electromagnetic Catapult and the Stationary Mass Driver can only be built where there is no air (0 to 0.0001 atm in the
// game's data, CanBuildParameter.terraformParameterCanBuild), but the game asks this once, when they are built. On a world that gets
// an atmosphere later they go on working for ever, and nobody ever needs the Magnetic Launch Rails, which are made for air.
// Fix: the launcher's own building rule is asked again every month. While there is too much air for it, the launcher is switched off
// the way the player can do it (Enabled = 0, and it stays there), so everything in the game that counts working launchers leaves it out:
// the mission planner, routes, the free lift to orbit and other mods. The building stays, and works again when the air is gone.
// - Flights that have left already fly on. Missions that still wait on the ground for this launcher are cancelled by the game's own
//   cancel, which gives the goods back.
// - Routes that need it wait ("cannot start") instead of loading goods for a launch that is cancelled, and go on by themselves later.
// - The building's window says why it is off and which launcher works in this air; one notification lists what was switched off.
// 1.0.1: how many were on is noted for each save, so after loading one the same number comes back when the air is gone.
// 1.0.3: two saves written at the same moment of the game keep their own notes.
// 1.0.2: after a load its notice no longer comes back with the words of the game's own.
// Which launchers: every launch building whose own rule starts at no air at all (min 0). Launch rails (0.0001 to 2 atm) are left alone.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CustomUpdate;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.PlanMissionElements;
using HarmonyLib;
using Language;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;
using EParameter = Game.ContractsObjectives.Objective.ChangeHabitabilityParametersObjectiveData.WhatHabitabilityParameterToChange;

namespace AirlessLauncherFix
{
    [BepInPlugin("com.grimacester.solarexpanse.airlesslauncherfix", "Airless Launcher Fix", "1.0.3")]
    public class Plugin : BaseUnityPlugin
    {
        const string Guid = "com.grimacester.solarexpanse.airlesslauncherfix";
        internal static ManualLogSource Log;
        static bool started;
        static int warned;
        static ConfigEntry<bool> drivers, tell;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(Guid)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            bool on = Config.Bind("General", "Enabled", true, "Electromagnetic Catapults stop working on a world that has air, by the game's own rule for building them. They are not removed and work again without air. false: they work for ever once built, as in the base game.").Value;
            drivers = Config.Bind("General", "MassDrivers", true, "The same for Stationary Mass Drivers, which have the same building rule. false: only Electromagnetic Catapults stop.");
            tell = Config.Bind("General", "Notification", true, "One notification that lists the launchers that were switched off.");
            if (!on) { Log.LogInfo("Airless Launcher Fix 1.0.3 disabled in config"); return; }
            var h = new Harmony(Guid);
            int n = Hook(h, typeof(ObjectInfo), "UpdateHabitabilityAndOrVisualization", null, nameof(Monthly))
                  + Hook(h, typeof(ObjectInfoData), "OnAfterLoad", null, nameof(Loaded))
                  + Hook(h, typeof(Facility), "set_Enabled", nameof(StayOff), null)
                  + Hook(h, typeof(SpaceCraftCyclicalMissionController), "TryPlanCycleMission", nameof(RouteWaits), null)
                  + Hook(h, typeof(FacilityBaseDescriptor), "GetFacilityStats", null, nameof(SayWhy));
            try { if (SaveNotes.Notes.Init(h, Path.Combine(Paths.ConfigPath, Guid + ".saves.txt"), Collect, d => notes = d, s => { if (warned++ < 8) Log.LogWarning(s); })) n++; }
            catch (Exception e) { Warn("Save notes", e); }
            string line = "Airless Launcher Fix 1.0.3: " + n + "/6 hooks, mass drivers " + (drivers.Value ? "too" : "left alone");
            if (n == 6) Log.LogInfo(line); else Log.LogWarning(line + " (game updated?)");
            var go = new GameObject("AirlessLauncherFix") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<AfterLoad>();
        }

        static int Hook(Harmony h, Type t, string name, string prefix, string postfix)
        {
            try
            {
                h.Patch(AccessTools.DeclaredMethod(t, name),
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Plugin), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Plugin), postfix));
                return 1;
            }
            catch (Exception e) { Log.LogError("Hook failed on " + t.Name + "." + name + ": " + e.Message); return 0; }
        }

        static void Warn(string what, Exception e) { if (warned++ < 8) Log.LogWarning(what + " skipped: " + e); }

        // ---- the rule ----

        class State { public bool seen, off, all; public long before; }
        static ConditionalWeakTable<Facility, State> states = new ConditionalWeakTable<Facility, State>();
        static readonly HashSet<Facility> off = new HashSet<Facility>();

        // ---- how many were on, kept with each save (SaveNotes.cs): place.company.building > number,all ----
        static Dictionary<string, string> notes = new Dictionary<string, string>();
        static string Key(Facility f)
        {
            var d = f.ObjectInfoData;
            return d == null || d.ObjectInfo == null || d.company == null ? null : d.ObjectInfo.id + "." + d.company.ID + "." + f.ID;
        }
        static Dictionary<string, string> Collect()
        {
            var r = new Dictionary<string, string>();
            foreach (var f in off)
            {
                State s; string k = f == null ? null : Key(f);
                if (k != null && states.TryGetValue(f, out s) && s.off) r[k] = s.before.ToString(CultureInfo.InvariantCulture) + "," + (s.all ? "1" : "0");
            }
            return r;
        }
        static bool Recall(Facility f, State s)
        {
            string v, k = Key(f); long n;
            if (k == null || !notes.TryGetValue(k, out v)) return false;
            var p = v.Split(',');
            if (p.Length != 2 || !long.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return false;
            s.before = n; s.all = p[1] == "1";
            return true;
        }

        // The air pressure part of a launcher's own building rule, if the launcher is made for no air at all.
        static CanBuildParameter.TerraformParameterOneCanBuild AirRule(Facility f)
        {
            var b = f as FacilityBonus;
            var data = b == null ? null : b.BonusData;
            if (data == null) return null;
            bool ship = data.bonus == EBonus.SpaceCraftInPlanMission && !string.IsNullOrEmpty(data.fakeSCId);
            bool lift = data.bonus == EBonus.LaunchCostOptionInPlanMission && !string.IsNullOrEmpty(data.fakeLVId) && drivers.Value;
            if (!ship && !lift) return null;
            var r = PressureRule(f.facilityDescriptor);
            return r != null && r.min <= 0 ? r : null;
        }

        static CanBuildParameter.TerraformParameterOneCanBuild PressureRule(FacilityBaseDescriptor d)
        {
            var p = d == null || d.CanBuildParameter == null ? null : d.CanBuildParameter.terraformParameterCanBuild;
            if (p == null || p.list == null) return null;
            foreach (var r in p.list) if (r != null && r.terraformParameterSettingsCanBuild == EParameter.Pressure) return r;
            return null;
        }

        static bool TooMuchAir(Facility f)
        {
            var r = AirRule(f);
            var at = r == null || f.ObjectInfoData == null ? null : f.ObjectInfoData.ObjectInfo;
            return at != null && at.HabitabilityParameters != null && (int)r.Check(at, f.facilityDescriptor) > 0;
        }

        // For other mods: true while this launcher is switched off because of the air.
        public static bool Stopped(Facility f) { return f != null && off.Contains(f); }

        // ---- switching off and on ----

        static readonly AccessTools.FieldRef<ObjectInfo, List<ObjectInfoData>> fCompanies = AccessTools.FieldRefAccess<ObjectInfo, List<ObjectInfoData>>("objectsInfoData");

        static void Monthly(ObjectInfo __instance)
        {
            if (LoadSaveManager.OnExtractAllFromSaveData || AfterLoad.Pending) return;
            try { Check(__instance); } catch (Exception e) { Warn("Air check", e); }
        }

        static void Loaded() { AfterLoad.Pending = true; }

        internal static void CheckAll()
        {
            states = new ConditionalWeakTable<Facility, State>();
            off.Clear();
            foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos.ToArray())
                if (o != null) try { Check(o); } catch (Exception e) { Warn("Air check", e); }
            Log.LogInfo("Launchers checked after loading: " + off.Count + " switched off by air");
            notes = new Dictionary<string, string>();
        }

        static void Check(ObjectInfo o)
        {
            var all = fCompanies(o);
            if (all == null) return;
            for (int i = 0; i < all.Count; i++)
            {
                var d = all[i];
                if (d == null || d.ListFacility == null) continue;
                for (int k = d.ListFacility.Count - 1; k >= 0; k--)
                {
                    if (k >= d.ListFacility.Count) continue;
                    var f = d.ListFacility[k];
                    if (AirRule(f) != null && f.BuildProgress >= 1) Check(o, d, f);
                }
            }
        }

        static void Check(ObjectInfo o, ObjectInfoData d, Facility f)
        {
            bool air = TooMuchAir(f);
            var s = states.GetOrCreateValue(f);
            // Found switched off right after loading: by this fix before the save was written, if it kept the number. Also when the air
            // has gone since.
            bool mine = !s.seen && f.Enabled == 0 && Recall(f, s);
            if (mine && !air) s.off = true;
            if (air && !s.off)
            {
                s.off = true;
                if (!mine)
                {
                    s.before = f.Enabled;
                    s.all = f.Enabled >= f.Quantity || !s.seen && f.Enabled == 0;
                }
                off.Add(f);
                f.Enabled = 0;
                int cancelled = CancelWaiting(o, d, (FacilityBonus)f);
                int routes = Routes(d).Count(r => LauncherOf(r.Key, r.Value) == f);
                Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "{0} on {1} ({2}): off, {3} atm is above {4}; {5} were on, {6} waiting missions cancelled, {7} routes wait",
                    f.Name, o.ObjectName, d.company == null ? "?" : d.company.ID, Atm(o.HabitabilityParameters.pressure), Atm(AirRule(f).max), s.before, cancelled, routes));
                if (!mine && s.before > 0 && d.company != null && d.company.IsPlayer) AfterLoad.News.Add(new Item { at = o, name = f.Name, routes = routes, limit = AirRule(f).max });
            }
            else if (!air && s.off)
            {
                s.off = false;
                off.Remove(f);
                f.Enabled = s.all ? f.Quantity : Math.Min(s.before, f.Quantity);
                Log.LogInfo(f.Name + " on " + o.ObjectName + ": no air any more, " + f.Enabled + " on again");
            }
            s.seen = true;
        }

        // Whatever switches a launcher on (the slider, a second one built on the stack, an AI company): not in this air.
        static void StayOff(Facility __instance, ref long __0)
        {
            if (__0 <= 0 || !(__instance is FacilityBonus) || LoadSaveManager.OnExtractAllFromSaveData) return;
            try { if (TooMuchAir(__instance)) __0 = 0; } catch (Exception e) { Warn("Switch check", e); }
        }

        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, SpaceCraftCyclicalMissionController.CyclicalMissionStatus> fStatus =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, SpaceCraftCyclicalMissionController.CyclicalMissionStatus>("cyclicalMissionStatus");
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, Spacecraft> fShip = AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, Spacecraft>("sc");
        static readonly AccessTools.FieldRef<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>> fRoutes =
            AccessTools.FieldRefAccess<CycleMissionManager, Dictionary<Spacecraft, CycleMissionsData>>("SCtoCycleMissionsData");

        // Missions that wait on the ground for this launcher. Nothing has left yet, so the game's own cancel gives everything back.
        static int CancelWaiting(ObjectInfo o, ObjectInfoData d, FacilityBonus f)
        {
            int n = 0;
            var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
            foreach (var m in MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo.ToArray())
            {
                if (m == null || m.cancel || m.complete || m.start != o || m.company != d.company || m.DateLaunch <= now) continue;
                var sc = m.spacecraftInfo2 as Spacecraft;
                if (sc == null || sc.CurrentPhase != Spacecraft.EPhase.PlanedMission || !Uses(m, sc, d, f)) continue;
                try
                {
                    var c = sc.CraftCyclicalMissionController;
                    sc.CancelMission(m);
                    n++;
                    Free(sc, c);
                }
                catch (Exception e) { Warn("Cancelling a waiting mission", e); }
            }
            return n;
        }

        static bool Uses(MissionInfo m, Spacecraft sc, ObjectInfoData d, FacilityBonus f)
        {
            if (f.BonusData.bonus == EBonus.SpaceCraftInPlanMission)
                return sc.scFromFacility && sc.spacecraftType != null && sc.spacecraftType.ID == f.BonusData.fakeSCId;
            if (IsFrom(m.launchVehicleInfo2, d, f)) return true;
            if (m.ListLaunchVehicleInfo2 != null) foreach (var lv in m.ListLaunchVehicleInfo2) if (IsFrom(lv, d, f)) return true;
            return false;
        }

        static bool IsFrom(ILaunchVehicleInfo info, ObjectInfoData d, Facility f)
        {
            var lv = info as LaunchVehicle;
            return lv != null && lv.launchVehicleType != null && lv.launchVehicleType.FakeForFacility && d.GetFakeLVFromFacilityReverse(lv) == f;
        }

        // The game keeps "planned a flight" set after a cancelled launch and then never plans this route again until a reload.
        static void Free(Spacecraft sc, SpaceCraftCyclicalMissionController c)
        {
            if (c == null) return;
            c.CycleMissionPlanFlyWas = false;
            if (sc.CycleMissionsData != null) sc.CycleMissionsData.wasSetPMParameterForCodeJobSystem = false;
        }

        // ---- routes ----

        static IEnumerable<KeyValuePair<Spacecraft, CycleMissionsData>> Routes(ObjectInfoData d)
        {
            var all = MonoBehaviourSingleton<CycleMissionManager>.InstanceIsNull ? null : fRoutes(MonoBehaviourSingleton<CycleMissionManager>.Instance);
            return all == null ? new KeyValuePair<Spacecraft, CycleMissionsData>[0] : all.Where(r => r.Key != null && r.Value != null && r.Value.Company == d.company).ToArray();
        }

        static bool IsAt(ObjectInfo ship, ObjectInfo body)
        {
            return body != null && (ship == body || body.LowOrbitCustom != null && body.LowOrbitCustom.GetObjectInfo() == ship);
        }

        // The switched off launcher that the next leg of this route needs, or null. Same choice of the leg as in TryPlanCycleMission.
        static Facility LauncherOf(Spacecraft sc, CycleMissionsData cd)
        {
            if (off.Count == 0) return null;
            var type = sc.GetTypeSpaceCraft();
            if (type == null) return null;
            bool pod = type.MagneticCatapult;
            var at = sc.CurrentlyOnThisObject;
            var from = pod || type.LowOrbitContainer || IsAt(at, cd.A) ? cd.A : IsAt(at, cd.B) ? cd.B : null;
            var lv = from == cd.A ? cd.LvTypeA : cd.LvTypeB;
            if (from == null || !pod && lv == null) return null;
            var d = from.GetObjectInfoData(cd.Company);
            if (d == null || d.ListFacility == null) return null;
            Facility found = null;
            foreach (var f in d.ListFacility)
            {
                var b = f as FacilityBonus;
                if (b == null || b.BonusData == null) continue;
                if (pod ? b.BonusData.fakeSCId != type.ID : b.BonusData.fakeLVId != lv.ID) continue;
                if (!off.Contains(f)) return null;
                found = f;
            }
            return found;
        }

        [HarmonyPriority(Priority.Last)] // after Cyclic Fastest Fix, which moves the route to another launcher when there is one
        static bool RouteWaits(SpaceCraftCyclicalMissionController __instance, object __0, object __1)
        {
            if (off.Count == 0 || __0 != null || __1 != null) return true;
            try
            {
                var sc = fShip(__instance);
                var cd = sc == null ? null : sc.CycleMissionsData;
                if (cd == null || cd.Pause || cd.wasSetPMParameterForCodeJobSystem || sc.CurrentPhase != Spacecraft.EPhase.None || LauncherOf(sc, cd) == null) return true;
                if (__instance.CycleMissionPlanFlyWas && sc.GetMissionInfo() == null) Free(sc, __instance);
                fStatus(__instance) = SpaceCraftCyclicalMissionController.CyclicalMissionStatus.W8CanNotStart;
                return false;
            }
            catch (Exception e) { Warn("Route check", e); return true; }
        }

        // ---- what the player sees ----

        internal static string Atm(double v) { return v.ToString(v >= 1 ? "0.0" : v >= 0.01 ? "0.00" : "0.######", CultureInfo.InvariantCulture); }

        // Launch buildings with an air pressure rule that this world meets.
        internal static string Instead(ObjectInfo o)
        {
            var names = new List<string>();
            foreach (var d in SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllFacility.ListNotEmpty)
            {
                var g = d as GroundFacilityDescriptor;
                if (g == null || g.bonusData == null || string.IsNullOrEmpty(g.bonusData.fakeLVId) && string.IsNullOrEmpty(g.bonusData.fakeSCId)) continue;
                var r = PressureRule(g);
                if (r != null && (int)r.Check(o, g) == 0 && !names.Contains(g.Name)) names.Add(g.Name);
            }
            return names.Count == 0 ? null : string.Join(", ", names.ToArray());
        }

        static void SayWhy(Facility __2, List<ValueTuple<string, string>> __result)
        {
            if (__2 == null || __result == null || off.Count == 0 || !off.Contains(__2)) return;
            try
            {
                var o = __2.ObjectInfoData.ObjectInfo;
                string high = LEManager.Get("CanBuildParameter.Terraform.TooHigh", null).Replace("{0}", LEManager.Get("WhatHabitabilityParameterToChange.Pressure", null));
                string text = "\n" + high + ": " + Atm(o.HabitabilityParameters.pressure) + " atm (max " + Atm(AirRule(__2).max) + ")";
                string other = Instead(o);
                if (other != null) text += "\nWorks here: " + other;
                string head = LEManager.Get("Game.UI.Windows.FacilityInfoWindow.NotOperationDueTo", null);
                int i = __result.FindIndex(p => p.Item1 != null && p.Item1.StartsWith(head, StringComparison.Ordinal));
                if (i >= 0) __result[i] = new ValueTuple<string, string>(__result[i].Item1, text);
                else __result.Add(new ValueTuple<string, string>(head + "\n", text));
            }
            catch (Exception e) { Warn("Reason in the building's window", e); }
        }

        internal class Item { public ObjectInfo at; public string name; public int routes; public double limit; }

        internal static void Show(List<Item> news)
        {
            if (!tell.Value || news.Count == 0) return;
            var parts = news.GroupBy(n => n.name).Select(g => g.Key + " on " + string.Join(", ", g.Select(n => n.at.ObjectName).ToArray()));
            int routes = news.Sum(n => n.routes);
            string other = Instead(news[0].at);
            string text = "Too much air, switched off: " + string.Join("; ", parts.ToArray()) + ". Limit: " + Atm(news[0].limit) + " atm."
                + (routes == 0 ? "" : routes == 1 ? " 1 route waits." : " " + routes + " routes wait.")
                + (other == null ? "" : " Works in this air: " + other + ".");
            Log.LogInfo("Notification: " + text);
            var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
            var src = nm == null ? null : nm.GetNotification((ENotificationActionAfterClick)26); // the game's own route warning: its icon and sound
            var field = AccessTools.Field(typeof(NotificationData), "notification");
            if (src == null || field == null) return;
            var note = Instantiate(src);
            field.SetValue(note, text.Replace("{", "(").Replace("}", ")"));
            note.addExtraText = false;
            UnsavedNotice.Show(nm, note, MonoBehaviourSingleton<GameManager>.Instance.Player, news[0].at);
        }
    }

    public class AfterLoad : MonoBehaviour
    {
        internal static bool Pending;
        internal static readonly List<Plugin.Item> News = new List<Plugin.Item>();

        void LateUpdate()
        {
            if (!Pending && News.Count == 0 || LoadSaveManager.OnExtractAllFromSaveData) return;
            try
            {
                if (Pending)
                {
                    if (MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull || MonoBehaviourSingleton<MissionInfoManager>.InstanceIsNull) return;
                    Pending = false;
                    News.Clear();
                    Plugin.CheckAll();
                }
                Plugin.Show(News);
            }
            catch (Exception e) { Plugin.Log.LogWarning("After loading: " + e); }
            News.Clear();
        }
    }
}
