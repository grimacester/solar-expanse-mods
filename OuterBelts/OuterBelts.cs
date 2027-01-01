// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Outer Belts
// The game's asteroid belts all sit between Mars and Jupiter, and almost nothing carries nitrogen or other inert
// gases, so there is no realistic way to build a breathable buffer gas into a terraformed atmosphere.
// This adds three new asteroid groups, filled with real named bodies and smaller random ones:
//  - Outer Main Belt (2.82-3.3 AU): dark, water- and carbon-rich C/P/D-type bodies.
//  - Centaurs (6-28 AU, eccentric orbits): icy bodies with water, nitrogen, CO2 and noble gas.
//  - Kuiper Belt (31-50 AU): nitrogen-ice-rich bodies.
// Named bodies use the same real-to-game scale the game uses for its own big bodies (deposits of about
// 17,900 t per km of real radius, e.g. Ceres 470 km = 8.4 Mt), capped at Ceres size. Push one home and crash it
// into a planet; with Impact Materials its volatiles become atmosphere. The game has no methane or carbon
// monoxide resource, so those ices are counted as carbon.
// Save safety: the asteroids are saved under the game's own Outer Belt group (same orbit), and moved into the new
// groups when the save loads. A save made with this mod still loads after the mod is removed: the asteroids stay,
// listed under Outer Belt.
// 1.7.3: used-up D-type rocks of the game's own belts are replaced again (the game counted our rocks among its own); small rocks keep their
// different looks after loading a second save in one session; while asteroids can only be pushed for a contract, ours show no pusher count.
// 1.7.1: the new bodies are also made when no other mod keeps the BepInEx object running (they never came with only our mods installed).
// 1.7.0: big and small random rocks of the Kuiper Belt come in a steady mix (3 small, then 1 big), and a used-up rock is
// replaced by the kind that is missing. Before, the number of giants was fixed from the slots left beside the named bodies
// (1 of 2) and stayed 1 after the named bodies had been pulled away and 9 or 10 slots were random.
// 1.6.4: a body that wears a moon's surface no longer copies that moon's sea, clouds and air (a terraformed Callisto
// put an ocean on 2002 MS4), and every body has materials of its own, so city lights and water no longer show on others.
// 1.6.3: a named body used as a space elevator counterweight is not marked discovered (its label would come back).
// 1.6.2: never creates bodies while a save is about to load (loading a second save in one session put 20 extra bodies on ids the save uses).
// 1.6.1: no more 55-70 ms hitch every 10 s: the search window and the region rings are looked up once, not again and again.
// 1.6.0: a body pushed into orbit around a planet or moon (Orcus at Mars, Chariklo at Callisto) leaves its group and no longer
// counts toward the group's total, so a new random body is found in its place (cfg FreeCapturedSlots). The body stays,
// listed under the body it orbits (and in favourites, which are kept by id).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using ScriptableObjectScripts;

namespace OuterBelts
{
    [BepInPlugin("com.grimacester.solarexpanse.outerbelts", "Outer Belts", "1.7.3")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Populate, RefillSmall, NamedKnown, ScaleMass, MixModels, Rings, OuterMainOn, CentaursOn, UpdateOld;
        internal static ConfigEntry<int> SmallOuterMain, SmallCentaurs, SmallKuiper;
        internal static ConfigEntry<double> PerKmRadius, MaxDeposits, RoundMinRadius, GiantShare, GiantDiameterKm, GiantSpread;
        internal static ConfigEntry<bool> RoundIcons, FreeCaptured;
        internal static Plugin Instance;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Instance = this;
            Log = Logger;
            Populate = Config.Bind("General", "Populate", true, "Create the named bodies and small asteroids of the new groups when a game is loaded or started.");
            RefillSmall = Config.Bind("General", "RefillSmall", true, "When small asteroids of a group are destroyed (impacts), new ones are found to keep the count. Named bodies never come back.");
            NamedKnown = Config.Bind("General", "NamedBodiesKnown", true, "Named bodies (Orcus, Chiron, Interamnia, ...) are already known to every company, like Ceres. Small ones must be found by observatories, like the game's own new asteroids.");
            OuterMainOn = Config.Bind("General", "OuterMainBelt", false, "Populate the Outer Main Belt (2.8-3.3 AU, dark water/carbon-rich asteroids with a little nitrogen). Off by default: it overlaps the game's Outer Belt and adds little. Bodies already in a save stay in its group.");
            CentaursOn = Config.Bind("General", "Centaurs", true, "Populate the Centaurs (Chiron, Chariklo, ... scattered between Jupiter and Neptune; no Regions ring, they are not a belt).");
            FreeCaptured = Config.Bind("General", "FreeCapturedSlots", true, "A body pushed into orbit around a planet or moon leaves its group (Centaurs, Kuiper Belt, ...): it no longer counts toward the group's total, so a new random body is found in its place. The captured body itself stays, listed under the body it orbits. false = it keeps its place in the group (1.5 behaviour).");
            UpdateOld = Config.Bind("General", "UpdateOldDeposits", true, "On load, named bodies still carrying the old 1.0 deposits (five easy rows) get the current layered deposits, unless they have been mined.");
            SmallOuterMain = Config.Bind("Counts", "OuterMainBeltTotal", 10, "Objects kept in the Outer Main Belt: named bodies plus small random ones to make up the total.");
            SmallCentaurs = Config.Bind("Counts", "CentaursTotal", 10, "Objects kept among the Centaurs: named bodies plus small random ones to make up the total.");
            SmallKuiper = Config.Bind("Counts", "KuiperBeltTotal", 10, "Objects kept in the Kuiper Belt: named bodies plus random ones to make up the total (a share of the random ones are giants, see [Giants]).");
            GiantShare = Config.Bind("Giants", "KuiperGiantShare", 0.25, "Share of the random Kuiper Belt objects that are giants: too big to crash into anything safely, so they are pulled into orbit, mined and settled (end-game colonies). Kept as a steady mix: 0.25 = three small ones, then a giant, and a used-up one is replaced by the kind that is missing. Rocks already there never change. 0 = none.");
            GiantDiameterKm = Config.Bind("Giants", "GiantAsteroidSizeKm", 200.0, "Typical asteroid size (diameter, km) of a giant. Its deposit total follows from its radius at DepositsPerKmRadius (200 km = about 1.8 Mt).");
            GiantSpread = Config.Bind("Giants", "GiantAsteroidSizeSpread", 0.2, "Random spread of a giant's asteroid size: 0.2 = 80% to 120% of GiantAsteroidSizeKm.");
            PerKmRadius = Config.Bind("Scale", "DepositsPerKmRadius", 17900.0, "Total deposits (t) of a named body per km of its real radius. The game's own big bodies use about 17,900 (Ceres 470 km = 8.4 Mt).");
RoundMinRadius = Config.Bind("Look", "RoundModelMinRadiusKm", 200.0, "Named bodies at least this big (real radius, km) use the game's Ceres model instead of a lumpy asteroid. 0 = off.");
            RoundIcons = Config.Bind("Look", "RoundIcons", true, "Named bodies that use the round model also get a round icon (favourites bar, popups, lists): the icon of the moon whose surface they wear, else Ceres's.");
            ScaleMass = Config.Bind("Scale", "MassFromDeposits", true, "Mass (and so how many pushers are needed) scales with total deposits at Ceres's ratio: a Ceres-sized body needs what Ceres needs.");
            MixModels = Config.Bind("Look", "MixAsteroidModels", true, "Smaller bodies borrow the model of a random asteroid of the game's own belts, so they don't all look alike.");
            Rings = Config.Bind("Look", "RegionRings", false, "Draw a coloured ring for the Centaurs and the Kuiper Belt in the Regions view, like the game's own belts.");
            MaxDeposits = Config.Bind("Scale", "MaxDeposits", 8.4e6, "Cap on a named body's total deposits (t). Default = Ceres.");
            new Harmony("com.grimacester.solarexpanse.outerbelts").PatchAll();
            Log.LogInfo("Outer Belts active: populate " + Populate.Value);
        }

        float nextCheck;
        void Update()
        {
            if (Belts.Busy) { Belts.NextStep(); return; }
            if (Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 5f;
            try { Belts.Tick(); }
            catch (Exception e) { if (Belts.warned++ < 3) Log.LogWarning("Outer Belts tick failed: " + e); }
        }
    }

    class Body
    {
        public string name; public double radiusKm, a, e, i; public Mix mix;
        public Body(string n, double r, double a, double e, double i, Mix m) { name = n; radiusKm = r; this.a = a; this.e = e; this.i = i; mix = m; }
    }

    class Mix
    {
        public string subType; public (string res, double share)[] parts;
        public bool layered;          // named body: game-style layered rows, first part is the main resource
        public string[] seconds;      // small body: main resource (parts[0]) plus one of these
        public Mix(string st, params (string, double)[] p) { subType = st; parts = p; }
    }

    class BeltDef
    {
        public int id; public string key, prefix; public double au, aMin, aMax, eMin, eMax, iMax; public Mix mix; public Body[] named;
        public Func<int> smallCount; public Color ringColor; public Func<bool> enabled = () => true;
        public Func<double> giantShare = () => 0;   // share of the random bodies created as giants (5-digit designation)
        public ObjectInfoGroups group;
    }

    static class Belts
    {
        internal static int warned;
        internal static bool broken;   // a creation failed: stop creating for this session (no retry storm)
        internal static readonly Dictionary<string, (Mix mix, double total)> pending = new Dictionary<string, (Mix, double)>();
        const int SaveGroupId = 3;   // the game's Outer Belt: saved asteroids reload there if the mod is gone

        // Shares of total deposits. Methane and CO ices are counted as carbon (the game has neither resource).
        static readonly Mix OuterMain = new Mix("ObjectSubType.AsteroidDark",
            ("water", .35), ("volatile", .30), ("silicon", .20), ("metal", .10), ("nitrogen", .04), ("noblegas", .01));
        static readonly Mix Centaur = new Mix("ObjectSubType.AsteroidDark", ("co2", 1.0)) { seconds = new[] { "nitrogen", "water" } };
        static readonly Mix Kuiper = new Mix("ObjectSubType.AsteroidDark", ("nitrogen", 1.0)) { seconds = new[] { "co2", "water", "noblegas" } };
        // Named bodies (2026-12-09): main / second / third; under 3 Mt only the first two.
        static Mix L(params (string, double)[] p) { return new Mix("ObjectSubType.AsteroidDark", p) { layered = true }; }

