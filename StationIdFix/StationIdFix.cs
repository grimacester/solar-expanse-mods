// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station ID Fix 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// Vanilla bug: a new space station gets id = body id + 11000 + 1000 * (number of stations at that body).
// After a station is scrapped, the count drops, so the next station built there gets the id of a
// station that still exists. On the next save the game's station "repair" (ObjectInfoManager.
// InjectIntoSaveGameData) renumbers stations by the same rule without checking for clashes, so two
// stations end up with one id: the save then has one station's data under both (Mars "error2", no
// resources), the routes of both fail to load, and the background route planner stalls (few ships fly).
// This plugin (1) gives a newly built station the first free id slot at its body, and (2) blocks the
// save-time renumbering when the new id is already taken (the station keeps its current, unique id).
// 1.1.0: (3) the building site of an interstellar ship gets a free id too (id = body id + 9025 + 151 * count,
// where finished sites are not counted, so a new site could get the id of an old one: "Same id for two
// object"); (4) after the save-time repair every station and its core module are written with their own id
// (vanilla wrote the id of the last station with the same old id for both); (5) saves that already hold
// such doubles are put right while loading: see SaveRepair.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;
using Manager;

namespace StationIdFix
{
    [BepInPlugin("com.grimacester.solarexpanse.stationidfix", "Station ID Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.stationidfix";
        static bool started, inSaveRepair;
        static ManualLogSource Log;
        static FieldInfo fAll, fBuilt;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            fAll = AccessTools.Field(typeof(ObjectInfoManager), "allObjectInfos");
            fBuilt = AccessTools.Field(typeof(ObjectInfoManager), "inGameChangeSystemData");
            var h = new Harmony(HarmonyId);
            int n = 0;
            var inject = AccessTools.Method(typeof(ObjectInfoManager), "InjectIntoSaveGameData");
            var change = AccessTools.Method(typeof(ObjectInfo), "ChangeID", new[] { typeof(int) });
            var create = AccessTools.Method(typeof(ObjectInfoManager), "CreateSpecialObjectInfo");
            if (inject != null && change != null && fAll != null)
            {
                h.Patch(inject, prefix: M("InjectPre"), finalizer: M("InjectFin"));
                h.Patch(change, prefix: M("ChangePre"));
                n += 2;
            }
            if (create != null && fAll != null) { h.Patch(create, postfix: M("CreatePost")); n++; }
            var site = AccessTools.Method(typeof(ObjectInfoManager), "CreateInterstellarConstruction");
            var station = AccessTools.Method(typeof(ObjectInfoManager), "CreateSpaceStationConstruction");
            if (site != null && station != null)
            {
                h.Patch(site, postfix: M("CreatedPost"));
                h.Patch(station, postfix: M("CreatedPost"));
                n += 2;
            }
            var load = AccessTools.Method(typeof(LoadSaveManager), "ExtractAllFromSaveData");
            if (load != null) { h.Patch(load, prefix: M("LoadPre")); n++; }
            Log.LogInfo("Station ID Fix 1.1.0 active: " + n + "/6 hooks");
        }

        static HarmonyMethod M(string name) { return new HarmonyMethod(typeof(Plugin).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)); }

        static List<ObjectInfo> All()
        {
            try { var mgr = MonoBehaviourSingleton<ObjectInfoManager>.Instance; return mgr != null ? fAll.GetValue(mgr) as List<ObjectInfo> : null; }
            catch { return null; }
        }

        static bool Taken(int id, ObjectInfo self)
        {
            var all = All();
            if (all == null) return false;
            foreach (var o in all) if (o != null && o != self && o.id == id) return true;
            return false;
        }

        static void InjectPre() { inSaveRepair = true; }
        static Exception InjectFin(Exception __exception)
        {
            inSaveRepair = false;
            try { WriteOwnIds(); } catch (Exception e) { if (logs++ < 30) Log.LogWarning("Station ids not checked: " + e.Message); }
            return __exception;
        }

        // Each station or site with its line in the save's list of built objects.
        static readonly Dictionary<ObjectInfo, ObjectInfoManager.InGameChangeSystemDataCreatedObject> lines = new Dictionary<ObjectInfo, ObjectInfoManager.InGameChangeSystemDataCreatedObject>();

