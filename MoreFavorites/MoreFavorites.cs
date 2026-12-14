// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// More Favorites 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// The game hard-codes a cap on favourite bodies (the add button greys out at 9 and adding stops
// past that). This replaces both hard-coded limits with MaxFavorites from the config file
// (BepInEx\config\com.grimacester.solarexpanse.morefavorites.cfg, default 25). Favourites are saved by
// the game's own code, so the extra ones persist. Delete the folder to undo; with the mod gone,
// a save holding more than the game's cap loads only the first ones.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace MoreFavorites
{
    [BepInPlugin("com.grimacester.solarexpanse.morefavorites", "More Favorites", "1.0.1")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.morefavorites";
        static ManualLogSource Log;
        static bool started;
        static ConfigEntry<int> cfgMax;
        static int replaced;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgMax = Config.Bind("Favorites", "MaxFavorites", 25, "Most favourite bodies allowed (game default is 9)");
            var h = new Harmony(HarmonyId);
            var tp = new HarmonyMethod(typeof(Plugin).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.NonPublic));
            var add = AccessTools.Method(typeof(Game.UI.SmallScripts.AddFavoriteObjects), "AddFavoriteObject");
            var btn = AccessTools.Method(typeof(Game.UI.Windows.Elements.ObjectInfoElements.UIObjectName), "EnableDisableAddFavorite");
            if (add != null) h.Patch(add, transpiler: tp);
            if (btn != null) h.Patch(btn, transpiler: tp);
            if (replaced == 2) Log.LogInfo("More Favorites 1.0.1 active: up to " + cfgMax.Value);
            else Log.LogWarning("More Favorites: expected 2 limits, replaced " + replaced + " (game updated?)");
        }

        // Each method has exactly one "ldc.i4.s 9" (the cap); swap it for the configured value.
        // AddFavoriteObject blocks when count > cap, the button disables when count >= cap, so both
        // become Max - 1 / Max respectively by passing (Max - 1) to the "> 9" check and Max to "< 9".
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            bool isAdd = original.Name == "AddFavoriteObject";
            var get = typeof(Plugin).GetMethod(isAdd ? "AddLimit" : "ButtonLimit", BindingFlags.Static | BindingFlags.NonPublic);
            bool done = false;
            foreach (var ins in instructions)
            {
                if (!done && ins.opcode == OpCodes.Ldc_I4_S && Convert.ToInt32(ins.operand) == 9)
                {
                    done = true;
                    replaced++;
                    yield return new CodeInstruction(OpCodes.Call, get).MoveLabelsFrom(ins);
                    continue;
                }
                yield return ins;
            }
        }

        static int Max() { return Math.Max(1, cfgMax.Value); }
        static int AddLimit() { return Max() - 1; }   // game: refuse when count > limit
        static int ButtonLimit() { return Max(); }    // game: button active while count < limit
    }
}
