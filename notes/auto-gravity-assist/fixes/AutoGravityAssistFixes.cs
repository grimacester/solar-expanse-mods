// Reference fixes for Auto Gravity Assist 0.1.15, written as a separate Harmony plugin.
// Nothing here is copied from the mod: it only names the mod's methods and fields through reflection.
// Inside the mod itself every fix is a few plain lines; see ../README.md.
// Turn single fixes off in BepInEx/config/example.autogravityassist.fixes.cfg to see each bug again.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CustomUpdate;
using Data.ScriptableObject;
using Game.Info;
using Game.UI.Windows.Elements.PlanMissionElements;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

[BepInPlugin("example.autogravityassist.fixes", "Auto Gravity Assist reference fixes", "1.0.0")]
[BepInDependency("local.ggg.gravityassistplanner")]
public class AutoGravityAssistFixes : BaseUnityPlugin
{
    static ManualLogSource log;
    static Type view, chains;
    static MethodInfo bind, finalFor, firstFor, firstStarted;
    static ConfigEntry<bool> impulse, cancel, assistOff, hidden, slider;

    void Awake()
    {
        log = Logger;
        impulse = Config.Bind("Fixes", "ImpulseShips", true, "Constant-acceleration ships may use assists while set to impulse.");
        cancel = Config.Bind("Fixes", "CancelFreesShip", true, "Cancelling an assisted trip frees the ship.");
        assistOff = Config.Bind("Fixes", "AssistOffPicksRealFlight", true, "Turning the assist off selects the cheapest direct flight, and clicking the chart no longer crashes. Off brings the crash back.");
        hidden = Config.Bind("Fixes", "HideOnOtherPages", true, "Controls only show while the chart shows.");
        slider = Config.Bind("Fixes", "SliderFollowsChart", true, "The window slider shows the chart's real width.");

        view = AccessTools.TypeByName("GravityAssistPlanner.GAView");
        chains = AccessTools.TypeByName("GravityAssistPlanner.ChainVisibility");
        bind = AccessTools.Method(view, "Bind");
        finalFor = AccessTools.Method(chains, "FinalFor");
        firstFor = AccessTools.Method(chains, "FirstFor");
        firstStarted = AccessTools.Method(chains, "FirstStarted");

        var h = new Harmony("example.autogravityassist.fixes");
        h.Patch(bind, prefix: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(BeforeBind)),
            postfix: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(AfterBind)),
            transpiler: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(AskForMode)));
        h.Patch(AccessTools.Method(view, "OnEnable"), postfix: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(AfterEnable)));
        h.Patch(AccessTools.Method(typeof(PMTabSchedule), "SolarAndConstantAccelerationSCEnableDisableUI"), postfix: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(AfterModeChange)));
        h.Patch(AccessTools.Method(chains, "CancelChainBeforeLaunch"), prefix: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(CancelWholeTrip)));
        h.Patch(AccessTools.Method(view, "RestoreRows"), transpiler: new HarmonyMethod(typeof(AutoGravityAssistFixes), nameof(ReplaceCornerClick)));
        log.LogInfo("Reference fixes installed.");
    }

    static T Get<T>(object o, string field) { return (T)AccessTools.Field(o.GetType(), field).GetValue(o); }
    static void Set(object o, string field, object value) { AccessTools.Field(o.GetType(), field).SetValue(o, value); }
    static PMMissionParameter Plan(PMTabSchedule tab)
    {
        return tab == null || tab.PlanMissionWindow == null ? null : tab.PlanMissionWindow.PMMissionParameter;
    }

    // 2. Ships that can do constant acceleration, while the player has them on impulse.
    static PMMissionParameter binding;
    static void BeforeBind(PMTabSchedule __0) { binding = Plan(__0); }
    static bool UsesConstantAcceleration(SpacecraftType type)
    {
        if (!type.ConstanceAcceleration) return false;
        return !impulse.Value || binding == null || !binding.Burst;   // Burst == true is the Impulse choice
    }
    static IEnumerable<CodeInstruction> AskForMode(IEnumerable<CodeInstruction> code)
    {
        var getter = AccessTools.PropertyGetter(typeof(SpacecraftType), nameof(SpacecraftType.ConstanceAcceleration));
        int n = 0;
        foreach (var c in code)
        {
            if (c.Calls(getter)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = AccessTools.Method(typeof(AutoGravityAssistFixes), nameof(UsesConstantAcceleration)); n++; }
            yield return c;
        }
        log.LogInfo("Constant acceleration checks replaced: " + n);
    }
    // The Impulse / Constant acceleration choice first switches the chart object and only then sets Burst,
    // so OnEnable alone still sees the old choice. The game calls this method last.
    static void AfterModeChange(PMTabSchedule __instance)
    {
        if (!impulse.Value || Plan(__instance) == null) return;
        var v = (MonoBehaviour)AccessTools.Method(AccessTools.TypeByName("GravityAssistPlanner.Plugin"), "Find").Invoke(null, new object[] { __instance });
        if (v == null || !v.gameObject.activeInHierarchy || Get<PMTabSchedule>(v, "tab") != __instance) return;
        var header = Get<RectTransform>(v, "header");
        bool shown = header != null && header.gameObject.activeSelf;
        if (!shown) bind.Invoke(v, new object[] { __instance });
    }
    static void AfterEnable(MonoBehaviour __instance)
    {
        if (!impulse.Value && !hidden.Value) return;
        var tab = Get<PMTabSchedule>(__instance, "tab");
        if (Plan(tab) != null) bind.Invoke(__instance, new object[] { tab });
    }

    // 3. Cancelling before launch: the second leg has to leave the ship's queue before the first one is cancelled.
    static bool CancelWholeTrip(MissionInfo __0, ref bool __result)
    {
        if (!cancel.Value || __0 == null) return true;
        var second = (MissionInfo)finalFor.Invoke(null, new object[] { __0 });
        var first = second != null ? __0 : (MissionInfo)firstFor.Invoke(null, new object[] { __0 });
        if (second == null) second = __0;
        if (first == null || first == second) return true;
        var ship = first.spacecraftInfo2 as Spacecraft;
        __result = false;
        if (ship == null || first.complete || first.cancel || second.cancel || (bool)firstStarted.Invoke(null, new object[] { first })) return false;
        if (second.trajectoryObject != null) second.trajectoryObject.cancel = true;
        second.Cancel();
        AccessTools.Method(typeof(Spacecraft), "DeleteCanceledFromQueuedMissionList").Invoke(ship, null);
        ship.CancelMission(first);
        __result = true;
        return false;
    }

    // 1 and 4. Assist off: select the cheapest direct flight instead of cell (0,0), which usually holds no flight.
    static IEnumerable<CodeInstruction> ReplaceCornerClick(IEnumerable<CodeInstruction> code)
    {
        var click = AccessTools.Method(typeof(PMTabSchedule), "PublicGridClicked", new[] { typeof(int), typeof(int) });
        int n = 0;
        foreach (var c in code)
        {
            if (c.Calls(click)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = AccessTools.Method(typeof(AutoGravityAssistFixes), nameof(SelectDirect)); n++; }
            yield return c;
        }
        log.LogInfo("Corner clicks replaced: " + n);
    }
    static void SelectDirect(PMTabSchedule tab, int i, int j)
    {
        if (assistOff.Value)
        {
            var find = AccessTools.Method(AccessTools.TypeByName("GravityAssistPlanner.Plugin"), "Find");
            var v = find.Invoke(null, new object[] { tab });
            // Still active: the player clicked a cell whose best flight is direct, and the game handles that click
            // right after this. Clicking again from here would come back through SelectRoute, Pick and RestoreRows.
            if (v != null && (bool)AccessTools.Property(view, "Active").GetValue(v, null)) return;
            var problem = v == null ? null : Get<object>(v, "available");
            if (problem != null)
            {
                var cost = Get<double[]>(problem, "Direct");
                int height = Get<int>(problem, "Height"), best = -1;
                for (int k = 0; k < cost.Length; k++)
                    if (cost[k] > 0 && !double.IsInfinity(cost[k]) && (best < 0 || cost[k] < cost[best])) best = k;
                if (best >= 0)
                {
                    i = best / height; j = best % height;
                    AccessTools.Method(view, "PlacePointer").Invoke(v, new object[] { i, j });
                }
            }
        }
        tab.PublicGridClicked(i, j);
    }

    // 5 and 6. After the mod showed its controls: hide them if the chart is not on screen, and make the slider tell the truth.
    static void AfterBind(MonoBehaviour __instance)
    {
        var tab = Get<PMTabSchedule>(__instance, "tab");
        if (tab == null || Plan(tab) == null) return;
        if (hidden.Value && !__instance.gameObject.activeInHierarchy)
        {
            foreach (var f in new[] { "header", "selector", "rangeRoot" })
            {
                var r = Get<RectTransform>(__instance, f);
                if (r != null) r.gameObject.SetActive(false);
            }
        }
        if (!slider.Value || Get<bool>(__instance, "rangeInFlight")) return;
        var range = Get<Slider>(__instance, "timeRange");
        var picker = Get<object>(__instance, "picker");
        if (range == null || picker == null || Get<double>(__instance, "baseRangeYears") <= 0) return;
        double years = (Get<DateTime>(picker, "_dateDepartureEnd") - Get<DateTime>(picker, "_dateDepartureStart")).TotalDays / 365.2425;
        if (years <= 0 || Math.Abs(years - Get<double>(__instance, "currentYears")) < 0.05) return;
        Set(__instance, "currentYears", years);
        range.SetValueWithoutNotify((float)years);
        Get<TMPro.TMP_Text>(__instance, "rangeText").text = "PORKCHOP LAUNCH WINDOW: " + years.ToString("0.#") + " YEARS";
    }
}
