// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Enter Confirms 1.1.0 - BepInEx 5 plugin for Solar Expanse.
// 1.1.0: with no popup open, Enter presses Next in the plan-mission (and cyclic route) windows, i.e.
// whatever button sits in the Next spot on the current page (the game's own tutorial lookup finds it).
// 1.2.0: on the last page (schedule), where there is no Next, Enter presses the OK / schedule button.
// 1.2.3: Enter that ends typing no longer confirms as well; the box has already let go of the keyboard when Update looks.
// The game's yes/no popups (PopUpWindowYesNo) only respond to the mouse. This makes Enter (main or
// keypad) press the popup's Yes button, exactly as a click would (same handler, same checks; a greyed-out
// Yes is not pressed). A popup that shows only one button (an OK / close notice) is closed by Enter too.
// Enter typed into a text box is left alone: press Enter once to leave the box, then again to confirm.
// No game code is patched. Delete the folder to undo.
using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace EnterConfirms
{
    [BepInPlugin("com.grimacester.solarexpanse.enterconfirms", "Enter Confirms", "1.2.3")]
    public class Plugin : BaseUnityPlugin
    {
        static bool started;
        static FieldInfo fYes, fNo, fYes2;
        ConfigEntry<bool> cfgSingle, cfgNext;
        static MethodInfo mNext;
        static FieldInfo fTabs = AccessTools.Field(typeof(Game.UI.Windows.Windows.PlanMissionWindow), "allTabs");
        static FieldInfo fSchedule = AccessTools.Field(typeof(Game.UI.Windows.Elements.PlanMissionElements.PMTabSchedule), "schedule");
        int logs;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            fYes = AccessTools.Field(typeof(PopUpWindowYesNo), "btnYes");
            fNo = AccessTools.Field(typeof(PopUpWindowYesNo), "btnNo");
            fYes2 = AccessTools.Field(typeof(PopUpWindowYesNo), "btnYes2");
            cfgSingle = Config.Bind("Popups", "EnterClosesSingleButtonPopups", true, "When a popup has only one button (an OK / close notice), Enter presses it");
            cfgNext = Config.Bind("PlanMission", "EnterPressesNext", true, "With no popup open, Enter presses Next in the plan-mission windows");
            mNext = AccessTools.Method(typeof(Game.UI.Windows.Windows.PlanMissionWindow), "ForTutorialFunctionGetNextButton", new[] { typeof(bool) });
            if (fYes == null || fNo == null) { Logger.LogWarning("Enter Confirms: popup buttons not found (game updated?); not active"); enabled = false; return; }
            Logger.LogInfo("Enter Confirms 1.2.3 active: Enter = Yes in popups, Next in mission planning");
        }

        // The event system handles Enter before our Update and takes the focus off the text box, so look at the end of every frame.
        static bool wasTyping;
        void LateUpdate() { if (started) wasTyping = TypingInTextBox(); }

        static bool Usable(Button b) { return b != null && b.gameObject.activeInHierarchy && b.interactable; }

        void Update()
        {
            if (!started || !(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))) return;
            try
            {
                if (wasTyping || TypingInTextBox()) return;
                var popup = Resources.FindObjectsOfTypeAll<PopUpWindowYesNo>()
                    .Where(p => p != null && p.gameObject.scene.IsValid() && p.gameObject.activeInHierarchy)
                    .OrderByDescending(p => p.transform.GetSiblingIndex())
                    .FirstOrDefault();
                if (popup == null) { if (cfgNext.Value) PressNext(); return; }
                var yes = fYes.GetValue(popup) as Button;
                var no = fNo.GetValue(popup) as Button;
                var yes2 = fYes2 != null ? fYes2.GetValue(popup) as Button : null;
                Button press = null;
                if (Usable(yes)) press = yes;
                else if (cfgSingle.Value && (yes == null || !yes.gameObject.activeInHierarchy) && (yes2 == null || !yes2.gameObject.activeInHierarchy) && Usable(no)) press = no;
                if (press == null) return;
                press.onClick.Invoke();
                if (logs++ < 5) Logger.LogInfo("Enter pressed popup button: " + (press == yes ? "Yes" : "only button"));
            }
            catch (Exception e) { if (logs++ < 5) Logger.LogWarning("Enter Confirms skipped: " + e.Message); }
        }

        void PressNext()
        {
            if (mNext == null) return;
            var win = Resources.FindObjectsOfTypeAll<Game.UI.Windows.Windows.PlanMissionWindow>()
                .FirstOrDefault(w => w != null && w.gameObject.scene.IsValid() && w.gameObject.activeInHierarchy);
            if (win == null) return;
            var rt = mNext.Invoke(win, new object[] { true }) as RectTransform;
            var b = rt != null ? rt.GetComponent<Button>() : null;
            if (Usable(b))
            {
                b.onClick.Invoke();
                if (logs++ < 10) Logger.LogInfo("Enter pressed Next in mission planning");
                return;
            }
            // Last page: no Next, so press the schedule (OK) button instead.
            var tabs = fTabs != null ? fTabs.GetValue(win) as System.Collections.IEnumerable : null;
            if (tabs == null) return;
            foreach (var o in tabs)
            {
                var tab = o as Game.UI.Windows.Elements.PlanMissionElements.PMTabSchedule;
                if (tab == null || !tab.isActiveAndEnabled || !tab.gameObject.activeInHierarchy) continue;
                var ok = fSchedule != null ? fSchedule.GetValue(tab) as Button : null;
                if (!Usable(ok)) return;
                ok.onClick.Invoke();
                if (logs++ < 10) Logger.LogInfo("Enter pressed OK (schedule) in mission planning");
                return;
            }
        }

        static bool TypingInTextBox()
        {
            var es = EventSystem.current;
            var go = es != null ? es.currentSelectedGameObject : null;
            if (go == null) return false;
            var tmp = go.GetComponent<TMPro.TMP_InputField>();
            if (tmp != null && tmp.isFocused) return true;
            var ugui = go.GetComponent<InputField>();
            return ugui != null && ugui.isFocused;
        }
    }
}
