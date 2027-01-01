// Realistic Climate - habitability: the base game's planet-wide magnetosphere generators, retired.
// * Old generators already built (new games starting in a later epoch, old saves) are swapped for Settlement Magnetic
//   Shields, one for one, the first time each body's climate updates.
// * The Mars contract "Artificial Magnetosphere for Mars" asked to build a generator (no longer buildable) and to push
//   the game's fixed Radiation value below 6 (only the generators did that). Now it asks for Settlement Magnetic Shields,
//   and the radiation step completes once your shields cover your whole colony on that body.
using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Data.ScriptableObject;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;
using UnityEngine;

namespace HabitabilityRework
{
    static partial class Hab
    {
        static readonly HashSet<string> OldMagnets = new HashSet<string> { "build_terraform_magnet", "build_terraform_space_magnet" };
        const string FacShield = "build_hab_settlement_shield";
        static MyIDScriptableObject shieldDesc;
        static bool contractsFixed;
        static readonly HashSet<ObjectInfo> swappedBodies = new HashSet<ObjectInfo>();

        internal static void PatchLegacy(Harmony h, ref int ok)
        {
            try
            {
                var t = AccessTools.TypeByName("Game.ContractsObjectives.CompanyObjectiveData");
                h.Patch(AccessTools.Method(t, "CheckHabitabilityParameter", new[] { typeof(double) }),
                    prefix: new HarmonyMethod(typeof(Hab), "RadiationObjectivePrefix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability contract hook failed: " + e); }
        }

        static MyIDScriptableObject ShieldDescriptor()
        {
            if (shieldDesc != null) return shieldDesc;
            var all = AllScriptableObjectManager.Instance != null ? AllScriptableObjectManager.Instance.AllMyIDScriptableObjects : null;
            if (all != null) foreach (var so in all) if (so != null && so.ID == FacShield) { shieldDesc = so; break; }
            return shieldDesc;
        }

        // The Mars magnetosphere contract asks for a few settlement shields instead of a planet-wide generator network, so it
        // pays 10 million instead of 800 million. Its other rewards (two follow-up contracts and a later start date) stay the game's own.
        const string ShieldContract = "contract_mars_terraform_magnet";
        const int ShieldPayout = 10000000;
        static void FixShieldPayout(object contract)
        {
            var def = contract as ContractDefinition;
            if (def == null || def.ID != ShieldContract || def.Rewards == null) return;
            foreach (var r in def.Rewards)
                if (r != null && r.rewardType == EReward.Money && r.amount > ShieldPayout)
                {
                    Plugin.Log.LogInfo("habitability: the Mars shield contract pays " + ShieldPayout / 1000000 + " million (was " + r.amount / 1000000 + ")");
                    r.amount = ShieldPayout;
                }
        }

        // Contract objectives that name an old generator now name the settlement shield (UI text and the build check follow).
        static void FixContracts()
        {
            if (contractsFixed) return;
            var shield = ShieldDescriptor();
            if (shield == null) return;
            contractsFixed = true;
            int n = 0;
            try
            {
                var all = AllScriptableObjectManager.Instance.AllContract;
                var list = Traverse.Create(all).Field("list").GetValue() as IEnumerable;
                if (list == null) return;
                foreach (var c in list)
                {
                    if (c == null) continue;
                    FixShieldPayout(c);
                    foreach (var field in new[] { "objectives", "helpObjectives" })
                    {
                        var objs = Traverse.Create(c).Field(field).GetValue() as IEnumerable;
                        if (objs == null) continue;
                        foreach (var ob in objs)
                        {
                            if (ob == null) continue;
                            var tr = Traverse.Create(ob);
                            var p = tr.Field("productItem").GetValue() as MyIDScriptableObject;
                            if (p != null && OldMagnets.Contains(p.ID)) { tr.Field("productItem").SetValue(shield); n++; }
                            var p2 = tr.Field("productItem2").GetValue() as MyIDScriptableObject;
                            if (p2 != null && OldMagnets.Contains(p2.ID)) { tr.Field("productItem2").SetValue(shield); n++; }
                            var arr = tr.Field("productItems").GetValue() as MyIDScriptableObject[];
                            if (arr != null) for (int i = 0; i < arr.Length; i++) if (arr[i] != null && OldMagnets.Contains(arr[i].ID)) { arr[i] = shield; n++; }
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("habitability: contract update skipped: " + e.Message); }
            Plugin.Log.LogInfo("habitability: " + n + " contract objective(s) now ask for Settlement Magnetic Shields");
        }

        // "Radiation below X" objectives: done once the company's shields cover its whole colony on that body.
        static bool RadiationObjectivePrefix(object __instance)
        {
            try
            {
                var tr = Traverse.Create(__instance);
                var ob = tr.Property("Objective").GetValue();
                if (ob == null) return true;
                var otr = Traverse.Create(ob);
                var ch = otr.Field("changeHabitabilityParametersObjectiveData").GetValue();
                if (ch == null || Convert.ToInt32(Traverse.Create(ch).Field("whatHabitabilityParameterToChange").GetValue()) != 5) return true;
                if (tr.Property("IsComplete").GetValue<bool>()) return false;
                int id = otr.Field("fromID").GetValue<int>();
                var o = ObjectInfoManager.Instance.GetByID(id);
                var company = tr.Property("company").GetValue() as Game.Company;
                var d = o != null && company != null ? o.GetObjectInfoData(company) : null;
                if (d == null) return !HabOn;
                Env e; var c = ColonyOf(d, out e);
                if (c.shields > 0 && c.coverage >= 0.999)
                {
                    Plugin.Log.LogInfo("habitability: radiation objective on " + SafeName(o) + " done: shields cover the colony");
                    tr.Method("MarkAsComplete").GetValue();
                    return false;
                }
                return !HabOn; // with our model the game's fixed Radiation value no longer means anything
            }
            catch (Exception e) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability: radiation objective left to the game: " + e.Message); return true; }
        }

        // Old generators on this body become settlement shields, one for one (every company).
        static void SwapOldMagnets(ObjectInfo o)
        {
            if (!Plugin.SwapOldMagnets.Value || swappedBodies.Contains(o)) return;
            var shield = ShieldDescriptor();
            if (shield == null) return;
            swappedBodies.Add(o);
            var datas = o.ObjectsInfoData;
            if (datas == null) return;
            foreach (var d in datas)
            {
                var facs = d != null ? oidFacilities(d) : null;
                if (facs == null) continue;
                foreach (var f in facs)
                {
                    if (f == null || f.facilityDescriptor == null || !OldMagnets.Contains(f.facilityDescriptor.ID ?? "")) continue;
                    string old = f.facilityDescriptor.ID;
                    var tr = Traverse.Create(f);
                    tr.Field("facilityDescriptor").SetValue(shield);
                    tr.Field("productionItemType").SetValue(shield);
                    tr.Field("idProductionItemType").SetValue(FacShield);
                    if (f.Quantity > 0) Plugin.Log.LogInfo("habitability: " + f.Quantity + " " + old + " on " + SafeName(o) + " (" + (d.company != null ? d.company.ToString() : "?") +
                                       ") swapped for settlement shields");
                }
            }
        }

        // From RememberOwner (each body's climate update)
        static void LegacyPass(ObjectInfo o)
        {
            FixContracts();
            try
            {
                SwapOldMagnets(o);
                // one of the two kinds stands in the orbit, which has no climate of its own
                if (o.ChildrensObjectInfo != null) foreach (var c in o.ChildrensObjectInfo) if (c != null && c.objectTypes == Data.EObjectTypes.Orbit) SwapOldMagnets(c);
            }
            catch (Exception e) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability: generator swap skipped: " + e.Message); }
        }
    }
}
