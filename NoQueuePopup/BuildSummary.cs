// No Queue Popup 1.4.0: one construction notice per body when its construction queue runs empty.
// Game: ProductionItem.Build() shows a notification for every finished unit (Facility.NotificationType() =
// BuildingBuild2, text "{0} construction completed on {1}" from Facility.TextNotification()). Here, for the player,
// that call is answered with None while Build runs, the facility is remembered per body, and once nothing on the
// body is under construction any more (ObjectInfoData.productionItems and productionItemBuildingModule hold no
// unfinished facility) one notice lists everything finished since: "LAUNCH PAD, METAL MINING BASE x3 construction
// completed on VESTA". Items still waiting in the queue for resources do not hold the notice back; it says how many.
// cfg [Notifications] ConstructionSummary = false gives the game's per-building notices back.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game;
using Game.ObjectInfoDataScripts;
using Manager;
using ScriptableObjectScripts;

namespace NoQueuePopup
{
    static class BuildSummary
    {
        class Pending { public List<string> order = new List<string>(); public Dictionary<string, int> count = new Dictionary<string, int>(); public string body; public Action click; public object info; }

        static ManualLogSource Log;
        static ConfigEntry<bool> enabled;
        static ProductionItem inBuild;
        static readonly Dictionary<ObjectInfoData, Pending> pending = new Dictionary<ObjectInfoData, Pending>();
        static MethodInfo mText, mClick;
        static FieldInfo fItems, fModules, fQuery, fCompany, fBuild, fQCount;
        static float nextCheck;
        static int logs;

        public static void Init(ConfigFile cfg, ManualLogSource log, Harmony h)
        {
            Log = log;
            enabled = cfg.Bind("Notifications", "ConstructionSummary", true,
                "true: one notice per body when nothing is under construction there any more, listing everything finished since the last one. false: the game's notice for every finished building.");
            int ok = 0;
            try
            {
                fItems = AccessTools.Field(typeof(ObjectInfoData), "productionItems");
                fModules = AccessTools.Field(typeof(ObjectInfoData), "productionItemBuildingModule");
                fQuery = AccessTools.Field(typeof(ObjectInfoData), "listProductionQuery");
                fCompany = AccessTools.Field(typeof(ObjectInfoData), "company");
                fBuild = AccessTools.Field(typeof(ProductionItem), "build");
                mText = AccessTools.Method(typeof(Facility), "TextNotification");
                mClick = AccessTools.Method(typeof(ProductionItem), "OnClick");
                var b = AccessTools.Method(typeof(ProductionItem), "Build");
                if (b != null) { h.Patch(b, prefix: new HarmonyMethod(typeof(BuildSummary), "BuildPre"), finalizer: new HarmonyMethod(typeof(BuildSummary), "BuildFin")); ok++; }
                var nt = AccessTools.Method(typeof(Facility), "NotificationType");
                if (nt != null) { h.Patch(nt, postfix: new HarmonyMethod(typeof(BuildSummary), "TypePost")); ok++; }
            }
            catch (Exception e) { Log.LogError("Construction summary failed to hook: " + e); }
            if (fItems == null || fBuild == null || fCompany == null || mText == null) { Log.LogWarning("Construction summary: a game field was not found (game updated?); game notices kept"); ok = 0; }
            Log.LogInfo("Construction summary: " + ok + "/2 hooks" + (enabled.Value ? "" : " (off in cfg: game notices)"));
        }

        static void BuildPre(ProductionItem __instance) { inBuild = __instance; }
        static Exception BuildFin(Exception __exception) { inBuild = null; return __exception; }

        // Facility.NotificationType is only called from ProductionItem.Build for this notice.
        static void TypePost(Facility __instance, ref ENotificationActionAfterClick __result)
        {
            if (!enabled.Value || fItems == null || __instance == null || !ReferenceEquals(__instance, inBuild)) return;
            if (__result == ENotificationActionAfterClick.None) return;
            try
            {
                var oid = __instance.ObjectInfoData;
                var company = oid != null ? fCompany.GetValue(oid) as Company : null;
                if (oid == null || company == null || !company.IsPlayer) return;
                if (NotificationManager.Instance != null && NotificationManager.Instance.SilentMode) return;
                var text = mText.Invoke(__instance, null) as string[];
                if (text == null || text.Length < 2) return;
                Pending p;
                if (!pending.TryGetValue(oid, out p)) { p = new Pending(); pending[oid] = p; }
                string name = text[0] ?? "?";
                if (!p.count.ContainsKey(name)) { p.order.Add(name); p.count[name] = 0; }
                p.count[name]++;
                p.body = text[1];
                p.info = oid.ObjectInfo;
                var item = __instance;
                p.click = () => { try { if (mClick != null) mClick.Invoke(item, null); } catch { } };
                __result = ENotificationActionAfterClick.None;
            }
            catch (Exception e) { if (logs++ < 3) Log.LogWarning("Construction summary: " + e.Message); }
        }

        static bool Busy(ObjectInfoData oid)
        {
            foreach (var f in new[] { fItems, fModules })
            {
                var list = f != null ? f.GetValue(oid) as System.Collections.IList : null;
                if (list == null) continue;
                foreach (var o in list)
                    if (o is Facility && !(bool)fBuild.GetValue(o)) return true;
            }
            return false;
        }

        static int Waiting(ObjectInfoData oid)
        {
            var list = fQuery != null ? fQuery.GetValue(oid) as System.Collections.IList : null;
            if (list == null || list.Count == 0) return 0;
            int n = 0;
            foreach (var q in list)
            {
                if (q == null) continue;
                if (fQCount == null) fQCount = AccessTools.Field(q.GetType(), "countToBuild");
                n += fQCount != null ? Math.Max(1, (int)fQCount.GetValue(q)) : 1;
            }
            return n;
        }

        // Called from the plugin's Update.
        public static void Tick()
        {
            if (pending.Count == 0 || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.5f;
            var nm = NotificationManager.Instance;
            if (nm == null) return;
            foreach (var oid in pending.Keys.ToList())
            {
                var p = pending[oid];
                try
                {
                    if (oid == null || oid.ObjectInfo == null) { pending.Remove(oid); continue; }
                    if (Busy(oid)) continue;
                    pending.Remove(oid);
                    var company = fCompany.GetValue(oid) as Company;
                    string list = string.Join(", ", p.order.Select(n => p.count[n] > 1 ? n + " x" + p.count[n] : n).ToArray());
                    int wait = Waiting(oid);
                    string extra = wait > 0 ? "\n" + wait + (wait == 1 ? " more building is" : " more buildings are") + " queued, waiting for resources." : "";
                    nm.ShowNotification2(extra, nm.GetNotification(ENotificationActionAfterClick.BuildingBuild2), company, oid.ObjectInfo, p.click, new object[] { list, p.body });
                    Log.LogInfo("Construction finished at " + oid.ObjectInfo.ObjectName + ": " + System.Text.RegularExpressions.Regex.Replace(list, "<[^>]*>", "") + (wait > 0 ? " (" + wait + " waiting for resources)" : ""));
                }
                catch (Exception e) { pending.Remove(oid); if (logs++ < 3) Log.LogWarning("Construction summary: " + e.Message); }
            }
        }
    }
}
