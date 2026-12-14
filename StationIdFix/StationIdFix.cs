// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station ID Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Vanilla bug: a new space station gets id = body id + 11000 + 1000 * (number of stations at that body).
// After a station is scrapped, the count drops, so the next station built there gets the id of a
// station that still exists. On the next save the game's station "repair" (ObjectInfoManager.
// InjectIntoSaveGameData) renumbers stations by the same rule without checking for clashes, so two
// stations end up with one id: the save then has one station's data under both (Mars "error2", no
// resources), the routes of both fail to load, and the background route planner stalls (few ships fly).
// This plugin (1) gives a newly built station the first free id slot at its body, and (2) blocks the
// save-time renumbering when the new id is already taken (the station keeps its current, unique id).
// Nothing else changes.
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
    [BepInPlugin("com.grimacester.solarexpanse.stationidfix", "Station ID Fix", "1.0.1")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.stationidfix";
        static bool started, inSaveRepair;
        static ManualLogSource Log;
        static FieldInfo fAll;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            fAll = AccessTools.Field(typeof(ObjectInfoManager), "allObjectInfos");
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
            Log.LogInfo("Station ID Fix 1.0.1 active: " + n + "/3 hooks");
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
        static Exception InjectFin(Exception __exception) { inSaveRepair = false; return __exception; }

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
                    int slot = (__instance.id - parent.id - 11000) / 1000;
                    if (slot >= 0 && parent.id + 11000 + slot * 1000 == __instance.id) __instance.repairSaveNumberSpaceStation = slot;
                }
            }
            catch { }
            if (logs++ < 30) Log.LogWarning("Blocked station renumber " + __instance.id + " -> " + __0 + " (id already used); kept " + __instance.id);
            return false;
        }

        // New station: if its id is already used at this body, take the first free slot.
        // __1 = object type (SpaceStationConstruction), __4 = id from a save (> 0 when loading: left alone).
        static void CreatePost(ObjectInfo __0, ObjectInfoManager.ECreatedObjectType __1, int __4, ObjectInfo __result)
        {
            try
            {
                if (__result == null || __0 == null || __1 != ObjectInfoManager.ECreatedObjectType.SpaceStationConstruction || __4 > 0) return;
                if (!Taken(__result.id, __result)) return;
                for (int slot = 0; slot < 60; slot++)
                {
                    int id = __0.id + 11000 + slot * 1000;
                    if (Taken(id, __result)) continue;
                    int old = __result.id;
                    __result.ChangeID(id);
                    __result.repairSaveNumberSpaceStation = slot;
                    if (logs++ < 30) Log.LogWarning("New station at " + __0.ObjectName + " got used id " + old + "; moved to free id " + id);
                    return;
                }
            }
            catch (Exception e) { if (logs++ < 30) Log.LogWarning("Station ID Fix skipped: " + e.Message); }
        }
    }
}
