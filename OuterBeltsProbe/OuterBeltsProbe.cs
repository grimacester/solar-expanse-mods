// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Outer Belts Probe (research tool, changes nothing in the game)
// Logs the data an outer-belt / Kuiper Belt mod needs: asteroid groups (belts) with their distance and spawn flags,
// the asteroid sub-types and their resource randomisation, the dynamic-asteroid spawn settings, and the
// atmosphere mass / ideal mass of every body that has an atmosphere. Runs once after a save is loaded,
// and again on Ctrl+F11.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game.Info;
using ScriptableObjectScripts;

namespace OuterBeltsProbe
{
    [BepInPlugin("com.grimacester.solarexpanse.outerbeltsprobe", "Outer Belts Probe", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        bool done;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Log.LogInfo("Outer Belts Probe active: dumps once after a save loads, Ctrl+F11 to repeat");
        }

        void Update()
        {
            try
            {
                if (Input.GetKeyDown(KeyCode.F11) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) Dump();
                if (done) return;
                var mgr = Manager();
                if (mgr == null) return;
                var all = Traverse.Create(mgr).Field("allObjectInfos").GetValue<List<ObjectInfo>>();
                if (all == null || all.Count < 50) return;
                if (Time.realtimeSinceStartup < 1) return;
                done = true;
                StartCoroutine(Later());
            }
            catch (Exception e) { if (!done) { done = true; Log.LogWarning("probe idle check failed: " + e.Message); } }
        }

        IEnumerator Later() { yield return new WaitForSecondsRealtime(20f); Dump(); }

        static object Manager()
        {
            var t = AccessTools.TypeByName("Manager.ObjectInfoManager");
            if (t == null) return null;
            var baseT = t.BaseType;
            var p = baseT == null ? null : AccessTools.Property(baseT, "Instance");
            return p == null ? null : p.GetValue(null, null);
        }

        static string S(object o) { return o == null ? "null" : o.ToString(); }

        static void Dump()
        {
            Log.LogInfo("===== Outer Belts Probe dump =====");
            var mgr = Manager();
            if (mgr == null) { Log.LogInfo("ObjectInfoManager not ready"); return; }
            var tm = Traverse.Create(mgr);
            try
            {
                Log.LogInfo("asteroidGenerateMinMass " + S(tm.Field("asteroidGenerateMinMass").GetValue()) + " max " + S(tm.Field("asteroidGenerateMaxMass").GetValue())
                    + ", minCountAsteroidAfterThatSpawn " + S(tm.Field("minCountAsteroidAfterThatSpawn").GetValue())
                    + ", asteroidDistanceFake " + S(tm.Field("asteroidDistanceFake").GetValue()));
                var need = tm.Field("asteroidSubTypeNeedIfNotSpawn").GetValue() as IEnumerable;
                if (need != null) foreach (var st in need) Log.LogInfo("respawn sub-type: " + (st == null ? "null" : ((ObjectSubType)st).ID));
            }
            catch (Exception e) { Log.LogWarning("spawn settings: " + e.Message); }

            try
            {
                var groups = tm.Field("allObjectInfosGroups").GetValue() as IEnumerable;
                if (groups != null) foreach (var g in groups)
                {
                    var tg = Traverse.Create(g);
                    var kids = tg.Field("objectInGroup").GetValue() as IEnumerable;
                    var names = new List<string>(); var subs = new Dictionary<string, int>();
                    if (kids != null) foreach (ObjectInfo k in kids)
                    {
                        if (k == null) continue;
                        if (names.Count < 12) names.Add(k.ObjectName);
                        var sid = k.ObjectSubType == null ? "none" : k.ObjectSubType.ID;
                        subs[sid] = subs.ContainsKey(sid) ? subs[sid] + 1 : 1;
                    }
                    Log.LogInfo(string.Format("group id {0} '{1}' ({2}) auValue {3} spawnRandom {4} onlyIfOther>15 {5} children {6} [{7}] e.g. {8}",
                        S(tg.Field("idObjectInfoGroups").GetValue()), S(tg.Field("translateID").GetValue()), ((Component)g).gameObject.name,
                        S(tg.Field("auValue").GetValue()), S(tg.Field("isParentSpawnRandomAsteroid").GetValue()), S(tg.Field("spawnAsteroidIfOtherMoreThan15").GetValue()),
                        names.Count, string.Join(", ", subs.Select(kv => kv.Key + " x" + kv.Value).ToArray()), string.Join(", ", names.ToArray())));
                }
            }
            catch (Exception e) { Log.LogWarning("groups: " + e.Message); }

            try
            {
                foreach (var st in Resources.FindObjectsOfTypeAll<ObjectSubType>().OrderBy(x => x.name))
                {
                    var parts = new List<string>();
                    var map = st.ResourceRandomMap;
                    if (map != null) foreach (var kv in map)
                        parts.Add((kv.Key.definition == null ? "null" : kv.Key.definition.name.Replace("id_resource_", "")) + "/" + kv.Key.state + " " + (kv.Value == null ? "?" : (kv.Value.isInfinite ? "inf" : kv.Value.range.x + "-" + kv.Value.range.y)));
                    var hp = st.HabitabilityParameters;
                    Log.LogInfo("sub-type " + st.ID + " (" + st.name + "): " + string.Join(", ", parts.ToArray())
                        + (hp == null ? "" : " | habitability T " + S(Traverse.Create(hp).Field("temperature").GetValue()) + " albedo " + S(Traverse.Create(hp).Field("albedo").GetValue())));
                }
            }
            catch (Exception e) { Log.LogWarning("sub-types: " + e.Message); }

            try
            {
                var all = tm.Field("allObjectInfos").GetValue<List<ObjectInfo>>();
                foreach (var o in all)
                {
                    if (o == null) continue;
                    double cur = 0, ideal = 0;
                    try { cur = o.CurrentAtmosphereMass; ideal = o.IdealAtmosphereMass; } catch { }
                    var rows = o.ListRowResourcesData;
                    bool vol = rows != null && rows.Any(r => r != null && r.ResourcesType != null && (r.ResourcesType.name.Contains("nitrogen") || r.ResourcesType.name.Contains("noblegas")));
                    if (cur <= 0 && !vol) continue;
                    double a = 0; try { a = Convert.ToDouble(Traverse.Create(o.SolarBody).Field("a").GetValue()); } catch { }
                    var gas = rows == null ? "" : string.Join(", ", rows.Where(r => r != null && r.ResourcesType != null && r.Value > 0)
                        .Select(r => r.ResourcesType.name.Replace("id_resource_", "") + "/" + r.ResourceState + " " + r.Value.ToString("0.###E+0")).ToArray());
                    Log.LogInfo(string.Format("body {0} id {1} type {2} sub {3} a {4:0.###} atm {5:0.###E+0} / ideal {6:0.###E+0} = {7:0.####} atm | {8}",
                        o.ObjectName, o.id, o.objectTypes, o.ObjectSubType == null ? "none" : o.ObjectSubType.ID, a, cur, ideal, ideal > 0 ? cur / ideal : 0, gas));
                }
            }
            catch (Exception e) { Log.LogWarning("bodies: " + e.Message); }
            Log.LogInfo("===== end of probe dump =====");
        }
    }
}
