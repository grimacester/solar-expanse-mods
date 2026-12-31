// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Lists on a planet's page show all their rows instead of two or three; spacecraft and launch vehicles scroll after four.
// How: the game sizes each list to (rows, but at most maxRows) x rowHeight. This raises maxRows, and Keeper corrects the height when
// rows are taller than the game expects or arrive later, then lets the page lay itself out again.
// The icon grids have eight columns, but with up to two rows the game spaces them so wide that the eighth is cut off: they get the smaller
// gap the game uses for longer lists. Should even that not fit, the grid gets fewer columns.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Game.UI.Windows.Windows;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace CameraChanges
{
    static class PageLists
    {
        internal static ConfigEntry<bool> ShowAll, FitIcons;
        internal static ConfigEntry<int> ShipRows;
        static readonly FieldInfo[] all = new FieldInfo[6];
        static readonly string[] names = { "facilityList", "resourcesList", "resourcesListExplore", "missionsList", "rocketList", "launchVehicleList" };

        internal static void Settings(ConfigFile c)
        {
            ShowAll = c.Bind("Planet page", "ShowWholeLists", true, "Facilities, resources, deposits and missions show all their rows.");
            ShipRows = c.Bind("Planet page", "ShipRows", 4, new ConfigDescription("Rows the spacecraft and launch vehicle lists show before they scroll.", new AcceptableValueRange<int>(3, 50)));
            FitIcons = c.Bind("Planet page", "FitIcons", true, "As many icons in a row as fit, so the last one is not cut off.");
        }

        internal static string Patch(Harmony h)
        {
            for (int i = 0; i < names.Length; i++) all[i] = AccessTools.Field(typeof(ObjectInfoWindow), names[i]);
            return "page lists " + Plugin.Hook(h, typeof(PageLists), AccessTools.Method(typeof(ObjectInfoWindow), "RebuildLayout"), nameof(BeforeLayout), null) + "/1";
        }

        static void BeforeLayout(ObjectInfoWindow __instance)
        {
            if (__instance.GetComponent<Keeper>() != null) return;
            var k = __instance.gameObject.AddComponent<Keeper>();
            for (int i = 0; i < all.Length; i++)
                try
                {
                    var list = all[i] == null ? null : all[i].GetValue(__instance) as MonoBehaviour;
                    if (list != null) k.Lists.Add(new PageList(list, i >= 4));
                }
                catch (Exception e) { Plugin.Warn("Page list " + names[i], e); }
        }
    }

    sealed class PageList
    {
        readonly MonoBehaviour list;
        readonly bool ships;
        readonly FieldInfo maxRows, columns, rowHeight, expanded, made, blocked;
        readonly ScrollRect scroll;
        readonly RectTransform box;
        readonly GridLayoutGroup grid;
        float seenBox = -1f, seenContent = -1f;

        internal PageList(MonoBehaviour list, bool ships)
        {
            this.list = list; this.ships = ships;
            var t = list.GetType();
            maxRows = Need(t, "maxRows"); columns = Need(t, "itemsInARow"); rowHeight = Need(t, "rowHeight");
            expanded = Need(t, "listViewExpanded"); made = Need(t, "creatRows"); blocked = Need(t, "blockConformSizeAndScrollbarsToVisibleContent");
            scroll = Need(t, "scrollView").GetValue(list) as ScrollRect;
            if (scroll == null || scroll.content == null) throw new Exception("no scroll area");
            box = (RectTransform)scroll.transform;
            var parent = Need(t, "parentPrefab").GetValue(list) as Transform;
            grid = parent == null ? null : parent.GetComponent<GridLayoutGroup>();
            if (ships) maxRows.SetValue(list, PageLists.ShipRows.Value);
            else if (PageLists.ShowAll.Value) maxRows.SetValue(list, 1000);
            FitIcons();
        }

        static FieldInfo Need(Type t, string name)
        {
            var f = AccessTools.Field(t, name);
            if (f == null) throw new MissingFieldException(t.Name, name);
            return f;
        }

        void FitIcons()
        {
            if (!PageLists.FitIcons.Value || grid == null || grid.constraint != GridLayoutGroup.Constraint.FixedColumnCount) return;
            var spread = scroll.GetComponentInChildren<GridLayoutViewportExpand>(true);
            float gap = spread != null ? spread.gridSpacingMax : grid.spacing.x;
            float room = box.rect.width - grid.padding.left - grid.padding.right;
            int fit = Mathf.FloorToInt((room + gap) / (grid.cellSize.x + gap));
            if (spread != null && fit < grid.constraintCount && Mathf.FloorToInt((room + spread.gridSpacingMin) / (grid.cellSize.x + spread.gridSpacingMin)) >= grid.constraintCount)
            {
                spread.gridSpacingMax = spread.gridSpacingMin;                          // all of them fit with the smaller gap the game uses for long lists
                return;
            }
            if (fit < 3 || fit >= grid.constraintCount) return;
            if ((int)columns.GetValue(list) == grid.constraintCount) columns.SetValue(list, fit);
            grid.constraintCount = fit;
            if (spread != null && PageLists.ShowAll.Value) spread.maxRows = 1000;       // the game squeezes the icons when there are more than two rows
        }

        // Returns true when the height changed, by the game or here, so that what is below has to move.
        internal bool Check()
        {
            if (scroll == null || !scroll.gameObject.activeInHierarchy) { seenBox = -1f; return false; }
            float high = box.rect.height, content = scroll.content.rect.height;
            if (high == seenBox && content == seenContent) return false;
            if (!(bool)expanded.GetValue(list) && !(bool)blocked.GetValue(list) && (ships || PageLists.ShowAll.Value))
            {
                int n = 0;
                foreach (var r in (IEnumerable)made.GetValue(list)) { var c = r as Component; if (c != null && c.gameObject.activeSelf) n++; }
                int per = Mathf.Max(1, (int)columns.GetValue(list));
                float row = (float)rowHeight.GetValue(list), game = (n + per - 1) / per * row, want = Mathf.Max(game, content);
                if (ships) want = Mathf.Min(want, (int)maxRows.GetValue(list) * row);
                if (n == 0) want = game;
                if (Mathf.Abs(want - high) > 1f) { box.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, want); high = box.rect.height; }
                if (ships && content > high + 1f && scroll.verticalScrollbar != null) scroll.verticalScrollbar.gameObject.SetActive(true);   // the game lets a list scroll only while its bar shows
            }
            bool moved = Mathf.Abs(high - seenBox) > 0.5f;
            seenBox = high; seenContent = content;
            return moved;
        }

        internal void Relay() { LayoutRebuilder.MarkLayoutForRebuild(box); }
    }

    public class Keeper : MonoBehaviour
    {
        internal readonly List<PageList> Lists = new List<PageList>();

        void LateUpdate()
        {
            try { foreach (var l in Lists) if (l.Check()) l.Relay(); }
            catch (Exception e) { Plugin.Warn("Page lists", e); enabled = false; }
        }
    }
}
