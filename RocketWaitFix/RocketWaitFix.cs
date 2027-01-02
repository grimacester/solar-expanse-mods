// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Rocket Wait Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// A reusable rocket has to wait before it can fly again. Loading a save while its last flight was still under way started that wait over.
// The save keeps the right launch date. But loading launches every flight again (Spacecraft.ChangeStage), and LaunchVehicle.AfterLaunch
// writes today as the rocket's launch date. A rocket that was ready long ago had to wait again too, if its ship was still flying.
// Now a flight that is only restarted by loading gives the rocket the date it really left.
// If the rocket has flown again since, the later launch counts.
// To remove: delete the plugin. Nothing of its own is stored in the save.
using System;
using BepInEx;
using BepInEx.Logging;
using CustomUpdate;
using HarmonyLib;
using Manager;

namespace RocketWaitFix
{
    [BepInPlugin("com.grimacester.solarexpanse.rocketwaitfix", "Rocket Wait Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.rocketwaitfix";
        static ManualLogSource log;
        static DateTime? left;   // while the game restarts a loaded flight: the day it really left
        static int said, warned;

        void Awake()
        {
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            if (!Config.Bind("General", "Enabled", true, "Loading a save doesn't make a reusable rocket wait again from the start. Off: as in the base game.").Value)
            { Logger.LogInfo("Rocket Wait Fix 1.0.0 disabled in config"); return; }
            log = Logger;
            var h = new Harmony(Id);
            try
            {
                h.Patch(AccessTools.DeclaredMethod(typeof(Spacecraft), "ChangeStage"), prefix: new HarmonyMethod(typeof(Plugin), nameof(StagePre)),
                    finalizer: new HarmonyMethod(typeof(Plugin), nameof(StageEnd)));
                h.Patch(AccessTools.DeclaredMethod(typeof(LaunchVehicle), "AfterLaunch"), prefix: new HarmonyMethod(typeof(Plugin), nameof(LaunchPre)),
                    postfix: new HarmonyMethod(typeof(Plugin), nameof(LaunchPost)));
                Logger.LogInfo("Rocket Wait Fix 1.0.0 active");
            }
            catch (Exception e) { h.UnpatchSelf(); Logger.LogError("Rocket Wait Fix not active: " + e); }
        }

        static void StagePre(Spacecraft __instance, int __0)
        {
            left = null;
            if (__0 != 3) return;   // 3: on its way
            try
            {
                var m = __instance.GetMissionInfo();
                if (m != null && m.loadingFromSaveAndLaunch) left = m.DateLaunch;
            }
            catch (Exception e) { Warn(e); }
        }

        static void StageEnd() { left = null; }

        static void LaunchPre(LaunchVehicle __instance, out DateTime? __state) { __state = __instance.launchTime; }

        static void LaunchPost(LaunchVehicle __instance, DateTime? __state)
        {
            if (left == null || __instance.launchVehicleType.reusability <= 0) return;   // single-use rockets are gone and have no wait
            try
            {
                DateTime now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime, day = left.Value;
                if (__state != null && __state.Value > day) day = __state.Value;
                if (day >= now) return;
                __instance.launchTime = day;
                if (said++ < 20) log.LogInfo("Loaded flight: rocket " + __instance.ID + " left on " + day.ToString("yyyy-MM-dd") + ", its wait goes on from there");
            }
            catch (Exception e) { Warn(e); }
        }

        static void Warn(Exception e) { if (warned++ < 3) log.LogWarning("Rocket Wait Fix: " + e.Message); }
    }
}
