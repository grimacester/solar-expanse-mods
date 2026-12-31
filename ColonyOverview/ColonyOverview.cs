// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Colony Overview
// One button in the game's right-hand bar opens one window with four lists: power, life support, resources and launch windows.
// The window is a real game window (it closes with Escape, and opening another one replaces it) and does nothing while it is closed.
// The ideas come from Power Tracker and Life Support Tracker by jfmmm and Resource Tracker and Launch Windows by stockmaj;
// the code here is written from scratch.
// Files: ColonyOverview.cs (plugin, button), Window.cs (window and lists), Launch.cs (transfer search, alarms).
using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Game;
using Game.UI;
using Game.UI.MainWindow;
using HarmonyLib;
using Manager;
using UnityEngine;
using UnityEngine.UI;

namespace ColonyOverview
{
    [BepInPlugin("com.grimacester.solarexpanse.colonyoverview", "Colony Overview", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<int> Tab, AlarmDays;
        internal static ConfigEntry<string> SortResource, SortBy, LifeSort, LaunchSort;
        internal static ConfigEntry<bool> OnlyChosen, ShowDv, ShowNext, ShowFastest, ShowReturn, ShowUndiscovered, AlarmPauses;
        static int errors;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Tab = Config.Bind("Window", "Tab", 0, "The tab that was open last: 0 power, 1 life, 2 resources, 3 launch.");
            LifeSort = Config.Bind("Life", "Sort", "4+", "Sorted column and direction.");
            SortResource = Config.Bind("Resources", "SortResource", "", "Resource the list is sorted by. Empty = by name of the place.");
            SortBy = Config.Bind("Resources", "SortBy", "Quantity", new ConfigDescription("What the chosen resource is sorted by.", new AcceptableValueList<string>("Quantity", "Net", "Lasts")));
            OnlyChosen = Config.Bind("Resources", "OnlyChosen", false, "List only the chosen resource, one line for each place.");
            LaunchSort = Config.Bind("Launch", "Sort", "2+", "Sorted column and direction.");
            ShowReturn = Config.Bind("Launch", "ShowReturn", true, "Show the trip back.");
            ShowFastest = Config.Bind("Launch", "ShowFastest", false, "Show the shortest flight the chosen craft can make.");
            ShowNext = Config.Bind("Launch", "ShowNextWindow", false, "Show the window after the first one.");
            ShowDv = Config.Bind("Launch", "ShowDeltaV", false, "Show the delta-v column.");
            ShowUndiscovered = Config.Bind("Launch", "ShowUndiscovered", false, "Search also finds bodies that are not discovered yet.");
            AlarmDays = Config.Bind("Launch", "AlarmDaysBefore", 0, "How many days before the launch date an alarm goes off.");
            AlarmPauses = Config.Bind("Launch", "AlarmPausesGame", true, "Pause the game when an alarm goes off.");
            var h = new Harmony("com.grimacester.solarexpanse.colonyoverview");
            try
            {
                h.Patch(AccessTools.Method(typeof(UIManager), "Start"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AddToGame)));
                Log.LogInfo("Colony Overview active");
            }
            catch (Exception e) { Log.LogError("the game's menu was not found (game updated?), no button: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(TimeController), "SetupFutureReferenceTimestamps"), postfix: new HarmonyMethod(typeof(Alarms), nameof(Alarms.Hook))); }
            catch (Exception e) { Log.LogError("day hook not found (game updated?), no launch alarms: " + e.Message); }
            try { h.Patch(Memo.Saver(), postfix: new HarmonyMethod(typeof(Memo), nameof(Memo.OnSave)) { priority = Priority.Last }); }
            catch (Exception e) { Log.LogError("save hook not found (game updated?), launch list and alarms are not saved: " + e.Message); }
        }

        internal static void Warn(string where, Exception e) { if (errors++ < 8) Log.LogWarning(where + ": " + e); }

        static void AddToGame(UIManager __instance)
        {
            try
            {
                if (!OverviewWindow.Create(__instance)) return;
                AddButton(__instance.buttonsOpenWindows);
                Log.LogInfo("Button and window added");
            }
            catch (Exception e) { Warn("menu", e); }
        }

        // An ordinary child of the game's button list with its own Button, so it keeps working wherever another mod moves it.
        static void AddButton(ButtonsOpenWindows bar)
        {
            var from = bar.transform.Find("ButtonStatistics");
            if (from == null) from = bar.transform.Find("ButtonAuctionHouse");
            if (from == null) from = bar.transform.GetChild(0);
            var go = Instantiate(from.gameObject, bar.transform, false);
            go.name = "ButtonColonyOverview";
            go.transform.SetAsLastSibling();
            var button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.interactable = true; // the copied one is locked until its building stands
            button.onClick.AddListener(() => UIManager.Instance.Open(OverviewWindow.Type, null));
            var tip = go.GetComponent<ShowToolTip>();
            if (tip != null) { tip.KeyTooltip = ""; tip.CustomTextFromCode = "COLONY OVERVIEW"; }
            var icon = go.transform.Find("ButtonIcon");
            var sprite = Icon();
            if (icon != null && sprite != null)
            {
                var img = icon.GetComponent<Image>();
                img.sprite = sprite;
                img.preserveAspect = true;
            }
            go.SetActive(true);
        }

        static Sprite sprite;

        static Sprite Icon()
        {
            if (sprite != null) return sprite;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("overview-icon.png"))
            using (var m = new MemoryStream())
            {
                if (s == null) return null;
                s.CopyTo(m);
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "ColonyOverviewIcon", hideFlags = HideFlags.DontSave };
                t.LoadImage(m.ToArray());
                sprite = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f));
                sprite.name = "ColonyOverviewIcon";
                sprite.hideFlags = HideFlags.DontSave;
                return sprite;
            }
        }
    }
}
