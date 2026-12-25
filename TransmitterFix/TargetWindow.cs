// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.1.0: the energy transfer window.
//  - The game gives every new transmitter a row for the body it orbits (or, on the ground, for that body's orbit) and locks it: it
//    cannot be changed or removed, even when nothing there can receive power. It is an ordinary row now. A new transmitter gets it
//    only when there is a receiver at that place; otherwise its list starts empty and all its power is "left". In existing games a
//    home row at 0 % is dropped when the window opens. The home body can be picked again like any other target.
//  - A target whose receiver is switched off, or still being built, says so where the game says "receiver removed".
//  - Picking another body for a row now really moves the power: the game kept sending to the old receiver until the save was reloaded.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Game.Info;
using Game;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.EnergyTransferElements;
using Game.UI.Windows.Windows;
using Target = Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.EnergyTransferFacility.TransferTargetInfo;

namespace TransmitterFix
{
    static class TargetWindow
    {
        internal const int Hooks = 6;
        const string OffText = "Receiver is switched off", BuildingText = "Receiver is still being built";
        static int warned;

        internal static int Init(Harmony h)
        {
            var w = typeof(EnergyTransferWindow);
            return Hook(h, AccessTools.DeclaredMethod(typeof(EnergyTransferFacility), "GetTransferTargetInfos"), null, "NewList")
                 + Hook(h, AccessTools.DeclaredMethod(w, "SetData"), "DropIdleHome", null)
                 + Hook(h, AccessTools.DeclaredMethod(w, "UpdateRows"), null, "Unlock")
                 + Hook(h, AccessTools.DeclaredMethod(w, "SearchFieldFilter"), null, "AllowHome")
                 + Hook(h, AccessTools.DeclaredMethod(w, "OnTargetSelected"), null, "Moved")
                 + Hook(h, AccessTools.DeclaredMethod(typeof(EnergyTransferRow), "SetData"), null, "Mark");
        }

        static int Hook(Harmony h, System.Reflection.MethodBase m, string pre, string post)
        {
            try
            {
                // last: Station Receiver Fix also sets the warning label
                h.Patch(m, prefix: pre == null ? null : new HarmonyMethod(typeof(TargetWindow), pre), postfix: post == null ? null : new HarmonyMethod(typeof(TargetWindow), post) { priority = Priority.Last });
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogError("Transmitter window, hook " + (pre ?? post) + " failed: " + e.Message); return 0; }
        }

        static void Warn(string where, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Transmitter window (" + where + "): " + e.Message); }

        internal static ObjectInfo Body(Target t) { return t != null ? (ObjectInfo)t.target : null; }

        internal static List<Facility> Receivers(ObjectInfo o, Company company)
        {
            var d = o != null && company != null ? o.GetObjectInfoData(company) : null;
            return d == null || d.ListFacility == null ? new List<Facility>() : d.ListFacility.Where(f => f is IEnergyReceiverFacilityOrModule).ToList();
        }

        // The row the game locks: the body an orbital transmitter circles, or the orbit above a ground transmitter.
        static bool IsHome(ObjectInfo at, ObjectInfo target)
        {
            if (at == null || target == null) return false;
            return ((int)at.objectTypes == 4 && target == at.ParentObjectInfo) || ((int)target.objectTypes == 4 && target.ParentObjectInfo == at);
        }

        static void NewList(ObjectInfoData __0, List<Target> __result)
        {
            try { if (__0 != null && __result != null) __result.RemoveAll(t => Receivers(Body(t), __0.company).Count == 0); }
            catch (Exception e) { Warn("new transmitter", e); }
        }

        static void DropIdleHome(object __0)
        {
            try
            {
                var f = __0 as Facility; var t = __0 as IEnergyTransferFacilityOrModule;
                if (f == null || t == null || t.Targets == null || f.ObjectInfoData == null) return;
                t.Targets.RemoveAll(x => x != null && x.ratio <= 0 && IsHome(f.ObjectInfoData.ObjectInfo, Body(x)));
            }
            catch (Exception e) { Warn("open", e); }
        }

        static readonly System.Reflection.MethodInfo trash = AccessTools.DeclaredMethod(typeof(EnergyTransferWindow), "OnRowTrashClick"),
            filter = AccessTools.DeclaredMethod(typeof(EnergyTransferWindow), "SearchFieldFilter"), select = AccessTools.DeclaredMethod(typeof(EnergyTransferWindow), "OnTargetSelected");

        // The game leaves a locked row without its listeners: add the ones every other row has.
        static void Unlock(EnergyTransferWindow __instance, List<EnergyTransferRow> ___energyTransferRows)
        {
            try
            {
                foreach (var r in ___energyTransferRows)
                {
                    if (r == null || r.TargetSearchField.Interactable) continue;
                    var row = r;
                    row.TrashButton.interactable = true;
                    row.TrashButton.onClick.AddListener(() => trash.Invoke(__instance, new object[] { row }));
                    row.TargetSearchField.Interactable = true;
                    row.TargetSearchField.AdditionalFilter = o => (bool)filter.Invoke(__instance, new object[] { row, o });
                    row.TargetSearchField.onObjectSelect += o => select.Invoke(__instance, new object[] { row, o });
                }
            }
            catch (Exception e) { Warn("rows", e); }
        }

        static void AllowHome(Facility ___facility, IEnergyTransferFacilityOrModule ___energyTransferFacilityOrModule, EnergyTransferRow __0, ObjectInfo __1, ref bool __result)
        {
            try
            {
                if (__result || __1 == null || ___facility == null || ___facility.ObjectInfoData == null || !IsHome(___facility.ObjectInfoData.ObjectInfo, __1)) return;
                __result = !___energyTransferFacilityOrModule.Targets.Any(t => t != null && t != __0.TargetInfo && Body(t) == __1) && Receivers(__1, ___facility.Company).Count > 0;
            }
            catch (Exception e) { Warn("picker", e); }
        }

        static void Moved(EnergyTransferRow __0, object __1)
        {
            try
            {
                if (!(__1 is ObjectInfo) || __0 == null || __0.TargetInfo == null) return;
                __0.TargetInfo.receiverFacility = null;
                __0.SetData(__0.TargetInfo);
            }
            catch (Exception e) { Warn("target", e); }
        }

        static void Mark(Target __0, GameObject ___warningLabel)
        {
            try
            {
                var o = Body(__0);
                if (o == null || ___warningLabel == null) return;
                var list = Receivers(o, MonoBehaviourSingleton<Manager.GameManager>.Instance.Player);
                if (list.Count == 0) return;   // the game's "receiver removed"
                bool works = list.Any(f => f.Enabled > 0);
                if (!works)
                {
                    var text = ___warningLabel.GetComponentInChildren<TMP_Text>(true);
                    if (text == null) return;
                    foreach (var c in ___warningLabel.GetComponentsInChildren<Language.StaticTranslateText>(true)) c.enabled = false;   // it would write the game's text back
                    text.text = list.Any(f => f.Quantity > 0) ? OffText : BuildingText;
                }
                ___warningLabel.SetActive(!works);
            }
            catch (Exception e) { Warn("label", e); }
        }
    }
}
