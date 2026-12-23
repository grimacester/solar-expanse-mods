// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The Fusion for Earth contract. It is a copy of the game's fusion power contract with its own id, texts, goods and reward, so it
// behaves like any other contract. The game's delivery check looks at one place at a time, so this one counts everything the player
// holds on Earth and in its orbit, and takes the goods once all of them are there.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Data;
using Data.ScriptableObject;
using Game;
using Game.ContractsObjectives;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Language;
using Manager;
using ScriptableObjectScripts;

namespace EarthGov
{
    static class EarthQuest
    {
        internal const string Id = "earthgov_fusionforearth";
        const string Before = "contract_general_fusionpower";
        static readonly KeyValuePair<string, float>[] parts =
        {
            new KeyValuePair<string, float>("steel", 300), new KeyValuePair<string, float>("alloy", 550),
            new KeyValuePair<string, float>("chips", 300), new KeyValuePair<string, float>("hel3", 770),
        };
        static readonly Dictionary<string, string> texts = new Dictionary<string, string>
        {
            { Id + "_Title", "Fusion for Earth" },
            { Id + "_fluff", "You proved fusion works. Now bring it home. Earth still burns coal to keep its cities lit, and the planet is paying for it. Deliver the parts and the helium-3, and we will build the reactor." },
            { Id + "_fluffEnd", "Everything is here. EarthGov's engineers start on the reactor today, and it should be running in a little over three years. After that, the coal plants close one by one." },
            { Id + "_part", "Have {0} of {1} on Earth or in its orbit" },
            { Id + "_partb", "Have {0} of {1} on Earth or in its orbit" },
        };
        static ContractDefinition def;
        static readonly double[] seen = new double[4];

        internal static bool Text(string key, ref string result)
        {
            string t; if (!texts.TryGetValue(key, out t)) return false;
            result = t; return true;
        }

        // Before the save is read: the game matches saved contracts by id.
        internal static void Register()
        {
            if (!Plugin.Quest.Value) return;
            var all = AllScriptableObjectManager.Instance != null ? AllScriptableObjectManager.Instance.AllContract : null;
            if (all == null) return;
            def = all.List.FirstOrDefault(c => c != null && c.ID == Id);
            if (def != null) return;
            var model = all.List.FirstOrDefault(c => c != null && c.ID == Before);
            if (model == null) { Plugin.Log.LogWarning("the game has no " + Before + "; no Fusion for Earth contract"); return; }
            var d = UnityEngine.Object.Instantiate(model);
            d.name = Id;
            Field(d, "id", Id);
            Field(d, "overrideTranslation", "");
            Field(d, "rewards", new List<Reward> { new Reward { rewardType = EReward.Money, amount = 25000000 } });
            Field(d, "rewardsStartContract", new List<Reward>());
            Field(d, "helpObjectives", new List<Objective>());
            Field(d, "steamAchievements", null);
            Field(d, "isFinalContract", false);
            Field(d, "skipForAI", true);
            Field(d, "yearsToExpire", 0);
            d.isLocked = true; d.dateTimeStringStartEnable = false;
            var goals = new List<Objective>();
            foreach (var p in parts)
                goals.Add(new Objective
                {
                    ID = Id + "_part", objectiveType = EObjectiveType.Deliver, resourceTypeType = EResourceTypeType.resorces, fake = true, checkCompletedOnStart = false,
                    productItem = Economy.Res(Plan.P + p.Key), howMuch = p.Value, fromID = -1, toID = -1,
                });
            Field(d, "objectives", goals);
            ((List<ContractDefinition>)AccessTools.Field(all.GetType(), "list").GetValue(all)).Add(d);
            ((List<ContractDefinition>)AccessTools.Field(all.GetType(), "listNotEmpty").GetValue(all)).Add(d);
            AllScriptableObjectManager.Instance.AllMyIDScriptableObjects.Add(d);
            def = d;
        }

        static void Field(object o, string name, object value)
        {
            var f = AccessTools.Field(o.GetType(), name);
            if (f == null) throw new MissingFieldException(o.GetType().Name + "." + name);
            f.SetValue(o, value);
        }

        internal static void AfterLoad() { for (int i = 0; i < seen.Length; i++) seen[i] = -1; }

