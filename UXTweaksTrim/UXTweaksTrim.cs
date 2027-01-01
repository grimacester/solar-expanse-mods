// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// UXTweaks Trim 1.6.5 - BepInEx 5 plugin for Solar Expanse.
// Fixes for problems UXTweaks causes or leaves, in one place (bundled with the compatibility patches).
// 1.6.0: SPACECRAFT / LAUNCH VEHICLES lists on a planet or station page ran down over the sections
// below once 4+ ships were queued. UXTweaks lifts the lists' row cap (maxRows 1000), and a queue add
// only refills the list (UIRocketList.SetData), which never lays the page out again. These two lists
// now keep the game's own scrolling behaviour: up to ShipListVisibleRows rows, then a scrollbar, and
// the page is laid out again whenever they change. See class ShipLists.
// 1.6.1: 1.6.0 hooked only page layout (SetData is overloaded, so the hook threw and took the
// UXTweaks hook with it), and the late-row resize grew the ship lists back to every row.
// 1.6.3: the counter UXTweaks puts on every row of the notification list asked for a private copy of the font's material, and
// Unity keeps those copies until the game is closed (3,400 in 50 game years). It now uses the font's shared material.
// UXTweaks 1.4.0 has no config. This switches off its planet-page additions (SimpleTweaks'
// FullCycle covers them) and keeps everything else, notably the "Delivered: ..." cargo line on
// arrival notifications. It does this by skipping UXTweaks' own helper methods, so it works no
// matter when UXTweaks applies its patches. Delete the folder to undo.
// 1.1.0: fixes planet-page lists (cyclic routes especially) showing only a few rows. UXTweaks' list
// expansion sizes each list ONCE, when the info window lays itself out, to the rows that exist at that
// moment, and turns scrolling off. Cyclic route rows are filled in after that, so the list stayed
// e.g. 3 rows tall with no scrollbar until the dropdown was toggled. This re-runs UXTweaks' sizing
// whenever a list's row count changes.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Game.UI.Windows.Windows;

