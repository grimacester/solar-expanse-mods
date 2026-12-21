// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Year Tick Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Game bug: TimeController.SetupFutureReferenceTimestamps runs on every save load and sets the next yearly event to
// "now + 1 year" and the next monthly event to "now + 1 month" (they are not saved). Yearly population growth
// (ObjectInfoData.OnEachYearPopulationGrowth) and the yearly autosave therefore only happen after a full game year
// without reloading; shorter sessions never grow any colony.
// Fix: after the timestamps are set, the yearly event falls on the next 1 January and the monthly one on the 1st of
// next month, so they keep their calendar dates however often you reload.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Manager;

namespace YearTickFix
{
    [BepInPlugin("com.grimacester.solarexpanse.yeartickfix", "Year Tick Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.yeartickfix";
        static ManualLogSource Log;
        static bool started, monthly;
        static AccessTools.FieldRef<TimeController, DateTime> fYear, fMonth;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("Fix", "CalendarYearTick", true,
                "Yearly events (population growth, yearly autosave) happen every 1 January, not one full game year after the last load.").Value)
            { Log.LogInfo("Year Tick Fix 1.0.0 disabled in config"); return; }
            monthly = Config.Bind("Fix", "CalendarMonthTick", true,
                "Monthly events happen on the 1st of each month, not one month after the last load.").Value;
            try
            {
                fYear = AccessTools.FieldRefAccess<TimeController, DateTime>("nextYear");
                fMonth = AccessTools.FieldRefAccess<TimeController, DateTime>("nextMonth");
                new Harmony(HarmonyId).Patch(AccessTools.Method(typeof(TimeController), "SetupFutureReferenceTimestamps"),
                    postfix: new HarmonyMethod(typeof(Plugin), nameof(SetupPost)));
                Log.LogInfo("Year Tick Fix 1.0.0 active: yearly events on 1 January" + (monthly ? ", monthly on the 1st" : ""));
            }
            catch (Exception e) { Log.LogError("Year Tick Fix hook failed: " + e.Message); }
        }

        static void SetupPost(TimeController __instance)
        {
            try
            {
                DateTime now = __instance.CurrentTime;
                var y = new DateTime(now.Year, 1, 1).AddYears(1);
                fYear(__instance) = y;
                DateTime m = fMonth(__instance);
                if (monthly) { m = new DateTime(now.Year, now.Month, 1).AddMonths(1); fMonth(__instance) = m; }
                if (logs++ < 5) Log.LogInfo("Game date " + now.ToString("yyyy-MM-dd") + ": next yearly event " + y.ToString("yyyy-MM-dd") + ", next monthly event " + m.ToString("yyyy-MM-dd"));
            }
            catch (Exception e) { if (logs++ < 5) Log.LogWarning("Year Tick Fix: " + e.Message); }
        }
    }
}
