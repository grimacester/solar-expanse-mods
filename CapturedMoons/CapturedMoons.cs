// Captured Moons
// An asteroid or comet moved into orbit around a body becomes that body's child (the game adds it to the
// body's moon list), but the bottom bar's moon popup only shows moons and orbits, so it never appears there.
// This lets asteroids, comets, dwarf planets and protoplanets in a body's moon list show in that popup too,
// and redraws the bar as soon as something changes parent, instead of only on load.
// 1.1.0: an asteroid captured around a moon is listed under that moon's planet as well.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Data;
using Game.Info;

namespace CapturedMoons
{
    [BepInPlugin("com.grimacester.solarexpanse.capturedmoons", "Captured Moons", "1.1.0")]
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
            var perBody = AccessTools.Method(typeof(MajorObjectsDynamic), "<RenderMajorObjectsView>b__15_2");
            if (perBody != null)
                h.Patch(perBody, prefix: new HarmonyMethod(typeof(Plugin), nameof(BodyPre)), postfix: new HarmonyMethod(typeof(Plugin), nameof(BodyPost)));
            else Log.LogWarning("Captured Moons: per-body hook not found; objects orbiting moons won't be listed");
            var change = AccessTools.Method(typeof(Manager.ObjectInfoManager), "ChangeParent");
            if (change != null) { h.Patch(change, postfix: new HarmonyMethod(typeof(Plugin), nameof(ChangePost))); n++; }
            if (n == 2) Log.LogInfo("Captured Moons active");
            else Log.LogWarning("Captured Moons: only " + n + "/2 hooks found (game updated?)");
        }

        static bool Captured(ObjectInfo o)
        {
            if (o == null) return false;
            switch (o.objectTypes)
            {
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: return true;
                default: return false;
            }
        }

        static void FilterPost(ObjectInfo __0, ref bool __result)
        {
            if (!__result && Captured(__0)) __result = true;
        }

        // 1.1.0: something captured around a moon is listed under the planet too. Added to the planet's moon
        // list only while its bar icon is drawn, then taken out again.
        static void BodyPre(ObjectInfo __0, out List<ObjectInfo> __state)
        {
            __state = null;
            try
            {
                var moons = __0 != null ? __0.mounsObjectInfo : null;
                if (moons == null || moons.Count == 0) return;
                foreach (var m in moons.ToArray())
                {
                    if (m == null || m.mounsObjectInfo == null) continue;
                    foreach (var g in m.mounsObjectInfo)
                        if (Captured(g) && !moons.Contains(g)) { (__state = __state ?? new List<ObjectInfo>()).Add(g); }
                }
                if (__state != null) moons.AddRange(__state);
            }
            catch (Exception e) { Log.LogWarning("Nested listing skipped: " + e.Message); __state = null; }
        }

        static void BodyPost(ObjectInfo __0, List<ObjectInfo> __state)
        {
            if (__state == null || __0 == null || __0.mounsObjectInfo == null) return;
            foreach (var g in __state) __0.mounsObjectInfo.Remove(g);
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