namespace UXTweaksTrim
{
    [BepInPlugin("com.grimacester.solarexpanse.uxtweakstrim", "UXTweaks Trim", "1.6.5")]
    [BepInDependency("com.mod.solarexpanse.uxtweaks", BepInDependency.DependencyFlags.HardDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.uxtweakstrim";
        static bool started;
        static BepInEx.Logging.ManualLogSource Log;

        // UXTweaks list-expansion internals (private static), used to re-size lists that grew late.
        static MethodInfo mExpandAll, mIsList, mGetAccess, mCount;
        static ObjectInfoWindow lastWindow;
        static readonly Dictionary<int, int> lastRows = new Dictionary<int, int>();
        bool resizeOn;
        float next;
        int fixes;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            bool cyc = Config.Bind("PlanetPage", "HideCyclicalRouteCargo", false, "Hide UXTweaks' cargo text on cyclical route rows (SimpleTweaks FullCycle shows this)").Value;
            bool one = Config.Bind("PlanetPage", "HideOneWayMissionCargo", false, "Hide UXTweaks' cargo icons on one-way mission rows").Value;
            bool exp = Config.Bind("PlanetPage", "DisableListExpansion", false, "Stop UXTweaks resizing planet-page lists to show every row").Value;
            bool fix = Config.Bind("PlanetPage", "ResizeListsWhenRowsChange", true, "Re-size UXTweaks' expanded lists when rows are added after the window opened (fixes cyclic routes showing only a few rows)").Value;
            // 1.5.1: the 8th icon was cut off again after 1.5.0, so the cap is back on by default (new key, so the old 0 does not carry over).
            maxPerRow = Config.Bind("PlanetPage", "MaxIconsPerRow", 7, "Most icons per row in planet / asteroid page grids (facilities, resources, deposits); 0 = off (game layout). Without a cap the game fits 8 and the 8th is cut off").Value;
            var h = new Harmony(HarmonyId);
            var skip = new HarmonyMethod(typeof(Plugin).GetMethod("Skip", BindingFlags.Static | BindingFlags.NonPublic));
            int n = 0;
            if (cyc) n += Off(h, skip, "SolarExpanseUXTweaks.Patches.ObjectInfoCyclicalMissionResourcesPatch", "AddCyclicalMissionResources");
            if (one) n += Off(h, skip, "SolarExpanseUXTweaks.Patches.ObjectInfoOneWayMissionCargoPatch", "AddMissionCargoIcons");
            if (exp) n += Off(h, skip, "SolarExpanseUXTweaks.Patches.ObjectInfoListExpansionPatch", "ExpandObjectInfoLists");
            if (fix && !exp)
            {
                var t = AccessTools.TypeByName("SolarExpanseUXTweaks.Patches.ObjectInfoListExpansionPatch");
                if (t != null)
                {
                    mExpandAll = AccessTools.Method(t, "ExpandObjectInfoLists");
                    mIsList = AccessTools.Method(t, "IsObjectInfoUiList");
                    mGetAccess = AccessTools.Method(t, "GetAccess");
                    mCount = AccessTools.Method(t, "CountActiveRows");
                }
                if (mExpandAll != null && mIsList != null && mGetAccess != null && mCount != null) resizeOn = true;
                else Logger.LogWarning("UXTweaks list sizing not found (UXTweaks updated?); late-row resize off");
            }
            var rebuild = AccessTools.Method(typeof(ObjectInfoWindow), "RebuildLayout");
            if (rebuild != null && (resizeOn || maxPerRow > 0))
                h.Patch(rebuild, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("RebuildPost", BindingFlags.Static | BindingFlags.NonPublic)));
            int shipRows = Config.Bind("PlanetPage", "ShipListVisibleRows", 4, "Rows the SPACECRAFT and LAUNCH VEHICLES lists show before they scroll (3 or more; 0 = UXTweaks behaviour, show every row)").Value;
            bool shipLv = Config.Bind("PlanetPage", "ShipListIncludeLaunchVehicles", true, "Also make the LAUNCH VEHICLES list scroll the same way").Value;
            int shipHooks = shipRows > 0 ? ShipLists.Init(h, Logger, shipRows, shipLv) : 0;
            Logger.LogInfo("UXTweaks Trim 1.6.5: maxPerRow=" + maxPerRow + ", cyclical=" + cyc + ", oneWay=" + one + ", listExpansion off=" + exp + ", resize on row change=" + resizeOn + ", ship lists " + (shipHooks > 0 ? Math.Max(3, shipRows) + " rows (" + shipHooks + " hooks)" : "off") + ", " + n + " UXTweaks features switched off, shared font material in " + SharedFonts(h) + "/2 places");
        }

        // Reading or setting TMP_Text.fontMaterial makes a copy of the material that nothing ever destroys.
        int SharedFonts(Harmony h)
        {
            int n = 0;
            var swap = new HarmonyMethod(typeof(Plugin).GetMethod("UseSharedMaterial", BindingFlags.Static | BindingFlags.NonPublic));
            foreach (var place in new[] { "NotificationHistoryTweaks:EnsureCounterObject", "ObjectInfoMissionCargoText:Configure" })
                try
                {
                    var p = place.Split(':');
                    var t = AccessTools.TypeByName("SolarExpanseUXTweaks.Patches." + p[0]);
                    var m = t == null ? null : AccessTools.Method(t, p[1]);
                    if (m == null) { Logger.LogWarning("UXTweaks " + place + " not found (UXTweaks updated?); its font copies stay"); continue; }
                    h.Patch(m, transpiler: swap);
                    n++;
                }
                catch (Exception e) { Logger.LogWarning("Font material in " + place + " left alone: " + e.Message); }
            return n;
        }

        static IEnumerable<CodeInstruction> UseSharedMaterial(IEnumerable<CodeInstruction> code)
        {
            MethodInfo get = AccessTools.PropertyGetter(typeof(TMP_Text), "fontMaterial"), set = AccessTools.PropertySetter(typeof(TMP_Text), "fontMaterial");
            MethodInfo getShared = AccessTools.PropertyGetter(typeof(TMP_Text), "fontSharedMaterial"), setShared = AccessTools.PropertySetter(typeof(TMP_Text), "fontSharedMaterial");
            foreach (var c in code)
            {
                if (Equals(c.operand, get)) c.operand = getShared;
                else if (Equals(c.operand, set)) c.operand = setShared;
                yield return c;
            }
        }

