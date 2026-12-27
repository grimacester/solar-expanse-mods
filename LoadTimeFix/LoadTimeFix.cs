// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Load Time Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: loading a late save takes far longer than reading it.
// 1. Every asteroid found during the campaign is created again while loading, and each one asks its orbit for the period. A new
//    orbit does not know the gravity engine yet, so the game searches every object in the scene for it, once per asteroid.
//    Fix: the engine found by the first search is handed to the others for as long as it exists.
// 2. The loading screen always stays for 10 seconds (LoadingScreen.minTime), even when the scene is ready after half a second.
//    Fix: a setting, 1.5 seconds by default, enough for the picture and the hint to fade in. They stay on screen while the save is read.
// 3. Tilted Worlds (Workshop 3840282977) lines up the rings of objects in orbit after every single object put in orbit, and searches
//    all loaded memory for them each time. Fix: only for the first object of each ring, see Rings below.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Game.Info;
using Game.UI.Screens;
using HarmonyLib;
using UnityEngine;

namespace LoadTimeFix
{
    [BepInPlugin("com.grimacester.solarexpanse.loadtimefix", "Load Time Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.loadtimefix";
        internal static ManualLogSource Log;
        static bool started;
        static ConfigEntry<float> wait;
        static GravityEngine engine;
        static readonly FieldInfo MinTime = AccessTools.Field(typeof(LoadingScreen), "minTime");

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool on = Config.Bind("General", "Enabled", true, "Loading a save no longer searches the whole scene again for every asteroid and every object in orbit.").Value;
            wait = Config.Bind("General", "LoadingScreenSeconds", 1.5f, new ConfigDescription("Shortest time the loading screen waits before the game starts loading the save. The game's own value is 10.", new AcceptableValueRange<float>(0.5f, 10f)));
            if (!on) { Log.LogInfo("Load Time Fix 1.0.0 disabled in config"); return; }
            var h = new Harmony(HarmonyId);
            int n = Hook(h, AccessTools.DeclaredMethod(typeof(OrbitEllipse), "GetPeriod"), transpiler: nameof(UseKnownEngine))
                  + Hook(h, AccessTools.DeclaredMethod(typeof(OrbitUniversal), "GetPeriod"), transpiler: nameof(UseKnownEngine))
                  + Hook(h, AccessTools.DeclaredMethod(typeof(LoadingScreen), "Start"), prefix: nameof(ShorterWait));
            Log.LogInfo("Load Time Fix 1.0.0: " + n + "/3 hooks");
            var go = new GameObject("LoadTimeFix") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Rings>().harmony = h;
        }

        internal static int Hook(Harmony h, MethodBase m, string prefix = null, string transpiler = null, Type from = null)
        {
            try
            {
                h.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(from ?? typeof(Plugin), prefix), transpiler: transpiler == null ? null : new HarmonyMethod(typeof(Plugin), transpiler));
                return 1;
            }
            catch (Exception e) { Log.LogError("Load Time Fix hook failed (" + (prefix ?? transpiler) + "): " + e.Message); return 0; }
        }

        static IEnumerable<CodeInstruction> UseKnownEngine(IEnumerable<CodeInstruction> code)
        {
            var search = AccessTools.Method(typeof(UnityEngine.Object), nameof(FindObjectOfType), new[] { typeof(Type) });
            int hits = 0;
            foreach (var c in code)
            {
                if (c.Calls(search)) { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(Plugin), nameof(KnownEngine)); hits++; }
                yield return c;
            }
            if (hits != 1) Log.LogWarning("Load Time Fix: expected 1 engine search in GetPeriod, found " + hits);
        }

        // Same answer as the search: the first active engine. A new scene destroys the old engine, which makes the check fail.
        static UnityEngine.Object KnownEngine(Type t)
        {
            if (engine == null || !engine.gameObject.activeInHierarchy) engine = FindObjectOfType(t) as GravityEngine;
            return engine;
        }

        static void ShorterWait(LoadingScreen __instance)
        {
            try { if ((float)MinTime.GetValue(__instance) > wait.Value) MinTime.SetValue(__instance, wait.Value); }
            catch (Exception e) { Log.LogWarning("Load Time Fix: loading screen keeps its own time: " + e.Message); }
        }
    }

    // Tilted Worlds turns the ring of a body so that the first object in it circles in the plane of the equator. That is needed once,
    // for the first object of a ring; the others join a ring that is already right. (Not at the end of the load: by then Realistic
    // Mirrors has turned its own models, and one of those would be taken as the measure.)
    public class Rings : MonoBehaviour
    {
        internal Harmony harmony;
        static readonly AccessTools.FieldRef<ObjectInfo, GameObject> Ring = AccessTools.FieldRefAccess<ObjectInfo, GameObject>("pointsOfOrbitParent");
        static bool firstInRing = true;
        static int skipped, run;

        void Start()
        {
            var t = AccessTools.TypeByName("TiltedWorlds.OrbitPointsPatch");
            if (t == null) return;
            var align = AccessTools.DeclaredMethod(t, "Postfix");
            bool ok = align != null && align.GetParameters().Length == 0
                && Plugin.Hook(harmony, AccessTools.DeclaredMethod(typeof(ObjectInfo), "CreateObjectOnOrbit"), prefix: nameof(Before), from: typeof(Rings)) == 1
                && Plugin.Hook(harmony, align, prefix: nameof(OnlyFirst), from: typeof(Rings)) == 1;
            Plugin.Log.LogInfo(ok ? "Tilted Worlds: a ring of objects in orbit is lined up when its first object is placed" : "Tilted Worlds found, but its orbit rings work differently now: left alone");
        }

        static void Before(ObjectInfo __instance)
        {
            var ring = Ring(__instance);
            firstInRing = ring == null || ring.transform.childCount == 0;
        }

        static bool OnlyFirst()
        {
            if (firstInRing) run++; else skipped++;
            return firstInRing;
        }

        void LateUpdate()
        {
            if (skipped > 20) Plugin.Log.LogInfo("Orbit rings lined up " + run + " times instead of " + (run + skipped));
            skipped = run = 0;
        }
    }
}
