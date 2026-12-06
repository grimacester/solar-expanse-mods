// Keep Discovering 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Observatories in asteroid-discovery mode switch themselves off when nothing is left to find, and
// never come back on when new undiscovered asteroids appear later (e.g. after you delete one).
// SimpleTweaks' KeepScanning only checks at the moment an asteroid is destroyed, before its
// replacement exists. This re-checks every few in-game days: each idle observatory of yours is
// given a discovery order while undiscovered asteroids are waiting. Observatories you stop by hand
// stay off until you start them again (this session; after a reload they count as idle).
// Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;

namespace KeepDiscovering
{
    [BepInPlugin("com.grimacester.solarexpanse.keepdiscovering", "Keep Discovering", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.keepdiscovering";
        static ManualLogSource Log;
        static bool started, busy, warned;
        static ConfigEntry<double> cfgDays;
        static DateTime lastCheck = DateTime.MinValue;
        static readonly HashSet<ObservatoryFacility> stoppedByHand = new HashSet<ObservatoryFacility>();
        static int restarts;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            cfgDays = Config.Bind("Discovery", "CheckEveryDays", 5.0, "In-game days between checks for idle observatories");
            var h = new Harmony(HarmonyId);
            int n = 0;
            var upd = AccessTools.Method(typeof(ObservatoryFacility), "MyUpdate");
            if (upd != null) { h.Patch(upd, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("UpdatePost", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            var stop = AccessTools.Method(typeof(ObservatoryFacility), "StopOperation");
            if (stop != null) { h.Patch(stop, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("StopPre", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            var order = AccessTools.Method(typeof(ObservatoryFacility), "OrderDiscovery");
            if (order != null) { h.Patch(order, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("OrderPre", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            var expl = AccessTools.Method(typeof(ObservatoryFacility), "OrderExploration");
            if (expl != null) { h.Patch(expl, prefix: new HarmonyMethod(typeof(Plugin).GetMethod("OrderPre", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            Log.LogInfo("Keep Discovering 1.0.0: " + n + "/4 hooks, check every " + cfgDays.Value + " days");
        }

        // StopOperation is the player's Stop button (the game's own "nothing left" path doesn't call it).
        static void StopPre(ObservatoryFacility __instance) { if (!busy && __instance != null) stoppedByHand.Add(__instance); }
        static void OrderPre(ObservatoryFacility __instance) { if (!busy && __instance != null) stoppedByHand.Remove(__instance); }

        static void UpdatePost()
        {
            if (busy) return;
            try
            {
                if (LoadSaveManager.OnExtractAllFromSaveData) return;
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                if (lastCheck != DateTime.MinValue && now >= lastCheck && (now - lastCheck).TotalDays < cfgDays.Value) return;
                lastCheck = now;
                busy = true;
                Check();
            }
            catch (Exception e) { if (!warned) { warned = true; Log.LogWarning("Check failed: " + e.Message); } }
            finally { busy = false; }
        }

        static void Check()
        {
            Company player = MonoBehaviourSingleton<GameManager>.Instance.Player;
            var mgr = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            if (player == null || mgr == null) return;
            var all = mgr.allObjectInfos.ToList();
            int free = 0;
            foreach (var oi in all)
            {
                if (oi == null || (int)oi.objectTypes != 2) continue;   // asteroids
                var d = oi.GetObjectInfoData(player);
                if (d != null && !d.IsDiscoveredOrNotAsteroid && !d.IsBeingCurrentlyDiscovered && !d.IsHideToDiscover) free++;
            }
            if (free == 0) return;
            foreach (var oi in all)
            {
                if (free <= 0) break;
                var d = oi == null ? null : oi.GetObjectInfoData(player);
                if (d == null) continue;
                foreach (var f in d.ListFacility.ToList())
                {
                    var obs = f as ObservatoryFacility;
                    if (obs == null || obs.Quantity < 1 || (int)obs.WorkMode != 0 || stoppedByHand.Contains(obs)) continue;
                    if (obs.OrderDiscovery(null))
                    {
                        free--;
                        if (restarts++ < 20) Log.LogInfo("Restarted discovery at " + oi.ObjectName);
                    }
                    if (free <= 0) break;
                }
            }
        }
    }
}
