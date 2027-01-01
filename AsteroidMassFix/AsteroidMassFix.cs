// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Asteroid Mass Fix
// Moving an entire asteroid ("Cargo: entire asteroid") was far cheaper than carrying a fraction of it as cargo.
// In the game's fuel mass (PMMissionParameter.GetMassToCalculateFuel):
//  - only ONE spacecraft's mass is counted, however many ships fly (cargo missions count all of them);
//  - the asteroid itself counts as (real mass)^(1/n) (ObjectInfo.MassToCalculateFuel), a few thousand tonnes
//    at most, regardless of what it holds.
// This counts every ship, and replaces the asteroid term with the total of its resource deposits, so a push
// costs what moving that much material costs. Resources stored on it are still counted by the game.
// The planner's cargo box shows the mass being pushed. Interstellar missions are left to the game.
// 1.4.0: spawned asteroids get a mass and size from their deposit total, class and random junk rock, so the
// pusher (Atlas) count follows what the rock holds instead of a dice roll (RealisticMass.cs, cfg PushMass).
using System;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UIPlanMissionElements;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Windows;

namespace AsteroidMassFix
{
    [BepInPlugin("com.grimacester.solarexpanse.asteroidmassfix", "Asteroid Mass Fix", "1.6.3")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> CountAllShips, LogMasses;
        internal static ConfigEntry<string> RockMass;
        internal static ConfigEntry<double> Multiplier, FuelPushScale;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Realistic fuel, mass and size for whole-asteroid pushes, and the crash limit. false = the game's own rules for all of it. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Asteroid Mass Fix is switched off in its config"); return; }
            CountAllShips = Config.Bind("Fix", "CountAllShips", true,
                "Count the dry mass of every ship pushing the asteroid (the game counts only one).");
            RockMass = Config.Bind("Fix", "AsteroidMass", "Realistic", new ConfigDescription(
                "What the asteroid itself weighs for fuel: Realistic = from its real mass, with pushers throwing local rock as extra reaction mass (default); Deposits = total of its resource deposits; Game = the game's value.",
                new AcceptableValueList<string>("Realistic", "Deposits", "Game")));
            Multiplier = Config.Bind("Fix", "Multiplier", 1.0, "Scales the asteroid mass for fuel (Realistic and Deposits modes). 0.5 = half as heavy.");
            FuelPushScale = Config.Bind("Fix", "FuelPushScale", 0.943, "Realistic mode: fuel weight (t) = this x cube root of the real mass (kg). 0.943 = about 20% more fuel than the deposit total for an average rock.");
            LogMasses = Config.Bind("Debug", "LogMasses", true, "Log the asteroid masses used (at most every few seconds).");
            RealisticMass.Bind(Config);
            ImpactLimit.Bind(Config);
            RealisticMass.LoadStore();
            new Harmony("com.grimacester.solarexpanse.asteroidmassfix").PatchAll();
            Log.LogInfo("Asteroid Mass Fix active: all ships " + CountAllShips.Value + ", asteroid mass " + RockMass.Value + " x" + Multiplier.Value + "; push mass " + RealisticMass.Model.Value + "; crash limit " + (ImpactLimit.Enabled.Value ? ImpactLimit.MaxKg.Value.ToString("0.00E+0") + " kg (techs x" + ImpactLimit.DeorbitFactor.Value + ", " + ImpactLimit.RocheKg.Value.ToString("0.0E+0") + " kg)" : "off"));
        }

        float nextTick;
        static int tickWarned;
        void Update()
        {
            if (UnityEngine.Time.realtimeSinceStartup < nextTick) return;
            nextTick = UnityEngine.Time.realtimeSinceStartup + 5f;
            try { RealisticMass.Tick(); }
            catch (Exception e) { if (tickWarned++ < 3) Log.LogWarning("Push mass tick failed: " + e); }
        }

        internal static double Deposits(ObjectInfo ast)
        {
            double sum = 0;
            var rows = ast == null ? null : ast.ListRowResourcesData;
            if (rows != null) foreach (var d in rows) if (d != null && d.Value > 0) sum += d.Value;
            return sum;
        }

