// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Magnetosphere Layer Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: switching on the Magnetospheres map layer shows nothing; a body's field only appears after hovering its
// magnetic field value, and then stays. The game switches the fields through a list of LayerMarkers that
// LabelsManager.MakeReference collects once, at start, from the objects active at that moment. Fields that are not in
// that list never react to the button.
// Fix: when the layer is switched, every body's field is set to match, whether or not it is in the game's list.
// Bodies the game is not drawing (fast orbits at high speed) stay hidden, as in ObjectInfo.ShowHideMagneticField.
// The log says how many fields the game's own list held and what they looked like when the list was made.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using Game.Info;
using HarmonyLib;
using Manager;
using UnityEngine;

namespace MagnetosphereLayerFix
{
    [BepInPlugin("com.grimacester.solarexpanse.magnetospherelayerfix", "Magnetosphere Layer Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.magnetospherelayerfix";
        const LabelsManager.ELayerLabel Layer = LabelsManager.ELayerLabel.Magnetospheres;
        static ManualLogSource Log;
        static bool started, failed;
        static int last = -1;          // -1 not applied yet, 0 off, 1 on
        static float checkAt = -1f;    // when to look again whether the fields stayed as set
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("Fix", "SwitchAllFields", true,
                "The Magnetospheres map layer shows and hides the magnetic field of every body.").Value)
            { Log.LogInfo("Magnetosphere Layer Fix 1.0.0 disabled in config"); return; }
            try
            {
                var h = new Harmony(HarmonyId);
                h.Patch(AccessTools.Method(typeof(LabelsManager), "MakeReference"), postfix: new HarmonyMethod(typeof(Plugin), nameof(ListMade)));
                h.Patch(AccessTools.Method(typeof(LabelsManager), "LateUpdate"), postfix: new HarmonyMethod(typeof(Plugin), nameof(LateUpdatePost)));
                Log.LogInfo("Magnetosphere Layer Fix 1.0.0 active: 2/2 hooks");
            }
            catch (Exception e) { Log.LogError("Magnetosphere Layer Fix hook failed: " + e.Message); }
        }

        static void Say(string s) { if (logs++ < 40) Log.LogInfo(s); }

        static List<MagneticField> Listed(LabelsManager lm)
        {
            var r = new List<MagneticField>();
            var d = Traverse.Create(lm).Field("layersObjects").GetValue() as IDictionary;
            var l = d != null && d.Contains(Layer) ? d[Layer] as IList : null;
            if (l != null) foreach (var o in l) { var m = o as LayerMarker; var f = m != null ? m.GetComponent<MagneticField>() : null; if (f != null) r.Add(f); }
            return r;
        }

        // The game has just collected its list: note which fields it missed and why.
        static void ListMade(LabelsManager __instance)
        {
            last = -1; checkAt = -1f;   // a new scene
            try
            {
                var listed = new HashSet<MagneticField>(Listed(__instance));
                var all = Resources.FindObjectsOfTypeAll<MagneticField>().Where(f => f != null && f.gameObject.scene.IsValid()).ToList();
                var missed = all.Where(f => !listed.Contains(f)).ToList();
                Say("Game's layer list made: " + listed.Count + " of " + all.Count + " magnetic fields in it" + (missed.Count == 0 ? "" : "; missed: "
                    + string.Join(", ", missed.Take(6).Select(Why)) + (missed.Count > 6 ? " ..." : "")));
            }
            catch (Exception e) { Say("Could not read the game's layer list: " + e.Message); }
        }

        static string Why(MagneticField f)
        {
            string s = Body(f) + " (" + (f.GetComponent<LayerMarker>() == null ? "no marker, " : "");
            if (!f.gameObject.activeSelf) return s + "switched off)";
            for (var t = f.transform.parent; t != null; t = t.parent) if (!t.gameObject.activeSelf) return s + "parent '" + t.name + "' switched off)";
            return s + "active)";
        }

        static string Body(MagneticField f) { var o = f.GetComponentInParent<ObjectInfo>(true); return o != null ? o.name : f.name; }

        static void LateUpdatePost(LabelsManager __instance)
        {
            if (failed) return;
            try
            {
                int on = (__instance.LayerLabel & Layer) == Layer ? 1 : 0;
                if (on != last)
                {
                    if (MonoBehaviourSingleton<CameraControl.MyCameraController>.InstanceIsNull || MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull) return;   // the game waits for its camera too
                    bool first = last < 0;
                    last = on;
                    int have = 0, changed = 0, notDrawn = 0;
                    foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
                    {
                        if (o == null || o.magneticField == null) continue;
                        have++;
                        bool drawn = o.viewRener == null || o.viewRener.enabled;
                        if (!drawn) notDrawn++;
                        bool want = on == 1 && drawn;
                        if (o.magneticField.gameObject.activeSelf == want) continue;
                        o.magneticField.gameObject.SetActive(want); changed++;
                    }
                    if (!first || on == 1 || changed > 0)
                        Say("Layer " + (on == 1 ? "on" : "off") + ": " + have + " fields, " + Listed(__instance).Count + " in the game's list, " + changed + " had to be switched by this fix, " + notDrawn + " bodies not drawn");
                    checkAt = on == 1 ? Time.unscaledTime + 2f : -1f;
                }
                else if (checkAt >= 0f && Time.unscaledTime >= checkAt)
                {
                    checkAt = -1f;
                    int act = 0, lines = 0;
                    foreach (var o in MonoBehaviourSingleton<ObjectInfoManager>.Instance.allObjectInfos)
                    {
                        if (o == null || o.magneticField == null || !o.magneticField.gameObject.activeInHierarchy) continue;
                        act++;
                        if (o.magneticField.GetComponentsInChildren<Renderer>(false).Any(r => r.enabled)) lines++;
                    }
                    Say("2 s later: " + act + " fields still on, " + lines + " with lines to draw");
                }
            }
            catch (Exception e) { failed = true; Log.LogWarning("Magnetosphere Layer Fix stopped: " + e); }
        }
    }
}