        static void CreatedPost(ObjectInfoManager __instance, ObjectInfo __result)
        {
            try
            {
                var built = fBuilt != null ? fBuilt.GetValue(__instance) as ObjectInfoManager.InGameChangeSystemData : null;
                var list = __result != null && built != null ? built.listCreatedObject : null;
                if (list == null || list.Count == 0) return;
                var last = list[list.Count - 1];
                if (last != null && last.idObjectInfo == __result.id) lines[__result] = last;
            }
            catch (Exception e) { if (logs++ < 30) Log.LogWarning("Station not noted: " + e.Message); }
        }

        // The game's repair looks lines up by old id, so two stations that once shared an id both got the id of
        // the last one; and it gives the core module the new id even where the station kept its own.
        static void WriteOwnIds()
        {
            foreach (var p in lines)
            {
                if (p.Key == null || p.Value == null) continue;
                if (p.Value.idObjectInfo != p.Key.id)
                {
                    if (logs++ < 30) Log.LogWarning("Save list had id " + p.Value.idObjectInfo + " for " + p.Key.ObjectName + "; wrote its own id " + p.Key.id);
                    p.Value.idObjectInfo = p.Key.id;
                }
                var core = p.Value.createByFacility as InterstellarConstructionFacility;
                if (core != null && core.OiInterstellarConstruction == p.Key && core.OiInterstellarConstructionID != p.Key.id)
                    core.RepairSaveSetOiInterstellarConstructionID(p.Key.id);
            }
        }

        static void LoadPre(SaveGameData __0)
        {
            lines.Clear();
            try { SaveRepair.Run(__0, Log); } catch (Exception e) { Log.LogWarning("Save not checked for double station ids: " + e); }
        }

        // Save-time repair: never move a station onto an id another object already has.
        static bool ChangePre(ObjectInfo __instance, int __0)
        {
            if (!inSaveRepair || __instance == null || __instance.id == __0) return true;
            if (!Taken(__0, __instance)) return true;
            // Keep the current id and make the station's slot number agree with it, so later saves leave it alone.
            try
            {
                var parent = __instance.parentObjectInfo;
                if (parent != null)
                {
                    int slot = SaveRepair.SlotOf(__instance.id, parent.id, true);
                    if (__instance.SpaceStationConstructionFacility && slot >= 0) __instance.repairSaveNumberSpaceStation = slot;
                    slot = SaveRepair.SlotOf(__instance.id, parent.id, false);
                    if (__instance.InterstellarConstructionFacility && slot >= 0) __instance.repairSaveIndexInterstellar = slot;
                }
            }
            catch { }
            if (logs++ < 30) Log.LogWarning("Blocked station renumber " + __instance.id + " -> " + __0 + " (id already used); kept " + __instance.id);
            return false;
        }

        // New station or building site: if its id is already used, take the first free slot.
        // __1 = object type, __4 = id from a save (> 0 when loading: left alone).
        static void CreatePost(ObjectInfo __0, ObjectInfoManager.ECreatedObjectType __1, int __4, ObjectInfo __result)
        {
            try
            {
                if (__result == null || __0 == null || __4 > 0) return;
                bool station = __1 == ObjectInfoManager.ECreatedObjectType.SpaceStationConstruction;
                if (!station && __1 != ObjectInfoManager.ECreatedObjectType.InterstellarConstruction) return;
                if (!Taken(__result.id, __result)) return;
                for (int slot = 0; slot < SaveRepair.Slots; slot++)
                {
                    int id = SaveRepair.IdOf(__0.id, station, slot);
                    if (Taken(id, __result)) continue;
                    int old = __result.id;
                    int before = __result.OldID;
                    __result.ChangeID(id);
                    __result.SetOldID(before);   // it never had the other id: without this the save repair moves the other one's flights here
                    if (station) __result.repairSaveNumberSpaceStation = slot; else __result.repairSaveIndexInterstellar = slot;
                    if (logs++ < 30) Log.LogWarning("New " + (station ? "station" : "building site") + " at " + __0.ObjectName + " got used id " + old + "; moved to free id " + id);
                    return;
                }
            }
            catch (Exception e) { if (logs++ < 30) Log.LogWarning("Station ID Fix skipped: " + e.Message); }
        }
    }
}
