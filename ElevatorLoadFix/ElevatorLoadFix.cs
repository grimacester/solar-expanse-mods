// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Elevator Load Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (moved out of Impact Materials 1.2.3-1.4.1).
// Game bug: FacilityBonus.OnLoadState calls SpaceElevatorPrefab3dViewAfterBuild on every save load, which runs
// orbitData.SendAllItems(counterweightData): the counterweight asteroid's whole stock is sent to the planet's low orbit
// again each time, so free resources pile up in orbit around every planet with an elevator.
// Fix: SendAllItems does nothing while OnLoadState runs. The first send, when the elevator is built, still happens.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.ObjectInfoDataScripts;

namespace ElevatorLoadFix
{
    [BepInPlugin("com.grimacester.solarexpanse.elevatorloadfix", "Elevator Load Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.elevatorloadfix";
        static ManualLogSource Log;
        static bool started, inLoad;
        static int skips;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("Fix", "NoElevatorCargoOnLoad", true,
                "Stop each space elevator sending its counterweight asteroid's cargo to the planet's orbit again on every save load (free resources). The first send, when the elevator is built, still happens.").Value)
            { Log.LogInfo("Elevator Load Fix 1.0.0 disabled in config"); return; }
            try
            {
                var h = new Harmony(HarmonyId);
                h.Patch(AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "OnLoadState"),
                    prefix: new HarmonyMethod(typeof(Plugin), nameof(LoadPre)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(LoadFin)));
                h.Patch(AccessTools.Method(typeof(ObjectInfoData), "SendAllItems"), prefix: new HarmonyMethod(typeof(Plugin), nameof(SendPre)));
                Log.LogInfo("Elevator Load Fix 1.0.0 active: 2 hooks");
            }
            catch (Exception e) { Log.LogError("Elevator Load Fix hooks failed: " + e.Message); }
        }

        static void LoadPre() { inLoad = true; }
        static Exception LoadFin(Exception __exception) { inLoad = false; return __exception; }
        static bool SendPre(ObjectInfoData __instance, ObjectInfoData __0)
        {
            if (!inLoad) return true;
            if (skips++ < 20) Log.LogInfo("Counterweight " + (__0 != null && __0.ObjectInfo != null ? __0.ObjectInfo.ObjectName : "?") + " did not resend its cargo to "
                + (__instance != null && __instance.ObjectInfo != null ? __instance.ObjectInfo.ObjectName : "?") + " (already sent when the elevator was built)");
            return false;
        }
    }
}
