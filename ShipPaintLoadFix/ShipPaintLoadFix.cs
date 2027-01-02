// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Ship Paint Load Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Loading a save could end in an almost empty game: no buildings, no flights, no message. Log: "Failed to load save state".
// Every model of one of your ships in orbit listens for a change of paint (SpacecraftSkins.onSkinChanged) and stops in OnDestroy.
// Unity doesn't call OnDestroy on an object that was never active, such as a ship at a moon you never looked at. That model stays on
// the list, which outlives the game. The next load calls the whole list (ApplyFromSave), fails at the deleted model and stops there.
// Choosing a paint (Select, Revalidate) and a paint that finished loading (OnTextureLoaded) call the same list.
// Now deleted models are taken off the list right before it is called.
// Game versions without ship paints don't have the fault; there the plugin does nothing.
// To remove: delete the plugin. Nothing is stored in the save.
using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace ShipPaintLoadFix
{
    [BepInPlugin("com.grimacester.solarexpanse.shippaintloadfix", "Ship Paint Load Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string Id = "com.grimacester.solarexpanse.shippaintloadfix";
        static ManualLogSource log;
        static FieldInfo listeners;

        void Awake()
        {
            if (Harmony.HasAnyPatches(Id)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            if (!Config.Bind("General", "Enabled", true, "Loading a save can't fail because of a ship model left over from the game before. Off: as in the base game.").Value)
            { Logger.LogInfo("Ship Paint Load Fix 1.0.0 disabled in config"); return; }
            log = Logger;
            try
            {
                var t = AccessTools.TypeByName("Game.VisualizationScripts.SpacecraftSkins");
                if (t == null) { Logger.LogInfo("Ship Paint Load Fix: this game version has no ship paints; not needed"); return; }
                listeners = AccessTools.Field(t, "onSkinChanged");
                var clean = new HarmonyMethod(typeof(Plugin), nameof(Clean));
                var h = new Harmony(Id);
                int n = 0;
                if (listeners != null && typeof(Delegate).IsAssignableFrom(listeners.FieldType))
                    foreach (var name in new[] { "ApplyFromSave", "Select", "Revalidate", "OnTextureLoaded" })
                    {
                        var m = AccessTools.Method(t, name);
                        if (m != null) { h.Patch(m, prefix: clean); n++; }
                    }
                if (n < 4) Logger.LogWarning("Ship Paint Load Fix: " + n + " of 4 places found (game updated?)");
                if (n > 0) Logger.LogInfo("Ship Paint Load Fix 1.0.0 active");
            }
            catch (Exception e) { Logger.LogError("Ship Paint Load Fix not active: " + e); }
        }

        static void Clean()
        {
            try
            {
                var all = listeners.GetValue(null) as Delegate;
                if (all == null) return;
                Delegate keep = null;
                int dead = 0;
                foreach (var d in all.GetInvocationList())
                {
                    // a deleted Unity object is still there for C#, but equals null for Unity
                    if (d.Target is UnityEngine.Object o && o == null) dead++;
                    else keep = Delegate.Combine(keep, d);
                }
                if (dead == 0) return;
                listeners.SetValue(null, keep);
                log.LogInfo("Took " + dead + " deleted ship model(s) off the paint list");
            }
            catch (Exception e) { log.LogWarning("Ship Paint Load Fix: " + e.Message); }
        }
    }
}
