// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Station Receiver Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
//
// Bug 1 (Teddit conflict, makes station receivers useless):
//   Teddit 1.14.x (workshop 3830119104, gameplay_patches.yaml energyModuleConsumeFuel: true) puts a
//   prefix on EnergyProductionModule.ProductEnergy(double) that returns false and runs its own
//   generic fuel-burning production code for EVERY space power module. That skips the game's
//   EnergyReceiverModule / EnergyTransferModule overrides, so on stations:
//     - a receiver module never turns received power into production (shows 0, mods show "-"),
//     - its powerReceived buffer is never reset, sits at the cap, and every transmitter then
//       sends it 0 (the power stays at the source),
//     - a station-mounted transmitter module never sends anything.
//   Fix: postfix on the same method; when the original was skipped, run the module's real
//   override (receiver / transmitter types only). Other modules keep Teddit's behaviour.
//
// Bug 2 (base game, cosmetic): EnergyTransferRow.SetData shows "Receiver removed from location"
//   unless the target has a ground EnergyReceiverFacility; it ignores station receiver modules.
//   Fix: postfix recomputes the warning using the receiver interface (facility or module).
//
// Writes nothing to saves or game files. Delete the folder to undo.
using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.EnergyTransferElements;

namespace StationReceiverFix
{
    [BepInPlugin("com.grimacester.solarexpanse.stationreceiverfix", "Station Receiver Fix", "1.0.1")]
    [BepInDependency("com.teddit.teddit", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.stationreceiverfix";
        static ManualLogSource Log;
        static bool started;
        static MethodInfo realProduct;
        static FieldInfo fWarning, fTargetInfo;
        static int fixedTicks;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool tick = Config.Bind("Fixes", "RunReceiverModuleTick", true, "Run the game's own station receiver/transmitter module code when another mod (Teddit) skips it").Value;
            bool warn = Config.Bind("Fixes", "FixReceiverRemovedWarning", true, "Stop the Energy Transfer window saying 'Receiver removed' for targets that have a station receiver module").Value;
            var h = new Harmony(HarmonyId);
            int n = 0;
            try
            {
                if (tick)
                {
                    realProduct = AccessTools.Method(typeof(EnergyProductionModule), "ProductEnergy", new[] { typeof(bool), typeof(double), typeof(bool) });
                    var day = AccessTools.Method(typeof(EnergyProductionModule), "ProductEnergy", new[] { typeof(double) });
                    if (realProduct != null && day != null)
                    {
                        var post = new HarmonyMethod(typeof(Plugin).GetMethod("TickPost", BindingFlags.Static | BindingFlags.NonPublic));
                        post.priority = Priority.Last;
                        h.Patch(day, postfix: post);
                        n++;
                    }
                    else Log.LogWarning("ProductEnergy methods not found (game updated?); tick fix off");
                }
                if (warn)
                {
                    fWarning = AccessTools.Field(typeof(EnergyTransferRow), "warningLabel");
                    fTargetInfo = AccessTools.Field(typeof(EnergyTransferRow), "targetInfo");
                    var setData = AccessTools.Method(typeof(EnergyTransferRow), "SetData");
                    if (fWarning != null && fTargetInfo != null && setData != null)
                    {
                        h.Patch(setData, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("SetDataPost", BindingFlags.Static | BindingFlags.NonPublic)));
                        n++;
                    }
                    else Log.LogWarning("EnergyTransferRow fields not found (game updated?); warning fix off");
                }
                Log.LogInfo("Station Receiver Fix 1.0.1 active: tick=" + tick + ", warning=" + warn + ", " + n + " hooks");
            }
            catch (Exception e) { Log.LogError("Station Receiver Fix failed to hook: " + e); }
        }

        // Runs after Teddit's prefix. __runOriginal is false when a prefix skipped the game's code.
        static void TickPost(EnergyProductionModule __instance, double __0, bool __runOriginal)
        {
            if (__runOriginal || __instance == null) return;
            if (!(__instance is EnergyReceiverModule) && !(__instance is EnergyTransferModule)) return;
            try
            {
                realProduct.Invoke(__instance, new object[] { __0 == 0.0, __0, false });
                if (__0 != 0.0 && fixedTicks++ < 5)
                    Log.LogInfo("Ran game code for " + __instance.facilityDescriptor.name + " on " + __instance.ObjectInfoData.ObjectInfo.ObjectName + ": production " + __instance.EnergyProduction.ToString("F2"));
            }
            catch (Exception e) { Log.LogWarning("Receiver tick error: " + (e.InnerException ?? e).Message); }
        }

        static void SetDataPost(EnergyTransferRow __instance, EnergyTransferFacility.TransferTargetInfo __0)
        {
            try
            {
                var label = fWarning.GetValue(__instance) as GameObject;
                if (label == null || __0 == null) return;
                ObjectInfo oi = __0.target;
                if (oi == null) return;
                var data = oi.GetObjectInfoData(MonoBehaviourSingleton<Manager.GameManager>.Instance.Player);
                if (data == null) return;
                bool hasReceiver = data.ListFacility.Any(f => f is IEnergyReceiverFacilityOrModule);
                label.SetActive(!hasReceiver);
            }
            catch (Exception e) { Log.LogWarning("Warning fix error: " + e.Message); }
        }
    }
}
