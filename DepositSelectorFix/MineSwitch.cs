// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Turns a resource off for the player's mines on one body, whatever deposits of it exist now or appear later.
// It uses Deposit Selector's own state "resource restricted, no deposit chosen", which its mining filter already
// treats as "mine none" and which it already saves, so nothing new is stored.
using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements;
using Game.UI.Windows.Elements.ObjectInfoElements;
using HarmonyLib;
using ScriptableObjectScripts;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DepositSelectorFix
{
    static class MineSwitch
    {
        static BepInEx.Logging.ManualLogSource log;
        static FieldInfo fManual, fBodies, fReady;
        static Dictionary<RowResourcesData, bool> choices;
        static Func<RowExploredResourcesData, ObjectInfoData> ownerOf;
        static Func<ObjectInfo, RowResourcesData, bool> isSelected;
        static MethodInfo tipExplored, tipStock;
        static int warned, logs;

        internal static bool Patch(Harmony h, Type plugin, Type sel, BepInEx.Logging.ManualLogSource l)
        {
            log = l;
            try
            {
                if (sel == null) return false;
                fManual = AccessTools.Field(sel, "ManualResources"); fBodies = AccessTools.Field(sel, "ManualBodies"); fReady = AccessTools.Field(plugin, "Ready");
                choices = AccessTools.Field(sel, "Choices")?.GetValue(null) as Dictionary<RowResourcesData, bool>;
                var owner = AccessTools.Method(sel, "Owner"); var isSel = AccessTools.Method(sel, "IsSelected");
                var setArgs = new[] { typeof(ListElementData), typeof(Game.UI.Windows.Windows.UIWindow) };
                var setExplored = AccessTools.DeclaredMethod(typeof(UIRowExploredResources), "SetData", setArgs);
                var setStock = AccessTools.DeclaredMethod(typeof(UIRowResources), "SetData", setArgs);
                var refresh = AccessTools.DeclaredMethod(typeof(UIRowExploredResources), "RowExploredResourcesDataOnOnValueChange");
                tipExplored = AccessTools.DeclaredMethod(typeof(UIRowExploredResources), "GetTooltip"); tipStock = AccessTools.DeclaredMethod(typeof(UIRowResources), "GetTooltip");
                if (fManual == null || fBodies == null || fReady == null || choices == null || owner == null || isSel == null
                    || setExplored == null || setStock == null || refresh == null || tipExplored == null || tipStock == null)
                { log.LogWarning("Right-click to stop mining a resource is off: Deposit Selector or the game changed"); return false; }
                ownerOf = AccessTools.MethodDelegate<Func<RowExploredResourcesData, ObjectInfoData>>(owner);
                isSelected = AccessTools.MethodDelegate<Func<ObjectInfo, RowResourcesData, bool>>(isSel);
                h.Patch(refresh, postfix: new HarmonyMethod(typeof(MineSwitch), nameof(RefreshPost)));
                h.Patch(tipExplored, postfix: new HarmonyMethod(typeof(MineSwitch), nameof(ExploredTipPost)));
                h.Patch(tipStock, postfix: new HarmonyMethod(typeof(MineSwitch), nameof(StockTipPost)));
                h.Patch(setExplored, postfix: new HarmonyMethod(typeof(MineSwitch), nameof(ExploredSetPost)));
                h.Patch(setStock, postfix: new HarmonyMethod(typeof(MineSwitch), nameof(StockSetPost)));
                return true;
            }
            catch (Exception e) { log.LogWarning("Right-click to stop mining a resource is not fully active: " + e.Message); return false; }
        }

        static HashSet<string> Manual { get { return fManual.GetValue(null) as HashSet<string>; } }
        static bool Ready { get { return (bool)fReady.GetValue(null); } }
        static string Key(ObjectInfo body, ResourceDefinition res) { return body.id + ":" + res.ID; }

        internal static bool IsOff(ObjectInfo body, ResourceDefinition res)
        {
            var manual = Manual;
            if (body == null || res == null || manual == null || manual.Count == 0 || !manual.Contains(Key(body, res)) || KeepChoices.Remembers(body, res)) return false;
            var rows = body.ListRowResourcesData;
            if (rows != null)
                foreach (var r in rows)
                    if (r != null && r.ResourcesType == res && isSelected(body, r)) return false;
            return true;
        }

        internal static void Set(ObjectInfoData data, ResourceDefinition res, bool off)
        {
            var body = data.ObjectInfo;
            if (off)
            {
                (fBodies.GetValue(null) as HashSet<string>).Add(body.id.ToString());
                Manual.Add(Key(body, res));
                KeepChoices.Forget(body, res);
                if (body.ListRowResourcesData != null)
                    foreach (var r in body.ListRowResourcesData)
                        if (r != null && r.ResourcesType == res) choices[r] = false;
                if (data.listExploredResourcesRows != null)
                    foreach (var r in data.listExploredResourcesRows)
                        if (r != null && r.ResourceType == res) r.SelectedToMine = false;
                data.ClearResourceDepositsCaches();
            }
            else NormalMining(data, res);
            if (logs++ < 40) log.LogInfo(body.ObjectName + ": " + res.ID + (off ? " is no longer mined" : " is mined normally again"));
        }

        // Drops the restriction: the game mines every deposit of the resource again. One explored deposit is marked, as the game does when exploring.
        internal static void NormalMining(ObjectInfoData data, ResourceDefinition res)
        {
            Manual.Remove(Key(data.ObjectInfo, res));
            RowExploredResourcesData pick = null;
            if (data.listExploredResourcesRows != null)
                foreach (var r in data.listExploredResourcesRows)
                {
                    if (r == null || r.ResourceType != res) continue;
                    r.SelectedToMine = false;
                    if (pick == null && r.ObservedData != null && r.ExploredFullyOrPreliminary) pick = r;
                }
            if (pick != null) pick.SelectedToMine = true;
            data.ClearResourceDepositsCaches();
        }

        // Where the row belongs, or null when it is not the player's or nothing can be mined there.
        static ObjectInfoData Place(ListElement row, out ResourceDefinition res)
        {
            res = null;
            ObjectInfoData data = null;
            var deposit = row as UIRowExploredResources;
            if (deposit != null)
            {
                var d = deposit.ExploredResourcesData;
                if (d == null || d.ObservedData == null) return null;
                res = d.ResourceType; data = ownerOf(d);
            }
            else
            {
                var stock = row as UIRowResources;
                if (stock == null || stock.ResourcesData == null) return null;
                res = stock.ResourcesData.ResourcesType; data = stock.ResourcesData.ObjectInfoData;
            }
            return res != null && data != null && data.company != null && data.company.IsPlayer && data.ObjectInfo != null && data.ObjectInfo.CanMineResources ? data : null;
        }

        internal static void RightClick(ListElement row)
        {
            try
            {
                if (!Ready) return;
                ResourceDefinition res;
                var data = Place(row, out res);
                if (data == null) return;
                bool off = IsOff(data.ObjectInfo, res);
                // a stored good that cannot lie on the ground has nothing to switch
                if (!off && row is UIRowResources && !res.CanBeLeftOnObject) return;
                Set(data, res, !off);
                var gm = MonoBehaviourSingleton<Manager.GameManager>.Instance;
                if (gm != null && gm.mouseClickSound != null) gm.mouseClickSound.PlayValidInvalidSound(true);
                var tips = MonoBehaviourSingleton<ToolTipManager>.Instance;
                if (tips != null && tips.ToolTipWindow != null && tips.ToolTipWindow.gameObject.activeSelf)
                {
                    var t = (ValueTuple<string, List<ValueTuple<string, string>>, string>)(row is UIRowResources ? tipStock : tipExplored).Invoke(row, null);
                    tips.ToolTipWindow.SetText(t.Item1);
                }
            }
            catch (Exception e) { Warn("Right-click on a resource", e); }
        }

        static void Warn(string what, Exception e) { if (warned++ < 5) log.LogWarning(what + " skipped: " + (e.InnerException ?? e).Message); }

        static void Listen(ListElement row, Button button)
        {
            var go = button != null ? button.gameObject : row.gameObject;
            var c = go.GetComponent<MineSwitchClick>();
            if (c == null) c = go.AddComponent<MineSwitchClick>();
            c.Row = row;
        }

        static void ExploredSetPost(UIRowExploredResources __instance) { try { Listen(__instance, __instance.Button); } catch (Exception e) { Warn("Deposit row", e); } }
        static void StockSetPost(UIRowResources __instance) { try { Listen(__instance, __instance.Button); } catch (Exception e) { Warn("Stock row", e); } }

        const string OffText = "\n\n<color=#FF5A4D>Not mined here.</color> <color=#00FFE9>Right-click to mine it again.</color>";
        const string OnText = "\n\n<color=#00FFE9>Right-click to stop mining it here, new deposits included.</color>";

        static void ExploredTipPost(UIRowExploredResources __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result) { Tip(__instance, ref __result); }
        static void StockTipPost(UIRowResources __instance, ref ValueTuple<string, List<ValueTuple<string, string>>, string> __result) { Tip(__instance, ref __result); }

        static void Tip(ListElement row, ref ValueTuple<string, List<ValueTuple<string, string>>, string> result)
        {
            try
            {
                if (!Ready || string.IsNullOrEmpty(result.Item1)) return;
                ResourceDefinition res;
                var data = Place(row, out res);
                if (data == null) return;
                bool off = IsOff(data.ObjectInfo, res);
                if (!off && row is UIRowResources && !res.CanBeLeftOnObject) return;
                result.Item1 += off ? OffText : OnText;
            }
            catch (Exception e) { Warn("Mining tooltip", e); }
        }

        // Red outline on every deposit of a resource that is turned off (Deposit Selector's green one marks chosen deposits).
        static readonly Dictionary<UIRowExploredResources, GameObject> frames = new Dictionary<UIRowExploredResources, GameObject>();

        static void RefreshPost(UIRowExploredResources __instance)
        {
            try
            {
                bool off = false;
                var d = __instance.ExploredResourcesData;
                if (d != null && d.ObservedData != null && d.ResourceType != null && Ready && Restricted(d.ResourceType.ID))
                {
                    var data = ownerOf(d);
                    off = data != null && IsOff(data.ObjectInfo, d.ResourceType);
                }
                GameObject f;
                bool have = frames.TryGetValue(__instance, out f) && f != null;
                if (!have)
                {
                    if (!off || __instance.Button == null) return;
                    frames[__instance] = f = Frame(__instance.Button);
                }
                if (f.activeSelf != off) f.SetActive(off);
            }
            catch (Exception e) { Warn("Mining outline", e); }
        }

        // Cheap test first: this runs for every deposit row on every change of its amount.
        static bool Restricted(string id)
        {
            var m = Manual;
            if (m == null) return false;
            foreach (var k in m) if (k.Length > id.Length && k[k.Length - id.Length - 1] == ':' && k.EndsWith(id, StringComparison.Ordinal)) return true;
            return false;
        }

        static GameObject Frame(Button button)
        {
            var parent = button.targetGraphic != null ? button.targetGraphic.transform : button.transform;
            var go = new GameObject("DepositSelectorFix_NotMined", typeof(RectTransform));
            Stretch(go, parent, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Edge(go, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -2), Vector2.zero);
            Edge(go, Vector2.zero, new Vector2(1, 0), Vector2.zero, new Vector2(0, 2));
            Edge(go, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(2, 0));
            Edge(go, new Vector2(1, 0), Vector2.one, new Vector2(-2, 0), Vector2.zero);
            return go;
        }

        static void Edge(GameObject frame, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax)
        {
            var go = new GameObject("Edge", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            Stretch(go, frame.transform, min, max, offMin, offMax);
            var i = go.GetComponent<Image>();
            i.color = new Color(1f, 0.25f, 0.2f, 1f);
            i.raycastTarget = false;
        }

        static void Stretch(GameObject go, Transform parent, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax)
        {
            var t = (RectTransform)go.transform;
            t.SetParent(parent, false);
            t.anchorMin = min; t.anchorMax = max; t.offsetMin = offMin; t.offsetMax = offMax;
        }
    }

    // Sits next to the row's button, which itself only reacts to the left mouse button.
    public class MineSwitchClick : MonoBehaviour, IPointerClickHandler
    {
        internal ListElement Row;
        public void OnPointerClick(PointerEventData e)
        {
            if (e != null && e.button == PointerEventData.InputButton.Right && Row != null) MineSwitch.RightClick(Row);
        }
    }
}