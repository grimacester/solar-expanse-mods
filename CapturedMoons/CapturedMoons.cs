// Captured Moons
// An asteroid or comet moved into orbit around a body becomes that body's child (the game adds it to the
// body's moon list), but the bottom bar's moon popup only shows moons and orbits, so it never appears there.
// This lets asteroids, comets, dwarf planets and protoplanets in a body's moon list show in that popup too,
// and redraws the bar as soon as something changes parent, instead of only on load.
using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Data;
using Game.Info;

namespace CapturedMoons
{
    [BepInPlugin("com.grimacester.solarexpanse.capturedmoons", "Captured Moons", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;

        void Awake()
        {
            Log = Logger;
            var h = new Harmony("com.grimacester.solarexpanse.capturedmoons");
            int n = 0;
            var c = typeof(MajorObjectsDynamic).GetNestedType("<>c", BindingFlags.NonPublic);
            var filter = c != null ? AccessTools.Method(c, "<RenderMajorObjectsView>b__15_3") : null;
            if (filter != null && filter.ReturnType == typeof(bool))
            { h.Patch(filter, postfix: new HarmonyMethod(typeof(Plugin), nameof(FilterPost))); n++; }
            var change = AccessTools.Method(typeof(Manager.ObjectInfoManager), "ChangeParent");
            if (change != null) { h.Patch(change, postfix: new HarmonyMethod(typeof(Plugin), nameof(ChangePost))); n++; }
            if (n == 2) Log.LogInfo("Captured Moons active");
            else Log.LogWarning("Captured Moons: only " + n + "/2 hooks found (game updated?)");
        }

        static void FilterPost(ObjectInfo __0, ref bool __result)
        {
            if (__result || __0 == null) return;
            switch (__0.objectTypes)
            {
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet:
                    __result = true; break;
            }
        }

        static readonly MethodInfo mRedraw = AccessTools.Method(typeof(MajorObjectsDynamic), "InstanceOnCreateDynamicObjectInfo");
        static int logged;

        static void ChangePost(ObjectInfo __0, ObjectInfo __1)
        {
            try
            {
                if (logged++ < 20) Log.LogInfo((__0 != null ? __0.ObjectName : "?") + " now orbits " + (__1 != null ? __1.ObjectName : "?") + "; redrawing the bottom bar");
                var bar = UnityEngine.Object.FindObjectOfType<MajorObjectsDynamic>();
                if (bar != null && mRedraw != null) mRedraw.Invoke(bar, new object[] { __0 });
            }
            catch (Exception e) { Log.LogWarning("Bottom bar redraw skipped: " + e.Message); }
        }
    }
}
