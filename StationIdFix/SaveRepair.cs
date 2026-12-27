// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Puts right, while a save is loading and before the game reads it, what the double station ids left in it.
// The save file itself is not touched; the next save is written with the repaired ids.
//  1. Two lines of the "built objects" list with one id, while a station record has no line: the game's
//     repair wrote the last station's id for both. The earlier line gets its own station back.
//  2. Two records with one id (a new building site with the id of an old one): one of them gets a free id.
//  3. A station marked as gone although its core module still stands in orbit: the game lost it because of
//     the wrong id and put an empty building site next to it at every load. The station comes back.
// A save without any of this is left exactly as it is.
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;
using Manager;

namespace StationIdFix
{
    static class SaveRepair
    {
        internal const int Slots = 200;
        internal static int IdOf(int body, bool station, int slot) { return station ? body + 11000 + slot * 1000 : body + 9025 + slot * 151; }
        internal static int SlotOf(int id, int body, bool station)
        {
            int d = id - IdOf(body, station, 0), step = station ? 1000 : 151;
            return d >= 0 && d % step == 0 && d / step < Slots ? d / step : -1;
        }

        static bool Station(ObjectInfoManager.InGameChangeSystemDataCreatedObject e) { return e.createdObjectType == ObjectInfoManager.ECreatedObjectType.SpaceStationConstruction; }

        internal static void Run(SaveGameData save, ManualLogSource log)
        {
            if (save == null || save.ObjectInfoSaves == null || save.inGameChangeSystemData == null || save.inGameChangeSystemData.listCreatedObject == null) return;
            var entries = save.inGameChangeSystemData.listCreatedObject.Where(e => e != null
                && (Station(e) || e.createdObjectType == ObjectInfoManager.ECreatedObjectType.InterstellarConstruction)).ToList();
            if (entries.Count == 0) return;
            var records = save.ObjectInfoSaves.Where(r => r != null && r.IDObjectInfo != null).ToList();
            var used = new HashSet<int>(save.inGameChangeSystemData.listCreatedObject.Where(e => e != null).Select(e => e.idObjectInfo));

            // 1. lines that lost their own id
            foreach (var g in entries.GroupBy(e => e.idObjectInfo).Where(g => g.Count() > 1).ToList())
            {
                var same = g.ToList();
                int spare = same.Count - records.Count(r => r.IDObjectInfo.ID == g.Key);
                for (int i = 0; i < same.Count - 1 && spare > 0; i++)
                {
                    var e = same[i];
                    var lost = records.Select(r => r.IDObjectInfo.ID).Where(id => !used.Contains(id) && SlotOf(id, e.parentID, Station(e)) >= 0).OrderBy(id => id).ToList();
                    if (lost.Count == 0) continue;
                    var core = e.createByFacility as InterstellarConstructionFacility;
                    bool shared = core != null && same.Any(o => o != e && o.createByFacility == e.createByFacility);
                    int own = core != null && !shared && lost.Contains(core.OiInterstellarConstructionID) ? core.OiInterstellarConstructionID : lost[0];
                    log.LogWarning("Save repair: two stations were listed with id " + g.Key + "; the first one is " + own + " again");
                    e.idObjectInfo = own;
                    e.oldIdObjectInfo = 0;
                    used.Add(own);
                    if (core != null && !shared && core.OiInterstellarConstructionID != own) core.RepairSaveSetOiInterstellarConstructionID(own);
                    spare--;
                }
            }

            // 2. records with one id
            foreach (var g in records.GroupBy(r => r.IDObjectInfo.ID).Where(g => g.Count() > 1).ToList())
            {
                var lines = entries.Where(e => e.idObjectInfo == g.Key).ToList();
                var recs = g.ToList();
                if (lines.Count != recs.Count) continue;
                var data = Groups(save, g.Key);
                var keep = recs.LastOrDefault(r => !r.isInGameDestroy) ?? recs[recs.Count - 1];
                int line = 0;
                for (int i = 0; i < recs.Count; i++)
                {
                    if (recs[i] == keep) continue;
                    var e = lines[line++];
                    int free = -1;
                    for (int slot = 0; slot < Slots && free < 0; slot++)
                    {
                        int id = IdOf(e.parentID, Station(e), slot);
                        if (!used.Contains(id) && !records.Any(r => r.IDObjectInfo.ID == id)) free = id;
                    }
                    if (free < 0) continue;
                    if (data.Count == recs.Count)
                    {
                        var kept = data[recs.IndexOf(keep)];
                        foreach (var d in data[i]) if (!kept.Contains(d))
                        {
                            d.id = free;
                            if (AccessTools.Field(typeof(ObjectInfoData), "listRowResourcesData").GetValue(d) is List<RowResourcesData> rows)
                                foreach (var row in rows) if (row != null && row.objectInfoIDSave != null) row.objectInfoIDSave.idObjectInfo = free;
                        }
                    }
                    if (recs[i].ListRowResourcesData != null) recs[i].ListRowResourcesData = recs[i].ListRowResourcesData.ToList();
                    recs[i].IDObjectInfo = new IdForObjectInfo(free);
                    e.idObjectInfo = free;
                    e.oldIdObjectInfo = 0;
                    used.Add(free);
                    log.LogWarning("Save repair: two objects had id " + g.Key + "; the old one is now " + free);
                }
            }

            // 3. stations lost through a wrong id
            var standing = new HashSet<Facility>();
            foreach (var d in save.objectInfoDatas)
                if (d != null && AccessTools.Field(typeof(ObjectInfoData), "listFacility").GetValue(d) is List<Facility> list)
                    foreach (var f in list) if (f is SpaceStationConstructionFacility && f.BuildProgress >= 1f) standing.Add(f);
            foreach (var e in entries.Where(Station))
            {
                var core = e.createByFacility as SpaceStationConstructionFacility;
                if (core == null || !standing.Contains(core) || entries.Count(o => Station(o) && o.createByFacility == e.createByFacility) != 1) continue;
                var strays = entries.Where(o => !Station(o) && o.createByFacility == e.createByFacility).ToList();
                bool wrong = core.OiInterstellarConstructionID != e.idObjectInfo;
                if (!wrong && strays.Count == 0) continue;
                var rec = records.FirstOrDefault(r => r.IDObjectInfo.ID == e.idObjectInfo);
                if (rec == null) continue;
                if (wrong) core.RepairSaveSetOiInterstellarConstructionID(e.idObjectInfo);
                if (rec.isInGameDestroy && rec.idImpactFrom == -1)
                {
                    rec.isInGameDestroy = false;
                    log.LogWarning("Save repair: station " + rec.customName + " (" + e.idObjectInfo + ") is back; its core still stood in orbit");
                }
                foreach (var o in strays)
                    foreach (var r in records.Where(r => r.IDObjectInfo.ID == o.idObjectInfo && !r.isInGameDestroy)) r.isInGameDestroy = true;
            }
        }

        // The company data of the objects with this id, one group for each object: every object writes its companies in one go.
        static List<List<ObjectInfoData>> Groups(SaveGameData save, int id)
        {
            var all = new List<List<ObjectInfoData>>();
            List<ObjectInfoData> now = null;
            foreach (var d in save.objectInfoDatas)
            {
                if (d == null || d.id != id) continue;
                if (now == null || now.Any(o => o == d || Equals(o.companyId.id, d.companyId.id))) all.Add(now = new List<ObjectInfoData>());
                now.Add(d);
            }
            return all;
        }
    }
}