        // name, real radius km, a AU, e, inclination deg
        static readonly BeltDef[] defs =
        {
            new BeltDef { id = 100, key = "Outer Main Belt", prefix = "OMB-", ringColor = new Color(0, 0, 0, 0), enabled = () => Plugin.OuterMainOn.Value, au = 3.05, aMin = 2.83, aMax = 3.29, eMin = 0, eMax = 0.2, iMax = 20, mix = OuterMain,
                smallCount = () => Plugin.SmallOuterMain.Value, named = new[] {
                new Body("INTERAMNIA", 153, 3.06, 0.15, 17.3, OuterMain),
                new Body("PATIENTIA", 113, 3.06, 0.07, 15.2, OuterMain),
                new Body("DIOTIMA", 104, 3.07, 0.04, 11.2, OuterMain),
                new Body("HERMIONE", 94, 3.45, 0.13, 7.6, OuterMain),
                new Body("ALAUDA", 97, 3.19, 0.02, 20.6, OuterMain) } },
            new BeltDef { id = 101, key = "Centaurs", prefix = "CEN-", ringColor = new Color(0.7f, 0.45f, 1f, 1), enabled = () => Plugin.CentaursOn.Value, au = 15, aMin = 6, aMax = 28, eMin = 0.2, eMax = 0.6, iMax = 30, mix = Centaur,
                smallCount = () => Plugin.SmallCentaurs.Value, named = new[] {
                new Body("CHARIKLO", 125, 15.8, 0.17, 23.4, L(("co2", .45), ("water", .35), ("nitrogen", .20))),
                new Body("CHIRON", 105, 13.6, 0.38, 6.9, L(("co2", .50), ("nitrogen", .30), ("water", .20))),
                new Body("BIENOR", 100, 16.5, 0.20, 20.8, L(("co2", .45), ("water", .35), ("noblegas", .20))),
                new Body("PHOLUS", 95, 20.4, 0.57, 24.7, L(("volatile", .45), ("co2", .35), ("nitrogen", .20))),
                new Body("ASBOLUS", 42, 18.0, 0.62, 17.6, L(("co2", .50), ("water", .30), ("nitrogen", .20))),
                new Body("HYLONOME", 37, 25.2, 0.25, 4.1, L(("nitrogen", .45), ("co2", .35), ("water", .20))),
                new Body("ECHECLUS", 32, 10.7, 0.46, 4.3, L(("co2", .45), ("nitrogen", .35), ("noblegas", .20))),
                new Body("NESSUS", 30, 24.6, 0.52, 15.6, L(("co2", .50), ("nitrogen", .30), ("volatile", .20))) } },
            new BeltDef { id = 102, key = "CelestialBodiesNames.KuiperBelt", prefix = "KBO-", ringColor = new Color(0.45f, 0.75f, 1f, 1), giantShare = () => Plugin.GiantShare.Value, au = 40, aMin = 31, aMax = 50, eMin = 0, eMax = 0.25, iMax = 30, mix = Kuiper,
                smallCount = () => Plugin.SmallKuiper.Value, named = new[] {
                new Body("ORCUS", 455, 39.4, 0.22, 20.6, L(("nitrogen", .50), ("water", .35), ("noblegas", .15))),
                new Body("SALACIA", 423, 42.2, 0.10, 23.9, L(("co2", .45), ("nitrogen", .35), ("water", .20))),
                new Body("2002 MS4", 400, 41.9, 0.14, 17.7, L(("nitrogen", .50), ("co2", .30), ("volatile", .20))),
                new Body("VARDA", 370, 45.5, 0.14, 21.5, L(("nitrogen", .45), ("volatile", .35), ("noblegas", .20))),
                new Body("IXION", 355, 39.6, 0.24, 19.6, L(("volatile", .40), ("nitrogen", .35), ("co2", .25))),
                new Body("VARUNA", 340, 42.9, 0.05, 17.2, L(("co2", .40), ("water", .35), ("nitrogen", .25))),
                new Body("HUYA", 203, 39.2, 0.28, 15.5, L(("nitrogen", .45), ("co2", .35), ("water", .20))),
                new Body("ARROKOTH", 18, 44.6, 0.04, 2.4, L(("volatile", .50), ("co2", .30), ("nitrogen", .20))) } },
        };

        static object mgr;
        static Traverse tm;
        internal static bool loading, sawLoad;
        internal static float readyAt = -1, firstSeen = -1; static bool loggedReady;
        static object lastMgrSeen;
        internal static object lastMgr   // the solar system the flags above belong to
        {
            get { return lastMgrSeen; }
            set { if (!ReferenceEquals(lastMgrSeen, value)) models = null; lastMgrSeen = value; }   // the old system's asteroids are gone
        }

        // 1.6.2: true from the moment a load is asked for until just before the save is read. The solar system that is
        // up in between is an empty one: bodies created in it take ids the save uses, and the save's own bodies then get
        // other ids (Rocky, the counterweight of Earth's elevator, turned into a second Varda).
        static bool LoadPending()
        {
            var l = SerializedMonoBehaviourSingleton<global::Manager.LoadSaveManager>.InstanceIsNull ? null : SerializedMonoBehaviourSingleton<global::Manager.LoadSaveManager>.Instance;
            return (l != null && l.IsScheduledToLoadAfterMainSceneReload) || global::Manager.LoadSaveManager.OnExtractAllFromSaveData;
        }

        internal static void ResetLog() { loggedReady = false; }

        // Saves damaged by 1.6.1 or older hold the named bodies more than once.
        static void WarnDoubles()
        {
            foreach (var g in All().Where(o => o != null && o.idTranslation != null).GroupBy(o => o.idTranslation).Where(g => g.Count() > 1))
                if (defs.Any(d => d.named.Any(b => b.name == g.Key)))
                    Plugin.Log.LogWarning(g.Key + " exists " + g.Count() + " times (ids " + string.Join(", ", g.Select(o => o.id.ToString()).ToArray()) + "): this save was damaged by loading a second save in one session with Outer Belts 1.6.1 or older; go back to an older save");
        }

        internal static object Manager()
        {
            var t = typeof(Manager.ObjectInfoManager);
            var p = AccessTools.Property(t.BaseType, "Instance");
            return p == null ? null : p.GetValue(null, null);
        }

        static List<ObjectInfo> All() { return tm.Field("allObjectInfos").GetValue<List<ObjectInfo>>(); }
        static IList Groups() { return tm.Field("allObjectInfosGroups").GetValue() as IList; }

        // 1.6.0: bodies the player moved into orbit around another body (Orcus, Varda at Mars, Salacia and
        // Bienor at Venus, Chariklo at Callisto). The game records every such move in inGameChangeSystemData.listChangeParent
        // (saved, replayed by ChangeParent on load) and sets parentObjectInfo; belt bodies have no parentObjectInfo.
        internal static HashSet<int> MovedIds()
        {
            var ids = new HashSet<int>();
            var change = tm == null ? null : tm.Field("inGameChangeSystemData").GetValue();
            var list = change == null ? null : Traverse.Create(change).Field("listChangeParent").GetValue() as IEnumerable;
            if (list == null) return ids;
            foreach (var e in list) if (e != null) ids.Add(Traverse.Create(e).Field("objectInfoToChangeID").GetValue<int>());
            return ids;
        }

        internal static bool Captured(ObjectInfo o, HashSet<int> moved)
        {
            return Plugin.FreeCaptured.Value && o != null && !o.IsInGameDestroy && o.parentObjectInfo != null && moved.Contains(o.id);
        }

        static readonly HashSet<int> freedLogged = new HashSet<int>();

        internal static bool IsOurs(ObjectInfo o, out BeltDef def)
        {
            def = null;
            if (o == null) return false;
            string id = o.idTranslation;
            if (id == null) return false;
            if (beltOf.TryGetValue(id, out def)) return def != null;
            foreach (var d in defs)
                if (id.StartsWith(d.prefix, StringComparison.Ordinal) || d.named.Any(b => b.name == id)) { def = d; break; }
            beltOf[id] = def;
            return def != null;
        }
        // 1.7.2: the belt follows from the name alone, so every name is looked at once (null = not one of ours).
        static readonly Dictionary<string, BeltDef> beltOf = new Dictionary<string, BeltDef>();

        // Adds the three groups to the game's group list (needed before a save loads: GetGroupByID, search window).
        internal static void EnsureGroups(object manager)
        {
            if (manager == null) return;
            mgr = manager; tm = Traverse.Create(manager);
            var groups = Groups();
            if (groups == null) return;
            ObjectInfoGroups template = null; bool added = false;
            foreach (ObjectInfoGroups g in groups) if (g != null && g.GetID() == SaveGroupId) template = g;
            foreach (var d in defs)
            {
                if (d.group != null && groups.Contains(d.group)) continue;
                var go = new GameObject("OuterBelts_" + d.id);
                if (template != null) go.transform.SetParent(template.transform.parent, false);
                var g = go.AddComponent<ObjectInfoGroups>();
                var tg = Traverse.Create(g);
                tg.Field("auValue").SetValue(d.au);
                tg.Field("objectInGroup").SetValue(new List<ObjectInfo>());
                tg.Field("translateID").SetValue(d.key);
                tg.Field("idObjectInfoGroups").SetValue(d.id);
                tg.Field("isParentSpawnRandomAsteroid").SetValue(false);   // keep the game's own respawns out
                tg.Field("spawnAsteroidIfOtherMoreThan15").SetValue(false);
                if (template != null) tg.Field("imagePlanetUI").SetValue(Traverse.Create(template).Field("imagePlanetUI").GetValue());
                d.group = g;
                groups.Add(g); added = true;
                Plugin.Log.LogInfo("Added group " + d.id + " " + g.ObjectName + " at " + d.au + " AU");
            }
            if (added && !inRebuild) { try { RebuildSearchRows(); } catch (Exception e) { Plugin.Log.LogWarning("search list rebuild failed: " + e.Message); } }
        }

        // The search window builds its rows once (SearchObjectWindow.ShowFirstTime, from UIManager.InitWindows).
        // If our groups came after that, rebuild the rows so they are listed.
        internal static bool inRebuild;
        internal static void RebuildSearchRows()
        {
            var w = Resources.FindObjectsOfTypeAll<Game.UI.Windows.Windows.SearchObjectWindow>().FirstOrDefault(x => x != null && x.gameObject.scene.IsValid());
            if (w == null) return;
            var rows = Traverse.Create(w).Field("listSearchRowsCreated").GetValue() as IList;
            if (rows == null || rows.Count == 0) return;   // not built yet: ShowFirstTime will include our groups
            inRebuild = true;
            try { w.ShowFirstTime(); Plugin.Log.LogInfo("Search list rebuilt with the Outer Belts groups"); }
            finally { inRebuild = false; }
        }

