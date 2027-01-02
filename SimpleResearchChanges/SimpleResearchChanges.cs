// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Simple Research Changes
// The game allows one lab on every body and every station, so the best way to do research is a lab on every rock.
// With this mod labs follow people and variety instead:
// - planets and large moons: the first lab at once, then one more for every 1,000 people living there
// - the home world: none, it has the Science and Education Complex (Complex.cs)
// - dwarf planets and mid-size moons: one lab each
// - asteroids: one lab for each asteroid type; comets: one lab in all; tiny moons: one lab in all
// - stations: one lab for a planet and its moons together
// The same limits hold for every company, each counted on its own. Labs that are already there stay and keep working.
// The body's page shows the labs and the limit, the build window says why a lab can't be built.
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Data;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Windows;
using Language;
using Manager;
using BuildRow = Game.UI.Windows.Elements.ChoseFacilityElements.UIRowFacility;
using PageList = Game.UI.Windows.Elements.ObjectInfoElements.UIFacilityList;

namespace SimpleResearchChanges
{
    [BepInPlugin("com.grimacester.solarexpanse.simpleresearchchanges", "Simple Research Changes", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<int> PeoplePerLab;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Lang.Init(Logger, Info.Metadata.GUID);
            PeoplePerLab = Config.Bind("Labs", "PeoplePerLab", 1000,
                new ConfigDescription("Planets and large moons: one more lab for every this many people living there. The first lab needs nobody.", new AcceptableValueRange<int>(1, 1000000)));
            var h = new Harmony("com.grimacester.solarexpanse.simpleresearchchanges");
            h.PatchAll();
            try { Upkeep.Init(h); }
            catch (Exception e) { Labs.Warn("Save notes", e); }
            Log.LogInfo("Simple Research Changes active, one more lab per " + PeoplePerLab.Value + " people");
        }
    }

    enum Kind { World, Home, Single, Rock, Comet, Tiny, Station, SolarStation }

    // The limit that holds at one place, and how much of it is used.
    sealed class Limit
    {
        public Kind Kind;
        public string Key;
        public ObjectInfo Center; // stations: the planet they count for
        public int Allowed = 1;
        public int Used;
        public List<ObjectInfo> Where = new List<ObjectInfo>();
        public bool Room { get { return Used < Allowed; } }
    }

    static class Labs
    {
        const double LargeGravity = 1.0, SmallGravity = 0.1; // m/s2
        static int warned;

        internal static void Warn(string what, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning(what + ": " + e); }

        internal static bool IsLab(FacilityBaseDescriptor d)
        {
            if (d == null) return false;
            var t = d.FacilityItemClass;
            return t != null && (typeof(LabFacility).IsAssignableFrom(t) || typeof(LabModule).IsAssignableFrom(t));
        }

        static bool IsBody(ObjectInfo o)
        {
            switch (o.objectTypes)
            {
                case EObjectTypes.Planet: case EObjectTypes.Moons: case EObjectTypes.Asteroid: case EObjectTypes.Comet:
                case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: return true;
                default: return false;
            }
        }

        // Which limit a place belongs to. Null where no lab can work, such as a low orbit without a station.
        static Limit Rule(ObjectInfo o)
        {
            if (o == null) return null;
            if (o.SpaceStationConstructionFacility)
            {
                ObjectInfo top = null;
                for (var p = o.parentObjectInfo; p != null && (IsBody(p) || p.objectTypes == EObjectTypes.Orbit); p = p.parentObjectInfo)
                    if (IsBody(p)) top = p;
                if (top == null) return new Limit { Kind = Kind.SolarStation, Key = "sun:" + (o.parentObjectInfo != null ? o.parentObjectInfo.id : 0) };
                var at = Rule(top);
                // a station at an asteroid or comet shares the one lab of that kind, or every rock could have a lab after all
                if (at.Kind == Kind.Rock || at.Kind == Kind.Comet || at.Kind == Kind.Tiny) return at;
                return new Limit { Kind = Kind.Station, Key = "station:" + top.id, Center = top };
            }
            if (!IsBody(o)) return null;
            double g = o.PlanetGravity;
            bool rock = o.objectTypes == EObjectTypes.Asteroid || o.objectTypes == EObjectTypes.Comet;
            if (g >= LargeGravity && !rock) return new Limit { Kind = Kind.World, Key = "body:" + o.id };
            if (g >= SmallGravity || o.objectTypes == EObjectTypes.Planet) return new Limit { Kind = Kind.Single, Key = "body:" + o.id };
            if (o.objectTypes == EObjectTypes.Comet) return new Limit { Kind = Kind.Comet, Key = "comet" };
            if (o.objectTypes == EObjectTypes.Asteroid) return new Limit { Kind = Kind.Rock, Key = "rock:" + (o.ObjectSubType != null ? o.ObjectSubType.ID : "") };
            return new Limit { Kind = Kind.Tiny, Key = "tiny" };
        }

