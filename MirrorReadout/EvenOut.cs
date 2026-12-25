// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.13.0: mirrors and shades together even out day and night.
// Orbital mirrors light the night side, shades dim the day side. Where a world needs shades, its mirrors keep shining as long as the
// shades there can cancel the heat they add (AutoShade.At). The day/night swing itself is Realistic Climate's; without it (or with its
// swing settings off) mirrors change only the average, so they are turned away as before and the texts below stay the game's.
using System;
using BepInEx.Configuration;
using HarmonyLib;
using Data.ScriptableObject;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace MirrorReadout
{
    static class EvenOut
    {
        internal const string ShadeId = "build_terraform_space_shade";
        internal const double Share = 0.75;   // the night side's most, as a share of the day side's light: same as Realistic Climate and PlanetLight.cs
        static ConfigEntry<bool> on;
        static ConfigEntry<bool> rcSwing, rcLight;
        static ConfigEntry<string> rcModel;
        static bool looked;
        static FacilityBaseDescriptor shade, mirror;
        static int warned;

        internal static int Init(ConfigFile c, Harmony h)
        {
            on = c.Bind("Physics", "MirrorsLightNightSide", true,
                "Where a world needs shades, its orbital mirrors keep lighting the night side as long as the shades there can cancel the heat they add. The ideal temperature always comes first. " +
                "Needs Realistic Climate (its day/night swing) and both ...HoldIdealTemperature settings. false = mirrors turn away from a world that needs shades.");
            try
            {
                h.Patch(AccessTools.PropertyGetter(typeof(FacilityBaseDescriptor), "Description"), postfix: new HarmonyMethod(typeof(EvenOut), nameof(Describe)));
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogError("Mirror and shade description hook failed: " + e.Message); return 0; }
        }

        // Does Realistic Climate's swing count mirrors and shades?
        static bool Swing
        {
            get
            {
                if (!looked)
                {
                    looked = true;
                    try
                    {
                        var t = AccessTools.TypeByName("RealisticClimate.Plugin");
                        if (t != null)
                        {
                            rcSwing = AccessTools.Field(t, "DaySwing")?.GetValue(null) as ConfigEntry<bool>;
                            rcLight = AccessTools.Field(t, "SwingLight")?.GetValue(null) as ConfigEntry<bool>;
                            rcModel = AccessTools.Field(t, "Model")?.GetValue(null) as ConfigEntry<string>;
                        }
                    }
                    catch (Exception e) { Plugin.Log.LogWarning("Realistic Climate's day/night settings not readable: " + e.Message); }
                }
                return rcSwing != null && rcLight != null && rcSwing.Value && rcLight.Value
                    && (rcModel == null || string.Equals(rcModel.Value, "Realistic", StringComparison.OrdinalIgnoreCase));
            }
        }

        internal static bool On { get { return on != null && on.Value && Swing; } }

        internal static bool Unlocked()
        {
            if (shade == null || mirror == null)
                foreach (var d in Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>())
                    if (d != null) { if (d.ID == ShadeId) shade = d; else if (d.ID == Plugin.MirrorId) mirror = d; }
            var player = MonoBehaviourSingleton<GameManager>.Instance.Player;
            return player != null && shade != null && mirror != null && player.IsUnlockFacility(shade) && player.IsUnlockFacility(mirror);
        }

        // The build list, the hover and the info window all read this text.
        static void Describe(FacilityBaseDescriptor __instance, ref string __result)
        {
            try
            {
                string id = __instance.ID;
                if (string.IsNullOrEmpty(__result) || id != ShadeId && id != Plugin.MirrorId || !Swing) return;
                __result = __result.TrimEnd(' ', '.') + ".\n" + (id == ShadeId ? "Can be used with mirrors to even out the temperature." : "Light hits the night side, which evens out temperatures.");
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Mirror and shade description: " + e.Message); }
        }
    }
}