        // Big named bodies are round: give them the Ceres model (mesh + materials of each LOD). Display only, redone after every load.
        static readonly HashSet<ObjectInfo> rounded = new HashSet<ObjectInfo>();
        static void ApplyRoundModels()
        {
            if (Plugin.RoundMinRadius.Value <= 0) return;
            var all = All();
            var ceres = all.FirstOrDefault(o => o != null && o.idTranslation != null && o.idTranslation.EndsWith(".Ceres", StringComparison.Ordinal))
                ?? all.FirstOrDefault(o => o != null && o.id == 86 && o.ObjectName != null && o.ObjectName.ToUpper().Contains("CERES"));
            if (ceres == null && warned++ < 3) Plugin.Log.LogWarning("Ceres not found: no round models");
            if (ceres == null || ceres.viewRener == null) return;
            int n = 0;
            foreach (var o in all)
            {
                BeltDef d;
                if (o == null || rounded.Contains(o) || !IsOurs(o, out d)) continue;
                var b = d.named.FirstOrDefault(x => x.name == o.idTranslation);
                ObjectInfo src = ceres;
                if (b == null || b.radiusKm < Plugin.RoundMinRadius.Value)
                {
                    if (!Plugin.MixModels.Value) { rounded.Add(o); continue; }
                    if (models == null) models = SceneModels(all, ceres);
                    if (models.Count == 0) { rounded.Add(o); continue; }
                    src = models[(int)((uint)StableHash(o.idTranslation) % (uint)models.Count)];
                }
                try
                {
                    Copy(src.viewRener, o.viewRener);
                    Copy(src.viewLOD1 ?? src.viewRener, o.viewLOD1);
                    Copy(src.viewLOD2 ?? src.viewLOD1 ?? src.viewRener, o.viewLOD2);
                    if (src == ceres && b != null) { Skin(o, b, all, ceres); Size(o, b, ceres); Icon(o, b, all, ceres); }
                    RelinkLights(o);
                    n++;
                }
                catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("round model for " + o.idTranslation + ": " + e.Message); }
                rounded.Add(o);
            }
            if (n > 0) Plugin.Log.LogInfo("Set the model of " + n + " Outer Belts bodies (Ceres for the big round ones, " + (models == null ? 0 : models.Count) + " game asteroid models for the rest)");
            if (iconsChanged) { iconsChanged = false; RefreshIcons(); }
        }

