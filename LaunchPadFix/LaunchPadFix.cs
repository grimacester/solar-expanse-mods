// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Launch Pad Fix 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// The Launch Pad "reduces launch vehicle launch cost by 10%". The game also gives the 10% to launch buildings that burn fuel
// (Magnetic Launch Rails, Rotary Launcher): BonusController.GetBonusFromPlanet hands the launcher's type on, but
// FacilityBonus.GetBonus never looks at it. A rail or a rotary launcher doesn't use the pad.
// Now only launch vehicles get it. What counts as a launch building is the game's own mark (LaunchVehicleType.FakeForFacility),
// so launchers added by other mods are covered too.
// The planner's fuel number and the fuel really taken come from the same calculation (PMTabSchedule.CalculateCostStart), so they agree.
// 1.1.0: ships that take off without a rocket (from small moons and dwarf planets) get the 10% too; the game never gave it to them.
// They pay by the rocket equation (PMTabSchedule.CalculateCostInFuel): fuel for the speed of a low orbit. That speed is lowered just so
// far that exactly this fuel is 10% less, because the game uses it again when it works out what is left in the tank.
// At asteroids and comets the game charges no takeoff fuel at all, so there is nothing to reduce.
// For every company. Flights that are already planned may get the new amount when a save is loaded.
// To remove: delete the plugin. Nothing is stored in the save.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Data.ScriptableObject;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Windows;
using Manager;
using ScriptableObjectScripts;

namespace LaunchPadFix
{
    [BepInPlugin("com.grimacester.solarexpanse.launchpadfix", "Launch Pad Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.launchpadfix";

        static ManualLogSource log;
        static FieldInfo window;
        static int warned;

        void Awake()
        {
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            if (!Config.Bind("General", "Enabled", true, "The Launch Pad's 10% off the launch fuel is for launch vehicles only, not for launch buildings such as the Rotary Launcher. Off: as in the base game.").Value)
            { Logger.LogInfo("Launch Pad Fix 1.1.0 disabled in config"); return; }
            log = Logger;
            bool ships = Config.Bind("General", "ShipsWithoutRocket", true, "The Launch Pad also takes 10% off the takeoff fuel of ships that leave without a rocket. Off: as in the base game.").Value;
            try
            {
                var m = AccessTools.Method(typeof(BonusController), "GetBonusFromPlanet");
                if (m == null) { Logger.LogWarning("Launch Pad Fix: game code not found (game updated?); not active"); return; }
                new Harmony(Id).Patch(m, postfix: new HarmonyMethod(typeof(Plugin), nameof(FromPlanet)));
                Logger.LogInfo("Launch Pad Fix 1.1.0 active");
            }
            catch (Exception e) { Logger.LogError("Launch Pad Fix not active: " + e); }
            if (!ships) return;
            var h = new Harmony(Id + ".ships");
            try
            {
                window = AccessTools.Field(typeof(PMTabSchedule), "planMissionWindow");
                h.Patch(AccessTools.DeclaredMethod(typeof(PMTabSchedule), "CalculateCostInFuel"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(Takeoffs)));
                Logger.LogInfo("Launch Pad Fix: ships without a rocket included");
            }
            catch (Exception e) { h.UnpatchSelf(); Logger.LogError("Launch Pad Fix: ships without a rocket left as in the base game: " + e); }
        }

        // The result is a factor: 1 = no reduction.
        static void FromPlanet(EBonus __0, LaunchVehicleType __2, ref float __result)
        {
            if (__0 == EBonus.LaunchCost && __2 != null && __2.FakeForFacility) __result = 1f;
        }

        // The method takes a square root only for the speed of a low orbit around the start: three times, each for a takeoff without a rocket.
        static IEnumerable<CodeInstruction> Takeoffs(IEnumerable<CodeInstruction> code)
        {
            var root = AccessTools.Method(typeof(Math), nameof(Math.Sqrt));
            int n = 0;
            var l = new List<CodeInstruction>();
            foreach (var c in code)
            {
                l.Add(c);
                if (!c.Calls(root)) continue;
                n++;
                l.Add(new CodeInstruction(OpCodes.Ldarg_0));
                l.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Plugin), nameof(WithPad))));
            }
            if (n != 3) throw new Exception(n + " of 3 places found (game updated?)");
            return l;
        }

        // speed in m/s
        static double WithPad(double speed, PMTabSchedule tab)
        {
            try
            {
                var p = ((PlanMissionWindow)window.GetValue(tab)).PMMissionParameter;
                double part = p.FlyCompany.BonusController.GetBonusFromPlanet(EBonus.LaunchCost, p.StartData, null);
                if (part >= 1) return speed;
                double exhaust = 1000.0 * p.SC.GetTypeSpaceCraft().GetExhaustV(p.FlyCompany), b = MonoBehaviourSingleton<GameManager>.Instance.Economic.PowVariable;
                double less = exhaust * Math.Log(1 + part * (Math.Pow(b, speed / exhaust) - 1), b);
                return less >= 0 && less <= speed ? less : speed;   // also false for "not a number"
            }
            catch (Exception e) { if (warned++ < 3) log.LogWarning("Launch Pad Fix: " + e.Message); return speed; }
        }
    }
}
