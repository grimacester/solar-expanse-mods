// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The window: a copy of the game's exploration window without its contents, with four tabs and one list that draws only the visible lines.
using System;
using System.Collections.Generic;
using System.Globalization;
using Data;
using Data.ScriptableObject;
using Extensions;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Windows;
using HarmonyLib;
using Language;
using Manager;
using ScriptableObjectScripts;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ColonyInfo
{
    public class OverviewWindow : UIWindow
    {
        internal const EWindowType Type = (EWindowType)7301;
        const float W = 720, Top = 130, Tabs = 57, Side = 14;
        static readonly string[] TabNames = { "POWER", "LIFE", "RESOURCES", "LAUNCH" };

        // ---- building ----

        static T Take<T>(UIWindow w, string field) { return (T)AccessTools.Field(typeof(UIWindow), field).GetValue(w); }
        static void Put(UIWindow w, string field, object v) { AccessTools.Field(typeof(UIWindow), field).SetValue(w, v); }

        internal static bool Create(UIManager ui)
        {
            var windows = AccessTools.Field(typeof(UIManager), "windows").GetValue(ui) as Dictionary<EWindowType, UIWindow>;
            var model = ui.GetWindow<ExplorationWindow>();
            var search = ui.GetWindow<SearchObjectWindow>();
            if (windows == null || model == null || search == null) { Plugin.Log.LogDebug("no game windows here"); return false; } // the main menu has none
            if (windows.ContainsKey(Type) && windows[Type] != null) return false;

            // copied while switched off, so nothing in the copy starts before it is ready
            bool was = model.gameObject.activeSelf;
            if (was) model.gameObject.SetActive(false);
            GameObject go;
            try { go = Instantiate(model.gameObject, model.transform.parent, false); }
            finally { if (was) model.gameObject.SetActive(true); }
            go.name = "ColonyInfoWindow";
            go.transform.SetSiblingIndex(model.transform.GetSiblingIndex() + 1);
            var old = go.GetComponent<ExplorationWindow>();
            var group = go.GetComponent<CanvasGroup>();
            var close = Take<Button>(old, "close");
            float time = Take<float>(old, "timeShowing");
            DestroyImmediate(old);
            var w = go.AddComponent<OverviewWindow>();
            Put(w, "canvasGroup", group);
            Put(w, "close", close);
            Put(w, "timeShowing", time);
            Put(w, "windowType", Type);
            w.Build(search);
            windows[Type] = w;
            return true;
        }

        RectTransform body;
        TMP_FontAsset font;
        Material fontMaterial;
        Toggle[] tabs;
        Table table;
        TMP_Dropdown ddResource, ddMeasure, ddFrom, ddCraft, ddAdd, ddOptions;
        TMP_InputField input;
        Toggle onlyChosen;
        RectTransform resourceBar, launchBar;
        TextMeshProUGUI note;
        int tab = -1;
        bool quiet;
        readonly Vector2[] scroll = new Vector2[4];

        void Build(SearchObjectWindow search)
        {
            var rt = (RectTransform)transform;
            var layout = GetComponent<VerticalLayoutGroup>();
            if (layout != null) DestroyImmediate(layout);
            rt.sizeDelta = new Vector2(W, rt.sizeDelta.y);
            var header = (RectTransform)transform.Find("BorderlessTop");
            var section = (RectTransform)transform.Find("TopSection");
            var back = (RectTransform)transform.Find("BorderlessBackground");
            back.sizeDelta = new Vector2(W, 0);
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                var c = transform.GetChild(i);
                if (c != header && c != section && c != back) DestroyImmediate(c.gameObject);
            }

            // header: the game's picture, cropped instead of stretched
            Place(header, 0, 0, W, Top);
            var picture = header.Find("BackGroundPanel") as RectTransform;
            var land = picture == null ? null : picture.Find("Landscape") as RectTransform;
            if (land != null)
            {
                picture.gameObject.AddComponent<RectMask2D>();
                land.anchorMin = land.anchorMax = land.pivot = new Vector2(0.5f, 0.5f);
                land.anchoredPosition = Vector2.zero;
                land.sizeDelta = new Vector2(W, W * 226f / 499f);
            }
            var title = header.Find("WindowTitle/Title").GetComponent<TextMeshProUGUI>();
            Untranslate(title.gameObject);
            title.text = "COLONY INFO";
            font = title.font;
            fontMaterial = title.fontSharedMaterial;
            var trivia = header.Find("ButtonTrivia");
            if (trivia != null) DestroyImmediate(trivia.gameObject);

            // tabs
            Place(section, Side, Top, W - 2 * Side, Tabs);
            var first = section.Find("ToggleExamine");
            for (int i = section.childCount - 1; i >= 0; i--)
                if (section.GetChild(i) != first) DestroyImmediate(section.GetChild(i).gameObject);
            tabs = new Toggle[4];
            for (int i = 0; i < 4; i++)
            {
                var g = i == 0 ? first.gameObject : Instantiate(first.gameObject, section, false);
                g.name = "Tab" + TabNames[i];
                Untranslate(g);
                g.GetComponentInChildren<TextMeshProUGUI>(true).text = TabNames[i];
                var t = g.GetComponent<Toggle>();
                t.onValueChanged = new Toggle.ToggleEvent();
                t.SetIsOnWithoutNotify(false);
                int n = i;
                t.onValueChanged.AddListener(on => { if (on && !quiet) Guard("tab", () => ShowTab(n)); });
                tabs[i] = t;
            }

            body = Rect("Body", transform);
            body.anchorMin = Vector2.zero; body.anchorMax = Vector2.one; body.pivot = new Vector2(0.5f, 1);
            body.offsetMin = new Vector2(Side, 8); body.offsetMax = new Vector2(-Side, -(Top + Tabs + 6));

            var model = transform.parent.GetComponentInChildren<ExplorationWindow>(true).transform.Find("ExamineSection");
            var dropModel = model.Find("DropdownObservatory").gameObject;
            var tickModel = model.Find("NotifyToggle/Background");
            var inputModel = search.transform.Find("UIContainer/SearchBarWithButtonContainer/InputField").gameObject;
            var headModel = search.transform.Find("UIContainer/ViewAndHeaderContainer/Descriptions/Name").gameObject;
            var barModel = search.transform.Find("UIContainer/ViewAndHeaderContainer/Scroll View/Scrollbar Vertical").gameObject;

            table = Rect("Table", body).gameObject.AddComponent<Table>();
            table.Build(this, headModel, barModel, tickModel.gameObject);

            float full = W - 2 * Side;
            resourceBar = Bar("ResourceBar", 40);
            Label("Sort", resourceBar, 0, 0, 40, 34);
            ddResource = Drop(dropModel, resourceBar, 42, 0, 210, PickResource);
            Label("by", resourceBar, 262, 0, 24, 34);
            ddMeasure = Drop(dropModel, resourceBar, 288, 0, 140, i => { Plugin.SortBy.Value = Measures[i]; Rebuild(true); });
            ddMeasure.AddOptions(new List<string>(Measures));
            onlyChosen = Tick(tickModel.gameObject, resourceBar, 442, 2);
            onlyChosen.onValueChanged.AddListener(on => { if (!quiet) { Plugin.OnlyChosen.Value = on; Rebuild(true); } });
            Label("Only this resource", resourceBar, 480, 0, full - 480, 34);

            launchBar = Bar("LaunchBar", 78);
            Label("From", launchBar, 0, 0, 44, 34);
            ddFrom = Drop(dropModel, launchBar, 46, 0, 260, PickFrom);
            Label("Craft", launchBar, 320, 0, 48, 34);
            ddCraft = Drop(dropModel, launchBar, 370, 0, full - 370, PickCraft);
            var box = Instantiate(inputModel, launchBar, false);
            box.name = "Search";
            Place((RectTransform)box.transform, 0, 39, 306, 34);
            var hint = box.transform.Find("Search");
            if (hint != null) DestroyImmediate(hint.gameObject);
            Untranslate(box);
            input = box.GetComponent<TMP_InputField>();
            input.onValueChanged = new TMP_InputField.OnChangeEvent();
            input.onEndEdit = new TMP_InputField.SubmitEvent();
            input.onSubmit = new TMP_InputField.SubmitEvent();
            input.SetTextWithoutNotify("");
            var ph = input.placeholder as TMP_Text;
            if (ph != null) ph.text = "Find a destination";
            input.onValueChanged.AddListener(_ => { table.ToTop(); Rebuild(true); });
            ddAdd = Drop(dropModel, launchBar, 320, 39, 200, PickAdd);
            ddOptions = Drop(dropModel, launchBar, 530, 39, full - 530, PickOption);

            note = Label("", body, 0, 90, full, 60);
            note.alignment = TextAlignmentOptions.Top;
            note.enableWordWrapping = true;
            note.color = Grey;
        }

        static void Guard(string where, Action a) { try { a(); } catch (Exception e) { Plugin.Warn(where, e); } }

        // The game's translation component would put the old text back.
        internal static void Untranslate(GameObject go)
        {
            foreach (var s in go.GetComponentsInChildren<StaticTranslateText>(true)) DestroyImmediate(s);
        }

        internal static RectTransform Rect(string name, Transform parent)
        {
            var g = new GameObject(name, typeof(RectTransform));
            g.layer = parent.gameObject.layer;
            g.transform.SetParent(parent, false);
            return (RectTransform)g.transform;
        }

        // From the upper left corner of the parent.
        internal static void Place(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0, 1);
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
        }

        RectTransform Bar(string name, float h)
        {
            var r = Rect(name, body);
            Place(r, 0, 0, W - 2 * Side, h);
            return r;
        }

        internal TextMeshProUGUI Label(string text, Transform parent, float x, float y, float w, float h)
        {
            var r = Rect("Text", parent);
            Place(r, x, y, w, h);
            var t = r.gameObject.AddComponent<TextMeshProUGUI>();
            t.font = font;
            t.fontSharedMaterial = fontMaterial;
            t.fontSize = 15;
            t.alignment = TextAlignmentOptions.Left;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            t.color = White;
            t.text = text;
            return t;
        }

        TMP_Dropdown Drop(GameObject model, Transform parent, float x, float y, float w, Action<int> pick)
        {
            var g = Instantiate(model, parent, false);
            g.name = "Dropdown";
            Untranslate(g);
            Place((RectTransform)g.transform, x, y, w, 34);
            var no = g.transform.Find("LabelNonInteractable");
            if (no != null) no.gameObject.SetActive(false);
            var d = g.GetComponent<TMP_Dropdown>();
            d.onValueChanged = new TMP_Dropdown.DropdownEvent();
            d.ClearOptions();
            d.interactable = true;
            if (d.itemText != null) { d.itemText.enableWordWrapping = false; d.itemText.overflowMode = TextOverflowModes.Ellipsis; }
            var arrow = g.transform.Find("ArrowButton");
            if (arrow != null)
            {
                var b = arrow.GetComponent<Button>();
                b.onClick = new Button.ButtonClickedEvent();
                b.onClick.AddListener(() => d.Show());
            }
            d.onValueChanged.AddListener(i => { if (!quiet) Guard("list", () => pick(i)); });
            return d;
        }

        Toggle Tick(GameObject model, Transform parent, float x, float y)
        {
            var g = Instantiate(model, parent, false);
            g.name = "Tick";
            Place((RectTransform)g.transform, x, y, 30, 30);
            var t = g.AddComponent<Toggle>();
            t.targetGraphic = g.GetComponent<Image>();
            t.targetGraphic.raycastTarget = true;
            var mark = g.transform.Find("Checkmark");
            mark.gameObject.SetActive(true);
            t.graphic = mark.GetComponent<Image>();
            return t;
        }

        // ---- opening and refreshing: nothing below runs while the window is closed ----

        public override void SetData(object obj) { }

        public override void Show()
        {
            quiet = true; // switching the window on makes the tab group pick its first tab
            try { base.Show(); } finally { quiet = false; }
            Guard("open", () =>
            {
                bodiesKnown = null;
                int t = Mathf.Clamp(Plugin.Tab.Value, 0, 3);
                quiet = true;
                for (int i = 0; i < 4; i++) tabs[i].isOn = i == t;
                quiet = false;
                ShowTab(t);
            });
        }

        protected override void RefreshUI() { if (tab >= 0) Rebuild(false); }

        float next;
        double lastTime;

        void LateUpdate()
        {
            if (tab < 0) return;
            bool results = tab == 3 && Finder.Fresh;
            if (!results && Time.unscaledTime < next) return;
            next = Time.unscaledTime + 1;
            double now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime.Ticks;
            if (!results && now == lastTime) return;
            lastTime = now;
            Finder.Fresh = false;
            Rebuild(false);
        }

        void ShowTab(int t)
        {
            if (tab >= 0) scroll[tab] = table.Position;
            tab = t;
            if (Plugin.Tab.Value != t) Plugin.Tab.Value = t;
            resourceBar.gameObject.SetActive(t == 2);
            launchBar.gameObject.SetActive(t == 3);
            float top = t == 2 ? 42 : t == 3 ? 80 : 0;
            table.Room(top);
            ((RectTransform)note.transform).anchoredPosition = new Vector2(0, -top - 60);
            if (t == 2) FillResources();
            if (t == 3) FillLaunch();
            Rebuild(true);
            table.Position = scroll[t];
        }

        void Rebuild(bool _)
        {
            Guard("list", () =>
            {
                note.text = "";
                if (tab == 0) Power(); else if (tab == 1) Life(); else if (tab == 2) Resources(); else if (tab == 3) Launch();
            });
        }

        // ---- shared ----

        internal static readonly Color White = new Color(0.93f, 0.95f, 0.96f), Grey = new Color(0.55f, 0.6f, 0.62f), Red = new Color(1f, 0.36f, 0.32f),
            Amber = new Color(1f, 0.72f, 0.25f), Green = new Color(0.4f, 0.87f, 0.5f), Teal = new Color(0.25f, 0.9f, 0.8f);

        static Company Player { get { return MonoBehaviourSingleton<GameManager>.Instance.Player; } }

        internal static string Date(DateTime d) { return d.ToString("yyyy MMM d", CultureInfo.InvariantCulture); }

        static string Mass(double v) { return MyExtensions.ToPostfixString(v, LEManager.Get("UI.MassFormat", null)); }
        static string Energy(double v) { return MyExtensions.ToPostfixString(v, LEManager.Get("UI.EnergyFormat", null)); }

        static string Net(double v, string unit)
        {
            if (Math.Abs(v) < 1e-6) return "0";
            string c = v < 0 ? "#FF5C52" : "#66DE80";
            return "<color=" + c + ">" + (v < 0 ? "-" : "+") + "</color>" + MyExtensions.ToPostfixString(Math.Abs(v), LEManager.Get(unit, null), false, false, 0, "<color=" + c + ">{0}</color>");
        }

        static double DaysLeft(double stock, double change) { return change < -1e-6 ? Math.Max(0, stock) / -change : double.PositiveInfinity; }

        static string Span(double days)
        {
            if (double.IsInfinity(days)) return "-";
            if (days <= 0) return "empty";
            if (days < 1) return "<1 d";
            if (days < 90) return Math.Round(days).ToString(CultureInfo.InvariantCulture) + " d";
            if (days < 730) return Math.Round(days / 30.44).ToString(CultureInfo.InvariantCulture) + " mo";
            double y = days / 365.25;
            return y > 9999 ? "9999+ y" : y.ToString(y < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " y";
        }

        // the sign for "never runs out"; empty when the game's font has none
        string Never()
        {
            if (never == null) never = note.font != null && note.font.HasCharacter('\u221E', true, true) ? "\u221E" : "";
            return never;
        }
        string never;

        static Color SpanColor(double days) { return double.IsInfinity(days) ? Grey : days < 365 ? Red : days < 1095 ? Amber : White; }

        static IEnumerable<KeyValuePair<ObjectInfo, ObjectInfoData>> Places()
        {
            var p = Player;
            if (p == null) yield break;
            foreach (var oi in new List<ObjectInfo>(MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos))
            {
                ObjectInfoData d = null;
                try
                {
                    if (oi == null || oi.IsInGameDestroy || oi.IsUseInSpaceElevator) continue;
                    d = oi.GetObjectInfoData(p);
                    if (d == null || d.ObjectInfo != oi || d.ListFacility == null) continue;
                }
                catch (Exception e) { Plugin.Warn("place skipped", e); continue; }
                yield return new KeyValuePair<ObjectInfo, ObjectInfoData>(oi, d);
            }
        }

        Line Place(ObjectInfo oi, int columns)
        {
            var l = new Line(columns) { Icon = oi.ImagePlanetUI, Name = oi.ObjectName };
            l.T[0] = l.Name;
            l.Click = () => UIManager.Instance.Open(EWindowType.ObjectInfo, oi);
            return l;
        }

        // "3-" = fourth column, largest first
        static void ReadSort(string s, int columns, out int col, out bool down)
        {
            col = 0; down = false;
            if (string.IsNullOrEmpty(s)) return;
            down = s.EndsWith("-", StringComparison.Ordinal);
            if (!int.TryParse(s.TrimEnd('+', '-'), out col) || col < 0 || col >= columns) col = 0;
        }

        static string Next(string sort, int col, int columns, bool downFirst)
        {
            int was; bool down;
            ReadSort(sort, columns, out was, out down);
            return col + ((was == col ? !down : downFirst) ? "-" : "+");
        }

        static int Compare(double a, double b) { return a.CompareTo(b); }
        static int ByName(string a, string b) { return string.Compare(a, b, StringComparison.OrdinalIgnoreCase); }

        void Empty(int lines, string text) { if (lines == 0) note.text = text; }

        // ---- power ----

        static readonly Col[] PowerCols = { new Col("Place", 220, true), new Col("Generation / day", 150), new Col("Consumption / day", 165), new Col("Balance / day", 135) };

        string powerSort = "3+"; // not remembered: every loaded game starts with the worst balance on top

        void Power()
        {
            int col; bool down;
            ReadSort(powerSort, 4, out col, out down);
            var lines = new List<Line>();
            foreach (var kv in Places())
            {
                double made = kv.Value.EnergyProduction, used = kv.Value.EnergyConsumptionMax;
                if (made < 0.005 && used < 0.005) continue;
                var l = Place(kv.Key, 4);
                double net = made - used;
                l.K = col == 1 ? made : col == 2 ? used : net;
                l.T[1] = Energy(made);
                l.T[2] = Energy(used);
                l.T[3] = Net(net, "UI.EnergyFormat");
                lines.Add(l);
            }
            lines.Sort((a, b) =>
            {
                int c = col == 0 ? ByName(a.Name, b.Name) : Compare(a.K, b.K);
                if (down) c = -c;
                return c != 0 ? c : ByName(a.Name, b.Name);
            });
            table.Set(PowerCols, lines, col, down, c => { powerSort = Next(powerSort, c, 4, c == 1 || c == 2); Rebuild(true); });
            Empty(lines.Count, "No place makes or uses power yet.");
        }

        // ---- life ----

        static readonly Col[] LifeCols = { new Col("Place", 230, true), new Col("Population", 105), new Col("Supply", 95), new Col("Change / day", 115), new Col("Left", 75) };

        string lifeSort = "4+"; // like power: every loaded game starts with the place that runs out first

        class Life5 { public Line L; public double[] K; }

        void Life()
        {
            var all = new List<Life5>();
            var supply = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResourceDefinitions.Supply;
            foreach (var kv in Places())
            {
                try
                {
                    var d = kv.Value;
                    long people = d.GetPopulationHabitats().Item1;
                    if (people <= 0) continue;
                    // what the buildings make and use, minus what the people eat; shipments are not part of it
                    var s = Flows(d).Find(f => f.Rd == supply) ?? new Flow();
                    double stock = s.Stock, change = s.Net, left = s.Left;
                    var l = Place(kv.Key, 5);
                    l.T[1] = people.ToString("#,0", CultureInfo.InvariantCulture);
                    l.T[2] = Mass(stock);
                    l.T[3] = Net(change, "UI.MassFormat");
                    l.T[4] = double.IsInfinity(left) ? Never() : Span(left);
                    l.C[4] = SpanColor(left);
                    all.Add(new Life5 { L = l, K = new[] { 0, people, stock, change, left } });
                }
                catch (Exception e) { Plugin.Warn("place skipped", e); }
            }
            int col; bool down;
            ReadSort(lifeSort, 5, out col, out down);
            all.Sort((a, b) =>
            {
                int c = col == 0 ? ByName(a.L.Name, b.L.Name) : Compare(a.K[col], b.K[col]);
                if (down) c = -c;
                return c != 0 ? c : ByName(a.L.Name, b.L.Name);
            });
            table.Set(LifeCols, all.ConvertAll(a => a.L), col, down, c => { lifeSort = Next(lifeSort, c, 5, c == 1 || c == 2); Rebuild(true); });
            Empty(all.Count, "Nobody lives away from home yet.");
        }

        // ---- resources ----

        static readonly string[] Measures = { "Quantity", "Net", "Lasts" };
        static readonly Col[] ResourceCols = { new Col("Place", 172, true), new Col("Resource", 130, true), new Col("Quantity", 80), new Col("In / day", 74), new Col("Out / day", 82), new Col("Net", 68), new Col("Lasts", 68) };
        readonly List<ResourceDefinition> goods = new List<ResourceDefinition>();

        static bool Counts(ResourceDefinition rd)
        {
            return rd != null && rd.ShowOnUI && rd.ID != "id_resource_energy" && rd.ID != "id_resource_human" && rd.ID != "id_resource_empty";
        }

        // One stock at one place, with what the place itself makes and uses in a day.
        class Flow
        {
            public ResourceDefinition Rd; public double Stock, In, Out, Want; public bool Short;
            public double Net { get { return In - Out; } }
            public double Left { get { double d = DaysLeft(Stock, Net); return Short ? Math.Min(d, 0.5) : d; } } // a trickle that is used up the same day is no stock
            public bool InUse { get { return Stock >= 0.005 || In >= 0.005 || Out >= 0.005 || Net < -1e-6; } }
        }

        // The game's own daily figures are not used: they count a landing or a loaded ship as if it happened every day.
        static List<Flow> Flows(ObjectInfoData d)
        {
            var all = new Dictionary<ResourceDefinition, Flow>();
            Func<ResourceDefinition, Flow> at = rd =>
            {
                Flow f;
                if (!all.TryGetValue(rd, out f)) all[rd] = f = new Flow { Rd = rd };
                return f;
            };
            if (d.ListRowResourcesData != null)
                foreach (var r in d.ListRowResourcesData) if (r != null && r.ResourcesType != null) at(r.ResourcesType).Stock += r.Value;
            List<ResourceDefinition> gas = null;
            foreach (var f in d.ListFacility)
            {
                if (f == null || f.facilityDescriptor == null || f.Enabled <= 0 || !f.ValidCanAddFacility) continue;
                var b = f.GetResourceBalance(false);
                bool makes = false;
                if (b != null)
                    foreach (var r in b.Select(MyExtensions.ResourceStorageType.Storage))
                        if (r.Key != null) { if (r.Value > 0) { makes = true; at(r.Key).In += r.Value; } else at(r.Key).Out -= r.Value; }
                var ex = makes ? null : f as OrbitalGasExtractorFacility;
                if (ex != null && ex.FinalEfficiencyBasedOnPowerDeliveryAndWorkforceAllocationAndResources > 0)
                {
                    // no figures of its own between loading a save and the first new day
                    var planet = d.ObjectInfo.parentObjectInfo == null ? null : d.ObjectInfo.parentObjectInfo.GetObjectInfo().GetObjectInfoData(d.company);
                    if (planet != null)
                        foreach (var g in planet.GetResourcesDepositsSortedByExplorationLevelAndMiningFactorForOrbitalGas())
                            if (g != null && g.ResourceType != null) (gas ?? (gas = new List<ResourceDefinition>())).Add(g.ResourceType);
                }
                // What it would use with enough in stock. Not the game's own efficiency: that drops to 0 together with the stock.
                var plant = f.facilityDescriptor.energyProductionData;
                if (plant != null && plant.input != null && (f is EnergyProductionFacility || f is EnergyProductionModule))
                    foreach (var i in plant.input)
                        if (i != null && i.resource != null) at(i.resource).Want += i.ratePerDay * f.Enabled * f.HabitabilityEfficiencyMultiplier;
                var refiner = f.facilityDescriptor.refinerData;
                if (refiner != null && refiner.Input != null && (f is RefineryFacility || f is RefineryModule)) // satellites and labs carry such data too, unused
                    foreach (var i in refiner.Input)
                        if (i != null && i.resource != null) at(i.resource).Want += i.ratePerDay * f.Enabled * f.HabitabilityEfficiencyMultiplier;
            }
            if (gas != null && d.ListRowResourcesData != null)
                foreach (var r in d.ListRowResourcesData) if (r != null && gas.Contains(r.ResourcesType) && at(r.ResourcesType).In == 0) at(r.ResourcesType).In = r.InTake;
            double eat = d.GetSupplyDemandPerDay();
            if (eat > 0)
            {
                var s = at(SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.AllResourceDefinitions.Supply);
                double eaten = Math.Min(eat, Math.Max(0, s.Stock) + s.In);
                s.Out += eat;
                s.Want += eat;
                if (s.Stock < 0.005) s.Stock = 0;
                foreach (var kv in Recycling.Rates) at(kv.Key).In += eaten * kv.Value;
            }
            // Buildings that find nothing use nothing, which would look like a stock that lasts for ever. Run out = no more there than one day brings in.
            foreach (var f in all.Values)
                if (f.Want > 1e-6 && f.Stock < f.Want && f.Stock <= 1.01 * f.In + 0.01 * f.Want && f.In < 0.999 * f.Want) { f.Stock = f.Stock < 0.005 ? 0 : f.Stock; f.Out = Math.Max(f.Out, f.Want); f.Short = true; }
            var list = new List<Flow>();
            foreach (var f in all.Values) if (Counts(f.Rd) && f.InUse) list.Add(f);
            return list;
        }

        // Every place with its stocks; a place that fails is left out.
        static List<KeyValuePair<ObjectInfo, List<Flow>>> Stocks()
        {
            var list = new List<KeyValuePair<ObjectInfo, List<Flow>>>();
            foreach (var kv in Places())
                try { list.Add(new KeyValuePair<ObjectInfo, List<Flow>>(kv.Key, Flows(kv.Value))); }
                catch (Exception e) { Plugin.Warn("place skipped", e); }
            return list;
        }

        void FillResources()
        {
            goods.Clear();
            // only what the player has, makes or uses somewhere: the game also knows resources that are not in play
            foreach (var kv in Stocks())
                foreach (var r in kv.Value) if (!goods.Contains(r.Rd)) goods.Add(r.Rd);
            goods.Sort((a, b) => ByName(Craft.Plain(a.Name), Craft.Plain(b.Name)));
            quiet = true;
            ddResource.ClearOptions();
            var names = new List<string> { "place name" };
            int at = 0;
            foreach (var rd in goods) { if (rd.ID == Plugin.SortResource.Value) at = names.Count; names.Add(rd.IconString + " " + Craft.Plain(rd.Name)); }
            ddResource.AddOptions(names);
            ddResource.value = at;
            ddMeasure.value = Math.Max(0, Array.IndexOf(Measures, Plugin.SortBy.Value));
            onlyChosen.isOn = Plugin.OnlyChosen.Value;
            quiet = false;
            ddMeasure.interactable = onlyChosen.interactable = at > 0;
        }

        void PickResource(int i)
        {
            Plugin.SortResource.Value = i <= 0 || i > goods.Count ? "" : goods[i - 1].ID;
            ddMeasure.interactable = onlyChosen.interactable = i > 0;
            table.ToTop();
            Rebuild(true);
        }

        class Stock { public ObjectInfo Oi; public string Name; public bool Has; public double K; public List<Flow> Rows = new List<Flow>(); }

        void Resources()
        {
            string want = Plugin.SortResource.Value;
            if (!goods.Exists(g => g.ID == want)) want = ""; // chosen in another game
            int measure = Math.Max(0, Array.IndexOf(Measures, Plugin.SortBy.Value));
            var places = new List<Stock>();
            foreach (var kv in Stocks())
            {
                var s = new Stock { Oi = kv.Key, Name = kv.Key.ObjectName };
                foreach (var r in kv.Value)
                {
                    bool chosen = r.Rd.ID == want;
                    if (chosen)
                    {
                        s.Has = true;
                        // most first, or for Net and Lasts the place in most trouble first
                        s.K = measure == 0 ? -r.Stock : measure == 1 ? r.Net : r.Left;
                    }
                    if (want == "" || chosen || !Plugin.OnlyChosen.Value) s.Rows.Add(r);
                }
                if (s.Rows.Count > 0) places.Add(s);
            }
            places.Sort((a, b) =>
            {
                if (a.Has != b.Has) return a.Has ? -1 : 1;
                int c = a.Has ? Compare(a.K, b.K) : 0;
                return c != 0 ? c : ByName(a.Name, b.Name);
            });
            var lines = new List<Line>();
            foreach (var s in places)
            {
                s.Rows.Sort((a, b) =>
                {
                    bool x = a.Rd.ID == want, y = b.Rd.ID == want;
                    return x != y ? (x ? -1 : 1) : Compare(b.Stock, a.Stock);
                });
                bool first = true;
                foreach (var r in s.Rows)
                {
                    double left = r.Left;
                    var l = Place(s.Oi, 7);
                    if (!first) { l.C[0] = Grey; l.Icon = null; }
                    l.Group = first;
                    first = false;
                    if (r.Rd.ID == want) l.C[1] = Teal;
                    l.C[6] = SpanColor(left);
                    var row = r;
                    l.Fill = () =>
                    {
                        l.T[1] = row.Rd.IconString + " " + Craft.Plain(row.Rd.Name);
                        l.T[2] = Mass(row.Stock);
                        l.T[3] = Mass(row.In);
                        l.T[4] = Mass(row.Out);
                        l.T[5] = Net(row.Net, "UI.MassFormat");
                        l.T[6] = Span(left);
                    };
                    lines.Add(l);
                }
            }
            table.Set(ResourceCols, lines, -1, false, null);
            Empty(lines.Count, "Nothing in stock.");
        }

        // ---- launch ----

        static readonly string[] KindNames = { "Optimal", "Next", "Fastest", "Return" };
        List<ObjectInfo> bodiesKnown;
        readonly List<ObjectInfo> froms = new List<ObjectInfo>();
        readonly List<Action> adds = new List<Action>(), options = new List<Action>();
        List<Craft> crafts = new List<Craft>();
        readonly HashSet<int> mine = new HashSet<int>();
        ObjectInfo from;
        Craft craft;

        static bool Found(ObjectInfo oi) { return !oi.IsHideToDiscover && (oi.objectTypes != EObjectTypes.Asteroid || oi.IsDiscoveredForPlayerCache); }

        void FillLaunch()
        {
            // every body that circles a star itself
            if (bodiesKnown == null)
            {
                bodiesKnown = new List<ObjectInfo>();
                foreach (var oi in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
                    if (oi != null && !oi.IsInGameDestroy && oi.objectTypes != EObjectTypes.Orbit && oi.objectTypes != EObjectTypes.Spacecraft && oi.objectTypes != EObjectTypes.SolarSystem
                        && Search.Orbit(oi) != null && Search.Root(oi) == oi) bodiesKnown.Add(oi);
                mine.Clear();
                foreach (var kv in Places())
                    if (kv.Value.ListFacility.Count > 0) { var r = Search.Root(kv.Key); if (r != null) mine.Add(r.id); }
            }
            var home = Search.Root(Player.mainObjectInfo);
            int id = Memo.Get("from", home == null ? -1 : home.id);
            from = bodiesKnown.Find(o => o.id == id) ?? bodiesKnown.Find(o => home != null && o.id == home.id) ?? (bodiesKnown.Count > 0 ? bodiesKnown[0] : null);
            froms.Clear();
            foreach (var o in bodiesKnown) if (o == from || mine.Contains(o.id) || o.objectTypes == EObjectTypes.Planet && Found(o)) froms.Add(o);
            froms.Sort((a, b) => a.DistanceToSunInAU.CompareTo(b.DistanceToSunInAU));

            crafts = Craft.All(Player);
            craft = null;
            foreach (var kv in Memo.All("craft.")) craft = crafts.Find(c => "craft." + c.Id == kv.Key) ?? craft;
            if (craft == null) foreach (var c in crafts) if (!c.Sail && (craft == null || c.MaxDv > craft.MaxDv)) craft = c;

            quiet = true;
            ddFrom.ClearOptions();
            ddFrom.AddOptions(froms.ConvertAll(o => o.ObjectName));
            ddFrom.value = Math.Max(0, froms.IndexOf(from));
            ddFrom.RefreshShownValue();
            ddCraft.ClearOptions();
            ddCraft.AddOptions(crafts.Count == 0 ? new List<string> { "none" } : crafts.ConvertAll(c => c.Name));
            ddCraft.value = Math.Max(0, crafts.IndexOf(craft));
            ddCraft.RefreshShownValue();

            adds.Clear();
            var names = new List<string> { "Add" };
            adds.Add(null);
            names.Add("My bases"); adds.Add(() => Add(bodiesKnown.FindAll(o => mine.Contains(o.id))));
            names.Add("Planets"); adds.Add(() => Add(bodiesKnown.FindAll(o => o.objectTypes == EObjectTypes.Planet && Found(o))));
            foreach (var g in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfosGroups)
            {
                if (g == null || g.objectInGroup == null || g.objectInGroup.Count == 0) continue;
                var group = g;
                names.Add(Craft.Plain(g.ObjectName));
                adds.Add(() => Add(bodiesKnown.FindAll(o => group.objectInGroup.Contains(o) && (Found(o) || Plugin.ShowUndiscovered.Value))));
            }
            names.Add("Clear the list"); adds.Add(() => { foreach (var kv in Memo.All("to.")) Memo.Remove(kv.Key); });
            ddAdd.ClearOptions();
            ddAdd.AddOptions(names);
            ddAdd.value = 0;
            ddAdd.RefreshShownValue();
            quiet = false;
            FillOptions();
        }

        void FillOptions()
        {
            options.Clear();
            var names = new List<string> { "Options" };
            options.Add(null);
            Action<string, BepInEx.Configuration.ConfigEntry<bool>> flag = (n, e) => { names.Add(n + (e.Value ? ": on" : ": off")); options.Add(() => e.Value = !e.Value); };
            flag("Return trip", Plugin.ShowReturn);
            flag("Fastest", Plugin.ShowFastest);
            flag("Next window", Plugin.ShowNext);
            flag("Delta-v", Plugin.ShowDv);
            flag("Undiscovered", Plugin.ShowUndiscovered);
            quiet = true;
            ddOptions.ClearOptions();
            ddOptions.AddOptions(names);
            ddOptions.value = 0;
            ddOptions.RefreshShownValue();
            quiet = false;
        }

        void Add(List<ObjectInfo> list) { foreach (var o in list) if (o != from) Memo.Set("to." + o.id, 1); }

        void PickFrom(int i) { if (i < froms.Count) { from = froms[i]; Memo.Set("from", from.id); table.ToTop(); Rebuild(true); } }

        void PickCraft(int i)
        {
            if (i >= crafts.Count) return;
            craft = crafts[i];
            foreach (var kv in Memo.All("craft.")) Memo.Remove(kv.Key);
            Memo.Set("craft." + craft.Id, 1);
            Rebuild(true);
        }

        void PickAdd(int i)
        {
            if (i > 0 && i < adds.Count) adds[i]();
            quiet = true; ddAdd.value = 0; quiet = false;
            Rebuild(true);
        }

        void PickOption(int i)
        {
            if (i > 0 && i < options.Count) options[i]();
            FillOptions();
            Rebuild(true);
        }

        static readonly Col[] LaunchCols = { new Col("Destination", 110, true), new Col("", 74, true), new Col("Depart", 104), new Col("In", 58), new Col("Δv", 42), new Col("Arrive", 104), new Col("Fuel min / max", 124), new Col("", 22, Cell.Cross) };
        static readonly Col[] LaunchColsNoDv = { LaunchCols[0], LaunchCols[1], LaunchCols[2], LaunchCols[3], LaunchCols[5], LaunchCols[6], LaunchCols[7] };

        void Launch()
        {
            if (from == null) { table.Set(LaunchColsNoDv, new List<Line>(), -1, false, null); Empty(0, "No body to leave from."); return; }
            string find = input.text.Trim();
            if (find.Length > 0) { Find(find); return; }

            var to = new List<ObjectInfo>();
            foreach (var kv in Memo.All("to."))
            {
                int id;
                if (!int.TryParse(kv.Key.Substring(3), out id)) continue;
                var o = bodiesKnown.Find(x => x != null && x.id == id);
                if (o != null && o != from && !o.IsInGameDestroy) to.Add(o);
            }
            bool busy = Finder.Want(from, to, craft), dv = Plugin.ShowDv.Value;
            Finder.Fresh = false;
            var cols = dv ? LaunchCols : LaunchColsNoDv;
            // kept by name: the columns after "In" move by one when delta-v is shown
            string by = Plugin.LaunchSort.Value.TrimEnd('+', '-');
            bool down = Plugin.LaunchSort.Value.EndsWith("-", StringComparison.Ordinal);
            int col = by == "" ? -1 : Array.FindIndex(cols, x => x.Title == by);
            if (col < 0) { by = "Depart"; col = 2; down = false; }
            Func<ObjectInfo, double> key = o =>
            {
                var s = Finder.Get(o.id);
                if (s == null || !s.Trips[0].Ok) return double.PositiveInfinity;
                var t = s.Trips[0];
                return by == "Arrive" ? t.Arr : by == "Δv" || by.StartsWith("Fuel") ? t.Dv : t.Dep;
            };
            to.Sort((a, b) =>
            {
                int c = col < 2 ? 0 : Compare(key(a), key(b));
                if (col == 1) c = 0;
                if (c == 0) c = ByName(a.ObjectName, b.ObjectName);
                return down ? -c : c;
            });

            var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
            var lines = new List<Line>();
            foreach (var o in to)
            {
                var s = Finder.Get(o.id);
                bool first = true;
                for (int k = 0; k < 4; k++)
                {
                    var kind = (Kind)k;
                    if (kind == Kind.Next && !Plugin.ShowNext.Value || kind == Kind.Fastest && !Plugin.ShowFastest.Value || kind == Kind.Return && !Plugin.ShowReturn.Value) continue;
                    var l = Place(o, cols.Length);
                    l.Group = first;
                    if (first)
                    {
                        if (mine.Contains(o.id)) l.C[0] = Teal;
                        l.T[cols.Length - 1] = "x";
                    }
                    else { l.T[0] = ""; l.Icon = null; }
                    l.T[1] = KindNames[k];
                    l.C[1] = Grey;
                    var trip = s == null ? new Trip() : s.Trips[k];
                    if (trip.Ok)
                    {
                        var leave = s.Date(trip.Dep);
                        bool sail = craft != null && craft.Sail;
                        bool far = craft != null && (sail ? o.DistanceToSunInAU > craft.SailRange || from.DistanceToSunInAU > craft.SailRange : trip.Dv > craft.MaxDv || trip.Weak);
                        int c = 2;
                        l.T[c++] = Date(leave);
                        l.T[c++] = Span(Math.Max(0.5, (leave - now).TotalDays));
                        if (dv) l.T[c++] = trip.Dv.ToString(trip.Dv < 100 ? "0.0" : "0", CultureInfo.InvariantCulture);
                        l.T[c++] = Date(s.Date(trip.Arr));
                        l.T[c] = craft == null || sail ? "-" : Mass(craft.FuelFor(trip.Dv, 0)) + " / " + Mass(craft.FuelFor(trip.Dv, craft.Cargo));
                        if (far) for (int i = 2; i <= c; i++) l.C[i] = Red;
                        if (far && l.T[c] != "-") l.T[c] = Craft.Plain(l.T[c]);
                    }
                    else l.T[2] = s == null ? "..." : "none";
                    if (!trip.Ok) l.C[2] = Grey;
                    l.OnCell = c =>
                    {
                        if (c == cols.Length - 1) Memo.Remove("to." + o.id);
                        Rebuild(true);
                    };
                    lines.Add(l);
                    first = false;
                }
            }
            table.Set(cols, lines, col, down, c => { if (c == 1 || c >= cols.Length - 1) return; Plugin.LaunchSort.Value = cols[c].Title + (c == col && !down ? "-" : "+"); Rebuild(true); });
            Empty(lines.Count, "Add destinations with the Add list or the search box.");
        }

        static readonly Col[] FindCols = { new Col("Click to add", 400, true), new Col("From the Sun", 140) };

        void Find(string text)
        {
            var lines = new List<Line>();
            foreach (var o in bodiesKnown)
            {
                if (o == null || o == from || !Found(o) && !Plugin.ShowUndiscovered.Value) continue;
                if (o.ObjectName.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var l = Place(o, 2);
                var body = o;
                l.T[1] = o.DistanceToSunInAU.ToString("0.0#", CultureInfo.InvariantCulture) + " AU";
                l.Click = () => { Memo.Set("to." + body.id, 1); input.SetTextWithoutNotify(""); Rebuild(true); };
                lines.Add(l);
            }
            lines.Sort((a, b) => ByName(a.Name, b.Name));
            table.Set(FindCols, lines, -1, false, null);
            Empty(lines.Count, "No body with that name.");
        }
    }

    enum Cell { Text, Tick, Cross }

    class Col
    {
        public string Title; public float Width; public bool Left; public Cell Kind;
        public Col(string t, float w, bool left = false) { Title = t; Width = w; Left = left; }
        public Col(string t, float w, Cell kind) { Title = t; Width = w; Kind = kind; }
    }

    class Line
    {
        public string[] T; public Color[] C; public Sprite Icon; public string Name; public double K; public bool Group; public Action Click, Fill; public Action<int> OnCell;
        public Line(int n) { T = new string[n]; C = new Color[n]; for (int i = 0; i < n; i++) C[i] = OverviewWindow.White; }
    }

    // A list that keeps only as many line objects as fit on the screen, however long the list is.
    class Table : MonoBehaviour
    {
        const float LineH = 28, HeadH = 24, IconW = 24;

        class View
        {
            public RectTransform R; public Image Back, Icon, Rule; public int Index = -1;
            public readonly List<TextMeshProUGUI> Text = new List<TextMeshProUGUI>();
            public readonly List<Button> Buttons = new List<Button>();
            public readonly List<GameObject> Ticks = new List<GameObject>(), Marks = new List<GameObject>();
        }

        OverviewWindow owner;
        GameObject headModel, tickModel;
        RectTransform rt, head, viewport, content;
        ScrollRect scroller;
        readonly List<GameObject> heads = new List<GameObject>();
        readonly List<View> views = new List<View>();
        Col[] cols;
        float[] left, width;
        List<Line> lines = new List<Line>();
        Action<int> onHead;
        int shownFirst = -1;
        float shownHeight;
        bool dirty;

        internal void Build(OverviewWindow w, GameObject headButton, GameObject scrollbar, GameObject tick)
        {
            owner = w; headModel = headButton; tickModel = tick;
            rt = (RectTransform)transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = rt.offsetMax = Vector2.zero;
            head = OverviewWindow.Rect("Head", rt);
            head.anchorMin = new Vector2(0, 1); head.anchorMax = Vector2.one; head.pivot = new Vector2(0, 1);
            head.sizeDelta = new Vector2(-12, HeadH);
            viewport = OverviewWindow.Rect("Viewport", rt);
            viewport.anchorMin = Vector2.zero; viewport.anchorMax = Vector2.one; viewport.pivot = new Vector2(0, 1);
            viewport.offsetMin = Vector2.zero; viewport.offsetMax = new Vector2(-12, -HeadH - 2);
            viewport.gameObject.AddComponent<RectMask2D>();
            var hit = viewport.gameObject.AddComponent<Image>();
            hit.color = Color.clear;
            content = OverviewWindow.Rect("Content", viewport);
            content.anchorMin = new Vector2(0, 1); content.anchorMax = Vector2.one; content.pivot = new Vector2(0, 1);
            content.offsetMin = content.offsetMax = Vector2.zero;
            var bar = Instantiate(scrollbar, rt, false);
            bar.name = "Scrollbar";
            var b = (RectTransform)bar.transform;
            b.anchorMin = new Vector2(1, 0); b.anchorMax = Vector2.one; b.pivot = Vector2.one;
            b.sizeDelta = new Vector2(7, -HeadH - 2); b.anchoredPosition = new Vector2(0, -HeadH - 2);
            var sb = bar.GetComponent<Scrollbar>();
            sb.onValueChanged = new Scrollbar.ScrollEvent();
            scroller = gameObject.AddComponent<ScrollRect>();
            scroller.viewport = viewport; scroller.content = content; scroller.horizontal = false;
            scroller.movementType = ScrollRect.MovementType.Clamped; scroller.scrollSensitivity = LineH * 1.5f; scroller.inertia = false;
            scroller.verticalScrollbar = sb;
            scroller.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        }

        internal void Room(float top) { rt.offsetMax = new Vector2(0, -top); dirty = true; }

        internal Vector2 Position { get { return content.anchoredPosition; } set { content.anchoredPosition = value; dirty = true; } }

        internal void ToTop() { scroller.StopMovement(); Position = Vector2.zero; }

        // up = smallest first; a plain sign when the game's font has no arrows
        static string Arrow(TMP_FontAsset font, bool down)
        {
            char c = down ? '\u25BC' : '\u25B2';
            return font != null && font.HasCharacter(c, true, true) ? c.ToString() : down ? "-" : "+";
        }

        internal void Set(Col[] c, List<Line> l, int sorted, bool down, Action<int> clicked)
        {
            onHead = clicked;
            if (c != cols) { cols = c; Layout(); }
            for (int i = 0; i < cols.Length; i++)
            {
                var t = heads[i].GetComponentInChildren<TextMeshProUGUI>(true);
                t.text = cols[i].Title;
                t.color = i == sorted ? OverviewWindow.Teal : OverviewWindow.White;
                if (i == sorted) t.text += " <size=75%>" + Arrow(t.font, down) + "</size>";
            }
            lines = l;
            float h = lines.Count * LineH;
            content.sizeDelta = new Vector2(0, h);
            float most = Mathf.Max(0, h - viewport.rect.height);
            if (content.anchoredPosition.y > most) content.anchoredPosition = new Vector2(0, most);
            dirty = true;
        }

        void Layout()
        {
            foreach (var h in heads) Destroy(h);
            heads.Clear();
            foreach (var v in views) Destroy(v.R.gameObject);
            views.Clear();
            float room = ((RectTransform)owner.transform).sizeDelta.x - 28 - 12, sum = 0, x = 0;
            foreach (var c in cols) sum += c.Width;
            left = new float[cols.Length]; width = new float[cols.Length];
            for (int i = 0; i < cols.Length; i++)
            {
                left[i] = x; width[i] = cols[i].Width * room / sum; x += width[i];
                var g = Instantiate(headModel, head, false);
                g.name = "Head" + i;
                OverviewWindow.Untranslate(g);
                OverviewWindow.Place((RectTransform)g.transform, left[i], 0, width[i] - 2, HeadH);
                var b = g.GetComponent<Button>();
                b.onClick = new Button.ButtonClickedEvent();
                int n = i;
                b.onClick.AddListener(() => { if (onHead != null) onHead(n); });
                var t = g.GetComponentInChildren<TextMeshProUGUI>(true);
                t.enableAutoSizing = false;
                t.fontSize = 13;
                t.enableWordWrapping = false;
                t.margin = new Vector4(4, 0, 4, 0);
                t.alignment = cols[i].Left ? TextAlignmentOptions.Left : cols[i].Kind == Cell.Tick ? TextAlignmentOptions.Center : TextAlignmentOptions.Right;
                g.SetActive(cols[i].Title != "" || cols[i].Kind == Cell.Text);
                heads.Add(g);
            }
        }

        View Make()
        {
            var v = new View { R = OverviewWindow.Rect("Line", content) };
            v.R.anchorMin = new Vector2(0, 1); v.R.anchorMax = Vector2.one; v.R.pivot = new Vector2(0, 1); v.R.sizeDelta = new Vector2(0, LineH);
            v.Back = v.R.gameObject.AddComponent<Image>();
            var b = v.R.gameObject.AddComponent<Button>();
            var cb = b.colors;
            cb.normalColor = new Color(1, 1, 1, 0.02f); cb.highlightedColor = new Color(1, 1, 1, 0.14f); cb.pressedColor = new Color(1, 1, 1, 0.22f); cb.selectedColor = cb.normalColor;
            cb.fadeDuration = 0.05f;
            b.colors = cb;
            b.targetGraphic = v.Back;
            b.onClick.AddListener(() => { var l = At(v); if (l != null && l.Click != null) l.Click(); });
            var rule = OverviewWindow.Rect("Rule", v.R);
            rule.anchorMin = new Vector2(0, 1); rule.anchorMax = Vector2.one; rule.pivot = new Vector2(0, 1); rule.sizeDelta = new Vector2(0, 1);
            v.Rule = rule.gameObject.AddComponent<Image>();
            v.Rule.color = new Color(1, 1, 1, 0.16f);
            v.Rule.raycastTarget = false;
            var icon = OverviewWindow.Rect("Icon", v.R);
            OverviewWindow.Place(icon, 2, 4, 20, 20);
            v.Icon = icon.gameObject.AddComponent<Image>();
            v.Icon.preserveAspect = true;
            v.Icon.raycastTarget = false;
            for (int i = 0; i < cols.Length; i++)
            {
                int n = i;
                TextMeshProUGUI t = null; Button cell = null; GameObject tick = null, mark = null;
                if (cols[i].Kind == Cell.Tick)
                {
                    tick = Instantiate(tickModel, v.R, false);
                    tick.name = "Tick";
                    OverviewWindow.Place((RectTransform)tick.transform, left[i] + (width[i] - 22) / 2, 3, 22, 22);
                    mark = tick.transform.Find("Checkmark").gameObject;
                    var img = tick.GetComponent<Image>();
                    img.raycastTarget = true;
                    cell = tick.AddComponent<Button>();
                    cell.targetGraphic = img;
                }
                else
                {
                    float pad = i == 0 ? IconW + 2 : 4;
                    t = owner.Label("", v.R, left[i] + pad, 0, width[i] - pad - 4, LineH);
                    t.fontSize = 14;
                    t.alignment = cols[i].Left ? TextAlignmentOptions.Left : cols[i].Kind == Cell.Cross ? TextAlignmentOptions.Center : TextAlignmentOptions.Right;
                    if (cols[i].Kind == Cell.Cross) { t.raycastTarget = true; cell = t.gameObject.AddComponent<Button>(); }
                }
                if (cell != null) cell.onClick.AddListener(() => { var l = At(v); if (l != null && l.OnCell != null && !string.IsNullOrEmpty(l.T[n])) l.OnCell(n); });
                v.Text.Add(t); v.Buttons.Add(cell); v.Ticks.Add(tick); v.Marks.Add(mark);
            }
            return v;
        }

        Line At(View v) { return v.Index >= 0 && v.Index < lines.Count ? lines[v.Index] : null; }

        void LateUpdate()
        {
            if (cols == null) return;
            int first = Mathf.Max(0, Mathf.FloorToInt(content.anchoredPosition.y / LineH));
            float h = viewport.rect.height;
            if (!dirty && first == shownFirst && h == shownHeight) return;
            dirty = false; shownFirst = first; shownHeight = h;
            int need = Mathf.Min(Mathf.CeilToInt(h / LineH) + 1, lines.Count - first);
            while (views.Count < need) views.Add(Make());
            for (int i = 0; i < views.Count; i++)
            {
                var v = views[i];
                bool on = i < need;
                if (v.R.gameObject.activeSelf != on) v.R.gameObject.SetActive(on);
                v.Index = on ? first + i : -1;
                if (!on) continue;
                var l = lines[v.Index];
                if (l.Fill != null) { l.Fill(); l.Fill = null; } // texts of a long list are only made for the lines on screen
                v.R.anchoredPosition = new Vector2(0, -v.Index * LineH);
                v.Rule.enabled = l.Group && v.Index > 0;
                v.Icon.enabled = l.Icon != null;
                v.Icon.sprite = l.Icon;
                for (int c = 0; c < cols.Length; c++)
                {
                    if (v.Text[c] != null) { v.Text[c].text = l.T[c] ?? ""; v.Text[c].color = l.C[c]; }
                    else { bool has = !string.IsNullOrEmpty(l.T[c]); v.Ticks[c].SetActive(has); v.Marks[c].SetActive(l.T[c] == "1"); }
                }
            }
        }
    }
}