        // ---- counting: every lab of a company, finished, being built or waiting for materials. One look at all bodies per frame at most.
        sealed class Tally { public int Used; public List<ObjectInfo> Where = new List<ObjectInfo>(); }
        static readonly Dictionary<Company, Dictionary<string, Tally>> tallies = new Dictionary<Company, Dictionary<string, Tally>>();
        static int tallyFrame = -1;

        internal static void Changed() { tallies.Clear(); }

        static Dictionary<string, Tally> Count(Company c)
        {
            if (tallyFrame != Time.frameCount) { tallies.Clear(); tallyFrame = Time.frameCount; }
            Dictionary<string, Tally> t;
            if (tallies.TryGetValue(c, out t)) return t;
            t = new Dictionary<string, Tally>();
            foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
            {
                if (o == null || o.IsInGameDestroy || (!IsBody(o) && !o.SpaceStationConstructionFacility)) continue;
                var d = o.GetObjectInfoData(c);
                if (d == null || d.ObjectInfo != o) continue;
                int n = At(d);
                if (n == 0) continue;
                var r = Rule(o);
                if (r == null) continue;
                Tally y;
                if (!t.TryGetValue(r.Key, out y)) t[r.Key] = y = new Tally();
                y.Used += n;
                y.Where.Add(o);
            }
            tallies[c] = t;
            return t;
        }

        // As the game counts for its own limit (CanBuildParameter.HowManyCanBuild). Spare modules that a station can't use don't count.
        static int At(ObjectInfoData d)
        {
            long n = 0;
            foreach (var q in d.ListProductionQuery)
                if (q != null && IsLab(q.MyIDScriptableObjectProductionItem as FacilityBaseDescriptor) && Placed(d, (FacilityBaseDescriptor)q.MyIDScriptableObjectProductionItem)) n += q.countToBuild;
            foreach (var f in d.ListFacility)
            {
                if (f == null || f.HideOnUI || !f.ValidCanAddFacility || !IsLab(f.facilityDescriptor) || !Placed(d, f.facilityDescriptor)) continue;
                if (f.Quantity > 0) n += f is LabModule ? 1 : f.Quantity; // a station runs one, more of them are spares
                if (f.BuildProgress < 1) n += f.CountToBuild > 0 ? f.CountToBuild - f.CountBuild : 1;
            }
            return (int)n;
        }

        // A station lab that lies on a planet is cargo.
        static bool Placed(ObjectInfoData d, FacilityBaseDescriptor lab)
        {
            return d.ObjectInfo.SpaceStationConstructionFacility || !typeof(LabModule).IsAssignableFrom(lab.FacilityItemClass);
        }

        // The world where a company starts, and the seat of the world government: people are for sale there, so they must not count, and it has its own building (Complex.cs).
        static bool IsHome(ObjectInfo o, Company c)
        {
            var gov = MonoBehaviourSingleton<GameManager>.Instance.WorldGovernmentCompany;
            return o == c.mainObjectInfo || (gov != null && o == gov.mainObjectInfo);
        }

        internal static Limit For(ObjectInfoData d)
        {
            if (d == null || d.ObjectInfo == null || d.company == null) return null;
            var r = Rule(d.ObjectInfo);
            if (r == null) return null;
            if (r.Kind == Kind.World && IsHome(d.ObjectInfo, d.company)) { r.Kind = Kind.Home; r.Allowed = 0; } // the Science and Education Complex is there
            if (r.Kind == Kind.World)
            {
                double people = d.CrewResource != null ? d.CrewResource.Value : 0;
                r.Allowed = (int)Math.Min(100000, Math.Max(1, Math.Ceiling(people / Plugin.PeoplePerLab.Value)));
            }
            Tally t;
            if (Count(d.company).TryGetValue(r.Key, out t)) { r.Used = t.Used; r.Where = t.Where; }
            if (r.Kind == Kind.Home) r.Allowed = r.Used; // labs from an older save read "2/2"
            return r;
        }

