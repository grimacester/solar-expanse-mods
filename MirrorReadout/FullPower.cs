// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.12.0: "full power" for Solar Cannons, and stat rows without lines in between.
// A tick box in every row of the cannons' target window. A world with a ticked row ignores the ideal temperature: every cannon, mirror
// and shade that is switched on counts in full, like before 1.10.0.
// Saved with the game, without a file of its own: the tick is the row's isDefault flag. The game writes that flag to the save and reads it
// in one place only (the target window, to lock the first row), so it means nothing on the other rows; the window gets to see them
// without it.
using System;
using System.Collections.Generic;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows;
using Game.UI.Windows.Elements.MirrorTargetElements;
using Game.UI.Windows.Windows;
using UnityEngine;
using UnityEngine.UI;
using Target = Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.SpaceMirrorOrShadeFacility.MirrorTargetInfo;

namespace MirrorReadout
{
    static class FullPower
    {
        const string Tip = "Full power: ignore the ideal temperature. Everything aimed at this world and all its shades count in full.";
        static int warned;

        internal static int Init(Harmony h)
        {
            int ok = 0;
            try
            {
                var m = AccessTools.DeclaredMethod(typeof(MirrorTargetingWindow), "UpdateRows");
                h.Patch(m, prefix: new HarmonyMethod(typeof(FullPower), nameof(Hide)), finalizer: new HarmonyMethod(typeof(FullPower), nameof(Restore))); ok++;
                h.Patch(m, postfix: new HarmonyMethod(typeof(FullPower), nameof(Boxes))); ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("Full power switch hook failed: " + e.Message); }
            return ok;
        }

        static void Warn(string where, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Full power (" + where + "): " + e); }

        static bool Ticked(SpaceMirrorOrShadeFacility f, int i) { return i > 0 && f.Targets[i] != null && f.Targets[i].isDefault; }

        // Does any cannon that is aimed at this world and switched on have the tick?
        internal static bool On(ObjectInfo o)
        {
            var set = o != null ? o.SpaceMirrorsAndShadesTargetingThisObject : null;
            if (set == null) return false;
            foreach (var id in set)
            {
                var f = (object)id != null ? id.Object as SpaceMirrorOrShadeFacility : null;
                if (f == null || f.Targets == null || !Plugin.IsCannon(f.facilityDescriptor)) continue;
                for (int i = 1; i < f.Targets.Count; i++) if (Ticked(f, i) && f.Targets[i].allocatedCount > 0 && (ObjectInfo)f.Targets[i].target == o) return true;
            }
            return false;
        }

        // ---- the target window ----

        static void Hide(SpaceMirrorOrShadeFacility ___facility, out List<Target> __state)
        {
            __state = null;
            var f = ___facility;
            if (f == null || f.Targets == null || !Plugin.IsCannon(f.facilityDescriptor)) return;
            for (int i = 1; i < f.Targets.Count; i++) if (Ticked(f, i)) { (__state ?? (__state = new List<Target>())).Add(f.Targets[i]); f.Targets[i].isDefault = false; }
        }

        static void Restore(List<Target> __state) { if (__state != null) foreach (var t in __state) t.isDefault = true; }

        static void Boxes(SpaceMirrorOrShadeFacility ___facility, List<MirrorTargetRow> ___mirrorTargetRows, List<Target> __state)
        {
            try
            {
                if (___facility == null || !Plugin.IsCannon(___facility.facilityDescriptor) || ___mirrorTargetRows == null) return;
                for (int i = 1; i < ___mirrorTargetRows.Count; i++) if (___mirrorTargetRows[i] != null) Box(___mirrorTargetRows[i], __state != null && __state.Contains(___mirrorTargetRows[i].TargetInfo));
            }
            catch (Exception e) { Warn("window", e); }
        }

        // Only aimed rows have the box; a ticked one without a target yet is not the Unassigned row.
        internal static bool HasBox(MirrorTargetRow row) { return row.TrashButton.transform.parent.Find("FullPower") != null; }

        // The row has free room between the number and the delete button, which sits at the right edge outside the row's layout.
        static void Box(MirrorTargetRow row, bool on)
        {
            var trash = row.TrashButton.transform as RectTransform;
            var look = row.MirrorsInputField.GetComponent<Image>();
            var go = new GameObject("FullPower", typeof(RectTransform), typeof(Image), typeof(LayoutElement), typeof(Toggle));
            go.layer = trash.gameObject.layer;
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            var r = (RectTransform)go.transform;
            r.SetParent(trash.parent, false);
            r.anchorMin = trash.anchorMin; r.anchorMax = trash.anchorMax; r.pivot = trash.pivot; r.sizeDelta = trash.sizeDelta;
            r.anchoredPosition = trash.anchoredPosition - new Vector2(trash.sizeDelta.x + 8, 0);
            var box = go.GetComponent<Image>();
            if (look != null) { box.sprite = look.sprite; box.type = look.type; box.color = look.color; box.material = look.material; box.pixelsPerUnitMultiplier = look.pixelsPerUnitMultiplier; }

            var tick = new GameObject("Tick", typeof(RectTransform), typeof(Image));
            tick.layer = go.layer;
            var tr = (RectTransform)tick.transform;
            tr.SetParent(r, false);
            tr.anchorMin = Vector2.zero; tr.anchorMax = Vector2.one; tr.sizeDelta = new Vector2(-14, -14); tr.anchoredPosition = Vector2.zero;
            var mark = tick.GetComponent<Image>();
            mark.color = new Color(0f, 0.86f, 0.82f, 1f);
            mark.raycastTarget = false;

            var toggle = go.GetComponent<Toggle>();
            toggle.targetGraphic = box;
            toggle.graphic = mark;
            toggle.SetIsOnWithoutNotify(on);
            toggle.onValueChanged.AddListener(v => Set(row, v));
            go.AddComponent<ShowToolTip>().KeyTooltip = Tip;
        }

        static void Set(MirrorTargetRow row, bool on)
        {
            try
            {
                var t = row.TargetInfo;
                if (t == null) return;
                t.isDefault = on;
                ObjectInfo o = t.target;
                if (on) AutoShade.Forget(o);
                Plugin.Log.LogInfo("Full power " + (on ? "on" : "off") + " for " + (o != null ? o.ObjectName : "a row without a target"));
            }
            catch (Exception e) { Warn("tick", e); }
        }
    }

    // Rows whose label starts with Mark belong to the row above: the window draws them without the line on top.
    static class StatBlocks
    {
        internal const string Mark = "<alpha=#FF>";   // draws nothing if the hook is missing

        internal static int Init(Harmony h)
        {
            try { h.Patch(AccessTools.DeclaredMethod(typeof(UIWindowWithStats), "AddStat0"), postfix: new HarmonyMethod(typeof(StatBlocks), nameof(NoLine))); return 1; }
            catch (Exception e) { Plugin.Log.LogError("Grouped rows hook failed: " + e.Message); return 0; }
        }

        static void NoLine(string __0, UIObjectStatsRow __result)
        {
            if (__result == null || __0 == null || !__0.StartsWith(Mark, StringComparison.Ordinal)) return;
            __result.Title = __0.Substring(Mark.Length);
            var line = __result.transform.Find("Line");
            if (line != null) line.gameObject.SetActive(false);
        }
    }
}
