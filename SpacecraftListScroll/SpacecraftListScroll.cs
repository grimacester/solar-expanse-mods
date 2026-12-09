// Spacecraft List Scroll 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// Problem: on a planet / station page, adding a 4th or 5th spacecraft to the build queue made the
// SPACECRAFT list run down over LAUNCH VEHICLES and PLANNED MISSIONS. The list grows to fit its rows
// (UXTweaks' list expansion lifts the game's row cap), but adding to the queue only refills the list
// (UIRocketList.SetData); nothing lays out the page again, so the sections below never move down.
// What this does: the SPACECRAFT and LAUNCH VEHICLES lists on that page go back to the game's own
// scrolling list, showing up to VisibleRows rows (default 4) with the game's scrollbar beyond that,
// and the page is laid out again whenever the list changes, so the sections below always sit under it.
// Other planet-page lists keep UXTweaks' behaviour. Works with or without UXTweaks. Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Game.UI.Windows.Windows;
using Game.UI.Windows.Elements.ObjectInfoElements;

namespace SpacecraftListScroll
{
    [BepInPlugin("com.grimacester.solarexpanse.spacecraftlistscroll", "Spacecraft List Scroll", "1.0.0")]
    [BepInDependency("com.mod.solarexpanse.uxtweaks", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.spacecraftlistscroll";
        static bool started;
        internal static ManualLogSource Log;
        static ConfigEntry<int> visibleRows;
        static ConfigEntry<bool> launchVehicles;

        static FieldInfo fRocketList, fLvList, fMaxRows, fRowHeight, fExpanded, fScroll, fCreatRows;
        static int warned, applied, dumped;
        static bool busy;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            started = true;
            Log = Logger;
            visibleRows = Config.Bind("PlanetPage", "VisibleRows", 4, "Rows the SPACECRAFT and LAUNCH VEHICLES lists show before they scroll (3 or more)");
            launchVehicles = Config.Bind("PlanetPage", "IncludeLaunchVehicles", true, "Also make the LAUNCH VEHICLES list scroll the same way");

            fRocketList = AccessTools.Field(typeof(ObjectInfoWindow), "rocketList");
            fLvList = AccessTools.Field(typeof(ObjectInfoWindow), "launchVehicleList");
            var baseList = typeof(UIRocketList).BaseType;   // UIListWithToggle<,> -> UIList<,>
            while (baseList != null && !(baseList.IsGenericType && baseList.GetGenericTypeDefinition().Name.StartsWith("UIList`"))) baseList = baseList.BaseType;
            if (baseList != null)
            {
                fMaxRows = AccessTools.Field(baseList, "maxRows");
                fRowHeight = AccessTools.Field(baseList, "rowHeight");
                fExpanded = AccessTools.Field(baseList, "listViewExpanded");
                fScroll = AccessTools.Field(baseList, "scrollView");
                fCreatRows = AccessTools.Field(baseList, "creatRows");
            }
            if (fRocketList == null || fMaxRows == null || fRowHeight == null || fScroll == null || fCreatRows == null)
            { Logger.LogWarning("Spacecraft List Scroll: game list fields not found (game updated?); mod off"); return; }

            var h = new Harmony(HarmonyId);
            int n = 0;
            var post = new HarmonyMethod(typeof(Plugin).GetMethod("AfterListChange", BindingFlags.Static | BindingFlags.NonPublic));
            // Planet page laid out (runs after UXTweaks' own postfix on the same method).
            var rebuild = AccessTools.Method(typeof(ObjectInfoWindow), "RebuildLayout");
            if (rebuild != null) { var hm = new HarmonyMethod(typeof(Plugin).GetMethod("AfterRebuild", BindingFlags.Static | BindingFlags.NonPublic)); hm.after = new[] { "com.mod.solarexpanse.uxtweaks" }; h.Patch(rebuild, postfix: hm); n++; }
            // List refilled (queue add / reorder / finish): the page is not laid out again by the game.
            var setData = AccessTools.Method(typeof(UIRocketList), "SetData");
            if (setData != null) { h.Patch(setData, postfix: post); n++; }
            // UXTweaks (and UXTweaks Trim, which calls it again when rows change) lifts the row cap: put it back.
            var uxt = AccessTools.TypeByName("SolarExpanseUXTweaks.Patches.ObjectInfoListExpansionPatch");
            var expand = uxt == null ? null : AccessTools.Method(uxt, "ExpandList");
            if (expand != null) { h.Patch(expand, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("AfterUxExpand", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
            else if (uxt != null) Logger.LogWarning("UXTweaks ExpandList not found (UXTweaks updated?); relying on page layout hooks only");
            Logger.LogInfo("Spacecraft List Scroll 1.0.0: " + n + " hooks, VisibleRows=" + Rows + ", launch vehicles=" + launchVehicles.Value + ", UXTweaks " + (uxt != null ? "found" : "not loaded"));
        }

        static int Rows { get { return Math.Max(3, visibleRows.Value); } }

        static bool Ours(object list, out ObjectInfoWindow w)
        {
            w = null;
            var rl = list as UIRocketList;
            if (rl == null) return false;
            for (var p = rl.transform.parent; p != null && w == null; p = p.parent) w = p.GetComponent<ObjectInfoWindow>();
            if (w == null) return false;   // the mission planner's lists are left alone
            if (ReferenceEquals(fRocketList.GetValue(w), rl)) return true;
            return launchVehicles.Value && fLvList != null && ReferenceEquals(fLvList.GetValue(w), rl);
        }

        static void AfterRebuild(ObjectInfoWindow __instance)
        {
            try
            {
                if (__instance == null) return;
                bool any = Cap(fRocketList.GetValue(__instance) as UIRocketList);
                if (launchVehicles.Value && fLvList != null) any |= Cap(fLvList.GetValue(__instance) as UIRocketList);
                if (any) Relayout(__instance);
                if (dumped++ < 1) Dump(fRocketList.GetValue(__instance) as UIRocketList);
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Page layout skipped: " + e.Message); }
        }

        static void AfterListChange(UIRocketList __instance)
        {
            if (busy) return;
            try
            {
                ObjectInfoWindow w;
                if (!Ours(__instance, out w)) return;
                Cap(__instance);
                Relayout(w);
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("List update skipped: " + e.Message); }
        }

        static void AfterUxExpand(MonoBehaviour __0)
        {
            try
            {
                ObjectInfoWindow w;
                if (Ours(__0, out w)) Cap((UIRocketList)__0);
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("UXTweaks re-cap skipped: " + e.Message); }
        }

        // The game's own scrolling list: height = min(rows, cap) x row height, scrollbar when there are more.
        static bool Cap(UIRocketList list)
        {
            if (list == null) return false;
            var sr = fScroll.GetValue(list) as ScrollRect;
            if (sr == null) return false;
            int cap = Rows;
            int rows = 0;
            var created = fCreatRows.GetValue(list) as System.Collections.IEnumerable;
            if (created != null) foreach (var r in created) { var c = r as Component; if (c != null && c.gameObject.activeSelf) rows++; }
            float rowH = (float)fRowHeight.GetValue(list);
            if (rowH <= 0f && created != null)
                foreach (var r in created) { var c = r as Component; var rt = c != null ? c.transform as RectTransform : null; if (rt != null && rt.rect.height > 0f) { rowH = rt.rect.height; break; } }
            fMaxRows.SetValue(list, cap);
            if (fExpanded != null) fExpanded.SetValue(list, false);
            bool scroll = rows > cap;
            sr.vertical = scroll;
            sr.horizontal = false;
            if (sr.verticalScrollbar != null) sr.verticalScrollbar.gameObject.SetActive(scroll);
            var srt = sr.transform as RectTransform;
            if (srt == null || rowH <= 0f) return false;
            float want = Math.Min(rows, cap) * rowH;   // same formula as UIList.ConformSizeAndScrollbarsToVisibleContent
            var le = sr.GetComponent<LayoutElement>();
            if (le != null && le.preferredHeight >= 0f) le.preferredHeight = want;
            if (Math.Abs(srt.rect.height - want) <= 0.5f) return false;
            srt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, want);
            if (!scroll && sr.content != null) sr.content.anchoredPosition = new Vector2(sr.content.anchoredPosition.x, 0f);
            if (applied++ < 10) Log.LogInfo((list.name ?? "list") + ": " + rows + " rows, showing " + Math.Min(rows, cap) + (scroll ? " (scrolls)" : "") + ", height " + want.ToString("0") + " px");
            return true;
        }

        // Lay the whole page out again so the sections under the list move with it.
        static void Relayout(ObjectInfoWindow w)
        {
            if (w == null || !w.gameObject.activeInHierarchy) return;
            busy = true;
            try { LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)w.transform); }
            finally { busy = false; }
        }

        // One-time log of how the list sits in the page, for future layout work.
        static void Dump(UIRocketList list)
        {
            if (list == null) return;
            var sr = fScroll.GetValue(list) as ScrollRect;
            var sb = new StringBuilder("Spacecraft list layout: maxRows=" + fMaxRows.GetValue(list) + " rowHeight=" + fRowHeight.GetValue(list));
            Transform t = sr != null ? sr.transform : list.transform;
            for (int i = 0; t != null && i < 8; i++, t = t.parent)
            {
                var rt = t as RectTransform;
                sb.Append("\n  ").Append(t.name).Append(" h=").Append(rt != null ? rt.rect.height.ToString("0") : "?");
                var vg = t.GetComponent<HorizontalOrVerticalLayoutGroup>();
                if (vg != null) sb.Append(" layout(ctrlH=").Append(vg.childControlHeight).Append(" expandH=").Append(vg.childForceExpandHeight).Append(")");
                var le = t.GetComponent<LayoutElement>();
                if (le != null) sb.Append(" LE(min=").Append(le.minHeight).Append(" pref=").Append(le.preferredHeight).Append(" ignore=").Append(le.ignoreLayout).Append(")");
                var csf = t.GetComponent<ContentSizeFitter>();
                if (csf != null) sb.Append(" fitter(v=").Append(csf.verticalFit).Append(")");
                if (t.GetComponent<RectMask2D>() != null || t.GetComponent<Mask>() != null) sb.Append(" mask");
                if (t.GetComponent<ObjectInfoWindow>() != null) break;
            }
            Log.LogInfo(sb.ToString());
        }
    }
}
