// Cyclic Fastest Fix
// Cyclic routes set to FASTEST fly fast only on the leg you plan by hand. Every later leg is planned in the
// background, and the game's Fastest pick there is limited by the planner's "effective delta-v", which the
// background planner never updates (PlanMissionWindow.Update skips it for code planning). The value left
// over is tiny, so no fast cell qualifies and the leg falls back to the slow minimum-energy path
// (seen: Earth -> Titan orbit taking 6 years on a Fusion Large ship set to Fastest).
// This sets that delta-v before the background Fastest pick, the same way the planner does on screen,
// using the ship's full fuel tank. Hand planning is untouched.
// 1.1.0: solar sails on very short legs. The planner forces a minimum fuel load of 1 t (CalculateCostInFuel),
// and for a sail the fuel "need" it reports is whatever of that load is left after the leg. On a leg with
// almost no delta-v (a station to an asteroid captured around the same planet: the asteroid's gravity is ~0)
// nothing is burnt, so the sail "needs" 1 t but has no tank, and CheckSCNoLVFuelOk (unlike its sibling
// CheckMaxCapacityFuelOk) has no sail exemption: the background leg fails every time with WrongScNoLVFuelOk.
// For a ship with no fuel tank at all, the fuel need, leftover and fuel load are set to 0 after the game works
// them out, so the leg plans and no propellant is taken from the start's storage.
// 1.2.0: the background Fastest search tests every plot cell with the full launch check, which includes
// "is the cargo still in the start's storage". When two routes leave the same body on the same day, both pass
// the cargo check when they are queued, the first one launches and takes the stock, and every cell of the second
// then fails on cargo alone. The game finds no cell ("fail to find" in Player.log), falls back to its slow
// first pick and launches anyway (seen: CYC TITAN ORBIT-MARS H2O, 1,799 days instead of ~1 year). The search now
// runs with the game's own DontCheckRemoveResources switch on, so the trajectory is chosen on fuel, thrust and
// life support only; the switch is put back right after. A leg that hits this is logged.
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.PlanMissionElements.PMScheduleElements;