        // The limit for building this lab here; null = not ours to decide.
        internal static Limit For(ObjectInfoData d, FacilityBaseDescriptor lab)
        {
            return IsLab(lab) && d != null && d.ObjectInfo != null && Placed(d, lab) ? For(d) : null;
        }

        static GroundFacilityDescriptor groundLab;
        static readonly System.Reflection.MethodInfo mFits = AccessTools.Method(typeof(CanBuildParameter), "CanBuildCheckHabitabilityParametersAndPlanetCharacteristic");

        internal static bool Fits(CanBuildParameter p, ObjectInfoData d, FacilityBaseDescriptor lab)
        {
            return mFits == null || (bool)mFits.Invoke(p, new object[] { d, lab });
        }

        // Could this body carry a lab at all?
        internal static bool Possible(ObjectInfoData d)
        {
            if (d.ObjectInfo.SpaceStationConstructionFacility) return true;
            if (groundLab == null) groundLab = Resources.FindObjectsOfTypeAll<GroundFacilityDescriptor>().Where(IsLab).OrderBy(x => x.ID == "build_lab" ? 0 : 1).FirstOrDefault();
            return groundLab != null && groundLab.CanBuildParameter != null && Fits(groundLab.CanBuildParameter, d, groundLab);
        }
    }

    // ---- the limits

    [HarmonyPatch(typeof(CanBuildParameter), "CanBuild")]
    static class CanBuildPatch
    {
        static void Postfix(CanBuildParameter __instance, ObjectInfoData __0, FacilityBaseDescriptor __1, ref bool __result)
        {
            try
            {
                var l = Labs.For(__0, __1);
                if (l == null) return;
                if (!l.Room) __result = false;
                // the game's own "one on this object" said no: our number counts instead
                else if (!__result && __instance.canBuildBy == CanBuildParameter.ECanBuild.countOnPlanet) __result = Labs.Fits(__instance, __0, __1);
            }
            catch (Exception e) { Labs.Warn("Lab limit", e); }
        }
    }

    [HarmonyPatch(typeof(CanBuildParameter), "HowManyCanBuild")]
    static class HowManyPatch
    {
        internal static int BuiltHere; // above 0: a lab that was started here is asking, not one that arrives

        static void Postfix(CanBuildParameter __instance, ObjectInfoData __0, FacilityBaseDescriptor __1, ref int __2, Facility __3, ref int __result)
        {
            if (BuiltHere > 0) return;
            try
            {
                var l = Labs.For(__0, __1);
                if (l == null) return;
                // never switch off a lab that works
                if (__3 != null && __3.Quantity > 0 && __3.ValidCanAddFacility) return;
                int room = Math.Max(0, l.Allowed - l.Used);
                __result = __instance.canBuildBy == CanBuildParameter.ECanBuild.countOnPlanet && !__0.ObjectInfo.SpaceStationConstructionFacility ? room : Math.Min(__result, room);
                __2 = l.Used;
            }
            catch (Exception e) { Labs.Warn("Lab count", e); }
        }
    }

    // A lab whose construction was started at the station is never turned into a spare by our limit: older saves may have more than allowed.
    [HarmonyPatch(typeof(ObjectInfoData), "AddFacility")]
    static class AddFacilityPatch
    {
        static int logged;
        internal static bool Started;

        static void Prefix(FacilityBaseDescriptor __0, bool __1, ref bool __state)
        {
            __state = !__1 && Labs.IsLab(__0);
            if (__state) HowManyPatch.BuiltHere++;
        }

        static void Finalizer(ObjectInfoData __instance, FacilityBaseDescriptor __0, bool __state)
        {
            if (!__state) { if (Labs.IsLab(__0)) Labs.Changed(); return; }
            HowManyPatch.BuiltHere--;
            Labs.Changed();
            try
            {
                if (QueueStartPatch.Running > 0) { Started = true; return; }
                if (logged >= 20) return;
                var l = Labs.For(__instance, __0);
                if (l == null) return;
                logged++;
                Plugin.Log.LogInfo("Lab started: " + __instance.company.ID + " at " + __instance.ObjectInfo.ObjectName + ", " + l.Key + " " + l.Used + "/" + l.Allowed);
            }
            catch (Exception e) { Labs.Warn("Lab start", e); }
        }
    }