        int Off(Harmony h, HarmonyMethod skip, string type, string method)
        {
            try
            {
                var t = AccessTools.TypeByName(type);
                var m = t == null ? null : AccessTools.Method(t, method);
                if (m == null) { Logger.LogWarning("UXTweaks " + type + "." + method + " not found (UXTweaks updated?); left on"); return 0; }
                h.Patch(m, prefix: skip);
                return 1;
            }
            catch (Exception e) { Logger.LogWarning("Could not switch off " + method + ": " + e.Message); return 0; }
        }

        static bool Skip() { return false; }

        // 1.5.0 (lag): 1.4.x walked every component of the planet page twice every 0.5 s, with reflection
        // calls per component, for as long as a planet page was open. Now the full scan runs only for a
        // few seconds after the page lays itself out (when rows arrive); the rest of the time a cheap check
        // every 2 s looks only at the lists found by that scan, and starts a new burst if one changed.
        static float burstUntil;
        static readonly List<MonoBehaviour> lists = new List<MonoBehaviour>();
        static readonly Dictionary<int, float> lastHeight = new Dictionary<int, float>();

        // Runs after UXTweaks' own postfix: remember the window and the row counts it was sized for.
        static void RebuildPost(ObjectInfoWindow __instance)
        {
            if (__instance == null) return;
            if (lastWindow != __instance) { lists.Clear(); lastHeight.Clear(); }
            lastWindow = __instance;
            burstUntil = Time.unscaledTime + 4f;
            if (mIsList != null) try { Snapshot(__instance, true, true); } catch { }
        }

        static ScrollRectGetter scroll = new ScrollRectGetter();
        class ScrollRectGetter
        {
            readonly Dictionary<Type, FieldInfo> f = new Dictionary<Type, FieldInfo>();
            public UnityEngine.UI.ScrollRect Get(MonoBehaviour mb)
            {
                FieldInfo fi;
                if (!f.TryGetValue(mb.GetType(), out fi)) { fi = AccessTools.Field(mb.GetType(), "scrollView"); f[mb.GetType()] = fi; }
                return fi != null ? fi.GetValue(mb) as UnityEngine.UI.ScrollRect : null;
            }
        }

        // Returns true when any list's active row count (or content height) differs from the last sizing.
        // full = walk the whole window and refresh the list cache; otherwise only the cached lists.
        static bool Snapshot(ObjectInfoWindow w, bool store, bool full)
        {
            bool changed = false;
            if (full)
            {
                lists.Clear();
                foreach (var mb in w.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && (bool)mIsList.Invoke(null, new object[] { mb })) lists.Add(mb);
            }
            foreach (var mb in lists)
            {
                if (mb == null) { changed = true; continue; }
                var acc = mGetAccess.Invoke(null, new object[] { mb.GetType() });
                int rows = (int)mCount.Invoke(null, new object[] { mb, acc });
                int id = mb.GetInstanceID(), old;
                if (!lastRows.TryGetValue(id, out old) || old != rows) { changed = true; if (store) lastRows[id] = rows; }
                var sr = scroll.Get(mb);
                if (sr != null && sr.content != null)
                {
                    float hgt = sr.content.rect.height, oh;
                    if (!lastHeight.TryGetValue(id, out oh) || Math.Abs(oh - hgt) > 2f) { changed = true; lastHeight[id] = hgt; }
                }
            }
            return changed;
        }

