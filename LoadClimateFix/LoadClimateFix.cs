// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Load Climate Fix 1.1.2 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle and of Realistic Climate).
// Problem: loading a save changes the climate. Europa was saved at 18 C and came back at -53 C.
// Cause (build 0.26.12.2.15): ObjectInfo.AfterLoadState runs preWarmInitCalculationsPerObject (15) climate steps for every
// body, and each one really moves vapour, water and ice (HabitabilityParametersNew.UpdateDepositStates), a month's worth,
// while no game time passes. That settles a new game, but it also runs for every save. A body in balance does not change;
// one that is warming up or cooling down jumps 15 months ahead on every load.
// Fix: for a body whose climate has been running (the save holds its saturation pressures), work out temperature and
// pressure once from the saved air and water, and move nothing. The next monthly step goes on from there. The saved
// temperature is the starting point, because the game does not save temperatureWithAtmosphereOld.
// 1.1.0: worlds under 0.08 m/s2 (Mimas, Phobos, asteroids) get a real temperature instead of a fixed 0 or -130 C (SmallWorlds.cs).
// Bodies without a saved climate keep the game's own steps. 1.1.2: and so does every new game: its start is read like a save.
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using HarmonyLib;
using Manager;

namespace LoadClimateFix
{
    [BepInPlugin("com.grimacester.solarexpanse.loadclimatefix", "Load Climate Fix", "1.1.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.loadclimatefix";
        static ManualLogSource Log;
        static ConfigEntry<bool> enabledCfg;
        static bool started;
        static int errors, kept;
        static float logAt = -1f;
        static readonly AccessTools.FieldRef<ObjectInfo, bool> moves = AccessTools.FieldRefAccess<ObjectInfo, bool>("enableUpdateDepositStates");
        static readonly System.Reflection.MethodInfo mUpdate = AccessTools.Method(typeof(ObjectInfo), "UpdateAndSumUpHabitabilityParameters");

        // A new game goes through InitFromStartGameConfiguration, which calls the same loader a save uses.
        static bool newGame;
        static void NewPre() { newGame = true; }
        static void NewFin() { newGame = false; }

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            enabledCfg = Config.Bind("General", "Enabled", true, "Loading a save keeps every body's air, water and ice as saved. false = the game's own behaviour: about 15 months of rain, freezing and evaporation on every load.");
            bool small = SmallWorlds.Patch(new Harmony(HarmonyId), Log, Config.Bind("General", "SmallWorldTemperatures", true, "Moons and asteroids with very low gravity get a temperature from their distance to the star, their mirrors and their shades. false = the game's fixed 0 C (moons) or -130 C (asteroids)."));
            try
            {
                var m = AccessTools.Method(typeof(ObjectInfo), "Manager.ISaveStateDataProvider.AfterLoadState");
                if (m == null || mUpdate == null) { Log.LogError("Load Climate Fix: the game's load step was not found, nothing changed"); return; }
                new Harmony(HarmonyId).Patch(m, prefix: new HarmonyMethod(typeof(Plugin), nameof(Pre)) { priority = Priority.First }, finalizer: new HarmonyMethod(typeof(Plugin), nameof(Fin)));
                var start = AccessTools.Method(typeof(GameManager), "InitFromStartGameConfiguration");
                if (start == null) Log.LogWarning("Load Climate Fix: the start of a new game was not found; new games are treated like saves");
                else new Harmony(HarmonyId).Patch(start, prefix: new HarmonyMethod(typeof(Plugin), nameof(NewPre)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(NewFin)));
                Log.LogInfo("Load Climate Fix 1.1.2 active" + (enabledCfg.Value ? "" : ", switched off in config") + "; small world temperatures: " + small);
            }
            catch (Exception e) { Log.LogError("Load Climate Fix hook failed: " + e.Message); }
        }

        void Update()
        {
            if (logAt < 0 || UnityEngine.Time.realtimeSinceStartup < logAt) return;
            logAt = -1f;
            Log.LogInfo("Save loaded: air, water and ice of " + kept + " bodies kept as saved");
            kept = 0;
        }

        class State { public TerraformationConfig.HabitabilityClass cfg; public int steps; public bool moves; }

        static void Pre(ObjectInfo __instance, out State __state)
        {
            __state = null;
            if (!enabledCfg.Value) return;
            try
            {
                var hp = __instance.baseHabitabilityParameters;
                if (hp == null || hp.saturationPressureForBoilingOld == null || hp.saturationPressureForBoilingOld.Count == 0) return;
                var cfg = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability;
                double t = hp.temperature - cfg.temperature.minKelwin;
                if (newGame) return;
                if (double.IsNaN(t) || double.IsInfinity(t) || t < 2) return;
                if (!hp.temperatureWithAtmosphereOld.HasValue) hp.temperatureWithAtmosphereOld = t;
                mUpdate.Invoke(__instance, null);
                __state = new State { cfg = cfg, steps = cfg.preWarmInitCalculationsPerObject, moves = moves(__instance) };
                cfg.preWarmInitCalculationsPerObject = 0;
                moves(__instance) = false;
                kept++;
                logAt = UnityEngine.Time.realtimeSinceStartup + 3f;
            }
            catch (Exception e) { if (errors++ < 5) Log.LogError("Load Climate Fix left a body to the game: " + e); }
        }

        // Runs even if the game's step fails, so the game's settings always come back.
        static void Fin(ObjectInfo __instance, State __state)
        {
            if (__state == null) return;
            __state.cfg.preWarmInitCalculationsPerObject = __state.steps;
            moves(__instance) = __state.moves;
        }
    }
}