        // 1.5.0: city lights. The game lights a body by setting "_FacilitiesLights" (built facilities / Economic.FacilitiesLightsMax)
        // on ObjectInfo.materialPlanet / materialPlanetLod1 (ObjectInfo.UpdateFacilitiesLightsVisualization), materials it took
        // from the renderers before our model swap. After the swap those are orphans, so the lights went to a material nobody
        // draws. Point the fields at the materials now on screen and let the game redraw the lights.
        static readonly FieldInfo fMatPlanet = AccessTools.Field(typeof(ObjectInfo), "materialPlanet");
        static readonly FieldInfo fMatLod1 = AccessTools.Field(typeof(ObjectInfo), "materialPlanetLod1");
        static readonly MethodInfo updateLights = AccessTools.Method(typeof(ObjectInfo), "UpdateFacilitiesLightsVisualization");
        static int lightsLogged;
        static void RelinkLights(ObjectInfo o)
        {
            if (fMatPlanet == null || fMatLod1 == null) { if (warned++ < 3) Plugin.Log.LogWarning("materialPlanet fields not found (game updated?): no city lights on Outer Belts bodies"); return; }
            var m0 = o.viewRener != null ? o.viewRener.sharedMaterial : null;
            var m1 = o.viewLOD1 != null ? o.viewLOD1.sharedMaterial : null;
            fMatPlanet.SetValue(o, m0);
            fMatLod1.SetValue(o, m1);
            OwnLook(o);
            try { if (updateLights != null) updateLights.Invoke(o, null); }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("city lights for " + o.idTranslation + ": " + (e.InnerException ?? e).Message); }
            if (lightsLogged++ < 30)
                Plugin.Log.LogInfo(string.Format("{0}: city lights on {1} ({2}){3}", o.idTranslation, m0 == null ? "-" : m0.shader.name,
                    m0 != null && m0.HasProperty("_FacilitiesLights") ? "lights " + m0.GetFloat("_FacilitiesLights").ToString("0.00") : "shader has no lights",
                    m1 == null ? "" : ", LOD1 " + (m1.HasProperty("_FacilitiesLights") ? "ok" : "no lights")));
        }

        // 1.4.0: big round bodies get a round icon (bars, favourites, lists): the icon of the moon whose surface they
        // wear (Orcus -> Charon, ...), else Ceres's. The game falls back to a per-type sprite (a lumpy asteroid) when a
        // body has no icon of its own (ObjectInfo.get_ImagePlanetUI -> AddFavoriteObjects.GetImagePlanetUI).
        static bool iconsChanged;
        static readonly FieldInfo fImagePlanetUI = AccessTools.Field(typeof(ObjectInfo), "imagePlanetUI");
        static void Icon(ObjectInfo o, Body b, List<ObjectInfo> all, ObjectInfo ceres)
        {
            if (!Plugin.RoundIcons.Value || fImagePlanetUI == null) return;
            string want; ObjectInfo donor = null;
            if (donorFor.TryGetValue(b.name, out want))
                donor = all.FirstOrDefault(x => x != null && ((x.idTranslation != null && x.idTranslation.EndsWith("." + want)) || string.Equals(x.ObjectName, want, StringComparison.OrdinalIgnoreCase)));
            Sprite s = null; string from = donor != null ? donor.idTranslation : null;
            try { s = donor != null ? donor.ImagePlanetUI : null; } catch { }
            if (s == null) { from = ceres.idTranslation; try { s = ceres.ImagePlanetUI; } catch { } }
            if (s == null) return;
            fImagePlanetUI.SetValue(o, s);
            iconsChanged = true;
            Plugin.Log.LogInfo(b.name + ": icon from " + from);
        }

        // Icons already drawn before the change: favourites bar entries and the bottom bar.
        static void RefreshIcons()
        {
            try
            {
                var fav = UnityEngine.Object.FindObjectOfType<Game.UI.SmallScripts.AddFavoriteObjects>();
                if (fav != null)
                {
                    var t = Traverse.Create(fav);
                    var objs = t.Field("listFavorite").GetValue() as IList;
                    var rows = t.Field("listHighlightHoverObjects").GetValue() as IList;
                    int k = 0;
                    if (objs != null && rows != null)
                        for (int i = 0; i < objs.Count && i < rows.Count; i++)
                        {
                            var o = objs[i] as ObjectInfo; var row = rows[i] as Component;
                            BeltDef d;
                            if (o == null || row == null || !IsOurs(o, out d)) continue;
                            var img = row.gameObject.GetComponentInChildren<UnityEngine.UI.Image>();
                            if (img != null) { img.sprite = o.ImagePlanetUI; k++; }
                        }
                    if (k > 0) Plugin.Log.LogInfo("Updated " + k + " favourites icons");
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("favourites icon refresh skipped: " + e.Message); }
            // 1.4.1: the bottom bar and its moon popups (incl. bodies captured around a planet) were drawn at load,
            // before the icons changed: redraw it (MajorObjectsDynamic.InstanceOnCreateDynamicObjectInfo restarts its render).
            try
            {
                var bar = UnityEngine.Object.FindObjectOfType<MajorObjectsDynamic>();
                var redraw = AccessTools.Method(typeof(MajorObjectsDynamic), "InstanceOnCreateDynamicObjectInfo");
                if (bar != null && redraw != null) { redraw.Invoke(bar, new object[] { null }); Plugin.Log.LogInfo("Bottom bar redrawn with the round icons"); }
                else Plugin.Log.LogWarning("Bottom bar not found for icon redraw (bar " + (bar != null) + ", method " + (redraw != null) + ")");
            }
            catch (Exception e) { Plugin.Log.LogWarning("bottom bar icon redraw skipped: " + e.Message); }
        }

        // The sea, plants, clouds and air of a body are numbers on its material (ObjectInfo.UpdateWaterVisualization and friends).
        // A copied material brings the other world's numbers, and the game only writes a body's own ones when its climate
        // changes, which never happens on an airless rock. So clear them and let the game write this body's own at once.
        static readonly string[] worldState = { "_WaterIntensity", "_VegetationIntensity", "_CloudsIntensity", "_FacilitiesLights" }; // the gas amounts are rewritten every month anyway
        static readonly MethodInfo[] drawOwn = new[] { "UpdateWaterVisualization", "UpdateCloudVisualization", "UpdateAtmosphereVisualization" }
            .Select(n => AccessTools.Method(typeof(ObjectInfo), n)).ToArray();
        static void OwnLook(ObjectInfo o)
        {
            string had = "";
            foreach (var r in new[] { o.viewRener, o.viewLOD1, o.viewLOD2 })
            {
                if (r == null) continue;
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    foreach (var p in worldState)
                    {
                        if (!m.HasProperty(p)) continue;
                        float v = m.GetFloat(p);
                        if (v > 0.01f && p != "_FacilitiesLights" && r == o.viewRener) had += " " + p.Substring(1) + " " + v.ToString("0.00");
                        m.SetFloat(p, 0f);
                    }
                }
            }
            if (o.viewRener != null && o.viewRener.sharedMaterial != null && o.HabitabilityParameters != null)
                foreach (var d in drawOwn)
                {
                    try { if (d != null) d.Invoke(o, null); }
                    catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("own look of " + o.idTranslation + ": " + (e.InnerException ?? e).Message); }
                }
            if (had != "") Plugin.Log.LogInfo(o.idTranslation + ": cleared from the copied surface:" + had);
        }

        // Copies, so that no two bodies share a material; the light layer of Realistic Mirrors and Shades belongs to the other body.
        static Material[] OwnMaterials(Renderer src)
        {
            return src.sharedMaterials.Where(m => m == null || !m.name.StartsWith("PlanetLight", StringComparison.Ordinal)).Select(m => m == null ? null : new Material(m)).ToArray();
        }

        // Big named bodies: surface of a cratered grey/brown moon (fixed per body), lightly tinted and shifted so it is not an obvious copy.
        static readonly Dictionary<string, string> donorFor = new Dictionary<string, string> {
            { "ORCUS", "Charon" }, { "SALACIA", "Umbriel" }, { "2002 MS4", "Callisto" }, { "VARDA", "Oberon" },
            { "IXION", "Rhea" }, { "VARUNA", "Titania" }, { "HUYA", "Dione" } };
        static readonly string[] donors = { "Charon", "Umbriel", "Callisto", "Oberon", "Rhea", "Titania", "Dione", "Tethys", "Ariel", "Mimas", "Moon", "Luna", "Iapetus" };
        static void Skin(ObjectInfo o, Body b, List<ObjectInfo> all, ObjectInfo ceres)
        {
            Func<string, ObjectInfo> find = n => all.FirstOrDefault(x => x != null && x.viewRener != null && ((x.idTranslation != null && x.idTranslation.EndsWith("." + n)) || string.Equals(x.ObjectName, n, StringComparison.OrdinalIgnoreCase)));
            string want; ObjectInfo donor = donorFor.TryGetValue(b.name, out want) ? find(want) : null;
            if (donor == null)
            {
                var avail = donors.Select(find).Where(x => x != null).ToList();
                if (avail.Count == 0) { Plugin.Log.LogWarning("No moon surfaces found for " + b.name + "; keeps Ceres's look"); return; }
                donor = avail[(int)((uint)StableHash(b.name) % (uint)avail.Count)];
            }
            var g = new System.Random(StableHash(b.name));
            // greys and browns only: a slight warm or neutral tint, never saturated
            float v = 0.75f + (float)g.NextDouble() * 0.25f, warm = (float)g.NextDouble() * 0.12f;
            var tint = new Color(v, v * (1 - warm * 0.5f), v * (1 - warm), 1);
            var shift = new Vector2((float)g.NextDouble(), 0);
            foreach (var pair in new[] { (donor.viewRener, o.viewRener), (donor.viewLOD1 ?? donor.viewRener, o.viewLOD1), (donor.viewLOD2 ?? donor.viewLOD1 ?? donor.viewRener, o.viewLOD2) })
            {
                if (pair.Item1 == null || pair.Item2 == null) continue;
                var before = pair.Item2.sharedMaterial;
                var mats = OwnMaterials(pair.Item1);
                foreach (var m in mats)
                {
                    if (m == null) continue;
                    // a moon under mirrors has its own city lights switched off by Realistic Mirrors and Shades: keep Ceres's colour then
                    if (m.HasProperty("_LightsColor") && m.GetVector("_LightsColor") == Vector4.zero && before != null && before.HasProperty("_LightsColor"))
                        m.SetVector("_LightsColor", before.GetVector("_LightsColor"));
                    if (m.HasProperty("_Color")) m.color = m.color * tint;
                    if (m.HasProperty("_MainTex")) m.mainTextureOffset = m.mainTextureOffset + shift;
                }
                pair.Item2.sharedMaterials = mats;
            }
            Plugin.Log.LogInfo(string.Format("{0}: surface from {1}, tint {2}", b.name, donor.idTranslation, tint));
        }

        // Draw at real size relative to Ceres (470 km) and report the real radius.
        static void Size(ObjectInfo o, Body b, ObjectInfo ceres)
        {
            if (ceres.viewRener == null || o.viewRener == null) return;
            var ct = ceres.viewRener.transform; var ot = o.viewRener.transform;
            float k = (float)(b.radiusKm / 470.0);
            var want = ct.lossyScale * k;
            var parent = ot.parent != null ? ot.parent.lossyScale : Vector3.one;
            ot.localScale = new Vector3(want.x / parent.x, want.y / parent.y, want.z / parent.z);
            if (o.SolarBody != null) o.SolarBody.radiusKm = (float)b.radiusKm;
            Plugin.Log.LogInfo(string.Format("{0}: drawn at {1:0.00}x Ceres (scale {2} vs Ceres {3})", b.name, k, ot.lossyScale, ct.lossyScale));
        }

        static List<ObjectInfo> models;
        // One asteroid of the game's own (scene) belts per distinct mesh.
        static List<ObjectInfo> SceneModels(List<ObjectInfo> all, ObjectInfo ceres)
        {
            var seen = new HashSet<Mesh>(); var list = new List<ObjectInfo>();
            foreach (var o in all)
            {
                BeltDef d;
                if (o == null || o == ceres || IsOurs(o, out d) || o.viewRener == null) continue;
                var t = Traverse.Create(o);
                if ((int)t.Field("objectTypes").GetValue<Data.EObjectTypes>() != 2 || t.Field("asteroidDynamicAdd").GetValue<bool>()) continue;
                var mf = o.viewRener.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || !seen.Add(mf.sharedMesh)) continue;
                list.Add(o);
            }
            Plugin.Log.LogInfo("Found " + list.Count + " distinct asteroid models in the game's belts");
            return list;
        }

        static int StableHash(string s) { unchecked { int h = 23; foreach (char c in s ?? "") h = h * 31 + c; return h; } }

        static double Deposits(ObjectInfo o)
        {
            var rows = Traverse.Create(o).Field("listRowResourcesData").GetValue() as IEnumerable;
            double sum = 0;
            if (rows != null) foreach (var x in rows) { var row = x as RowResourcesData; if (row != null) sum += row.Value; }
            return sum;
        }

        // Mass decides how many pushers a body needs. The game gives every new asteroid a random mass; scale ours by deposits at Ceres's mass per tonne.
        static readonly HashSet<ObjectInfo> massed = new HashSet<ObjectInfo>();
        static double smallPerT, smallDep; static int smallCount, bigCount; static object company; static Data.ScriptableObject.SpacecraftType puller; static bool calibrated, calibFailed;
        static readonly MethodInfo howMuch = AccessTools.Method(typeof(ObjectInfo), "AsteroidCanBePushHowMuch");
        static readonly MethodInfo canPush = AccessTools.Method(typeof(ObjectInfo), "AsteroidCanBePush");

        // Read how many Atlas the game asks for its own asteroids and for Ceres.
        static bool Calibrate(List<ObjectInfo> all, ObjectInfo ceres, double ceresDep)
        {
            if (calibrated) return true;
            if (calibFailed || howMuch == null || canPush == null) return false;
            var gm = AccessTools.Property(typeof(Manager.GameManager).BaseType, "Instance").GetValue(null, null);
            company = gm == null ? null : Traverse.Create(gm).Property("Player").GetValue();
            var types = Resources.FindObjectsOfTypeAll<Data.ScriptableObject.SpacecraftType>().Where(x => x != null && x.asteroidPullingParameter1 > 0).ToList();
            Plugin.Log.LogInfo("Asteroid pushers: " + string.Join(", ", types.Select(x => x.name).Distinct()));
            puller = types.FirstOrDefault(x => x.name.ToLower().Contains("atlas")) ?? types.FirstOrDefault();
            if (company == null || puller == null) { calibFailed = true; Plugin.Log.LogWarning("No player company or pusher type; masses left as is"); return false; }
            var pairs = new List<KeyValuePair<double, int>>();
            foreach (var o in all)
            {
                BeltDef d0;
                if (o == null || o == ceres || IsOurs(o, out d0)) continue;
                if ((int)Traverse.Create(o).Field("objectTypes").GetValue<Data.EObjectTypes>() != 2) continue;
                double dep = Deposits(o); if (dep <= 0) continue;
                int c = (int)howMuch.Invoke(o, new object[] { company, puller });
                if (c > 0 && c < 99999) pairs.Add(new KeyValuePair<double, int>(dep, c));
            }
            if (pairs.Count == 0) { calibFailed = true; Plugin.Log.LogWarning("Could not read the game's push counts"); return false; }
            var byC = pairs.OrderBy(p => p.Value).ToList(); var byD = pairs.OrderBy(p => p.Key).ToList();
            smallCount = byC[byC.Count / 2].Value; smallDep = byD[byD.Count / 2].Key;
            int cc = (int)howMuch.Invoke(ceres, new object[] { company, puller });
            bigCount = cc > 0 && cc < 99999 ? cc : 33;
            Plugin.Log.LogInfo(string.Format("Push scale ({0}): game asteroids median {1} for median {2:N0} t (n {3}, range {4}-{5}); Ceres {6}{7}",
                puller.name, smallCount, smallDep, pairs.Count, byC[0].Value, byC[byC.Count - 1].Value, bigCount, cc > 0 && cc < 99999 ? "" : " (assumed; game says " + cc + ")"));
            calibrated = true;
            return true;
        }

        // Heaviest mass that the target number of pushers can still move.
        static double MassFor(ObjectInfo o, int target)
        {
            // Same formula as ObjectInfo.AsteroidCanBePush: pushable when p1 * n * p2^clamp(n/2, min, max) / mass > p3.
            var t = Traverse.Create(puller);
            float p1 = t.Field("asteroidPullingParameter1").GetValue<float>(), p2 = t.Field("asteroidPullingParameter2").GetValue<float>(), p3 = t.Field("asteroidPullingParameter3").GetValue<float>();
            float mn = t.Field("asteroidPullingParameterMin").GetValue<float>(), mx = t.Field("asteroidPullingParameterMax").GetValue<float>();
            double thr = p1 * (double)target * Math.Pow(p2, Mathf.Clamp(target / 2f, mn, mx)) / p3;
            if (!formulaLogged) { formulaLogged = true; Plugin.Log.LogInfo(string.Format("Push formula {0}: p1 {1}, p2 {2}, p3 {3}, clamp {4}-{5}; {6} pushers move up to {7:E3}", puller.name, p1, p2, p3, mn, mx, target, thr)); }
            if (thr > 0 && !double.IsInfinity(thr)) return thr * 0.98;
            Plugin.Log.LogWarning("push formula gave " + thr + " for " + o.idTranslation);
            return -1;
        }
        static bool formulaLogged;

        static double MassForOld(ObjectInfo o, int target)
        {
            var nb = o.NBody; float keep = nb.mass;
            try
            {
                double lo = 1e6, hi = 1e26;
                for (int i = 0; i < 80; i++)
                {
                    double mid = Math.Sqrt(lo * hi);
                    nb.mass = (float)mid;
                    if ((bool)canPush.Invoke(o, new object[] { company, puller, target })) lo = mid; else hi = mid;
                }
                nb.mass = (float)lo;
                if (!(bool)canPush.Invoke(o, new object[] { company, puller, target })) return -1;
                return lo * 0.999;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("mass for " + o.idTranslation + ": " + e.Message); return -1; }
            finally { nb.mass = keep; }
        }
        // Asteroid Mass Fix 1.4.0+ (PushMass.Model = Realistic) sets masses for every spawned asteroid, ours included.
        static bool otherLogged;
        static bool OtherSetsMass()
        {
            bool on = AppDomain.CurrentDomain.GetData("se.asteroidmassfix.realistic") is bool b && b;
            if (on && !otherLogged) { otherLogged = true; Plugin.Log.LogInfo("Masses left to Asteroid Mass Fix (realistic push mass)"); }
            return on;
        }
        static void ApplyMasses()
        {
            var all = All();
            var ceres = all.FirstOrDefault(o => o != null && o.idTranslation != null && o.idTranslation.EndsWith(".Ceres", StringComparison.Ordinal));
            if (ceres == null || ceres.NBody == null) return;
            double ceresMass = ceres.Mass, ceresDep = Deposits(ceres);
            if (ceresMass <= 1 && ceresMass > 0.999 || ceresDep <= 0) return;
            double perT = ceresMass / Math.Max(ceresDep, Plugin.MaxDeposits.Value * 0.5);
            if (smallPerT <= 0)
            {
                var ratios = new List<double>();
                foreach (var o in all)
                {
                    BeltDef d0;
                    if (o == null || IsOurs(o, out d0) || o.NBody == null) continue;
                    if ((int)Traverse.Create(o).Field("objectTypes").GetValue<Data.EObjectTypes>() != 2) continue;
                    double dep = Deposits(o); if (dep > 0) ratios.Add(o.Mass / dep);
                }
                ratios.Sort();
                smallPerT = ratios.Count > 0 ? ratios[ratios.Count / 2] : perT;
                Plugin.Log.LogInfo(string.Format("Mass scale: Ceres {0:E3} for {1:N0} t = {2:E3} per t; game asteroids median {3:E3} per t (n {4})",
                    ceresMass, ceresDep, perT, ratios.Count > 0 ? ratios[ratios.Count / 2] : 0, ratios.Count));
            }
            if (!Calibrate(all, ceres, ceresDep)) return;
            int n = 0;
            foreach (var o in all)
            {
                BeltDef d;
                if (o == null || massed.Contains(o) || !IsOurs(o, out d) || o.NBody == null) continue;
                double dep = Deposits(o); if (dep <= 0) continue;
                // Pushers needed: log-interpolated from the game's typical small asteroid to Ceres, by deposits.
                double tt0 = Math.Max(0, Math.Min(1, (Math.Log(dep) - Math.Log(smallDep)) / (Math.Log(ceresDep) - Math.Log(smallDep))));
                int target = (int)Math.Round(smallCount + tt0 * (bigCount - smallCount));
                double m = MassFor(o, Math.Max(1, target));
                if (m > 0) { double unit = o.NBody.mass != 0 ? o.Mass / o.NBody.mass : 1; if (unit <= 0 || double.IsNaN(unit) || double.IsInfinity(unit)) unit = 1; o.NBody.mass = (float)(m / unit);   // Mass = nBody.mass x a fixed unit factor (1e24)
                     massed.Add(o); n++; int got = -1; try { got = (int)howMuch.Invoke(o, new object[] { company, puller }); } catch (Exception e) { Plugin.Log.LogWarning("count check: " + e.InnerException?.Message); } Plugin.Log.LogInfo(string.Format("{0}: {1:N0} t -> target {2} {3}, mass {4:E2} (Mass {5:E2}), game now says {6}", o.idTranslation, dep, target, puller.name, m, o.Mass, got)); continue; }
                Plugin.Log.LogWarning("No push mass for " + o.idTranslation + "; kept the deposit-based mass");
                // <= 150 kt: like the game's own asteroids; >= Ceres: Ceres's ratio; log-interpolated between.
                double lo = Math.Log(150000), hi = Math.Log(Math.Max(ceresDep, 200000)), x = Math.Log(dep);
                double tt = Math.Max(0, Math.Min(1, (x - lo) / (hi - lo)));
                double k = Math.Exp(Math.Log(smallPerT) + tt * (Math.Log(perT) - Math.Log(smallPerT)));
                o.NBody.mass = (float)(k * dep);
                massed.Add(o); n++;
            }
            if (n > 0) Plugin.Log.LogInfo("Set the mass of " + n + " Outer Belts bodies from their deposits");
        }

        // Regions view: copy the game's Outer Belt colour ring, scaled out to the new belt and tinted.
        static readonly Dictionary<BeltDef, List<GameObject>> rings = new Dictionary<BeltDef, List<GameObject>>();
        static bool ringsLogged, ringsFailed;
        static bool WantsRing(BeltDef d) { return d.ringColor.a > 0 && d.id != 102 && d.id != 101 && d.enabled(); }
        static bool HasRing(BeltDef d) { List<GameObject> have; return rings.TryGetValue(d, out have) && have.All(g => g != null); }
        static void ApplyRings()
        {
            if (ringsFailed) return;
            if (ringsLogged && defs.All(d => !WantsRing(d) || HasRing(d))) return;   // nothing to draw: skip the search through every loaded object
            var markers = Resources.FindObjectsOfTypeAll<LayerMarker>().Where(m => m != null && m.gameObject.scene.IsValid()).ToList();
            var region = markers.Where(m => { int l = (int)m.LayerLabel; return l == 64 || l == 128 || l == 256; }).ToList();
            if (!ringsLogged)
            {
                ringsLogged = true;
                foreach (var m in region)
                {
                    var rend = m.GetComponentInChildren<Renderer>(true);
                    Plugin.Log.LogInfo(string.Format("Region marker {0} '{1}' under '{2}': scale {3}, pos {4}, renderer {5} extents {6}",
                        (int)m.LayerLabel, m.name, m.transform.parent ? m.transform.parent.name : "-", m.transform.localScale, m.transform.position,
                        rend ? rend.GetType().Name + " " + rend.name : "none", rend ? rend.bounds.extents.ToString() : "-"));
                }
            }
            var src = region.FirstOrDefault(m => (int)m.LayerLabel == 128 && m.name == "Inner_belt");
            if (src == null) { ringsFailed = true; Plugin.Log.LogWarning("No Outer Belt ring found in the Regions view; no rings drawn (see the Region marker lines)"); return; }
            var lm = UnityEngine.Object.FindObjectOfType<Manager.LabelsManager>();
            var layers = lm == null ? null : Traverse.Create(lm).Field("layersObjects").GetValue() as IDictionary;
            foreach (var d in defs)
            {
                if (!WantsRing(d)) continue;   // Kuiper: the game shades it; Centaurs: not a belt   // the game already shades the Kuiper Belt (its "Outer_belt" region)
                if (HasRing(d)) continue;
                var clone = UnityEngine.Object.Instantiate(src.gameObject, src.transform.parent);
                clone.name = "OuterBelts_ring_" + d.id;
                // Map scene units by Neptune (30.1 AU): the Centaurs ring ends just inside the Kuiper Belt's inner line.
                var nep = All().FirstOrDefault(o => o != null && o.idTranslation != null && o.idTranslation.EndsWith(".Neptune", StringComparison.Ordinal));
                var srcRend = src.GetComponentInChildren<Renderer>(true);
                if (nep == null || srcRend == null) { Plugin.Log.LogWarning("Neptune or ring renderer not found; no Centaurs ring"); ringsFailed = true; return; }
                float perAU = Vector3.Distance(nep.transform.position, src.transform.position) / 30.1f;
                float k = (float)d.aMax * perAU / srcRend.bounds.extents.x;
                Plugin.Log.LogInfo(string.Format("Ring scale: {0:0.0} units per AU from Neptune; source ring extent {1:0} = {2:0.0} AU", perAU, srcRend.bounds.extents.x, srcRend.bounds.extents.x / perAU));
                var sc = src.transform.localScale; clone.transform.localScale = new Vector3(sc.x * k, sc.y * k, sc.z);   // flat in local XY
                foreach (var rend in clone.GetComponentsInChildren<Renderer>(true))
                {
                    var mats = rend.materials;
                    foreach (var mat in mats)
                    {
                        if (mat.HasProperty("_Color")) { var c = mat.color; mat.color = new Color(d.ringColor.r, d.ringColor.g, d.ringColor.b, c.a); }
                        if (mat.HasProperty("_TintColor")) { var c = mat.GetColor("_TintColor"); mat.SetColor("_TintColor", new Color(d.ringColor.r, d.ringColor.g, d.ringColor.b, c.a)); }
                    }
                    rend.materials = mats;
                }
                foreach (var lab in clone.GetComponentsInChildren<Game.VisualizationScripts.LabelObject>(true)) UnityEngine.Object.Destroy(lab);
                if (layers != null)
                {
                    var key = (Manager.LabelsManager.ELayerLabel)128;
                    var list = layers.Contains(key) ? layers[key] as IList : null;
                    var mk = clone.GetComponent<LayerMarker>();
                    if (list != null && mk != null) list.Add(mk);
                }
                clone.SetActive(true);
                rings[d] = new List<GameObject> { clone };
                var cr = clone.GetComponentInChildren<Renderer>(true);
                Plugin.Log.LogInfo(string.Format("Ring clone: active {0}, renderer {1} enabled {2}, extents {3}, registered {4}", clone.activeInHierarchy, cr ? cr.name : "-", cr && cr.enabled, cr ? cr.bounds.extents.ToString() : "-", layers != null));
                Plugin.Log.LogInfo("Drew the Regions ring for " + d.group.ObjectName + " (x" + k.ToString("0.0") + " the Outer Belt ring)");
            }
        }

        static bool Contains(Transform t, string word)
        {
            for (var x = t; x != null; x = x.parent) if (x.name.ToLower().Contains(word)) return true;
            return false;
        }

        // The game flags its asteroids pushable when the push tech unlocks (and on load); asteroids created later miss it.
        static string lastPushSummary;
        // 1.7.2: read directly instead of by name through reflection, for every body every 5 s. A class of its own: if a game
        // update renames one, only this step stops.
        static class Push
        {
            internal static readonly AccessTools.FieldRef<ObjectInfo, bool> push2 = AccessTools.FieldRefAccess<ObjectInfo, bool>("pushAsteroid2");
            internal static readonly AccessTools.FieldRef<ObjectInfo, bool> orbitOnly = AccessTools.FieldRefAccess<ObjectInfo, bool>("pushOnlyToOrbitAsteroid");
            internal static readonly AccessTools.FieldRef<ObjectInfo, int> target = AccessTools.FieldRefAccess<ObjectInfo, int>("pushOnlyToOrbitAsteroidToTargetID");
        }
        static void MirrorPushable()
        {
            var all = All();
            var counts = new Dictionary<(bool, bool, int), int>();
            foreach (var o in all)
            {
                BeltDef d0;
                if (o == null || (int)o.objectTypes != 2 || IsOurs(o, out d0)) continue;
                var k = (Push.push2(o), Push.orbitOnly(o), Push.target(o));
                counts[k] = counts.TryGetValue(k, out var c) ? c + 1 : 1;
            }
            var combos = counts.ToDictionary(x => x.Key.Item1 + "|" + x.Key.Item2 + "|" + x.Key.Item3, x => x.Value);
            string summary = string.Join(", ", combos.OrderByDescending(x => x.Value).Select(x => x.Key + " x" + x.Value));
            if (summary != lastPushSummary) { lastPushSummary = summary; Plugin.Log.LogInfo("Game asteroids push flags (push2|orbitOnly|target): " + summary); }
            var best = combos.Where(x => x.Key.StartsWith("True")).OrderByDescending(x => x.Value).Select(x => x.Key).FirstOrDefault();
            if (best == null) return;
            var parts = best.Split('|');
            bool p2 = parts[0] == "True", oo = parts[1] == "True"; int tid = int.Parse(parts[2]);
            int n = 0;
            foreach (var o in all)
            {
                BeltDef d;
                if (o == null || !IsOurs(o, out d)) continue;
                if (Push.push2(o) == p2 && Push.orbitOnly(o) == oo) continue;
                Push.push2(o) = p2; Push.orbitOnly(o) = oo; Push.target(o) = tid;
                n++;
            }
            if (n > 0) Plugin.Log.LogInfo("Gave " + n + " Outer Belts bodies the game asteroids' push flags (" + best + ")");
        }

        // Big round bodies spin like Ceres: copy its RotateObject onto the same place in ours.
        static readonly HashSet<ObjectInfo> spun = new HashSet<ObjectInfo>();
        static bool spinLogged;
        static void ApplySpin()
        {
            var all = All();
            var ceres = all.FirstOrDefault(o => o != null && o.idTranslation != null && o.idTranslation.EndsWith(".Ceres", StringComparison.Ordinal));
            if (ceres == null) return;
            var rot = ceres.GetComponentsInChildren<PlanetsScripts.RotateObject>(true).FirstOrDefault();
            if (!spinLogged) { spinLogged = true; Plugin.Log.LogInfo("Ceres spin: " + (rot == null ? "none found" : "on '" + rot.name + "' (view '" + (ceres.viewRener ? ceres.viewRener.name : "-") + "'), speed " + rot.planetSpeedRotation + ", axis " + rot.directionRotation)); }
            if (rot == null) return;
            bool onView = ceres.viewRener != null && rot.gameObject == ceres.viewRener.gameObject;
            bool onSelf = rot.gameObject == ceres.gameObject;
            if (!onView && !onSelf) return;
            int n = 0;
            foreach (var o in all)
            {
                BeltDef d;
                if (o == null || spun.Contains(o) || !IsOurs(o, out d)) continue;
                spun.Add(o);
                var b = d.named.FirstOrDefault(x => x.name == o.idTranslation);
                if (b == null || b.radiusKm < Plugin.RoundMinRadius.Value) continue;
                var host = onView ? (o.viewRener ? o.viewRener.gameObject : null) : o.gameObject;
                if (host == null || host.GetComponent<PlanetsScripts.RotateObject>() != null) continue;
                var mine = host.AddComponent<PlanetsScripts.RotateObject>();
                mine.directionRotation = rot.directionRotation;
                mine.planetSpeedRotation = rot.planetSpeedRotation * (0.5f + (float)((uint)StableHash(o.idTranslation) % 100) / 100f);
                Traverse.Create(mine).Field("objectInfo").SetValue(o);
                n++;
            }
            if (n > 0) Plugin.Log.LogInfo("Set " + n + " large Outer Belts bodies spinning like Ceres");
        }

        static void Copy(Renderer src, Renderer dst)
        {
            if (src == null || dst == null) return;
            var sf = src.GetComponent<MeshFilter>(); var df = dst.GetComponent<MeshFilter>();
            if (sf != null && df != null && sf.sharedMesh != null) df.sharedMesh = sf.sharedMesh;
            dst.sharedMaterials = OwnMaterials(src);
        }

        // A switched-off group stays registered (saves that hold its bodies must load) but leaves the search list once it is empty.
        static void HideEmptyDisabled()
        {
            foreach (var d in defs)
            {
                if (d.group == null) continue;
                bool show = d.enabled() || Traverse.Create(d.group).Field("objectInGroup").GetValue<List<ObjectInfo>>().Any(o => o != null && !o.IsInGameDestroy);
                if (d.group.gameObject.activeSelf == show) continue;
                d.group.gameObject.SetActive(show);
                rowsDirty = true;
                Plugin.Log.LogInfo((show ? "Showing " : "Hiding ") + d.group.ObjectName + " in the search list");
            }
        }

        // 1.0 gave named bodies 5 easy rows; replace those (if not mined) with the current layered deposits.
        static readonly HashSet<ObjectInfo> depChecked = new HashSet<ObjectInfo>();
        static void UpdateOldDeposits()
        {
            foreach (var o in All())
            {
                BeltDef d;
                if (o == null || depChecked.Contains(o) || !IsOurs(o, out d) || o.IsInGameDestroy) continue;
                depChecked.Add(o);
                var b = d.named.FirstOrDefault(x => x.name == o.idTranslation);
                if (b == null || !b.mix.layered) continue;
                var rows = Traverse.Create(o).Field("listRowResourcesData").GetValue<List<RowResourcesData>>();
                if (rows == null || rows.Count < 5 || rows.Any(x => x == null || (int)x.ResourceState != 0)) continue;   // already layered, or not ours from 1.0
                double planned = Math.Min(b.radiusKm * Plugin.PerKmRadius.Value, Plugin.MaxDeposits.Value);
                double have = rows.Sum(x => x.Value);
                if (have < planned * 0.9) { Plugin.Log.LogInfo(o.idTranslation + ": old deposits look mined (" + have.ToString("N0") + " of " + planned.ToString("N0") + " t); left as is"); continue; }
                var fresh = BuildRows(b.mix, planned, b.name);
                if (fresh.Count == 0) continue;
                Traverse.Create(o).Field("listRowResourcesData").SetValue(fresh);
                var types = new HashSet<ResourceDefinition>(fresh.Select(x => x.ResourcesType));
                foreach (var data in o.ObjectsInfoData ?? new List<Game.ObjectInfoDataScripts.ObjectInfoData>())
                {
                    if (data == null) continue;
                    try
                    {
                        var ex = Traverse.Create(data).Field("listExploredResourcesRows").GetValue() as IList;
                        if (ex != null)
                            for (int i = ex.Count - 1; i >= 0; i--)
                            {
                                var rt = Traverse.Create(ex[i]).Property("ResourceType").GetValue() as ResourceDefinition;
                                if (rt != null && !types.Contains(rt)) ex.RemoveAt(i);
                            }
                        Traverse.Create(data).Method("FillOrFixAfterLoadExploredResourcesRows").GetValue();
                    }
                    catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("explored rows for " + o.idTranslation + ": " + e.Message); }
                }
                Plugin.Log.LogInfo(o.idTranslation + ": replaced the old 1.0 deposits with " + string.Join(", ", fresh.Select(x => x.ResourcesType.name.Replace("id_resource_", "") + " " + x.Value.ToString("N0"))));
            }
        }

        static float nextRowCheck; internal static bool rowsDirty = true; static string lastRowState; static int sortIn;
        static readonly MethodInfo sortByAU = AccessTools.Method(typeof(Game.UI.Windows.Windows.SearchObjectWindow), "SortByAU", Type.EmptyTypes);
        static readonly MethodInfo findRow = AccessTools.Method(typeof(Game.UI.Windows.Windows.SearchObjectWindow), "FindSearchRow", new[] { typeof(ObjectInfoGroups) });
        // The window spawns its rows in a coroutine; if that ran before our groups existed, rebuild it once it is done.
        static Game.UI.Windows.Windows.SearchObjectWindow searchWindow;
        static void CheckSearchRows()
        {
            if (Time.realtimeSinceStartup < nextRowCheck) return;
            nextRowCheck = Time.realtimeSinceStartup + 10f;
            // Looked up once: walking every loaded object each time was a 55-70 ms hitch every 10 s (Frame Timer 2026-12-21).
            if (searchWindow == null) searchWindow = Resources.FindObjectsOfTypeAll<Game.UI.Windows.Windows.SearchObjectWindow>().FirstOrDefault(x => x != null && x.gameObject.scene.IsValid());
            var w = searchWindow;
            if (w == null || findRow == null) return;
            var tw = Traverse.Create(w);
            bool finished = tw.Field("spawnRowsCorutineFinish").GetValue<bool>();
            var rows = tw.Field("listSearchRowsCreated").GetValue() as IList;
            int count = rows == null ? -1 : rows.Count;
            bool missing = defs.Any(d => d.group != null && d.group.gameObject.activeSelf && findRow.Invoke(w, new object[] { d.group }) == null);
            string state = "finished " + finished + ", rows " + count + ", our rows missing " + missing + ", moved since build " + rowsDirty;
            if (state != lastRowState) { lastRowState = state; Plugin.Log.LogInfo("Search list: " + state); }
            if (sortIn > 0 && finished && count > 0 && --sortIn == 0)
            {
                try { sortByAU.Invoke(w, null); Plugin.Log.LogInfo("Search list sorted by distance from the Sun"); }
                catch (Exception e) { Plugin.Log.LogWarning("search list sort failed: " + e.Message); }
            }
            if (count <= 0 || (!missing && !rowsDirty)) return;
            rowsDirty = false;
            inRebuild = true;
            try { w.ShowFirstTime(); sortIn = 1; Plugin.Log.LogInfo("Search list rebuilt to include the Outer Belts groups"); }
            catch (Exception e) { Plugin.Log.LogWarning("search list rebuild failed: " + e.Message); }
            finally { inRebuild = false; }
        }

        // Called every 5 s: once the game is loaded (or a new game has run a while), create what is missing.
        internal static void Tick()
        {
            var m = Manager();
            if (m == null) { firstSeen = -1; return; }
            if (LoadPending()) return;
            if (!ReferenceEquals(m, lastMgr)) { lastMgr = m; sawLoad = loading = loggedReady = false; readyAt = firstSeen = -1; }   // another solar system: a new game, until its save is read
            EnsureGroups(m);
            var all = All();
            if (all == null || all.Count < 50 || loading) return;
            if (firstSeen < 0) firstSeen = Time.realtimeSinceStartup;
            bool ready = sawLoad ? Time.realtimeSinceStartup >= readyAt : Time.realtimeSinceStartup - firstSeen > 60f;
            if (!ready) return;
            if (!loggedReady) { loggedReady = true; Plugin.Log.LogInfo("Outer Belts running (" + (sawLoad ? "loaded save" : "new game") + ")"); WarnDoubles(); }
            step = 0;
        }

        // 1.7.2: one step per frame. All of them in one frame took 8 to 13 ms, a small stutter every 5 s (Frame Timer 2026-12-31).
        // A step that fails is named in the log and no longer keeps the later ones, such as creating the bodies, from running.
        static readonly (string name, Action run)[] steps =
        {
            ("groups", () => Regroup()),
            ("empty groups", HideEmptyDisabled),
            ("known bodies", () => { if (Plugin.NamedKnown.Value) MarkNamedKnown(); }),
            ("old deposits", () => { if (Plugin.UpdateOld.Value) UpdateOldDeposits(); }),
            ("search list", CheckSearchRows),
            ("models", ApplyRoundModels),
            ("masses", () => { if (Plugin.ScaleMass.Value && !OtherSetsMass()) ApplyMasses(); }),
            ("push flags", MirrorPushable),
            ("spin", ApplySpin),
            ("rings", () => { if (Plugin.Rings.Value) ApplyRings(); }),
            ("new bodies", () => { if (Plugin.Populate.Value && !broken) Fill(); }),
        };
        static readonly int[] stepWarned = new int[steps.Length];
        static int step = -1;
        internal static bool Busy { get { return step >= 0; } }
        internal static void NextStep()
        {
            int i = step;
            step = i + 1 < steps.Length ? i + 1 : -1;
            try
            {
                var m = Manager();
                if (m == null || loading || LoadPending() || !ReferenceEquals(m, lastMgr)) { step = -1; return; }   // a load began in between: start over after it
                steps[i].run();
            }
            catch (Exception e) { if (stepWarned[i]++ < 3) Plugin.Log.LogWarning("Outer Belts step '" + steps[i].name + "' failed: " + e); }
        }

        // Asteroids are saved under the game's Outer Belt; move ours back into their own groups.
        internal static int Regroup()
        {
            int moved = 0, pruned = 0;
            var movedIds = MovedIds();
            // 1.3.1: a destroyed body must never (re)enter a group list. The game's VirtualDestroy takes it out of its
            // group but leaves parentObjectInfoGropup, so a destroyed body saved under Outer Belt was moved back in here,
            // and ordering observation of the group then looped until the game crashed (stack overflow).
            foreach (var d in defs)
            {
                if (d.group == null) continue;
                var gl = Traverse.Create(d.group).Field("objectInGroup").GetValue<List<ObjectInfo>>();
                if (gl != null) pruned += gl.RemoveAll(x => x == null || x.IsInGameDestroy);
            }
            if (pruned > 0) Plugin.Log.LogInfo("Took " + pruned + " destroyed bodies out of the Outer Belts groups");
            foreach (var o in All())
            {
                BeltDef d;
                if (!IsOurs(o, out d) || d.group == null || o.IsInGameDestroy) continue;
                if (Captured(o, movedIds))
                {
                    // 1.6.0: out of every group list (the game's ChangeParent already took it out of the group it was in;
                    // before 1.6.0 this method put it back into ours on every load). parentObjectInfoGropup keeps pointing
                    // at its home group, as the game leaves it for its own captured asteroids.
                    bool wasListed = false;
                    var oldG = o.parentObjectInfoGropup;
                    if (oldG != null) wasListed |= Traverse.Create(oldG).Field("objectInGroup").GetValue<List<ObjectInfo>>().Remove(o);
                    foreach (var dd in defs)
                        if (dd.group != null) wasListed |= Traverse.Create(dd.group).Field("objectInGroup").GetValue<List<ObjectInfo>>().Remove(o);
                    o.parentObjectInfoGropup = d.group;
                    if (wasListed) rowsDirty = true;
                    if (freedLogged.Add(o.id))
                        Plugin.Log.LogInfo("freed belt slot: " + o.idTranslation + " from " + d.group.ObjectName + " (now orbits " + o.parentObjectInfo.ObjectName + ")");
                    continue;
                }
                if (o.parentObjectInfoGropup == d.group) continue;
                var old = o.parentObjectInfoGropup;
                if (old != null) Traverse.Create(old).Field("objectInGroup").GetValue<List<ObjectInfo>>().Remove(o);
                o.parentObjectInfoGropup = d.group;
                var list = Traverse.Create(d.group).Field("objectInGroup").GetValue<List<ObjectInfo>>();
                if (!list.Contains(o)) list.Add(o);
                moved++;
            }
            if (moved > 0) { Plugin.Log.LogInfo("Moved " + moved + " asteroids into the Outer Belts groups"); rowsDirty = true; }
            return moved;
        }

        static readonly HashSet<ObjectInfo> known = new HashSet<ObjectInfo>();
        // Real named bodies are known objects: discovered for every company, like the game's own Ceres or Hygiea.
        static void MarkNamedKnown()
        {
            int n = 0;
            foreach (var o in All())
            {
                BeltDef d;
                if (o == null || known.Contains(o) || o.IsUseInSpaceElevator || !IsOurs(o, out d) || !d.named.Any(b => b.name == o.idTranslation)) continue;
                var datas = o.ObjectsInfoData;
                if (datas == null) continue;
                foreach (var data in datas)
                {
                    if (data == null) continue;
                    // The getter also says true for anything that is not typed Asteroid, so set the field itself.
                    var tf = Traverse.Create(data).Field("isDiscoveredAsteroid");
                    if (!tf.FieldExists()) { if (warned++ < 3) Plugin.Log.LogWarning("isDiscoveredAsteroid not found (game updated?)"); return; }
                    if (!tf.GetValue<bool>()) { Traverse.Create(data).Property("IsDiscoveredOrNotAsteroid").SetValue(true); n++; }
                }
                if (!o.IsDiscoveredForPlayerCache) { o.IsDiscoveredForPlayerCache = true; n++; }
                known.Add(o);
            }
            if (n > 0) Plugin.Log.LogInfo("Marked named Outer Belts bodies as known (" + n + " company entries)");
        }

        static readonly System.Random rng = new System.Random();
        static double R(double a, double b) { return a + rng.NextDouble() * (b - a); }

        static void Fill()
        {
            var all = All();
            var subTypes = (tm.Field("asteroidSubTypeNeedIfNotSpawn").GetValue() as IEnumerable).Cast<ObjectSubType>().ToList();
            var movedIds = MovedIds();
            int made = 0;
            foreach (var d in defs)
            {
                if (d.group == null || !d.enabled()) continue;
                foreach (var b in d.named)
                {
                    if (Exists(all, b.name)) continue;   // exists, or was destroyed: never recreated
                    var total = Math.Min(b.radiusKm * Plugin.PerKmRadius.Value, Plugin.MaxDeposits.Value);
                    if (Create(d, b.name, b.a, b.e, b.i, b.mix, total, subTypes)) made++; else return;
                }
                // 1.6.0: captured bodies (in orbit around a planet or moon) no longer count toward the group's total.
                BeltDef dd; int alive = all.Count(o => o != null && !o.IsInGameDestroy && IsOurs(o, out dd) && dd == d && !Captured(o, movedIds));
                int ever = all.Count(o => o != null && IsOurs(o, out dd) && dd == d && !Captured(o, movedIds));
                int want = d.smallCount();   // total for the group, named included
                int need = Plugin.RefillSmall.Value ? want - alive : want - ever;
                // 1.7.0: which kind comes next follows from the random rocks in the belt now. Named bodies are not counted (they
                // never come back), nor are destroyed or captured ones; a rock on its way out counts until it arrives.
                double share = Math.Max(0, Math.Min(1, d.giantShare()));
                var rocks = all.Where(o => o != null && !o.IsInGameDestroy && IsOurs(o, out dd) && dd == d && !Captured(o, movedIds) && !d.named.Any(b => b.name == o.idTranslation)).ToList();
                int giants = rocks.Count(o => IsGiant(o.idTranslation, d)), small = rocks.Count - giants;
                for (int k = 0; k < need; k++)
                {
                    bool giant = GiantNext(small, giants, share);
                    string name;
                    do name = d.prefix + (giant ? "BIG-" + rng.Next(1000, 9999) : rng.Next(1000, 9999).ToString()); while (Exists(all, name));
                    double total = R(30000, 150000); Mix mix = d.mix;
                    if (giant)
                    {
                        double spread = Math.Max(0, Math.Min(0.9, Plugin.GiantSpread.Value));
                        double diameter = Plugin.GiantDiameterKm.Value * R(1 - spread, 1 + spread);
                        total = diameter / 2 * Plugin.PerKmRadius.Value;
                        mix = GiantMix(d.mix);
                    }
                    if (Create(d, name, R(d.aMin, d.aMax), R(d.eMin, d.eMax), R(0, d.iMax), mix, total, subTypes)) { made++; if (giant) giants++; else small++; } else return;
                }
            }
            if (made > 0) Plugin.Log.LogInfo("Created " + made + " asteroids in the Outer Belts groups");
        }

        // A giant when the belt then still has enough small rocks for every giant, the new one included (share 0.25: 3 to 1).
        internal static bool GiantNext(int small, int giants, double share)
        {
            return share > 0 && small * share >= (giants + 1) * (1 - share) - 1e-9;
        }

        // Giants are KBO-BIG-1234 (1.5.1); saves from 1.5.0 keep their 5-digit KBO-12345 giants. Ordinary random bodies 4 digits.
        internal static bool IsGiant(string id, BeltDef d)
        {
            if (id == null || d == null || !id.StartsWith(d.prefix, StringComparison.Ordinal)) return false;
            var rest = id.Substring(d.prefix.Length);
            if (rest.StartsWith("BIG-", StringComparison.Ordinal)) return true;
            return rest.Length == 5 && rest.All(char.IsDigit);
        }

        // Giants get layered deposits like the game's big bodies: the belt's main resource (easy surface row + big deep row)
        // plus one of its second resources underground.
        static Mix GiantMix(Mix small)
        {
            var second = small.seconds != null && small.seconds.Length > 0 ? small.seconds[rng.Next(small.seconds.Length)] : small.parts[0].res;
            double main = R(0.55, 0.7);
            return new Mix(small.subType, (small.parts[0].res, main), (second, 1 - main)) { layered = true };
        }

        static bool Exists(List<ObjectInfo> all, string name)
        {
            if (all.Any(o => o != null && o.idTranslation == name)) return true;
            foreach (var d in defs)
            {
                if (d.group == null) continue;
                var list = Traverse.Create(d.group).Field("objectInGroup").GetValue<List<ObjectInfo>>();
                if (list != null && list.Any(o => o != null && o.idTranslation == name)) return true;
            }
            return false;
        }

        static readonly MethodInfo create = AccessTools.Method(typeof(Manager.ObjectInfoManager), "CreateDynamicAsteroid");
        static readonly MethodInfo addDeposit = AccessTools.Method(typeof(ObjectInfo), "AddDeposit");
        static readonly MethodInfo removeDeposit = AccessTools.Method(typeof(ObjectInfo), "RemoveDeposit");

        static bool Create(BeltDef d, string name, double a, double e, double inc, Mix mix, double total, List<ObjectSubType> subTypes)
        {
            try
            {
                var st = subTypes.FirstOrDefault(s => s != null && s.ID == mix.subType) ?? subTypes.FirstOrDefault();
                if (create == null || st == null) { if (warned++ < 3) Plugin.Log.LogWarning("CreateDynamicAsteroid or sub-type not found (game updated?)"); return false; }
                var given = new Manager.ObjectInfoManager.AsteroidRandomCreateDynamicData();
                var tg = Traverse.Create(given);
                tg.Field("aRandom").SetValue((float)(a / d.au));
                tg.Field("eccRandom").SetValue((float)e);
                tg.Field("pRandom").SetValue((float)(1 - e));                 // perihelion = a (1 - e)
                tg.Field("omega_ucRandom").SetValue((float)R(0, 360));
                tg.Field("omega_lcRandom").SetValue((float)R(0, 360));
                tg.Field("inclinationRandom").SetValue((float)inc);
                tg.Field("massRandom").SetValue(-9);
                tg.Field("nameAsteroid").SetValue(name);
                var args = new object[] { d.group, st, null, given, -1 };
                pending[name] = (mix, total);   // the deposits are filled in when the game rolls them (NoRerollPatch)
                ObjectInfo o;
                try { o = create.Invoke(mgr, args) as ObjectInfo; }
                finally { pending.Remove(name); }
                if (o == null) { broken = true; Plugin.Log.LogWarning("Could not create " + name + "; Outer Belts stops creating for this session"); return false; }
                Plugin.Log.LogInfo(string.Format("Created {0} in {1}: a {2:0.##} AU, e {3:0.##}, i {4:0.#}Â°, deposits {5:N0} t{6}", name, d.group.ObjectName, a, e, inc, total,
                    IsGiant(name, d) ? string.Format(" (giant, asteroid size {0:0} km)", 2 * total / Plugin.PerKmRadius.Value) : ""));
                return true;
            }
            catch (Exception ex) { broken = true; Plugin.Log.LogWarning("Create " + name + " failed; Outer Belts stops creating for this session: " + ex); return false; }
        }

        internal static List<RowResourcesData> BuildRows(Mix mix, double total, string name = null)
        {
            // Named bodies get the same deposits in every game (seeded by name); small ones are random.
            var g = name != null && !defs.Any(dd => name.StartsWith(dd.prefix)) ? new System.Random(StableHash(name)) : rng;
            Func<double, double, double> R = (lo, hi) => lo + g.NextDouble() * (hi - lo);
            var rows = new List<RowResourcesData>();
            var defsByName = new Dictionary<string, ResourceDefinition>();
            foreach (var r in Resources.FindObjectsOfTypeAll<ResourceDefinition>()) if (r != null && !defsByName.ContainsKey(r.name)) defsByName[r.name] = r;
            Action<string, double, int, double, double> add = (res, value, state, mfLo, mfHi) =>
            {
                ResourceDefinition rd;
                if (value <= 0 || !defsByName.TryGetValue("id_resource_" + res, out rd)) return;
                var row = new RowResourcesData();
                row.ResourcesType = rd;
                row.ResourceState = (RowResourcesData.EResourceState)state;
                row.MiningFactor = (float)R(mfLo, mfHi);
                row.Value = value;
                var ids = new ResourceDefinitionIDSave(); ids.id = rd.ID; row.resourceTypeIDSave = ids;
                rows.Add(row);
            };
            if (mix.layered)
            {
                // Like the game's special asteroids (Ceres): main resource = small easy surface row + big slow deep row;
                // second underground and slow; third underground and slowest. Under 3 Mt: two resources only.
                var parts = total < 3e6 ? mix.parts.Take(2).ToArray() : mix.parts;
                double sum = parts.Sum(p => p.share);
                for (int k = 0; k < parts.Length; k++)
                {
                    double v = total * parts[k].share / sum * R(0.95, 1.05);
                    if (k == 0) { add(parts[k].res, v * 0.10, 0, 0.3, 0.5); add(parts[k].res, v * 0.90, 0, 0.03, 0.06); }
                    else if (k == 1) add(parts[k].res, v, 4, 0.05, 0.10);
                    else add(parts[k].res, v, 4, 0.01, 0.03);
                }
                return rows;
            }
            if (mix.seconds != null)
            {
                // Small bodies: two resources, like the game's random asteroids.
                double main = R(0.6, 0.8);
                add(mix.parts[0].res, total * main, 0, 0.2, 0.5);
                add(mix.seconds[g.Next(mix.seconds.Length)], total * (1 - main), 0, 0.1, 0.3);
                return rows;
            }
            foreach (var p in mix.parts) add(p.res, total * p.share * R(0.85, 1.15), 0, 0.2, 0.5);
            return rows;
        }

        // Saves: file our asteroids under the game's Outer Belt with the same orbit, so the save loads without the mod.
        internal static void RewriteSaveEntries()
        {
            if (tm == null) return;
            var change = tm.Field("inGameChangeSystemData").GetValue();
            var list = change == null ? null : Traverse.Create(change).Field("listCreatedObject").GetValue() as IEnumerable;
            if (list == null) return;
            int n = 0;
            foreach (var entry in list)
            {
                var te = Traverse.Create(entry);
                int parent = te.Field("parentID").GetValue<int>();
                var d = defs.FirstOrDefault(x => x.id == parent);
                if (d == null) continue;
                var data = te.Field("asteroidRandomCreateDynamicData").GetValue();
                if (data != null)
                {
                    var td = Traverse.Create(data);
                    td.Field("aRandom").SetValue((float)(td.Field("aRandom").GetValue<float>() * d.au / 3.0));
                }
                te.Field("parentID").SetValue(SaveGroupId);
                n++;
            }
            if (n > 0) Plugin.Log.LogInfo("Filed " + n + " Outer Belts asteroids under Outer Belt for the save");
        }
    }

    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "Awake")]
    static class AwakePatch { static void Postfix(Manager.ObjectInfoManager __instance) { try { Belts.EnsureGroups(__instance); } catch (Exception e) { Plugin.Log.LogWarning("groups at start: " + e.Message); } } }

    // Make sure the groups exist before the search window lists the groups.
    [HarmonyPatch(typeof(Game.UI.Windows.Windows.SearchObjectWindow), "ShowFirstTime")]
    static class SearchListPatch
    {
        static void Prefix()
        {
            if (Belts.inRebuild) return;
            Belts.inRebuild = true;
            try { Belts.EnsureGroups(Belts.Manager()); } catch (Exception e) { Plugin.Log.LogWarning("groups before search list: " + e.Message); }
            finally { Belts.inRebuild = false; }
        }
    }

    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "BeforeLoadState")]
    static class BeforeLoadPatch { static void Prefix(Manager.ObjectInfoManager __instance) { Belts.lastMgr = __instance; Belts.loading = true; Belts.sawLoad = true; Belts.ResetLog(); try { Belts.EnsureGroups(__instance); } catch { } } }

    // Saved asteroids are recreated under the game's Outer Belt (save safety); move ours out right away.
    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "ExtractFromSaveGameData")]
    static class ExtractPatch
    {
        static void Postfix(Manager.ObjectInfoManager __instance)
        {
            Belts.loading = false; Belts.sawLoad = true; Belts.readyAt = Time.realtimeSinceStartup + 10f;
            try { Belts.EnsureGroups(__instance); Belts.Regroup(); } catch (Exception e) { Plugin.Log.LogWarning("regroup after load: " + e.Message); }
        }
    }

    // The game keeps at least 10 rocks of some kinds in its own belts. It counts every rock of that kind, so ours (all dark ones) kept
    // it from replacing its own.
    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "SpawnAsteroidIfNeed")]
    static class OwnRocksPatch
    {
        static bool Skip(ObjectInfo o) { BeltDef d; return o.IsInGameDestroy || Belts.IsOurs(o, out d); }
        // Captured Moons (CapturedReplacement = TypeMinimum) changes the same place to its own test; ours comes after it and asks that one too.
        static Func<ObjectInfo, bool> theirs;
        static bool SkipToo(ObjectInfo o) { BeltDef d; return theirs(o) || Belts.IsOurs(o, out d); }
        [HarmonyPriority(Priority.Last)]
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var get = AccessTools.PropertyGetter(typeof(ObjectInfo), "IsInGameDestroy");
            var list = code.ToList(); int n = 0;
            foreach (var c in list)
            {
                var m = c.operand as System.Reflection.MethodInfo;
                if (m == null || m.Name != "Gone" || m.DeclaringType == null || m.DeclaringType.Name != "BeltSlots") continue;
                theirs = (Func<ObjectInfo, bool>)Delegate.CreateDelegate(typeof(Func<ObjectInfo, bool>), m);
                c.operand = AccessTools.Method(typeof(OwnRocksPatch), nameof(SkipToo)); n++;
            }
            foreach (var c in list) if (c.Calls(get)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = AccessTools.Method(typeof(OwnRocksPatch), nameof(Skip)); n++; }
            if (n != 1) Plugin.Log.LogWarning("rock count: expected 1 place, found " + n);
            return list;
        }
    }

    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "AfterLoadState")]
    static class AfterLoadPatch { static void Postfix() { Belts.loading = false; Belts.readyAt = Time.realtimeSinceStartup + 10f; } }

    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "InjectIntoSaveGameData")]
    static class SavePatch
    {
        static void Prefix() { try { Belts.RewriteSaveEntries(); } catch (Exception e) { Plugin.Log.LogWarning("save rewrite failed: " + e.Message); } }
    }

    // Keep our hand-set deposits: the game re-rolls deposits from the sub-type when an asteroid starts up.
    [HarmonyPatch(typeof(ObjectInfo), "ResourcesRandomization")]
    static class NoRerollPatch
    {
        static readonly AccessTools.FieldRef<ObjectInfo, List<RowResourcesData>> rowsField =
            AccessTools.FieldRefAccess<ObjectInfo, List<RowResourcesData>>("listRowResourcesData");
        static readonly AccessTools.FieldRef<ObjectInfo, float?> diameterField = AccessTools.FieldRefAccess<ObjectInfo, float?>("diameter");
        static bool Prefix(ObjectInfo __instance)
        {
            try
            {
                BeltDef d;
                if (!Belts.IsOurs(__instance, out d)) return true;
                (Mix mix, double total) p;
                bool isNew = Belts.pending.TryGetValue(__instance.idTranslation, out p);
                // Set a diameter before deposits, as other mods (Planetary Resources) size deposits from it in their postfix.
                // Named bodies: real size; small ones: from their deposits at the game's ~17,900 t per km of radius.
                if (!diameterField(__instance).HasValue)
                {
                    var b = d.named.FirstOrDefault(x => x.name == __instance.idTranslation);
                    double total = isNew ? p.total : (rowsField(__instance) ?? new List<RowResourcesData>()).Sum(x => x.Value);
                    double rKm = b != null ? b.radiusKm : Math.Max(0.5, total / Plugin.PerKmRadius.Value);
                    if (rKm > 0) diameterField(__instance) = (float)(2 * rKm);
                }
                if (isNew)
                {
                    var rows = Belts.BuildRows(p.mix, p.total, __instance.idTranslation);
                    if (rows.Count == 0) return true;
                    rowsField(__instance) = rows;   // our composition instead of the sub-type roll
                    return false;
                }
                var cur = rowsField(__instance);
                return cur == null || cur.Count == 0;   // loaded from a save: keep; empty: let the game fill it
            }
            catch (Exception e) { Plugin.Log.LogWarning("deposit setup failed, game rolls instead: " + e.Message); return true; }
        }
    }
}