        void Update()
        {
            float now = Time.unscaledTime;
            if (now < next) return;
            bool burst = now < burstUntil;
            next = now + (burst ? 0.5f : 2f);
            var w = lastWindow;
            if (w == null || !w.gameObject.activeInHierarchy) return;
            try { if (maxPerRow > 0) CapColumns(w); } catch { }   // 1.5.1: every check, not only in a burst (grids filled later kept 8)
            if (!resizeOn) return;
            try
            {
                bool changed = Snapshot(w, false, burst);
                if (changed && !burst) { burstUntil = now + 2f; Snapshot(w, false, true); }
                if (changed)
                {
                    mExpandAll.Invoke(null, new object[] { w });
                    Snapshot(w, true, false);
                    if (fixes++ < 10) Log.LogInfo("Planet page list grew after layout; re-sized it to show every row");
                }
                if (burst || changed) FitToContent(w);
            }
            catch (Exception e) { if (fixes++ < 10) Log.LogWarning("List re-size skipped: " + (e.InnerException ?? e).Message); }
        }
        // 1.2.0: rows that UXTweaks does not count (e.g. the cyclic route rows added to Planned Missions)
        // still sit in the list's content; UXTweaks sized the list from its own row count, so they
        // were cut off with scrolling disabled (Ceres showed 3 of many). Grow any expanded list (scrolling
        // off) to the real height of its content.
        static readonly Dictionary<Type, FieldInfo> scrollField = new Dictionary<Type, FieldInfo>();
        void FitToContent(ObjectInfoWindow w)
        {
            bool any = false;
            foreach (var mb in lists.ToArray())
            {
                if (mb == null || !mb.gameObject.activeInHierarchy) continue;
                FieldInfo f;
                if (!scrollField.TryGetValue(mb.GetType(), out f)) { f = AccessTools.Field(mb.GetType(), "scrollView"); scrollField[mb.GetType()] = f; }
                var sr = f != null ? f.GetValue(mb) as UnityEngine.UI.ScrollRect : null;
                if (sr == null || sr.vertical || sr.content == null) continue;   // only lists UXTweaks expanded
                if (ShipLists.IsShipList(mb)) continue;                          // 1.6.1: capped ship lists
                var srt = sr.transform as RectTransform;
                var view = sr.viewport != null ? sr.viewport : srt;
                float content = Math.Max(sr.content.rect.height, UnityEngine.UI.LayoutUtility.GetPreferredHeight(sr.content));
                float shown = view.rect.height;
                if (content <= shown + 2f) continue;
                srt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, srt.rect.height + (content - shown));
                var le = sr.GetComponent<UnityEngine.UI.LayoutElement>();
                if (le != null) { le.preferredHeight = srt.rect.height; le.minHeight = Math.Min(le.minHeight, srt.rect.height); }
                any = true;
                if (fitLogs++ < 10) Log.LogInfo("Planet page list " + mb.GetType().Name + " grown from " + shown.ToString("0") + " to " + content.ToString("0") + " px to show every row");
            }
            if (any) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)w.transform);
            // 1.4.0: the page's own (outer) scroll area could stay sized for the old content, so the last
            // rows (cyclic routes under Planned Missions) could not be scrolled to until the section was
            // closed and reopened. Re-lay out any scrolling content whose height lags its real height.
            // 1.4.1: switched off; it shrank the Planned Missions list to one scrolling row.
            if (false)
            foreach (var sr in w.GetComponentsInChildren<UnityEngine.UI.ScrollRect>(false))
            {
                if (sr == null || !sr.vertical || sr.content == null) continue;
                float pref = UnityEngine.UI.LayoutUtility.GetPreferredHeight(sr.content);
                if (pref <= 0 || Math.Abs(sr.content.rect.height - pref) <= 2f) continue;
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(sr.content);
                if (Math.Abs(sr.content.rect.height - pref) > 2f && sr.content.GetComponent<UnityEngine.UI.ContentSizeFitter>() != null)
                    sr.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, pref);
                if (fitLogs++ < 10) Log.LogInfo("Scroll area re-sized to " + pref.ToString("0") + " px so the bottom rows can be reached");
            }
        }
        int fitLogs;

        // 1.2.0: planet / asteroid page icon grids (facilities, resources, deposits) fit 8 icons per row
        // in the space the game gives them, so the 8th was cut off at the right edge. Cap icon grids at
        // MaxItemsPerRow columns. Wide grids (mission rows and other full-width lists) are left alone.
        static int maxPerRow;
        static readonly Dictionary<Type, FieldInfo> rowField = new Dictionary<Type, FieldInfo>();
        void CapColumns(ObjectInfoWindow w)
        {
            bool any = false;
            foreach (var g in w.GetComponentsInChildren<UnityEngine.UI.GridLayoutGroup>(false))
            {
                if (g == null || g.cellSize.x <= 0 || g.cellSize.x > 200) continue;   // icon grids only
                if (g.constraint == UnityEngine.UI.GridLayoutGroup.Constraint.FixedColumnCount && g.constraintCount <= maxPerRow) continue;
                if (g.constraint == UnityEngine.UI.GridLayoutGroup.Constraint.FixedRowCount) continue;
                g.constraint = UnityEngine.UI.GridLayoutGroup.Constraint.FixedColumnCount;
                g.constraintCount = maxPerRow;
                any = true;
                // Keep the list's own items-per-row in step so UXTweaks / the game size it correctly.
                foreach (var mb in g.GetComponentsInParent<MonoBehaviour>(true))
                {
                    if (mIsList == null || mb == null || !(bool)mIsList.Invoke(null, new object[] { mb })) continue;
                    FieldInfo f;
                    if (!rowField.TryGetValue(mb.GetType(), out f)) { f = AccessTools.Field(mb.GetType(), "itemsInARow"); rowField[mb.GetType()] = f; }
                    if (f != null && (int)f.GetValue(mb) > maxPerRow) f.SetValue(mb, maxPerRow);
                    break;
                }
                if (capLogs++ < 10) Log.LogInfo("Icon grid " + g.name + " capped at " + maxPerRow + " per row");
            }
            if (any)
            {
                lastRows.Clear();   // row heights changed: let the sizing run again
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)w.transform);
            }
        }
        int capLogs;
    }

    // 1.6.0: planet/station page SPACECRAFT and LAUNCH VEHICLES lists (ObjectInfoWindow.rocketList /
    // launchVehicleList, both UIRocketList). Game: UIList.ConformSizeAndScrollbarsToVisibleContent sizes
    // the list to min(maxRows, rows) x rowHeight; UXTweaks sets maxRows 1000 and scrolling off.
    // UIRocketList.SetData re-lays out only the mission planner, so on the planet page the sections
    // below stayed put while the list grew over them. Here: cap back to VisibleRows, scroll beyond,
    // and lay the page out after every change.
    static class ShipLists
    {
        static BepInEx.Logging.ManualLogSource Log;
        static int cap;
        static bool withLv;
        static FieldInfo fRocketList, fLvList, fMaxRows, fRowHeight, fExpanded, fScroll, fCreatRows;
        static int warned, applied, dumped;

        internal static int Init(Harmony h, BepInEx.Logging.ManualLogSource log, int rows, bool lv)
        {
            Log = log; cap = Math.Max(3, rows); withLv = lv;
            fRocketList = AccessTools.Field(typeof(ObjectInfoWindow), "rocketList");
            fLvList = AccessTools.Field(typeof(ObjectInfoWindow), "launchVehicleList");
            var b = typeof(Game.UI.Windows.Elements.ObjectInfoElements.UIRocketList).BaseType;
            while (b != null && !(b.IsGenericType && b.GetGenericTypeDefinition().Name.StartsWith("UIList`"))) b = b.BaseType;
            if (b != null)
            {
                fMaxRows = AccessTools.Field(b, "maxRows");
                fRowHeight = AccessTools.Field(b, "rowHeight");
                fExpanded = AccessTools.Field(b, "listViewExpanded");
                fScroll = AccessTools.Field(b, "scrollView");
                fCreatRows = AccessTools.Field(b, "creatRows");
            }
            if (fRocketList == null || fMaxRows == null || fRowHeight == null || fScroll == null || fCreatRows == null)
            { Log.LogWarning("Ship lists: game list fields not found (game updated?); left to UXTweaks"); return 0; }
            int n = 0;
            // Each hook on its own, so one failure doesn't drop the others (1.6.0 lost two that way).
            // Page laid out: after UXTweaks' own postfix on the same method.
            try
            {
                var rebuild = AccessTools.Method(typeof(ObjectInfoWindow), "RebuildLayout");
                if (rebuild != null) { var hm = new HarmonyMethod(typeof(ShipLists).GetMethod("AfterRebuild", BindingFlags.Static | BindingFlags.NonPublic)); hm.after = new[] { "com.mod.solarexpanse.uxtweaks" }; h.Patch(rebuild, postfix: hm); n++; }
            }
            catch (Exception e) { Log.LogWarning("Ship lists: RebuildLayout hook failed: " + e.Message); }
            // List refilled (queue add / reorder / finished ship). SetData is overloaded (UIRocketList's own
            // List<StackedRowRocketData> version and the base UIList ones), so pick the one UIRocketList declares.
            try
            {
                var rl = typeof(Game.UI.Windows.Elements.ObjectInfoElements.UIRocketList);
                MethodInfo setData = null;
                foreach (var m in rl.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (m.Name == "SetData" && m.GetParameters().Length == 1) { setData = m; break; }
                if (setData != null) { h.Patch(setData, postfix: new HarmonyMethod(typeof(ShipLists).GetMethod("AfterSetData", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
                else Log.LogWarning("Ship lists: UIRocketList.SetData not found (game updated?)");
            }
            catch (Exception e) { Log.LogWarning("Ship lists: SetData hook failed: " + e.Message); }
            // UXTweaks lifts the cap again (also when Plugin.Update re-runs its sizing): put it back.
            try
            {
                var t = AccessTools.TypeByName("SolarExpanseUXTweaks.Patches.ObjectInfoListExpansionPatch");
                var expand = t == null ? null : AccessTools.Method(t, "ExpandList");
                if (expand != null) { h.Patch(expand, postfix: new HarmonyMethod(typeof(ShipLists).GetMethod("AfterUxExpand", BindingFlags.Static | BindingFlags.NonPublic))); n++; }
                else Log.LogWarning("Ship lists: UXTweaks ExpandList not found (UXTweaks updated?); using page hooks only");
            }
            catch (Exception e) { Log.LogWarning("Ship lists: UXTweaks hook failed: " + e.Message); }
            return n;
        }

        // Plugin.FitToContent must leave the ship lists alone (it grew them back to every row).
        internal static bool IsShipList(MonoBehaviour mb)
        {
            ObjectInfoWindow w;
            return fRocketList != null && Ours(mb, out w);
        }

        static bool Ours(object list, out ObjectInfoWindow w)
        {
            w = null;
            var rl = list as Game.UI.Windows.Elements.ObjectInfoElements.UIRocketList;
            if (rl == null) return false;
            for (var p = rl.transform.parent; p != null && w == null; p = p.parent) w = p.GetComponent<ObjectInfoWindow>();
            if (w == null) return false;   // mission planner lists stay as they are
            if (ReferenceEquals(fRocketList.GetValue(w), rl)) return true;
            return withLv && fLvList != null && ReferenceEquals(fLvList.GetValue(w), rl);
        }

        static void AfterRebuild(ObjectInfoWindow __instance)
        {
            try
            {
                if (__instance == null) return;
                bool any = Cap(fRocketList.GetValue(__instance) as MonoBehaviour);
                if (withLv && fLvList != null) any |= Cap(fLvList.GetValue(__instance) as MonoBehaviour);
                if (any) Relayout(__instance);
                if (dumped++ < 1) Dump(fRocketList.GetValue(__instance) as MonoBehaviour);
            }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Ship lists: page layout skipped: " + e.Message); }
        }

        static void AfterSetData(MonoBehaviour __instance)
        {
            try { ObjectInfoWindow w; if (Ours(__instance, out w)) { Cap(__instance); Relayout(w); } }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Ship lists: list update skipped: " + e.Message); }
        }

        static void AfterUxExpand(MonoBehaviour __0)
        {
            try { ObjectInfoWindow w; if (Ours(__0, out w)) Cap(__0); }
            catch (Exception e) { if (warned++ < 3) Log.LogWarning("Ship lists: re-cap skipped: " + e.Message); }
        }

        // The game's own formula: height = min(rows, maxRows) x rowHeight; scrollbar only when there are more.
        static bool Cap(MonoBehaviour list)
        {
            if (list == null) return false;
            var sr = fScroll.GetValue(list) as UnityEngine.UI.ScrollRect;
            if (sr == null) return false;
            int rows = 0;
            float rowH = (float)fRowHeight.GetValue(list);
            var created = fCreatRows.GetValue(list) as System.Collections.IEnumerable;
            if (created != null)
                foreach (var r in created)
                {
                    var c = r as Component;
                    if (c == null || !c.gameObject.activeSelf) continue;
                    rows++;
                    var rt = c.transform as RectTransform;
                    if (rowH <= 0f && rt != null && rt.rect.height > 0f) rowH = rt.rect.height;
                }
            fMaxRows.SetValue(list, cap);
            if (fExpanded != null) fExpanded.SetValue(list, false);
            bool scroll = rows > cap;
            sr.vertical = scroll;
            sr.horizontal = false;
            if (sr.verticalScrollbar != null) sr.verticalScrollbar.gameObject.SetActive(scroll);
            var srt = sr.transform as RectTransform;
            if (srt == null || rowH <= 0f) return false;
            float want = Math.Min(rows, cap) * rowH;
            var le = sr.GetComponent<UnityEngine.UI.LayoutElement>();
            if (le != null && le.preferredHeight >= 0f) le.preferredHeight = want;
            if (Math.Abs(srt.rect.height - want) <= 0.5f) return false;
            srt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, want);
            if (!scroll && sr.content != null) sr.content.anchoredPosition = new Vector2(sr.content.anchoredPosition.x, 0f);
            if (applied++ < 10) Log.LogInfo("Ship list " + list.name + ": " + rows + " rows, showing " + Math.Min(rows, cap) + (scroll ? " (scrolls)" : "") + ", height " + want.ToString("0") + " px");
            return true;
        }

        static void Relayout(ObjectInfoWindow w)
        {
            if (w != null && w.gameObject.activeInHierarchy)
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)w.transform);
        }

        // One-time log of how the list sits in the page (for future layout work; see memory game/ui.md).
        static void Dump(MonoBehaviour list)
        {
            if (list == null) return;
            var sr = fScroll.GetValue(list) as UnityEngine.UI.ScrollRect;
            var sb = new System.Text.StringBuilder("Ship list layout: maxRows=" + fMaxRows.GetValue(list) + " rowHeight=" + fRowHeight.GetValue(list));
            Transform t = sr != null ? sr.transform : list.transform;
            for (int i = 0; t != null && i < 8; i++, t = t.parent)
            {
                var rt = t as RectTransform;
                sb.Append("\n  ").Append(t.name).Append(" h=").Append(rt != null ? rt.rect.height.ToString("0") : "?");
                var vg = t.GetComponent<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>();
                if (vg != null) sb.Append(" layout(ctrlH=").Append(vg.childControlHeight).Append(" expandH=").Append(vg.childForceExpandHeight).Append(")");
                var le = t.GetComponent<UnityEngine.UI.LayoutElement>();
                if (le != null) sb.Append(" LE(min=").Append(le.minHeight).Append(" pref=").Append(le.preferredHeight).Append(" ignore=").Append(le.ignoreLayout).Append(")");
                var csf = t.GetComponent<UnityEngine.UI.ContentSizeFitter>();
                if (csf != null) sb.Append(" fitter(v=").Append(csf.verticalFit).Append(")");
                if (t.GetComponent<UnityEngine.UI.RectMask2D>() != null || t.GetComponent<UnityEngine.UI.Mask>() != null) sb.Append(" mask");
                if (t.GetComponent<ObjectInfoWindow>() != null) break;
            }
            Log.LogInfo(sb.ToString());
        }
    }
}
