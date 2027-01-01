// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Shift-click on a project that waits for goods (a building or ship in the queue). The rule is in MoonFreight.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Data;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;
using Game.UI.Windows.Windows;
using Manager;
using ScriptableObjectScripts;

namespace MoonFreight
{
    static class Shift
    {
        static int warned;
        static readonly Dictionary<Type, MethodInfo> price = new Dictionary<Type, MethodInfo>(), enable = new Dictionary<Type, MethodInfo>();

        static void Warn(string what, Exception e) { if (warned++ < 3) Plugin.Log.LogWarning(what + " skipped: " + e.Message); }
        static Game.Company Me() { return MonoBehaviourSingleton<GameManager>.Instance.Player; }

        static MethodInfo Get(Dictionary<Type, MethodInfo> cache, object row, string name)
        {
            var t = row is UIRowFacility ? typeof(UIRowFacility) : typeof(UIRowRocket);
            if (!cache.TryGetValue(t, out var m)) cache[t] = m = AccessTools.DeclaredMethod(t, name);
            return m;
        }

        // What the waiting project costs and where the goods have to be. missing: less what is there already.
        static (ResourcePrice, ObjectInfo) Needs(object row, bool missing)
        {
            return (ValueTuple<ResourcePrice, ObjectInfo>)Get(price, row, "GetResourcePriceAndObjectInfoForSpacecraftToConstructNotYetPay").Invoke(row, new object[] { false, missing });
        }

        static bool Offered(object row) { return (bool)Get(enable, row, "SpaceElevatorInstanceDragAndDropEnable").Invoke(row, null); }

        // The body the project belongs to and the mission already bringing its goods.
        static ObjectInfo Place(object row, out MissionInfo mission)
        {
            mission = null;
            ObjectInfoData d = null;
            if (row is UIRowFacility f && f.Facility is FacilityToConstructNotYetPay p) { d = p.ObjectInfoData; mission = p.MissionInfoToBuild; }
            else if (row is UIRowRocket r && r.CurrentRowRocketData != null && r.CurrentRowRocketData.rConstruct is SpacecraftConstructData s) { d = s.ObjectInfoData; mission = s.MissionInfoToBuild; }
            return d == null ? null : d.ObjectInfo;
        }

        // One missing resource and where it can come from.
        class Want
        {
            public ResourceDefinition What;
            public double Need, Total;
            public List<(ObjectInfo o, double stock)> At; // the largest stock first
        }

        static int frame = -1;
        static (ObjectInfo, Plugin.Rule) key;
        static List<ObjectInfo> around = new List<ObjectInfo>();

        // A captured moon that trades freely before the tech (setting CapturedMoonsNeedShips = false).
        static bool Open(ObjectInfo o) { return o.AsteroidFromPush && !o.IsUseInSpaceElevator && !Plugin.Closed(o); }

        // Everything that can send goods here at once, by the same rule as dragging. Before the tech a body, its low orbit and the
        // stations there; after it everything around the planet. A surface with an orbit above it only with a space elevator or magnetic catapult.
        static List<ObjectInfo> Around(ObjectInfo to, Plugin.Rule rule)
        {
            var root = Plugin.Root(to);
            var k = (rule == Plugin.Rule.Free ? root : to, rule);
            if (frame == UnityEngine.Time.frameCount && key.Equals(k)) return around;
            around = new List<ObjectInfo>();
            var own = to.objectTypes == EObjectTypes.Orbit ? null : to;
            var above = to.objectTypes == EObjectTypes.Orbit || Open(to) ? to.parentObjectInfo : null;
            foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
            {
                if (o == null || o.IsInGameDestroy || o.IsUseInSpaceElevator) continue;
                if (o.interstellarConstructionFacility || o.interstellarConstructionFacilityFinish) continue;   // its stock is for the ship being built there
                bool yes;
                if (rule == Plugin.Rule.Free) yes = Plugin.Root(o) == root;
                else if (above != null && o == above) yes = true;
                else
                {
                    var p = o.parentObjectInfo;
                    yes = p != null && (p == own || p == above) && (o.objectTypes == EObjectTypes.Orbit || Open(o));
                }
                if (yes && Plugin.Leaves(o)) around.Add(o);
            }
            frame = UnityEngine.Time.frameCount;
            key = k;
            return around;
        }

        // What is missing and where it is. null: nothing missing, or a mission is bringing it.
        static List<Want> Wants(object row)
        {
            if (Place(row, out var m) == null || m != null && !m.cancel && !m.complete) return null;
            var n = Needs(row, true);
            var to = n.Item2;
            if (to == null || n.Item1 == null) return null;
            var list = new List<Want>();
            foreach (var x in n.Item1.ListResources)
            {
                if (x.ResourceDefinition == null || x.Price <= 1e-7) continue;
                var w = list.Find(k => k.What == x.ResourceDefinition);
                if (w != null) { w.Need += x.Price; continue; }
                w = new Want { What = x.ResourceDefinition, Need = x.Price, At = new List<(ObjectInfo o, double stock)>() };
                foreach (var o in Around(to, Plugin.Current()))
                {
                    var d = o == to ? null : o.GetObjectInfoData(Me());
                    double have = d == null ? 0 : d.CheckResources(w.What);
                    if (have > 1e-7) { w.At.Add((o, have)); w.Total += have; }
                }
                w.At.Sort((a, b) => b.stock.CompareTo(a.stock));
                list.Add(w);
            }
            return list.Count == 0 ? null : list;
        }

