// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Rival Thinking Fix 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// Rival companies work out every decision in many small steps, and before each step they wait in CompanyBehaviour.MicroDelay.
// 1. That wait is one frame plus 10 ms of real time, in ONE line for all rivals together, whatever the game speed. At high speed
//    the plan for a single delivery takes months of game time, so the rivals barely act.
// 2. The line (Basic.UniTaskLock) passes its lock on to waiting steps that were cancelled. All of them are cancelled when a game is
//    left, and the line outlives the game: after loading another save, rivals could wait forever until the game was restarted.
// Now the waiting steps stand in our own line, and every game day lets the same number of them through, whatever the speed and the
// frame rate. A limit on the time per frame keeps the picture smooth; what does not fit waits for the next frame.
// While the game is paused steps come at the pace of the base game (after a load the rivals' plans are put back together in such steps),
// but they are taken off the next days, so pausing gives the rivals no head start.
// A step is never let through inside the call that asked for it, so nothing starts in the middle of loading a save.
// Without rivals nobody asks for a step, and nothing happens here.
// To remove: delete the plugin. Nothing is stored in the save.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using Manager;

namespace RivalThinkingFix
{
    [BepInPlugin("com.grimacester.solarexpanse.rivalthinkingfix", "Rival Thinking Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.rivalthinkingfix";

        struct Step { public UniTaskCompletionSource Done; public CancellationToken Cancel; }
        static readonly Queue<Step> line = new Queue<Step>();
        static readonly Stopwatch clock = new Stopwatch();
        static ConfigEntry<float> slice, perDay;
        static float last;
        static double credit;        // steps the rivals may still take; below zero: taken in advance during a pause
        static DateTime before;
        static bool fresh = true;

        void Awake()
        {
            enabled = false;
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            bool on = Config.Bind("General", "Enabled", true, "Rival companies get enough time to think at high game speed. Off: as in the base game.").Value;
            perDay = Config.Bind("General", "StepsPerGameDay", 300f, new ConfigDescription("How many small steps of thinking the rivals together get per game day, at every game speed. Higher: they decide faster.", new AcceptableValueRange<float>(10f, 1000f)));
            slice = Config.Bind("General", "LongestPerFrame", 4f, new ConfigDescription("The most time the rivals together may use in one frame, in milliseconds. Lower: smoother picture at high game speed, but they may not get all their steps.", new AcceptableValueRange<float>(0.5f, 20f)));
            if (!on) { Logger.LogInfo("Rival Thinking Fix 1.1.0 disabled in config"); return; }
            try
            {
                var m = AccessTools.Method(AccessTools.TypeByName("AI.CompanyBehaviour"), "MicroDelay", new[] { typeof(CancellationToken) });
                if (m == null || m.ReturnType != typeof(UniTask)) { Logger.LogWarning("Rival Thinking Fix: game code not found (game updated?); not active"); return; }
                new Harmony(Id).Patch(m, prefix: new HarmonyMethod(typeof(Plugin), nameof(Wait)));
                gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // else Unity clears the plugin object away and Update never runs
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => { credit = 0; fresh = true; };   // every load and new game starts with one: nothing owed from the last game
                enabled = true;
                Logger.LogInfo("Rival Thinking Fix 1.1.0 active");
            }
            catch (Exception e) { Logger.LogError("Rival Thinking Fix not active: " + e); }
        }

        static bool Wait(CancellationToken __0, ref UniTask __result)
        {
            var s = new Step { Done = new UniTaskCompletionSource(), Cancel = __0 };
            line.Enqueue(s);
            __result = s.Done.Task;
            return false;
        }

        void Update()
        {
            var tc = MonoBehaviourSingleton<TimeController>.InstanceIsNull ? null : MonoBehaviourSingleton<TimeController>.Instance;
            double rate = perDay.Value, days = 0;
            if (tc != null && GravityEngine.instance != null) { var today = tc.CurrentTime; if (!fresh) days = (today - before).TotalDays; before = today; fresh = false; }
            if (days > 0 && days < 30) credit = Math.Min(credit + days * rate, rate);   // a bigger jump is not played time; a day's worth is the most that is kept
            while (line.Count > 0 && line.Peek().Cancel.IsCancellationRequested) Drop();   // left over from the game before, or from a plan given up
            if (line.Count == 0) return;
            if (tc == null || tc.CurrentTimeScale <= 0)
            {
                float now = UnityEngine.Time.unscaledTime;
                if (credit < -rate || now - last < UnityEngine.Time.smoothDeltaTime + 0.01f) return;   // the wait of the base game
                last = now;
                Next();
                return;
            }
            clock.Restart();
            while (line.Count > 0 && credit >= 1 && clock.Elapsed.TotalMilliseconds < slice.Value) Next();
        }

        static void Drop() { var s = line.Dequeue(); s.Done.TrySetCanceled(s.Cancel); }

        static void Next()
        {
            var s = line.Dequeue();
            if (s.Cancel.IsCancellationRequested) { s.Done.TrySetCanceled(s.Cancel); return; }
            credit--;
            s.Done.TrySetResult();   // the rival's next step runs in here, and its following wait goes to the end of the line
        }
    }
}
