// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Depletion Time Fix (part of the Bug Fixes bundle).
// Game bug: "will be depleted in N months" and the used-per-day number in a resource's tooltip jump around although
// nothing changes. The game's daily tick is not always one day long. Farms and mines make exactly one day's worth per
// tick, but people eat and power plants burn by the real length of the tick, and the day's total is then shown as if
// every tick were one day (ObjectInfo.OnEachDayUpdateStorageAndDepositsBalance overwrites the length with 1). Where
// farms nearly cover what people eat, the time left swings by many months.
// Fix: what people and power plants use (and the water people give back) is counted per full day in those numbers.
// Only the shown rates change, never the stock itself or what is really used.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;

namespace DepletionTimeFix
{
    [BepInPlugin("com.grimacester.solarexpanse.depletiontimefix", "Depletion Time Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.depletiontimefix";
        internal static ManualLogSource Log;
        static bool started;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Show steady per-day use and time left for supplies and power plant fuel.").Value)
            { Log.LogInfo("Depletion Time Fix disabled in config"); return; }
            Log.LogInfo("Depletion Time Fix active: " + Rates.Install(new Harmony(HarmonyId)) + "/3 hooks");
        }
    }

    internal static class Rates
    {
        // What a row had counted in and out this tick before the patched method ran.
        internal struct Before { public double[] In, Out; }

        static AccessTools.FieldRef<RowResourcesData, double> accIn, accOut;
        static int errors, reports;

        internal static int Install(Harmony h)
        {
            int n = 0;
            try
            {
                accIn = AccessTools.FieldRefAccess<RowResourcesData, double>("accInTake");
                accOut = AccessTools.FieldRefAccess<RowResourcesData, double>("accOutTake");
            }
            catch (Exception e) { Warn("counters not found (game updated?)", e); return 0; }
            n += Hook(h, typeof(ObjectInfoData), "UpdateLifeSupport", nameof(PeoplePre), nameof(PeoplePost));
            n += Hook(h, typeof(EnergyProductionFacility), "ProductEnergy", nameof(PlantPre), nameof(PlantPost));
            n += Hook(h, typeof(EnergyProductionModule), "ProductEnergy", nameof(PlantPre), nameof(PlantPost));
            return n;
        }

        // First in, last out, so that what other mods add to the same method (Teddit's water recycling) is counted too.
        static int Hook(Harmony h, Type type, string method, string pre, string post)
        {
            try
            {
                h.Patch(AccessTools.DeclaredMethod(type, method, new[] { typeof(double) }),
                    prefix: new HarmonyMethod(typeof(Rates), pre) { priority = Priority.First },
                    postfix: new HarmonyMethod(typeof(Rates), post) { priority = Priority.Last });
                return 1;
            }
            catch (Exception e) { Warn(type.Name + "." + method + " not found (game updated?)", e); return 0; }
        }

        static void Warn(string where, Exception e) { if (errors++ < 5 && Plugin.Log != null) Plugin.Log.LogWarning(where + ": " + e.Message); }

        static void PeoplePre(ObjectInfoData __instance, double days, out Before __state)
        {
            __state = default(Before);
            try
            {
                if (days <= 0 || __instance.company == null || !__instance.company.IsPlayer) return;
                if (__instance.CrewResource == null || __instance.CrewResource.Value < 1) return;
                __state = Take(__instance.ListRowResourcesData);
            }
            catch (Exception e) { Warn("people", e); }
        }

        static void PeoplePost(ObjectInfoData __instance, double days, Before __state)
        {
            if (__state.In == null) return;
            try
            {
                PerDay(__instance.ListRowResourcesData, __state, days);
                if (reports < 3 && Math.Abs(days - 1) > 0.02)
                {
                    reports++;
                    Plugin.Log.LogInfo("Tick of " + days.ToString("0.00") + " days at " + __instance.ObjectInfo.ObjectName + " counted as one day");
                }
            }
            catch (Exception e) { Warn("people", e); }
        }

        static void PlantPre(Facility __instance, double days, out Before __state)
        {
            __state = default(Before);
            try
            {
                if (days <= 0 || __instance.Enabled <= 0) return;
                var plant = __instance.facilityDescriptor.energyProductionData;
                if (plant == null || plant.input == null || plant.input.Length == 0) return;
                __state = Take(__instance.ObjectInfoData.ListRowResourcesData);
            }
            catch (Exception e) { Warn("power plant", e); }
        }

        static void PlantPost(Facility __instance, double days, Before __state)
        {
            if (__state.In == null) return;
            try { PerDay(__instance.ObjectInfoData.ListRowResourcesData, __state, days); }
            catch (Exception e) { Warn("power plant", e); }
        }

        internal static Before Take(List<RowResourcesData> rows)
        {
            var b = new Before { In = new double[rows.Count], Out = new double[rows.Count] };
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] != null) { b.In[i] = accIn(rows[i]); b.Out[i] = accOut(rows[i]); }
            return b;
        }

        // What was added since Take() happened over "days"; count it as the amount for one full day.
        internal static void PerDay(List<RowResourcesData> rows, Before b, double days)
        {
            if (rows.Count != b.In.Length) return;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i] == null) continue;
                ref double a = ref accIn(rows[i]);
                if (a > b.In[i]) a = b.In[i] + (a - b.In[i]) / days;
                ref double o = ref accOut(rows[i]);
                if (o > b.Out[i]) o = b.Out[i] + (o - b.Out[i]) / days;
            }
        }
    }
}
