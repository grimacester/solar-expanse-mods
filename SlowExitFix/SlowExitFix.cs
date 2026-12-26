// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Slow Exit Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: after a long session the game hangs for 10 to 40 seconds when it is closed. The save is already written by then.
// Cause: every flight that finished during the session stays in the scene as a hidden object. When the scene is taken down,
// each of them asks for the flight manager to sign itself off. The manager is already gone, so the game searches every
// object in the scene for it, about 25 ms per flight, and finds nothing. Map labels and trajectory lines do the same.
// Fix: the first flight still searches; the others in the same frame skip it, as there is nothing to sign off from.
// Labels and trajectory lines skip it only after the game has been told to quit, because they have more to clean up otherwise.
// Saving is not touched: the game writes the exit save before it asks to quit, and nothing is skipped while the managers exist.
using System;
using BepInEx;
using BepInEx.Logging;
using Game.Info;
using Game.VisualizationScripts;
using HarmonyLib;
using Manager;
using UnityEngine;

namespace SlowExitFix
{
    [BepInPlugin("com.grimacester.solarexpanse.slowexitfix", "Slow Exit Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.slowexitfix";
        static ManualLogSource Log;
        static bool started, quitting;
        static int searchedFrame = -1;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "The game closes quickly after a long session instead of hanging. The save is not affected.").Value)
            { Log.LogInfo("Slow Exit Fix 1.0.0 disabled in config"); return; }
            Application.quitting += OnQuitting;
            var h = new Harmony(HarmonyId);
            int n = Hook(h, typeof(MissionInfo), nameof(FlightPrefix)) + Hook(h, typeof(LabelObject), nameof(MapPrefix)) + Hook(h, typeof(TrajectoryObject), nameof(MapPrefix));
            Log.LogInfo("Slow Exit Fix 1.0.0: " + n + "/3 hooks");
        }

        static int Hook(Harmony h, Type t, string prefix)
        {
            try { h.Patch(AccessTools.DeclaredMethod(t, "OnDestroy"), prefix: new HarmonyMethod(typeof(Plugin), prefix)); return 1; }
            catch (Exception e) { Log.LogError("Slow Exit Fix hook " + t.Name + " failed: " + e.Message); return 0; }
        }

        static void OnQuitting()
        {
            quitting = true;
            try
            {
                if (!MonoBehaviourSingleton<MissionInfoManager>.InstanceIsNull)
                    Log.LogInfo("Closing the game: " + MonoBehaviourSingleton<MissionInfoManager>.Instance.ListMissionInfo.Count + " flights to take down without searching for each");
            }
            catch { }
        }

        static bool FlightPrefix()
        {
            if (!MonoBehaviourSingleton<MissionInfoManager>.InstanceIsNull) return true;
            if (searchedFrame == Time.frameCount) return false;
            searchedFrame = Time.frameCount;
            return true;
        }

        static bool MapPrefix() => !(quitting && SerializedMonoBehaviourSingleton<LabelsManager>.InstanceIsNull);
    }
}