        internal static string Fmt(double t)
        {
            if (t >= 1e6) return (t / 1e6).ToString("0.##") + " MT";
            if (t >= 1e3) return (t / 1e3).ToString("0.#") + " KT";
            return t.ToString("0") + " T";
        }
    }

    [HarmonyPatch(typeof(PMMissionParameter), "GetMassToCalculateFuel")]
    static class MassPatch
    {
        static readonly AccessTools.FieldRef<PMMissionParameter, CargoAll> fCargo =
            AccessTools.FieldRefAccess<PMMissionParameter, CargoAll>("cargoAll");
        static readonly AccessTools.FieldRef<PMMissionParameter, bool> fInterstellar =
            AccessTools.FieldRefAccess<PMMissionParameter, bool>("interstellarMission");
        static DateTime lastLog = DateTime.MinValue;

        static void Postfix(PMMissionParameter __instance, ref double __result)
        {
            try
            {
                var cargo = fCargo(__instance);
                if (cargo == null || !cargo.entireAsteroid || fInterstellar(__instance)) return;
                var sc = __instance.SC; var data = __instance.StartData;
                ObjectInfo ast = data == null ? null : data.ObjectInfo;
                if (sc == null || ast == null) return;

                double before = __result, r = __result;
                int n = __instance.SCCount;
                if (Plugin.CountAllShips.Value && n > 1) r += (double)sc.GetMass() * (n - 1);
                RealisticMass.Ensure(ast);
                double gameRock = ast.MassToCalculateFuel, deposits = Plugin.Deposits(ast), newRock = gameRock;
                if (Plugin.RockMass.Value == "Realistic" && ast.Mass > 1)
                {
                    // Pushers throw local rock off the asteroid as extra reaction mass, so fuel moves far more than its
                    // own mass would in open space. Net effect: the rock weighs FuelPushScale x cube root of its real mass (kg).
                    newRock = Plugin.FuelPushScale.Value * Math.Pow(ast.Mass, 1.0 / 3.0) * Plugin.Multiplier.Value;
                    r += newRock - gameRock;
                    __result = Math.Max(r, 1);
                }
                else if (Plugin.RockMass.Value == "Deposits" && deposits > 0)
                {
                    newRock = deposits * Plugin.Multiplier.Value;
                    r += newRock - gameRock;
                    if (r > before) __result = r;
                }
                else if (r > before) __result = r;

                if (Plugin.LogMasses.Value && (DateTime.Now - lastLog).TotalSeconds > 3)
                {
                    lastLog = DateTime.Now;
                    var caller = new StackFrame(2, false).GetMethod();
                    Plugin.Log.LogInfo(string.Format(
                        "Entire asteroid {0}: deposits {1:N0} t, game asteroid mass {2:N0} t; ships {3} x {4:N0} t; fuel mass {5:N0} -> {6:N0} t (from {7})",
                        ast.ObjectName, deposits, gameRock, n, sc.GetMass(), before, __result, caller == null ? "?" : caller.DeclaringType.Name + "." + caller.Name));
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Asteroid Mass Fix skipped: " + e.Message); }
        }
    }

    // Shows the mass being pushed in the planner's "ENTIRE ASTEROID" cargo box.
    [HarmonyPatch(typeof(ResourcesList), "UpdateTextActiveEntireAsteroid")]
    static class CargoBoxPatch
    {
        static readonly AccessTools.FieldRef<ResourcesList, CargoAll> fCargos = AccessTools.FieldRefAccess<ResourcesList, CargoAll>("cargos");
        static readonly AccessTools.FieldRef<ResourcesList, ObjectInfo> fStart = AccessTools.FieldRefAccess<ResourcesList, ObjectInfo>("start");
        static readonly AccessTools.FieldRef<ResourcesList, PMTabCargo> fTab = AccessTools.FieldRefAccess<ResourcesList, PMTabCargo>("tabCargo");
        static readonly AccessTools.FieldRef<ResourcesList, TMPro.TextMeshProUGUI> fNoCargo = AccessTools.FieldRefAccess<ResourcesList, TMPro.TextMeshProUGUI>("noCargo");
        static readonly AccessTools.FieldRef<ResourcesList, TMPro.TextMeshProUGUI> fDrag = AccessTools.FieldRefAccess<ResourcesList, TMPro.TextMeshProUGUI>("dragDropText");
        static readonly AccessTools.FieldRef<PMTab, PlanMissionWindow> fWindow = AccessTools.FieldRefAccess<PMTab, PlanMissionWindow>("planMissionWindow");

        static void Postfix(ResourcesList __instance)
        {
            try
            {
                var cargo = fCargos(__instance); if (cargo == null || !cargo.entireAsteroid) return;
                var ast = fStart(__instance);
                string line = "Asteroid " + Plugin.Fmt(Plugin.Deposits(ast));
                var tab = fTab(__instance);
                var w = tab == null ? null : fWindow(tab);
                var p = w == null ? null : w.PMMissionParameter;
                if (p != null && p.SC != null && p.StartData != null)
                    line += ", total pushed " + Plugin.Fmt(p.GetMassToCalculateFuel());
                foreach (var t in new[] { fNoCargo(__instance), fDrag(__instance) })
                    if (t != null && t.text != null && !t.text.Contains("pushed") && !t.text.Contains("Asteroid "))
                        t.text = t.text + "\n<size=60%>" + line + "</size>";
            }
            catch (Exception e) { Plugin.Log.LogWarning("Asteroid Mass Fix cargo box skipped: " + e.Message); }
        }
    }
}
