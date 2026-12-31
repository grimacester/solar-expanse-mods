// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Notices: an arrival also says what it brought, and the list of past notices scrolls, keeps more, and shows repeats once with a count.
// How: the game can add a line to a notice (extraString), it just doesn't for arrivals. The list gets a scroll area of its own inside
// the game's frame, and the game is told to put past notices there.
using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using CustomUpdate;
using Data.ScriptableObject;
using Extensions;
using Game.ObjectInfoDataScripts;
using Game.UI.MainWindow;
using HarmonyLib;
using Language;
using Manager;
using ScriptableObjectScripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CameraChanges
{
    static class Notices
    {
        const int MostItems = 6;
        static ConfigEntry<bool> cargo, group;
        static ConfigEntry<int> keep;
        internal static ConfigEntry<int> Height;
        static AccessTools.FieldRef<NotificationManager, string> extra;
        static AccessTools.FieldRef<NotificationManager, Transform> past;
        static AccessTools.FieldRef<NotificationManager, int> limit;
        static AccessTools.FieldRef<NotificationUI, TextMeshProUGUI> label;
        static ScrollRect area;
        static Transform newest;
        static int count;

        internal static void Settings(ConfigFile c)
        {
            cargo = c.Bind("Notices", "ArrivalCargo", true, "Arrival notices list the cargo.");
            group = c.Bind("Notices", "GroupRepeats", true, "Past notices with the same text are shown once, with a count.");
            keep = c.Bind("Notices", "KeepPastNotices", 100, new ConfigDescription("How many past notices are kept. The game keeps 10. Notices of other companies count too.", new AcceptableValueRange<int>(10, 300)));
            Height = c.Bind("Notices", "ListHeight", 340, new ConfigDescription("Height of the list of past notices before it scrolls.", new AcceptableValueRange<int>(120, 800)));
        }

        internal static string Patch(Harmony h)
        {
            extra = AccessTools.FieldRefAccess<NotificationManager, string>("extraString");
            past = AccessTools.FieldRefAccess<NotificationManager, Transform>("transformParentNotificationHistory");
            limit = AccessTools.FieldRefAccess<NotificationManager, int>("notificationsLimit");
            label = AccessTools.FieldRefAccess<NotificationUI, TextMeshProUGUI>("text");
            int n = Plugin.Hook(h, typeof(Notices), AccessTools.Method(typeof(Spacecraft), "ShowNotificationLand"), nameof(BeforeLand), nameof(AfterLand))
                  + Plugin.Hook(h, typeof(Notices), AccessTools.Method(typeof(NotificationManager), "ClearLastNotificationsIfOlderOrForced"), nameof(BeforeClear), nameof(AfterClear))
                  + Plugin.Hook(h, typeof(Notices), AccessTools.Method(typeof(NotificationManager), "ShowHistory"), null, nameof(AfterShow));
            return "notices " + n + "/3";
        }

        // ---- what an arrival brought ----

        static void BeforeLand(Spacecraft __instance)
        {
            if (!cargo.Value) return;
            try
            {
                var m = __instance.GetMissionInfo();
                if (m == null || m.company == null || !m.company.IsPlayer || __instance.CargoAll == null) return;
                string line = Line(__instance.CargoAll);
                if (line == null) return;
                var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
                var notice = nm.GetNotification(__instance.GetTypeSpaceCraft().LowOrbitContainer ? (ENotificationActionAfterClick)32 : ENotificationActionAfterClick.RocketLand);
                if (notice == null) return;
                notice.addExtraText = true;                       // the game's own switch for the extra line
                extra(nm) = line;
            }
            catch (Exception e) { Plugin.Warn("Arrival cargo", e); }
        }

        static void AfterLand()
        {
            try { extra(MonoBehaviourSingleton<NotificationManager>.Instance) = ""; }
            catch (Exception e) { Plugin.Warn("Arrival cargo", e); }
        }

        static string Line(CargoAll all)
        {
            var mass = new Dictionary<ResourceDefinition, double>();
            var modules = new Dictionary<string, int>();
            int crew = 0;
            foreach (var part in new[] { all.listCargo, all.listCargoToOrbit })
            {
                if (part == null) continue;
                foreach (var c in part)
                {
                    if (c == null || c.IsCargoFuelSpecial || c.IsCargoLifeSupportSpecial) continue;      // what the ship itself uses
                    if (c.crew || c.resourceTypeType == EResourceTypeType.crew) crew += c.crewValue;
                    else if (c.resourceTypeType == EResourceTypeType.modules)
                    {
                        if (c.moduleData == null) continue;
                        int n; modules.TryGetValue(c.moduleData.ID, out n); modules[c.moduleData.ID] = n + 1;
                    }
                    else if (c.resourceType != null)
                    {
                        double left = c.cargoMass - c.massUseInFly, n;
                        if (left <= 0.0) continue;
                        mass.TryGetValue(c.resourceType, out n); mass[c.resourceType] = n + left;
                    }
                }
            }
            var items = new List<string>();
            foreach (var m in modules) items.Add((m.Value > 1 ? m.Value + "x " : "") + LEManager.Get(m.Key, null));
            if (crew > 0) items.Add(crew + " " + LEManager.Get("ToolTip_id_resource_human", null));
            var heavy = new List<KeyValuePair<ResourceDefinition, double>>(mass);
            heavy.Sort((a, b) => b.Value.CompareTo(a.Value));
            foreach (var r in heavy) items.Add(r.Key.IconString + " " + MyExtensions.ToPostfixString(r.Value, LEManager.Get("UI.MassFormat", null)) + " " + LEManager.Get(r.Key.ID, null));
            if (items.Count == 0) return null;
            var s = new StringBuilder(LEManager.Get("PlanMissionInfoLeft.CARGO", "Cargo")).Append(": ");
            for (int i = 0; i < items.Count && i < MostItems; i++) s.Append(i > 0 ? ", " : "").Append(items[i]);
            if (items.Count > MostItems) s.Append(", +").Append(items.Count - MostItems);
            return s.ToString();
        }

        // ---- past notices ----

        static void BeforeClear(NotificationManager __instance)
        {
            try
            {
                if (area == null) Build(__instance);
                limit(__instance) = keep.Value;
            }
            catch (Exception e) { Plugin.Warn("Past notices", e); }
        }

        static void Build(NotificationManager nm)
        {
            var frame = past(nm) as RectTransform;
            var old = frame == null ? null : frame.GetComponent<VerticalLayoutGroup>();
            if (old == null) throw new Exception("list not as expected");

            var view = Child("Past notices", frame);
            var size = view.gameObject.AddComponent<LayoutElement>();
            float width = frame.rect.width - old.padding.left - old.padding.right;
            view.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            view.gameObject.AddComponent<RectMask2D>();
            view.gameObject.AddComponent<Image>().color = Color.clear;                        // catches the wheel between the rows
            var rows = Child("Rows", view);
            rows.anchorMin = new Vector2(0f, 1f); rows.anchorMax = Vector2.one; rows.pivot = new Vector2(0f, 1f); rows.sizeDelta = Vector2.zero;
            var g = rows.gameObject.AddComponent<VerticalLayoutGroup>();
            g.spacing = old.spacing;
            g.childControlWidth = old.childControlWidth; g.childControlHeight = old.childControlHeight;
            g.childForceExpandWidth = old.childForceExpandWidth; g.childForceExpandHeight = old.childForceExpandHeight;
            g.childScaleWidth = old.childScaleWidth; g.childScaleHeight = old.childScaleHeight;
            rows.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var bar = Child("Bar", view);
            bar.anchorMin = new Vector2(1f, 0f); bar.anchorMax = Vector2.one; bar.pivot = new Vector2(1f, 0.5f); bar.sizeDelta = new Vector2(5f, 0f);
            bar.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.4f);
            var handle = Child("Handle", bar);
            handle.sizeDelta = Vector2.zero;
            var paint = handle.gameObject.AddComponent<Image>(); paint.color = new Color(1f, 1f, 1f, 0.5f);
            var sb = bar.gameObject.AddComponent<Scrollbar>();
            sb.handleRect = handle; sb.targetGraphic = paint; sb.direction = Scrollbar.Direction.BottomToTop;

            var sr = view.gameObject.AddComponent<ScrollRect>();
            sr.content = rows; sr.viewport = view; sr.horizontal = false; sr.movementType = ScrollRect.MovementType.Clamped; sr.scrollSensitivity = 30f;
            sr.verticalScrollbar = sb; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            var fit = view.gameObject.AddComponent<PastNotices>();
            fit.Rows = rows; fit.Size = size;

            for (int i = 0; i < frame.childCount;)
            {
                var c = frame.GetChild(i);
                if (c != view && c.GetComponent<NotificationUI>() != null) c.SetParent(rows, false); else i++;
            }
            past(nm) = rows;
            area = sr; newest = null; count = 0;
        }

        static RectTransform Child(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static void AfterClear()
        {
            if (area == null || !group.Value) return;
            try
            {
                var rows = area.content;
                if (rows.childCount == 0 || (rows.GetChild(0) == newest && rows.childCount == count)) return;
                var first = new Dictionary<string, NotificationUI>();
                for (int i = 0; i < rows.childCount;)
                {
                    var ui = rows.GetChild(i).GetComponent<NotificationUI>();
                    if (ui == null || ui.notification == null || label(ui) == null) { i++; continue; }
                    string key = (ui.Company == null ? 0 : ui.Company.GetInstanceID()) + "|" + ui.notification.ID + "|" + label(ui).text;
                    NotificationUI top;
                    if (!first.TryGetValue(key, out top)) { first.Add(key, ui); i++; continue; }
                    var had = ui.GetComponent<Repeats>();
                    var r = top.GetComponent<Repeats>();
                    if (r == null) r = top.gameObject.AddComponent<Repeats>();
                    r.Add(had == null ? 1 : had.Times, label(top));
                    ui.transform.SetParent(null);
                    UnityEngine.Object.Destroy(ui.gameObject);
                }
                newest = rows.GetChild(0); count = rows.childCount;
            }
            catch (Exception e) { Plugin.Warn("Repeats", e); }
        }

        static void AfterShow() { if (area != null) area.verticalNormalizedPosition = 1f; }
    }

    // The scroll area is as high as its rows, up to the chosen height.
    public class PastNotices : MonoBehaviour
    {
        internal RectTransform Rows;
        internal LayoutElement Size;

        void LateUpdate()
        {
            float h = Mathf.Min(Rows.rect.height, Notices.Height.Value);
            if (Mathf.Abs(Size.preferredHeight - h) > 0.5f) Size.preferredHeight = Size.minHeight = h;
        }
    }

    // How often a past notice came, written at its right edge.
    public class Repeats : MonoBehaviour
    {
        internal int Times = 1;
        TextMeshProUGUI badge;

        internal void Add(int more, TextMeshProUGUI like)
        {
            Times += more;
            if (badge == null)
            {
                var go = new GameObject("Times", typeof(RectTransform)) { layer = gameObject.layer };
                go.transform.SetParent(transform, false);
                go.AddComponent<LayoutElement>().ignoreLayout = true;
                var rt = (RectTransform)go.transform;
                rt.anchorMin = new Vector2(1f, 0f); rt.anchorMax = Vector2.one; rt.pivot = new Vector2(1f, 0.5f);
                rt.sizeDelta = new Vector2(50f, 0f); rt.anchoredPosition = new Vector2(-10f, 0f);
                badge = go.AddComponent<TextMeshProUGUI>();
                badge.font = like.font; badge.fontSharedMaterial = like.fontSharedMaterial; badge.fontSize = like.fontSize;
                badge.alignment = TextAlignmentOptions.MidlineRight; badge.raycastTarget = false; badge.enableWordWrapping = false;
                var m = like.margin; m.z += 50f; like.margin = m;
            }
            badge.text = "x" + Times;
        }
    }
}
