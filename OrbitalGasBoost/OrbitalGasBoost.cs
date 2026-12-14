// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Orbital Gas Boost 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// The Orbital Gas Extractor mines 0.1 t per day at most, for all gases together, scaled down by the body's
// pressure (10% at 1 atm, 100% at 200 atm and above). At Jupiter that is about 28 t a year, so it takes
// thousands of them to supply anything.
// Now: each extractor's mining rate is multiplied (cfg Rate.Multiplier, default 4). The game's own rules stay:
// denser air still pulls more and the output is still split by each gas's share of the air.
// To remove: delete the plugin folder.
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Game.ObjectInfoDataScripts;

namespace OrbitalGasBoost
{
    [BepInPlugin("com.grimacester.solarexpanse.orbitalgasboost", "Orbital Gas Boost", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.orbitalgasboost";
        static bool started;
        internal static ManualLogSource Log;
        internal static ConfigEntry<float> Multiplier;
        internal static ConfigEntry<bool> AllCompanies;
        static int warned, logged;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            Multiplier = Config.Bind("Rate", "Multiplier", 4f, "Orbital Gas Extractor output is multiplied by this (1 = the game's own rate).");
            AllCompanies = Config.Bind("Rate", "AllCompanies", false, "Also boost the AI companies' extractors (false = only yours).");
            var h = new Harmony(HarmonyId);
            var m = AccessTools.PropertyGetter(typeof(MiningFacility), "SingleMiningEfficiency");
            if (m != null) h.Patch(m, postfix: new HarmonyMethod(typeof(Plugin), "EffPost"));
            Log.LogInfo("Orbital Gas Boost 1.0.0 active: " + (m != null ? "1/1 hooks" : "0/1 hooks (MiningFacility.SingleMiningEfficiency not found, game updated?)")
                + "; multiplier x" + Multiplier.Value + (AllCompanies.Value ? ", all companies" : ", player only"));
        }

        // MiningFacility.SingleMiningEfficiency = rate per unit (t/day before the gas split); FinalMiningEfficiency
        // (x units working) feeds both OrbitalGasExtractorFacility.Mine and the tooltip.
        static void EffPost(MiningFacility __instance, ref double __result)
        {
            try
            {
                if (!(__instance is OrbitalGasExtractorFacility)) return;
                float k = Multiplier.Value;
                if (k == 1f || k < 0f) return;
                if (!AllCompanies.Value)
                {
                    var co = __instance.ObjectInfoData?.company;
                    if (co == null || !co.IsPlayer) return;
                }
                double before = __result;
                __result = before * k;
                if (logged < 5 && before > 0)
                {
                    logged++;
                    Log.LogInfo("Orbital gas extractor at " + (__instance.ObjectInfoData?.ObjectInfo?.ObjectName ?? "?")
                        + ": " + before.ToString("0.####") + " -> " + __result.ToString("0.####") + " t/day per unit");
                }
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Skipped: " + e.Message); }
        }
    }
}
