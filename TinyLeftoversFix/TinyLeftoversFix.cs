// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Tiny Leftovers Fix (part of the Bug Fixes bundle).
// Game flaw: stock is a fractional number, and fractions of a few kilograms stay behind when it is used or shipped.
// The game only treats practically zero as empty, so a body keeps showing "<0.01 t" of a resource for good.
// Fix: every 10 days of game time, stock of the player below 0.01 t is set to zero if it just lies there: the same
// amount as 10 days before, and nothing came in or went out on the last day. A slow mine or a factory living from hand
// to mouth changes its stock every day, so it is left alone. Only stored materials: never deposits, people or energy,
// and never other companies.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;

namespace TinyLeftoversFix
{
    [BepInPlugin("com.grimacester.solarexpanse.tinyleftoversfix", "Tiny Leftovers Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.tinyleftoversfix";
        const double EveryDays = 10;
        static ManualLogSource Log;
        static bool started;
        static ConfigEntry<double> limit;

        static Dictionary<RowResourcesData, double> seen = new Dictionary<RowResourcesData, double>();
        static DateTime last = DateTime.MinValue;
        static int logs, errors;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool on = Config.Bind("General", "Enabled", true, "Remove tiny leftovers of stored resources that nothing uses or adds to.").Value;
            limit = Config.Bind("General", "BelowTonnes", 0.01, new ConfigDescription("Stock below this many tonnes counts as a leftover.", new AcceptableValueRange<double>(0, 1)));
            if (!on) { Log.LogInfo("Tiny Leftovers Fix disabled in config"); return; }
            try
            {
                new Harmony(HarmonyId).Patch(AccessTools.Method(typeof(ObjectInfoManager), "OnEachDayUpdate", new[] { typeof(double) }),
                    postfix: new HarmonyMethod(typeof(Plugin), nameof(DayPost)));
                Log.LogInfo("Tiny Leftovers Fix active: idle stock below " + limit.Value + " t is removed");
            }
            catch (Exception e) { Log.LogError("Tiny Leftovers Fix hook failed (game updated?): " + e.Message); }
        }

        static void DayPost(ObjectInfoManager __instance)
        {
            try
            {
                DateTime now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                double days = (now - last).TotalDays;
                if (days >= 0 && days < EveryDays) return;
                last = now;
                Sweep(__instance);
            }
            catch (Exception e) { if (errors++ < 5) Log.LogWarning("Tiny Leftovers Fix: " + e); }
        }

        // Rows belong to one loaded game, so after a load nothing matches and the 10 days start again.
        static void Sweep(ObjectInfoManager manager)
        {
            var next = new Dictionary<RowResourcesData, double>();
            foreach (ObjectInfo body in manager.allObjectInfos)
            {
                if (body == null || body.IsInGameDestroy || body.ObjectsInfoData == null) continue;
                foreach (ObjectInfoData data in body.ObjectsInfoData)
                {
                    if (data == null || data.company == null || !data.company.IsPlayer) continue;
                    string gone = null;
                    foreach (RowResourcesData row in data.ListRowResourcesData)
                    {
                        if (row == null || !(row.Value > 0 && row.Value < limit.Value)) continue;
                        ResourceDefinition rd = row.ResourcesType;
                        if (rd == null || rd.ResourceType != ResourceDefinition.EResourceType.Normal) continue;
                        double before;
                        if (row.InTake > 0 || row.OutTake > 0 || !seen.TryGetValue(row, out before) || before != row.Value) { next[row] = row.Value; continue; }
                        gone += (gone == null ? "" : ", ") + rd.ID + " " + row.Value.ToString("0.######");
                        row.Value = 0;
                    }
                    if (gone == null) continue;
                    data.refreshDisplayInfo = true;
                    data.InvokeResourcesChange2();
                    if (logs++ < 40) Log.LogInfo("Removed at " + body.ObjectName + " (t): " + gone);
                }
            }
            seen = next;
        }
    }
}