namespace CyclicFastestFix
{
    [BepInPlugin("com.grimacester.solarexpanse.cyclicfastestfix", "Cyclic Fastest Fix", "1.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> LogPicks;

        void Awake()
        {
            Log = Logger;
            LogPicks = Config.Bind("Debug", "LogPicks", true, "Log the delta-v used for the first background Fastest picks.");
            new Harmony("com.grimacester.solarexpanse.cyclicfastestfix").PatchAll();
            Log.LogInfo("Cyclic Fastest Fix 1.2.0 active (Fastest delta-v, tankless sail fuel, cargo race)");
        }
    }

    [HarmonyPatch(typeof(PMTabSchedule), "ButtonFastestClickButton")]
    static class FastestPatch
    {
        static readonly AccessTools.FieldRef<PMTabSchedule, PMPorkchop> fPork = AccessTools.FieldRefAccess<PMTabSchedule, PMPorkchop>("porkchop");
        static int logged;

        static void Prefix(PMTabSchedule __instance)
        {
            try
            {
                var w = __instance.PlanMissionWindow;
                if (w == null || !w.ForCode) return;   // on screen the game keeps it current itself
                var par = w.PMMissionParameter;
                var pork = fPork(__instance);
                if (par == null || par.SC == null || par.CargoAll == null || pork == null) return;
                var type = par.SC.GetTypeSpaceCraft();
                if (type == null || type.SolarSC) return;
                double ve = type.GetExhaustV(par.FlyCompany);
                double dry = (double)par.SC.GetMass() + par.CargoAll.CargoCurrent;
                double tank = type.GetFuelCapacity(par.FlyCompany);
                if (!(ve > 0) || !(dry > 0) || !(tank > 0)) return;
                int eff = (int)(ve * Math.Log((dry + tank) / dry));   // same formula as the planner window
                float old = pork.EffectiveDeltaVOld;
                if (eff <= old) return;
                pork.SetEffectiveDeltaV(eff);
                if (Plugin.LogPicks.Value && logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Background Fastest {0} -> {1}: delta-v limit {2:N0} -> {3:N0} (full tank {4:N0} t)",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, old, eff, tank));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Cyclic Fastest Fix skipped: " + e.Message); }
        }
    }

    // 1.2.0: background Fastest search picks the trajectory without the cargo-in-storage test (see header).
    [HarmonyPatch(typeof(PMTabSchedule), "ButtonFastestClickButton")]
    static class CargoRacePatch
    {
        static int logged;
        static readonly System.Reflection.MethodInfo mCargo = AccessTools.Method(typeof(PMMissionParameter), "CheckCanRemoveResourcesCargo");

        static void Prefix(PMTabSchedule __instance, out PMMissionParameter __state)
        {
            __state = null;
            try
            {
                var w = __instance.PlanMissionWindow;
                if (w == null || !w.ForCode) return;
                var par = w.PMMissionParameter;
                if (par == null || !par.ForCyclicalMission || par.DontCheckRemoveResources) return;
                bool cargoThere = true;
                try { if (mCargo != null) cargoThere = (bool)mCargo.Invoke(par, null); } catch { }
                par.DontCheckRemoveResources = true;
                __state = par;
                if (!cargoThere && logged++ < 30)
                    Plugin.Log.LogWarning(string.Format("Background Fastest {0} -> {1}: the cargo is no longer all in the start's storage (another leg took it); trajectory picked without that check, as the game launches this leg anyway",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Cargo race fix skipped: " + e.Message); }
        }

        static void Finalizer(PMMissionParameter __state)
        {
            try
            {
                if (__state == null) return;
                __state.DontCheckRemoveResources = false;
                if (Plugin.LogPicks.Value && logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Background Fastest {0} -> {1}: {2:N0} days",
                        __state.Start == null ? "?" : __state.Start.ObjectName, __state.Target == null ? "?" : __state.Target.ObjectName,
                        (__state.Arrival - __state.DepartureTimeDate).TotalDays));
            }
            catch { }
        }
    }

    // SetFuelNeed(fuelNeed, minFuelCost, leftOverFuel, flightCost, fuelNeedToGetFuelToOrbit, costLv) is the one
    // place the planner stores its fuel result (FunctionCalculateFuel, ActiveTab, OnClickScheduleButton).
    [HarmonyPatch(typeof(PMMissionParameter), "SetFuelNeed")]
    static class TanklessSailPatch
    {
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fNeed = AccessTools.FieldRefAccess<PMMissionParameter, double>("fuelNeed");
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fLeft = AccessTools.FieldRefAccess<PMMissionParameter, double>("leftOverFuel");
        static int logged;

        static void Postfix(PMMissionParameter __instance)
        {
            try
            {
                var par = __instance;
                if (fNeed(par) <= 0 || par.SC == null) return;
                var type = par.SC.GetTypeSpaceCraft();
                if (type == null || !type.SolarSC) return;
                if (type.GetFuelCapacity(par.FlyCompany) > 0) return;   // only ships with no tank at all
                double was = fNeed(par);
                fNeed(par) = 0;
                fLeft(par) = 0;
                if (par.CargoAll != null && par.CargoAll.cargoFuel != null) par.CargoAll.cargoFuel.cargoMassPotencjal = 0;
                if (logged++ < 30)
                    Plugin.Log.LogInfo(string.Format("Sail {0} -> {1}: no fuel tank, fuel need {2:0.##} t set to 0",
                        par.Start == null ? "?" : par.Start.ObjectName, par.Target == null ? "?" : par.Target.ObjectName, was));
            }
            catch (Exception e) { if (logged++ < 30) Plugin.Log.LogWarning("Tankless sail fix skipped: " + e.Message); }
        }
    }
}