        internal static void Day()
        {
            if (def == null || !Plugin.Quest.Value) return;
            var cm = MonoBehaviourSingleton<ContractManager>.Instance; var me = MonoBehaviourSingleton<GameManager>.Instance.Player;
            if (cm == null || me == null || GameManager.SandboxMode) return;
            Contract c; bool fresh = false;
            cm.ContractsInstances.TryGetValue(def, out c);
            var state = c != null ? c.ContractStateForCompany(me) : ContractManager.EContractState.Available;
            if (state == ContractManager.EContractState.Available)
            {
                var fusion = cm.ContractsInstances.FirstOrDefault(x => x.Key != null && x.Key.ID == Before).Value;
                if (fusion == null || fusion.ContractStateForCompany(me) != ContractManager.EContractState.Completed) return;
                Plugin.Log.LogInfo("Fusion for Earth unlocked");
                cm.UpdateUnlock(me, Id);
                cm.ContractsInstances.TryGetValue(def, out c);
                fresh = true;
                if (c == null || c.ContractStateForCompany(me) != ContractManager.EContractState.Active) return;
                state = ContractManager.EContractState.Active;
            }
            if (state != ContractManager.EContractState.Active) return;
            var goals = c.PerCompanyContractData[me].ObjectivesDataList;
            if (goals == null || goals.Count != parts.Length || goals.All(g => g.IsComplete)) return;
            var places = Places(me);
            bool all = true;
            for (int i = 0; i < parts.Length; i++)
            {
                var rd = Economy.Res(Plan.P + parts[i].Key);
                double have = Math.Min(parts[i].Value, places.Sum(p => p.CheckResources(rd)));
                if (have < parts[i].Value) all = false;
                if ((int)have == (int)seen[i]) continue;
                seen[i] = have; goals[i].howMuchCurrent = have;
                try { var told = progress.GetValue(goals[i]) as Action<CompanyObjectiveData>; if (told != null) told(goals[i]); } catch (Exception e) { Plugin.Warn("contract progress", e); }
            }
            if (!all || fresh) return;            // the day it appears it only shows what is there
            for (int i = 0; i < parts.Length; i++)
            {
                var rd = Economy.Res(Plan.P + parts[i].Key); double left = parts[i].Value;
                foreach (var p in places)
                {
                    double take = Math.Min(left, p.CheckResources(rd));
                    if (take > 0 && p.RemoveResource(rd, take)) left -= take;
                    if (left <= 0) break;
                }
                if (parts[i].Key == "hel3") Economy.Data.AddResources(rd, parts[i].Value);       // the first five years of fuel; the rest is built in
            }
            Economy.Remember("reactor", Economy.Today);
            Economy.Count();
            Plugin.Log.LogInfo(Economy.Now.ToString("yyyy-MM-dd") + " Fusion for Earth delivered, reactor started");
            foreach (var g in goals.ToList()) if (!g.IsComplete) g.MarkAsComplete();
        }

        // The player's stores on Earth, in its low orbit and on stations around it; not on the Moon or on captured asteroids.
        static List<ObjectInfoData> Places(Company me)
        {
            var spots = new List<ObjectInfo> { Economy.Earth };
            Action<ObjectInfo> add = null;
            add = o =>
            {
                if (o == null || spots.Contains(o)) return;
                var t = o.GetObjectTypes();
                if (t != EObjectTypes.Orbit && t != EObjectTypes.Other) return;
                spots.Add(o);
                foreach (var k in o.ChildrensObjectInfo) add(k);
            };
            if (Economy.Earth.LowOrbitCustom != null) add(Economy.Earth.LowOrbitCustom.GetObjectInfo());
            foreach (var k in Economy.Earth.ChildrensObjectInfo) add(k);
            return spots.Select(o => o.GetObjectInfoData(me)).Where(x => x != null).ToList();
        }

        static readonly System.Reflection.FieldInfo progress = AccessTools.Field(typeof(CompanyObjectiveData), "OnProgress");
    }

    [HarmonyPatch(typeof(LEManager), "GetLocString")]
    static class TextPatch
    {
        static bool Prefix(string key, ref string result, ref bool __result)
        {
            if (key == null || !key.StartsWith(EarthQuest.Id, StringComparison.Ordinal) || !EarthQuest.Text(key, ref result)) return true;
            __result = true;
            return false;
        }
    }
}
