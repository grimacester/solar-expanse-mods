// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Clicks on the map: one click opens the information and leaves the camera alone, a double-click goes there as the game always did.
// While you pick the start and target of a mission, the map stays where you put it.
// How: the game's own click and planning methods run unchanged, but the camera ignores them (Quiet) unless it is a double-click.
// Clicks elsewhere (notices, the bar at the bottom, names on a page) keep moving the camera.
using System;
using BepInEx.Configuration;
using CameraControl;
using Data;
using Game.Info;
using Game.UI;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.SearchObjectElements;
using Game.UI.Windows.Windows;
using Game.VisualizationScripts;
using HarmonyLib;
using Manager;
using UnityEngine;

namespace CameraChanges
{
    static class Clicks
    {
        const float DoubleClick = 0.35f;
        static ConfigEntry<bool> calmClicks, calmPlanning;
        static AccessTools.FieldRef<MyCameraController, bool> shipFlag;
        static int quietFrame = -1;                 // the camera ignores new targets during this frame, until the click is handled
        static UnityEngine.Object lastClicked;
        static float lastTime = -10f;
        static ObjectInfo picked;                   // the body clicked last without moving the camera there

        internal static void Settings(ConfigFile c)
        {
            calmClicks = c.Bind("Clicks", "SingleClickKeepsCamera", true, "One click on a body or a ship opens its information without moving the camera. Double-click to zoom in and follow it.");
            calmPlanning = c.Bind("Clicks", "PlanningKeepsCamera", true, "The camera stays where it is while you pick the start and target of a mission.");
        }

        internal static string Patch(Harmony h)
        {
            shipFlag = AccessTools.FieldRefAccess<MyCameraController, bool>("targetIsSCOnFly");
            int n = 0;
            foreach (var arg in new[] { typeof(Transform), typeof(ObjectInfo) })
                n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(MyCameraController), "ChangeTarget", new[] { arg, typeof(bool) }), nameof(BeforeTarget), null);
            if (n < 2) return "clicks off";         // without both, the camera would still move
            lastLabelClick = AccessTools.Field(typeof(InfoBase), "timeLastClick2");
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(InfoBase), "MyOnMouseUpAsButton"), nameof(BeforeBehind), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(InfoBase), "MyOnMouseUpAsButtonFromObjectLabel"), nameof(BeforeBody), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(MissionsLabelsMainUI), "UnityEngine.EventSystems.IPointerClickHandler.OnPointerClick"), nameof(BeforeShip), nameof(AfterShip));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(LabelObject), "OnMouseDown"), nameof(BeforeLabel), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(PlanMissionWindow), "ChangeTargetForCamera"), nameof(BeforePlanView), null);
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(PMTabDestination), "DestinationInputOnObjectSelect"), nameof(BeforePick), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(PMTabDestination), "ActiveTab"), nameof(BeforePick), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(SearchRow), "OnClickSelectButton"), nameof(BeforeSearch), nameof(AfterClick));
            n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(PlanMissionWindow), "SetData", new[] { typeof(object) }), nameof(BeforePlan), null);
            foreach (var m in new[] { "Open", "OpenSecondWindow" })
                n += Plugin.Hook(h, typeof(Clicks), AccessTools.Method(typeof(UIManager), m, new[] { typeof(EWindowType), typeof(object) }), nameof(BeforeOpen), null);
            return "clicks " + n + "/13";
        }

        static bool Quiet { get { return quietFrame == Time.frameCount; } }

        static bool BeforeTarget()
        {
            if (Quiet) return false;
            picked = null;
            return true;
        }

        // The second click on the same thing within a moment goes through to the camera.
        static bool First(UnityEngine.Object what)
        {
            bool second = ReferenceEquals(lastClicked, what) && Time.unscaledTime - lastTime < DoubleClick;
            lastClicked = second ? null : what;
            lastTime = Time.unscaledTime;
            return calmClicks.Value && !second;
        }

        // The game also reports a click to a body that lies behind a window or behind a name that was just clicked, and then ignores it.
        static System.Reflection.FieldInfo lastLabelClick;
        static bool OnWindow()
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            return es != null && es.IsPointerOverGameObject() && !SerializedMonoBehaviourSingleton<UIManager>.Instance.HoveringOverPassThroughObject;
        }

        static void BeforeBehind(InfoBase __instance)
        {
            try { if (lastLabelClick != null && Time.time - (float)lastLabelClick.GetValue(null) < 0.01f) return; }
            catch (Exception e) { Plugin.Warn("Click", e); }
            BeforeBody(__instance);
        }

        static void BeforeBody(InfoBase __instance)
        {
            try
            {
                if (OnWindow() || !First(__instance)) return;
                quietFrame = Time.frameCount;
                picked = Body(__instance as ObjectInfo);
            }
            catch (Exception e) { Plugin.Warn("Click", e); }
        }

        // The body the camera would have gone to: for an orbit the body below it.
        static ObjectInfo Body(ObjectInfo o)
        {
            if (o == null || o.objectTypes == EObjectTypes.SolarOrbit) return null;
            if (o.objectTypes == EObjectTypes.Orbit && !o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility && o.parentObjectInfo != null) return o.parentObjectInfo;
            return o;
        }

        static void BeforeLabel(LabelObject __instance) { if (First(__instance)) quietFrame = Time.frameCount; }
        static void BeforePick() { if (calmPlanning.Value) quietFrame = Time.frameCount; }
        static bool BeforePlanView() { return !calmPlanning.Value; }
        static void AfterClick() { quietFrame = -1; }

        static void BeforeShip(MissionsLabelsMainUI __instance, UnityEngine.EventSystems.PointerEventData eventData, out bool __state)
        {
            __state = false;
            try
            {
                if (eventData.button != UnityEngine.EventSystems.PointerEventData.InputButton.Left || !First(__instance)) return;
                quietFrame = Time.frameCount;
                __state = shipFlag(MonoBehaviourSingleton<MyCameraController>.Instance);
            }
            catch (Exception e) { Plugin.Warn("Ship click", e); }
        }

        static void AfterShip(bool __state)
        {
            if (!Quiet) return;
            quietFrame = -1;
            try { shipFlag(MonoBehaviourSingleton<MyCameraController>.Instance) = __state; }    // the game now thinks it follows this ship
            catch (Exception e) { Plugin.Warn("Ship click", e); }
        }

        // The same list also searches the map for a body to go to; that keeps moving the camera.
        static void BeforeSearch()
        {
            try { if (calmPlanning.Value && !SerializedMonoBehaviourSingleton<UIManager>.Instance.GetWindow<SearchObjectWindow>().NormalMode) quietFrame = Time.frameCount; }
            catch (Exception e) { Plugin.Warn("Search", e); }
        }

        // Opened without a body, these windows take the one the camera is on. Now that is the body you clicked last.
        static bool UsePicked { get { return picked != null && picked != MonoBehaviourSingleton<ObjectInfoManager>.Instance.mainObjectInfoSun; } }
        static void BeforePlan(ref object obj) { if (obj == null && UsePicked) obj = picked; }
        static void BeforeOpen(EWindowType windowType, ref object obj)
        {
            if (obj == null && windowType == EWindowType.ObjectInfo && UsePicked) obj = picked;
        }
    }
}