    [HarmonyPatch(typeof(LabModule), "OnBuildInternal")]
    static class FinishPatch
    {
        static void Prefix() { HowManyPatch.BuiltHere++; }
        static void Finalizer() { HowManyPatch.BuiltHere--; Labs.Changed(); }
    }

    [HarmonyPatch(typeof(ObjectInfoData), "AddProductItemToQuery")]
    static class QueuePatch
    {
        static void Postfix(ObjectInfoData __instance, MyIDScriptableObjectProductionItemCountToBuild __0)
        {
            Labs.Changed();
            try
            {
                if (__0 == null || !Labs.IsLab(__0.MyIDScriptableObjectProductionItem as FacilityBaseDescriptor)) return;
                __instance.InvokeRefreshUIAddFacilityOrBuildProductItem(); // the build window
                __instance.MarkIsDirty(true); // the page: the game drew it before the lab was in the queue
            }
            catch (Exception e) { Labs.Warn("Queued lab", e); }
        }
    }

    // A queued lab gets its materials: for a moment it is in the queue and on the ground, so look again when the game is done.
    [HarmonyPatch(typeof(ObjectInfoData), "AddToProductionFromQuery")]
    static class QueueStartPatch
    {
        internal static int Running;

        static void Prefix(ObjectInfoData __instance, ref bool __state)
        {
            var q = __instance.ListProductionQuery;
            __state = q != null && q.Count > 0 && q[0] != null && Labs.IsLab(q[0].MyIDScriptableObjectProductionItem as FacilityBaseDescriptor);
            if (__state) Running++;
        }

        static void Finalizer(ObjectInfoData __instance, bool __state)
        {
            if (!__state) return;
            Running--;
            Labs.Changed();
            try { if (AddFacilityPatch.Started) { AddFacilityPatch.Started = false; __instance.InvokeRefreshUIAddFacilityOrBuildProductItem(); } }
            catch (Exception e) { Labs.Warn("Queued lab start", e); }
        }
    }

    // open windows ask again right here, still inside AddFacility
    [HarmonyPatch(typeof(ObjectInfoData), "InvokeRefreshUIAddFacilityOrBuildProductItem")]
    static class RefreshPatch { static void Prefix() { Labs.Changed(); } }

    [HarmonyPatch(typeof(LabFacility), "Scrap")]
    static class ScrapGroundPatch { static void Postfix() { Labs.Changed(); } }

    // A station lab is gone: a spare one at another station of the same planet may take its place.
    [HarmonyPatch(typeof(LabModule), "Scrap")]
    static class ScrapStationPatch
    {
        static void Postfix(LabModule __instance)
        {
            Labs.Changed();
            try
            {
                var from = __instance.ObjectInfoData;
                if (from == null || from.ObjectInfo == null || !from.ObjectInfo.SpaceStationConstructionFacility) return;
                var l = Labs.For(from);
                if (l == null || !l.Room) return;
                foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
                {
                    if (o == null || o == from.ObjectInfo || o.IsInGameDestroy || !o.SpaceStationConstructionFacility) continue;
                    var d = o.GetObjectInfoData(from.company);
                    if (d == null) continue;
                    var spare = d.ListFacility.FirstOrDefault(f => f is LabModule && !f.ValidCanAddFacility && f.Quantity > 0);
                    if (spare == null) continue;
                    var there = Labs.For(d);
                    if (there == null || there.Key != l.Key || !d.CanAddFacility(spare.facilityDescriptor, spare)) continue;
                    spare.ValidCanAddFacility = true;
                    spare.Enabled = 1; // the game switched it off with the spare mark
                    Labs.Changed();
                    return;
                }
            }
            catch (Exception e) { Labs.Warn("Spare lab", e); }
        }
    }

    // ---- what the player sees

    static class Words
    {
        const string Free = "#8BE28B", Full = "#B8B8B8", None = "#FFA040";

