// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Contract Station Retarget 1.0.1 - BepInEx 5 plugin for Solar Expanse.
// Vanilla: a contract objective that says "on your space station" (e.g. have a solar panel on the Mars
// station) is tied to the station you built for the contract. If that station is scrapped or destroyed,
// the objective keeps pointing at it and can never be finished.
// This plugin moves such an open objective to another station of yours when its station is gone:
//   1. a live station of yours at the same body, same station type as the contract asked for;
//   2. otherwise (option SameBodyAnyType) a live station of yours at the same body of any type;
//   3. otherwise the objective goes back to "build a station" (as before the first station was built),
//      and the next station you build there is picked up.
// It checks when a save loads, when a station is destroyed, and when a station is built.
// 1.0.2: for "have X on your station" the game itself forgets the station the moment it is destroyed, so this plugin found nothing
// to move. It now notes which objectives point at a station just before that.
// The game's own progress check then counts what is on the new station.
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game;
using Game.Info;
using Game.ContractsObjectives;
using Data.ScriptableObject;
using Manager;

namespace ContractStationRetarget
{
    [BepInPlugin("com.grimacester.solarexpanse.contractstationretarget", "Contract Station Retarget", "1.0.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.contractstationretarget";
        const int Unset = -999;
        static bool started;
        internal static ManualLogSource Log;
        static Plugin inst;
        static ConfigEntry<bool> Enabled, AnyType;
        static int warned;

        static readonly AccessTools.FieldRef<CompanyObjectiveData, int> FromId =
            AccessTools.FieldRefAccess<CompanyObjectiveData, int>("changeObjectiveFromID");
        static readonly System.Reflection.FieldInfo fOnProgress = AccessTools.Field(typeof(CompanyObjectiveData), "OnProgress");
        static readonly System.Reflection.MethodInfo mBuildCheck = AccessTools.Method(typeof(CompanyObjectiveData),
            "CheckCreateSpaceCraftOrLVOrBuildFacility", new[] { typeof(ObjectInfo) });

        // Objectives this plugin sent back to "build a station", with the body their station was at.
        // In memory only: after a reload the game's own rule (same station type) fills them.
        static readonly Dictionary<CompanyObjectiveData, ObjectInfo> waiting = new Dictionary<CompanyObjectiveData, ObjectInfo>();

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            inst = this;
            Enabled = Config.Bind("General", "Enabled", true, "Move contract objectives whose space station no longer exists to another station of yours.");
            AnyType = Config.Bind("General", "SameBodyAnyType", true,
                "If no station of the type the contract asked for is at that body, use any other station of yours at the same body. Off = only the same station type.");
            var destroy = AccessTools.Method(typeof(ObjectInfo), "VirtualDestroy", new[] { typeof(ObjectInfo) });
            if (FromId == null || destroy == null) { Log.LogWarning("Contract Station Retarget: game code not found (game updated?); not active"); return; }
            new Harmony(HarmonyId).Patch(destroy, prefix: new HarmonyMethod(typeof(Plugin), nameof(DestroyPre)), postfix: new HarmonyMethod(typeof(Plugin), nameof(DestroyPost)));
            try { LoadSaveManager.StaticOnSaveStateLoaded += ok => Later(3, "load"); } catch (Exception e) { Log.LogWarning("Load hook not set: " + e.Message); }
            try { Listen(); var clean = AccessTools.Method(typeof(ObjectInfoManager), "CleanStaticEvent"); if (clean != null) new Harmony(HarmonyId).Patch(clean, postfix: new HarmonyMethod(typeof(Plugin), nameof(Listen))); } catch (Exception e) { Log.LogWarning("Station-built hook not set: " + e.Message); }
            Log.LogInfo("Contract Station Retarget 1.0.2 active");
        }

        // The game drops every listener when it leaves a game; this one comes back.
        static void Listen() { ObjectInfoManager.OnCreatedSpaceStation -= OnStation; ObjectInfoManager.OnCreatedSpaceStation += OnStation; }
        static void OnStation(ObjectInfo o) { Later(3, "new station"); }

        static void DestroyPre(ObjectInfo __instance)
        {
            try
            {
                if (!Enabled.Value || __instance == null || !__instance.SpaceStationConstructionFacility || __instance.parentObjectInfo == null) return;
                foreach (var od in OpenObjectives())
                    if (FromId(od) == __instance.id) waiting[od] = __instance.parentObjectInfo;
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Destroy check skipped: " + e.Message); }
        }

        // The player's unfinished objectives whose station is filled in by the game.
        static IEnumerable<CompanyObjectiveData> OpenObjectives()
        {
            var cm = MonoBehaviourSingleton<ContractManager>.Instance;
            var gm = MonoBehaviourSingleton<GameManager>.Instance;
            if (cm == null || gm == null || gm.Player == null || cm.ActiveContracts == null) yield break;
            foreach (var contract in cm.ActiveContracts)
            {
                CompanyContractData data;
                if (contract == null || contract.PerCompanyContractData == null || !contract.PerCompanyContractData.TryGetValue(gm.Player, out data) || data == null || data.ObjectivesDataList == null) continue;
                foreach (var od in data.ObjectivesDataList)
                    if (od != null && !od.IsComplete && od.Objective != null && od.Objective.fromID == Unset) yield return od;
            }
        }

        static void DestroyPost(ObjectInfo __instance)
        {
            try
            {
                if (__instance != null && __instance.SpaceStationConstructionFacility) Later(2, "station " + __instance.ObjectName + " destroyed");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Destroy hook skipped: " + e.Message); }
        }

        // Wait a few frames so the game finishes its own work (and its own refill) first.
        static void Later(int frames, string why)
        {
            if (inst != null) inst.StartCoroutine(Run(frames, why));
        }

        static System.Collections.IEnumerator Run(int frames, string why)
        {
            for (int i = 0; i < frames; i++) yield return null;
            try { Sweep(why); }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Check skipped: " + e.Message); }
        }

        static bool Alive(ObjectInfo o) { return o != null && !o.IsInGameDestroy; }

        static bool IsOwnStation(ObjectInfo o, Company c)
        {
            if (!Alive(o) || !o.SpaceStationConstructionFacility) return false;
            var f = o.CreateByFacility;
            return f != null && f.Company == c;
        }

        static string TypeId(ObjectInfo o)
        {
            var f = o.CreateByFacility;
            return f != null && f.facilityDescriptor != null ? f.facilityDescriptor.ID : null;
        }

        static void Sweep(string why)
        {
            if (!Enabled.Value) return;
            var cm = MonoBehaviourSingleton<ContractManager>.Instance;
            var gm = MonoBehaviourSingleton<GameManager>.Instance;
            var om = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            if (cm == null || gm == null || om == null || cm.ActiveContracts == null) return;
            var player = gm.Player;
            if (player == null) return;
            // Objectives of an earlier load, or finished since.
            var open = new HashSet<CompanyObjectiveData>(OpenObjectives());
            foreach (var od in waiting.Keys.Where(k => !open.Contains(k)).ToList()) waiting.Remove(od);
            var stations = om.allObjectInfos.Where(o => IsOwnStation(o, player)).ToList();

            foreach (var contract in cm.ActiveContracts.ToList())
            {
                CompanyContractData data;
                if (contract == null || contract.PerCompanyContractData == null || !contract.PerCompanyContractData.TryGetValue(player, out data) || data == null) continue;
                var list = data.ObjectivesDataList;
                if (list == null) continue;
                for (int i = 0; i < list.Count; i++)
                {
                    var od = list[i];
                    if (od == null || od.IsComplete) continue;
                    var obj = od.Objective;
                    if (obj == null || obj.fromID != Unset) continue;
                    try { Check(od, obj, contract, list, i, stations, om, why); }
                    catch (Exception e) { if (warned++ < 3) Log.LogWarning("Objective skipped: " + e.Message); }
                }
            }
        }

        static void Check(CompanyObjectiveData od, Objective obj, Contract contract, List<CompanyObjectiveData> list, int index,
                          List<ObjectInfo> stations, ObjectInfoManager om, string why)
        {
            int cur = FromId(od);
            ObjectInfo body;
            string oldName;
            if (cur == Unset)
            {
                // Only objectives this plugin reset earlier; never fill one the contract has not reached yet.
                if (!waiting.TryGetValue(od, out body)) return;
                oldName = "(waiting)";
            }
            else
            {
                var old = om.GetByID(cur);
                if (Alive(old)) { waiting.Remove(od); return; }
                body = old != null ? old.parentObjectInfo : null;
                // Station ids are body id + 11000 + 1000 * n, so the body is recoverable from the id alone.
                if (body == null && cur >= 11000) body = om.GetByID(cur % 1000);
                oldName = old != null ? old.ObjectName + " [" + cur + "]" : "id " + cur;
            }

            string wantType = obj.fromIDUseTranslateBeforeBuild;
            var here = stations.Where(s => body != null && s.parentObjectInfo == body).ToList();
            var pick = here.FirstOrDefault(s => TypeId(s) == wantType)
                       ?? (AnyType.Value ? here.FirstOrDefault() : null);
            string label = ContractLabel(contract) + " objective " + (index + 1) + " (" + obj.objectiveType + ")";

            if (pick == null)
            {
                if (cur == Unset) return;
                FromId(od) = Unset;
                if (body != null) waiting[od] = body;
                Progress(od);
                Log.LogWarning(label + ": station " + oldName + " is gone and no station of yours is at " +
                               (body != null ? body.ObjectName : "that body") + "; back to 'build a station' (" + why + ")");
                return;
            }

            FromId(od) = pick.id;
            waiting.Remove(od);
            Progress(od);
            Log.LogWarning(label + ": station " + oldName + " is gone; now " + pick.ObjectName + " [" + pick.id + "] (" + why + ")");

            // Possession objectives are re-checked by the game on its own timer. A build-facility objective
            // only counts new builds, so count what the new station already has, if the contract has reached it.
            if (obj.objectiveType == EObjectiveType.BuildFacility && mBuildCheck != null && list.Take(index).All(x => x == null || x.IsComplete))
                mBuildCheck.Invoke(od, new object[] { pick });
        }

        static void Progress(CompanyObjectiveData od)
        {
            try { var a = fOnProgress != null ? fOnProgress.GetValue(od) as Action<CompanyObjectiveData> : null; if (a != null) a(od); }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("UI refresh skipped: " + e.Message); }
        }

        static string ContractLabel(Contract c)
        {
            try { var d = c.ContractDefinition; if (d != null) return "Contract " + d.ID; } catch { }
            return "Contract";
        }
    }
}
