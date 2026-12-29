// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Tooltip Flip Fix - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: many tooltips (resource deposits and stocks among them) always open to one fixed side of the mouse. Low on the
// screen, the bottom of the tooltip was cut off by the edge of the screen.
// Cause: ToolTipWindow.UpdatePosition only checks for room when the tooltip has no fixed side. Newer game versions also
// turn a tooltip that does not fit, but one taller than the room on both sides is still cut off.
// Fix: after the game has placed the tooltip, turn it to the other side of the mouse if it does not fit and there is more
// room there. If it fits on neither side, slide it until it is on the screen, next to the mouse and not under it.
using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace TooltipFlipFix
{
    [BepInPlugin("com.grimacester.solarexpanse.tooltipflipfix", "Tooltip Flip Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.tooltipflipfix";
        const float Gap = 8f; // distance to the mouse of a tooltip that had to slide past it, before UI scaling
        static ManualLogSource Log;
        static ConfigEntry<bool> Enabled;
        static bool turnedLogged, slidLogged;
        static int warned;

        void Awake()
        {
            if (Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "Tooltips turn to the other side of the mouse, or slide, when the edge of the screen would cut them off.");
            var h = new Harmony(HarmonyId);
            int n = Hook(h, typeof(ToolTipWindow), "UpdatePosition", nameof(Placed)) + Hook(h, typeof(ToolTipManager), "ShowToolTipPart1", nameof(Shown));
            Log.LogInfo("Tooltip Flip Fix: " + n + "/2 hooks");
        }

        static int Hook(Harmony h, Type t, string method, string postfix)
        {
            try { h.Patch(AccessTools.DeclaredMethod(t, method), postfix: new HarmonyMethod(typeof(Plugin), postfix)); return 1; }
            catch (Exception e) { Log.LogError("Tooltip Flip Fix hook " + method + " failed: " + e.Message); return 0; }
        }

        // The game places a new tooltip before it knows its size. Place it again, or it shows on the wrong side for one frame.
        static void Shown(ToolTipManager __instance)
        {
            if (!Enabled.Value) return;
            try { if (__instance.ToolTipWindow.gameObject.activeInHierarchy) __instance.ToolTipWindow.UpdatePosition(); }
            catch (Exception e) { Warn(e); }
        }

        static void Placed(ToolTipWindow __instance)
        {
            if (!Enabled.Value) return;
            try
            {
                var rt = (RectTransform)__instance.transform;
                Vector2 pivot = rt.pivot;
                if (pivot.x < 0f || pivot.x > 1f || pivot.y < 0f || pivot.y > 1f) return; // the game hides a blocked tooltip far off the screen
                Vector3 mouse = rt.position, scale = rt.lossyScale;
                Vector2 size = Vector2.Scale(rt.rect.size, scale);
                float x = Side(pivot.x, mouse.x, size.x, Screen.width), y = Side(pivot.y, mouse.y, size.y, Screen.height);
                if (x != pivot.x || y != pivot.y)
                {
                    rt.pivot = new Vector2(x, y);
                    if (!turnedLogged) { turnedLogged = true; Log.LogInfo("Turned a tooltip that did not fit on the screen (logged once)"); }
                }
                float bottom = mouse.y - size.y * y;
                // the top wins when it is taller than the screen, because the title is there
                float wanted = Mathf.Min(Mathf.Max(bottom, 0f), Screen.height - size.y);
                if (Mathf.Abs(wanted - bottom) > 0.5f)
                {
                    float gap = Gap * scale.x;
                    rt.position = new Vector3(mouse.x + (x < 0.5f ? gap : -gap), mouse.y + wanted - bottom, mouse.z);
                    if (!slidLogged) { slidLogged = true; Log.LogInfo("Slid a tooltip that fits neither above nor below the mouse (logged once)"); }
                }
                else rt.position = mouse;
            }
            catch (Exception e) { Warn(e); }
        }

        // 0 = opens towards the right or top, 1 = towards the left or bottom. Stays as the game chose it while it fits.
        static float Side(float pivot, float mouse, float size, float screen)
        {
            float before = mouse, after = screen - mouse;
            if (pivot >= 0.5f) return size > before && after > before ? 0f : pivot;
            return size > after && before > after ? 1f : pivot;
        }

        static void Warn(Exception e) { if (warned++ < 3) Log.LogWarning("Tooltip placement skipped: " + e.Message); }
    }
}