        internal static string Short(Limit l, ObjectInfo here)
        {
            if (!l.Room && l.Kind != Kind.World && !l.Where.Contains(here)) return "<color=" + None + ">" + Lang.T("No lab possible") + "</color>";
            return "<color=" + (l.Room ? Free : Full) + ">" + Lang.F("Labs {0}/{1}", l.Used, l.Allowed) + "</color>";
        }

        internal static string Why(Limit l, ObjectInfo here)
        {
            string s;
            switch (l.Kind)
            {
                case Kind.World: s = Lang.F("One more lab for every {0} people", Plugin.PeoplePerLab.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)); break;
                case Kind.Single: s = Lang.T("One lab on this world"); break;
                case Kind.Home: s = Upkeep.Gone(MonoBehaviourSingleton<GameManager>.Instance.Player) ? Lang.T("No lab possible") : Lang.T("Your Science and Education Complex does the research here"); break;
                case Kind.Rock: s = Lang.T("One lab for all asteroids of this type"); break;
                case Kind.Comet: s = Lang.T("One lab for all comets"); break;
                case Kind.Tiny: s = Lang.T("One lab for all tiny moons"); break;
                case Kind.Station: s = Lang.F("One lab for all stations of {0} and its moons", l.Center.ObjectName); break;
                default: s = Lang.T("One lab for all stations in solar orbit"); break;
            }
            if (l.Kind == Kind.Rock && here.ObjectSubType != null)
            {
                string type = LEManager.Get("Tooltip." + here.ObjectSubType.ID, null);
                if (!string.IsNullOrEmpty(type)) s = type + "\n" + s;
            }
            if (l.Where.Any(o => o != here))
                s += "\n" + Lang.F("Lab at: {0}", string.Join(", ", l.Where.Take(3).Select(o => o.ObjectName).ToArray()) + (l.Where.Count > 3 ? " ..." : ""));
            return s;
        }
    }

    // The body's page: in the head of the building list, where a station shows its module count.
    [HarmonyPatch(typeof(PageList), "SetData")]
    static class PagePatch
    {
        static readonly System.Reflection.FieldInfo fLabel = AccessTools.Field(typeof(PageList), "maxFacilityAmount");
        static readonly System.Reflection.FieldInfo fWindow = AccessTools.Field(typeof(PageList), "parentWindow");
        const string Head = "<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>{0}</color></b></font></size>\n\n";

        // The Science and Education Complex comes right after the headquarters. Facility Order has sorted the list by now.
        static void Prefix(ref List<Facility> list)
        {
            try { list = Complex.AfterHq(list); }
            catch (Exception e) { Labs.Warn("Complex on the page", e); }
        }

        static void Postfix(PageList __instance, List<Facility> list)
        {
            try
            {
                // reused tiles can keep an old place, so put them in the order of the list
                if (list != null && list.Any(x => x != null && Complex.Is(x.facilityDescriptor)) && __instance.CreateRows != null)
                {
                    int n = 0;
                    foreach (var row in __instance.CreateRows) if (row != null) row.transform.SetSiblingIndex(n++);
                }
                var label = fLabel.GetValue(__instance) as TextMeshProUGUI;
                var page = fWindow.GetValue(__instance) as ObjectInfoWindow;
                if (label == null || page == null || page.ObjectInfoDataCurrent == null) return;
                var d = page.ObjectInfoDataCurrent;
                bool station = d.ObjectInfo.SpaceStationConstructionFacility && label.gameObject.activeSelf;
                var tip = label.GetComponent<LabTip>();
                var l = Labs.For(d);
                if (l == null || !Labs.Possible(d)) { if (tip != null) tip.Set(null); return; }
                label.text = (station ? label.text + "   " : "") + Words.Short(l, d.ObjectInfo);
                label.gameObject.SetActive(true);
                if (tip == null) { tip = label.gameObject.AddComponent<LabTip>(); label.raycastTarget = true; }
                tip.Set(string.Format(Head, Lang.T("LABS")) + Words.Why(l, d.ObjectInfo));
            }
            catch (Exception e) { Labs.Warn("Labs on the page", e); }
        }
    }

    // While a queued building is dragged, the game counts the finished buildings to find the row for its line. The complex is not in that count.
    [HarmonyPatch(typeof(PageList), "ShowLinaQueryChange")]
    static class DragLinePatch
    {
        static void Prefix(PageList __instance, ref int indexToMove)
        {
            try
            {
                if (indexToMove >= 0 && __instance.CreateRows != null && __instance.CreateRows.Any(r => r != null && r.Facility != null && Complex.Is(r.Facility.facilityDescriptor))) indexToMove++;
            }
            catch (Exception e) { Labs.Warn("Line while dragging", e); }
        }
    }

    // Keeps our hover text apart from a hover text the game may have on the same label.
    sealed class LabTip : MonoBehaviour
    {
        static readonly System.Reflection.FieldInfo fCustom = AccessTools.Field(typeof(ShowToolTip), "showCustomFromCode");
        ShowToolTip tip;
        bool own;

        internal void Set(string text)
        {
            if (tip == null)
            {
                tip = GetComponent<ShowToolTip>();
                if (tip == null) { tip = gameObject.AddComponent<ShowToolTip>(); own = true; }
                if (fCustom != null) fCustom.SetValue(tip, true); // else the component looks only at its key
            }
            if (own) { tip.enabled = text != null; tip.KeyTooltip = ""; }
            tip.CustomTextFromCode = text ?? "";
        }
    }

    // The build window: the count behind the lab's name, and the reason when it is greyed out.
    [HarmonyPatch]
    static class BuildRowPatch
    {
        static readonly AccessTools.FieldRef<BuildRow, TMP_Text> rName = AccessTools.FieldRefAccess<BuildRow, TMP_Text>("textName");

        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(BuildRow), "SetDisable");
            yield return AccessTools.Method(typeof(BuildRow), "SetEnable");
        }

        static void Postfix(BuildRow __instance)
        {
            try
            {
                var lab = __instance.curentRowFacilityData != null ? __instance.curentRowFacilityData.FacilityDescriptor : null;
                if (!Labs.IsLab(lab)) return;
                var w = __instance.GetComponentInParent<ChoseFacilityWindow>(true);
                var o = w != null ? w.ObjectInfoCurrent : null;
                if (o == null) return;
                var l = Labs.For(o.GetObjectInfoData(MonoBehaviourSingleton<GameManager>.Instance.Player), lab);
                rName(__instance).text = LEManager.Get(lab.Name, null) + (l != null ? "   " + Words.Short(l, o) : "");
            }
            catch (Exception e) { Labs.Warn("Labs in the build window", e); }
        }
    }

    // The lab's own window names the game's limit ("Only 1 can be built on this object"). Ours goes there instead.
    [HarmonyPatch(typeof(FacilityBaseDescriptor), "GetFacilityStats")]
    static class StatsPatch
    {
        internal static FacilityBaseDescriptor Lab;
        internal static ObjectInfo Here;

        static void Prefix(FacilityBaseDescriptor __instance, ObjectInfo objectInfo, Facility facility)
        {
            Lab = Labs.IsLab(__instance) ? __instance : null;
            Here = objectInfo != null ? objectInfo : facility != null && facility.ObjectInfoData != null ? facility.ObjectInfoData.ObjectInfo : null;
        }

        static void Finalizer() { Lab = null; Here = null; }
    }

    [HarmonyPatch(typeof(CanBuildParameter), "GetRequirementsText")]
    static class RequirementPatch
    {
        static void Postfix(ref string __result)
        {
            if (StatsPatch.Lab == null || string.IsNullOrEmpty(__result)) return;
            try
            {
                var l = StatsPatch.Here == null ? null : Labs.For(StatsPatch.Here.GetObjectInfoData(MonoBehaviourSingleton<GameManager>.Instance.Player), StatsPatch.Lab);
                __result = l == null ? "" : Words.Why(l, StatsPatch.Here);
            }
            catch (Exception e) { Labs.Warn("Limit in the lab's window", e); }
        }
    }

    [HarmonyPatch(typeof(CanBuildParameter), "GetText")]
    static class ReasonPatch
    {
        static void Postfix(CanBuildParameter __instance, ObjectInfo __0, FacilityBaseDescriptor __1, ref string __result)
        {
            try
            {
                if (__0 == null || !Labs.IsLab(__1)) return;
                var d = __0.GetObjectInfoData(MonoBehaviourSingleton<GameManager>.Instance.Player);
                var l = Labs.For(d, __1);
                if (l != null && !l.Room && Labs.Fits(__instance, d, __1)) __result = Words.Why(l, __0);
            }
            catch (Exception e) { Labs.Warn("Reason", e); }
        }
    }
}