        static bool Enough(List<Want> l) { return l != null && l.All(w => w.Total + 1e-7 >= w.Need); }

        static string Amount(ResourceDefinition r, double v)
        {
            return new ResourcePrice(new List<ResourcePriceOne> { new ResourcePriceOne(r, v) }).ToStringTranslation();
        }

        // ---- hooks ----

        public static void EnablePost(object __instance, ref bool __result)
        {
            try
            {
                var rule = Plugin.Current();
                if (rule == Plugin.Rule.Game) return;
                if (Place(__instance, out _) != null) __result = Enough(Wants(__instance));
            }
            catch (Exception e) { Warn("Shift-click check", e); }
        }

        public static bool MovePre(object __instance)
        {
            try
            {
                if (Plugin.Current() == Plugin.Rule.Game) return true;
                var wants = Wants(__instance);
                if (!Enough(wants)) return false;
                var to = Needs(__instance, true).Item2;
                var there = to.GetObjectInfoData(Me());
                var said = new List<string>();
                foreach (var w in wants)
                {
                    double left = w.Need;
                    foreach (var a in w.At)
                    {
                        if (left <= 1e-7) break;
                        double take = Math.Min(left, a.stock);
                        var goods = new ResourcePrice(new List<ResourcePriceOne> { new ResourcePriceOne(w.What, take) });
                        if (!a.o.GetObjectInfoData(Me()).RemoveResource(goods)) continue;
                        there.AddResources(goods);
                        left -= take;
                        said.Add(take.ToString("0.##") + " " + w.What.ID + " from " + a.o.ObjectName);
                    }
                }
                Plugin.Log.LogInfo("Shift-click to " + to.ObjectName + ": " + string.Join(", ", said));
                // the goods are for this project, so it goes first in the queue, as when a mission brings them
                if (__instance is UIRowFacility f && f.Facility is FacilityToConstructNotYetPay p) there.MoveUpInQuery(p);
                else if (__instance is UIRowRocket r && r.CurrentRowRocketData != null && r.CurrentRowRocketData.rConstruct is SpacecraftConstructData s) there.MoveUpInQuery(s);
                there.AddToProductionFromQuery(false);
                var win = ((UnityEngine.Component)__instance).GetComponentInParent<ObjectInfoWindow>();
                if (win != null && win.Open) win.SetData(win.ObjectInfoCurrent.GetObjectInfoData(Me()));
                return false;
            }
            catch (Exception e) { Warn("Shift-click delivery", e); return false; }
        }

        // The goods come at once, so the tooltip must not promise a mission.
        public static void FlyPost(object __instance, ref bool showStringFlyToOrbit, ref bool __result)
        {
            try
            {
                if (Plugin.Current() == Plugin.Rule.Game || Place(__instance, out _) == null || !Offered(__instance)) return;
                showStringFlyToOrbit = false;
                __result = false;
            }
            catch (Exception e) { Warn("Shift-click tooltip", e); }
        }

        // One short line for each missing resource: the place that has the most of it. Before the tech only when shift-click works,
        // because then the game's own text about ships and markets says what else there is.
        public static void TipPost(object __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result)
        {
            try
            {
                var rule = Plugin.Current();
                if (rule == Plugin.Rule.Game || Place(__instance, out _) == null) return;
                var lines = new List<string>();
                var wants = Wants(__instance);
                bool enough = Enough(wants);
                if (wants == null || !enough && rule == Plugin.Rule.Ships) return;
                if (enough) lines.Add("<color=#00FFE9>Hold Shift and Click to bring the goods at once</color>");
                foreach (var w in wants)
                    lines.Add(w.At.Count == 0 ? "<color=#808080>" + Amount(w.What, w.Need) + ": none nearby</color>"
                        : w.Total + 1e-7 < w.Need ? "<color=#808080>" + Amount(w.What, w.Need) + ": only " + Amount(w.What, w.Total) + " nearby, most on " + w.At[0].o.ObjectNameHighLight + "</color>"
                        : Amount(w.What, w.Need) + ": " + (w.At[0].stock + 1e-7 < w.Need ? "most on " : "on ") + w.At[0].o.ObjectNameHighLight);
                __result.Item1 = (__result.Item1 ?? "") + Environment.NewLine + string.Join(Environment.NewLine, lines);
            }
            catch (Exception e) { Warn("Shift-click tooltip", e); }
        }

        // For Smart Build Queue: the tooltip already says where the goods are, so it can leave its own list out.
        public static bool Lists(object row) { var r = Plugin.Current(); return r == Plugin.Rule.Free ? Wants(row) != null : r == Plugin.Rule.Ships && Enough(Wants(row)); }
    }
}
