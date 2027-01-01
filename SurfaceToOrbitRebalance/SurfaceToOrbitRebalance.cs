// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Surface to Orbit Rebalance 1.2.0 - BepInEx 5 plugin for Solar Expanse.
// The Rotary Launcher whirls its payload up to thousands of g, yet it lifts finished modules as gladly as steel plates,
// so the early rockets have little left to do.
// Now the Rotary Launcher takes loose goods only: no modules. (The base game already refuses people on it, and modules on the
// Magnetic Catapult.) Every other launch building and every rocket is untouched.
// The rule sits in the same check as the base game's "no people" rule (PMMissionParameter.CheckLV), so the planner, routes and
// background flights all follow it, and the launcher page says why. Flights that are already planned still go.
// A route that sends modules up with a Rotary Launcher stops planning new flights until it gets another launcher.
// Rockets and launch buildings show their fuel per ton to orbit (Texts.cs).
// Hydrogen rockets burn less, and a tech halves the time between flights (Rockets.cs).
// To remove: delete the plugin. Nothing is stored in the save.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using CustomUpdate;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.PlanMissionElements;

namespace SurfaceToOrbitRebalance
{
    [BepInPlugin("com.grimacester.solarexpanse.surfacetoorbitrebalance", "Surface to Orbit Rebalance", "1.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.surfacetoorbitrebalance";
        const string Rotary = "id_LV_launch_spin_Fake";
        const string Why = "Modules cannot be launched to space with this launch facility"; // worded like the game's line about people

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> NoModules, FuelPerTon, HydrogenFuel;
        static AccessTools.FieldRef<PMMissionParameter, ILaunchVehicleInfo> lvOf;
        static AccessTools.FieldRef<PMMissionParameter, CargoAll> cargoOf;
        static AccessTools.FieldRef<PMMissionParameter, bool> noPeople;
        static AccessTools.FieldRef<PMMissionParameter, bool> wayBack;
        // Missions whose last launcher check failed because of this rule.
        static readonly ConditionalWeakTable<PMMissionParameter, object> refused = new ConditionalWeakTable<PMMissionParameter, object>();
        static int warned, told;

        void Awake()
        {
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            NoModules = Config.Bind("Rotary Launcher", "NoModules", true, "The Rotary Launcher cannot lift modules, only loose goods. Off: as in the base game.");
            FuelPerTon = Config.Bind("Texts", "FuelPerTon", true, "Show the fuel per ton to orbit of rockets and launch buildings in their descriptions, the build menu and the tech tree. Takes effect at the next start.");
            HydrogenFuel = Config.Bind("Rockets", "HydrogenFuel", true, "Hydrogen rockets burn less launch fuel: Pelican half, Magpie and Teratorn a third less. Takes effect at the next start.");
            try
            {
                lvOf = AccessTools.FieldRefAccess<PMMissionParameter, ILaunchVehicleInfo>("lv");
                cargoOf = AccessTools.FieldRefAccess<PMMissionParameter, CargoAll>("cargoAll");
                noPeople = AccessTools.FieldRefAccess<PMMissionParameter, bool>("tabLvTooltip5");
                wayBack = AccessTools.FieldRefAccess<PMMissionParameter, bool>("checkLVBOn");
                var h = new Harmony(Id);
                h.Patch(AccessTools.Method(typeof(PMMissionParameter), "CheckLV"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCheckLV)) { priority = Priority.Last });
                // Only the explanation: the rule works without these two.
                Explain(h, typeof(PMTab), "ShowCustomToolTip", typeof(Plugin), nameof(LauncherPageText));
                Explain(h, typeof(PMTabSchedule), "GetTextToltip", typeof(Plugin), nameof(FlightText));
                Rockets.Init(h);
                Texts.Init(h);
                Logger.LogInfo("Surface to Orbit Rebalance 1.2.0 active");
            }
            catch (Exception e) { Logger.LogError("Surface to Orbit Rebalance not active (game updated?): " + e); }
        }

        internal static void Explain(Harmony h, Type t, string method, Type from, string postfix)
        {
            try { h.Patch(AccessTools.Method(t, method), postfix: new HarmonyMethod(from, postfix)); }
            catch (Exception e) { Log.LogWarning(t.Name + "." + method + " not found (game updated?), that text is missing: " + e.Message); }
        }

        static void AfterCheckLV(PMMissionParameter __instance, ref bool __result)
        {
            try
            {
                refused.Remove(__instance);
                if (!NoModules.Value) return;
                var type = lvOf(__instance)?.GetLaunchVehicleType();
                if (type == null || type.ID != Rotary) return;
                // A route's modules stay aboard for the way back too, but the page for that launcher only knows the goods picked for it.
                if (!Modules(cargoOf(__instance)) && !(wayBack(__instance) && Modules(__instance.CycleMissionsDataData?.CargoAllStart))) return;
                __result = false;
                refused.Add(__instance, null);
                if (told++ == 0) Log.LogInfo("Rotary Launcher refused for a flight with modules");
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Launcher check skipped: " + e); }
        }

        // The lists the game adds up as the load to lift (CargoAll.CargoCurrent). On a gravity assist some goods only come aboard on the way.
        static bool Modules(CargoAll c)
        {
            return c != null && (Any(c.listCargo, false) || Any(c.listCargoToOrbit, false) || Any(c.listCargoGravityAssists, true));
        }

        static bool Any(List<Cargo> list, bool pickups)
        {
            if (list != null)
                foreach (var c in list)
                    if (c != null && c.resourceTypeType == EResourceTypeType.modules && c.moduleData != null && !(pickups && c.sendOnOrbitWhenAtoBtoC)) return true;
            return false;
        }

        static bool Refused(PMMissionParameter p) { return p != null && refused.TryGetValue(p, out _); }

        static void LauncherPageText(PMTab __instance, ref string __0, ref bool __result)
        {
            try
            {
                if (__result || !(__instance is PMTabSelectLV)) return;
                var p = __instance.PlanMissionWindow?.PMMissionParameter;
                if (!Refused(p) || noPeople(p)) return; // people aboard as well: the game's own line first
                __0 = Why;
                __result = true;
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Launcher page text skipped: " + e); }
        }

        static void FlightText(PMMissionParameter __0, ref string __result)
        {
            if (Refused(__0)) __result = string.IsNullOrEmpty(__result) ? Why : __result + Environment.NewLine + Why;
        }
    }
}
