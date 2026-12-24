// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Elevator Load Fix 1.1.0 - BepInEx 5 plugin for Solar Expanse (moved out of Impact Materials 1.2.3-1.4.1).
// Game bug: FacilityBonus.OnLoadState calls SpaceElevatorPrefab3dViewAfterBuild on every save load, which runs
// orbitData.SendAllItems(counterweightData): the counterweight asteroid's whole stock is sent to the planet's low orbit
// again each time, so free resources pile up in orbit around every planet with an elevator.
// Fix: SendAllItems does nothing while OnLoadState runs. The first send, when the elevator is built, still happens.
// 1.1.0, second game bug: an elevator hides its counterweight by making it undiscovered (SpaceElevatorPrefab3dViewAfterBuild),
// which puts it back on the observatories' list of asteroids to find. Once found again, its label is back on the map.
// Fix: a counterweight counts as "hidden from discovery" (the game's own flag), and an observatory already looking for one
// moves on. Scrapping the elevator ends that by itself: Scrap makes the asteroid discovered and clears SpaceElevatorConnection.
using System;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts;

namespace ElevatorLoadFix
{
    [BepInPlugin("com.grimacester.solarexpanse.elevatorloadfix", "Elevator Load Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.elevatorloadfix";
        static ManualLogSource Log;
        static bool started, inLoad;
        static int skips, moves;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool cargo = Config.Bind("Fix", "NoElevatorCargoOnLoad", true,
                "Stop each space elevator sending its counterweight asteroid's cargo to the planet's orbit again on every save load (free resources). The first send, when the elevator is built, still happens.").Value;
            bool hide = Config.Bind("Fix", "KeepCounterweightsHidden", true,
                "Stop observatories discovering a space elevator's counterweight asteroid again. The game hides it when the elevator is built, but its label came back on the map once an observatory found it again.").Value;
            if (!cargo && !hide) { Log.LogInfo("Elevator Load Fix 1.1.0 disabled in config"); return; }
            try
            {
                var h = new Harmony(HarmonyId);
                if (cargo)
                {
                    h.Patch(AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "OnLoadState"),
                        prefix: new HarmonyMethod(typeof(Plugin), nameof(LoadPre)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(LoadFin)));
                    h.Patch(AccessTools.Method(typeof(ObjectInfoData), "SendAllItems"), prefix: new HarmonyMethod(typeof(Plugin), nameof(SendPre)));
                }
                if (hide)
                {
                    h.Patch(AccessTools.PropertyGetter(typeof(ObjectInfo), "IsHideToDiscover"), postfix: new HarmonyMethod(typeof(Plugin), nameof(HidePost)));
                    h.Patch(AccessTools.Method(typeof(ObservatoryFacility), "OnObjectDiscovered"), prefix: new HarmonyMethod(typeof(Plugin), nameof(FoundPre)));
                }
                Log.LogInfo("Elevator Load Fix 1.1.0 active: cargo " + (cargo ? "on" : "off") + ", counterweights stay hidden " + (hide ? "on" : "off"));
            }
            catch (Exception e) { Log.LogError("Elevator Load Fix hooks failed: " + e.Message); }
        }

        static bool IsCounterweight(ObjectInfo o) { return o != null && o.IsUseInSpaceElevator && o.SpaceElevatorConnection != null; }

        static void HidePost(ObjectInfo __instance, ref bool __result) { if (!__result && IsCounterweight(__instance)) __result = true; }

        // An observatory that was already looking for a counterweight (picked before the elevator was finished, or saved so) takes the next asteroid.
        static readonly System.Reflection.MethodInfo mData = AccessTools.Method(typeof(ObservatoryFacility), "GetTargetObjectInfoDataForCompany");
        static readonly System.Reflection.MethodInfo mNext = AccessTools.Method(typeof(ObservatoryFacility), "FindNextObjectForDiscovery");
        static bool FoundPre(ObservatoryFacility __instance)
        {
            try
            {
                var d = mData.Invoke(__instance, null) as ObjectInfoData;
                if (d == null || d.ObjectInfo == null || d.ObjectInfo.IsInGameDestroy || !IsCounterweight(d.ObjectInfo)) return true;
                d.IsBeingCurrentlyDiscovered = false;
                if (moves++ < 20) Log.LogInfo(d.ObjectInfo.ObjectName + " is a space elevator counterweight; the observatory looks for another asteroid");
                mNext.Invoke(__instance, new object[] { false });
                return false;
            }
            catch (Exception e) { if (moves++ < 20) Log.LogWarning("Observatory check failed: " + e.Message); return true; }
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
