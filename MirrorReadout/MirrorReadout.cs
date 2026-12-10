// Mirror Readout
// The orbital mirror tooltip and Facility Info panel show one line, "Temperature Change For Primary Body".
// The game works it out for the first row of the mirror's target list only (the default row, which often
// has 0 mirrors), so mirrors aimed elsewhere read ~0°C. This adds one line per other aimed target that has
// mirrors on it, e.g. "Temperature Change For Europa (4 mirrors, +25% sunlight)  ~5°C". The primary line stays.
// The number is computed the way the game computes the primary line (FacilityBaseDescriptor::GetFacilityStats):
// the target's temperature with and without this facility's mirrors, after
// HabitabilityClass::mirrorsAndShadesInfluenceEstimationIterationsCount passes of
// HabitabilityParametersNew::UpdateTemperature on a copy of the target's parameters. "Without" is done by
// setting this target's allocatedCount to 0 for the calculation, then putting it back.
using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Data.ScriptableObject;
using Data.ScriptableObject.Terraformation;
using Manager;
using UnityEngine;

namespace MirrorReadout
{
    [BepInPlugin("com.grimacester.solarexpanse.mirrorreadout", "Mirror Readout", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        void Awake()
        {
            Log = Logger;
            var h = new Harmony("com.grimacester.solarexpanse.mirrorreadout");
            int ok = 0;
            try
            {
                var m = AccessTools.Method(typeof(FacilityBaseDescriptor), "GetFacilityStats");
                h.Patch(m, postfix: new HarmonyMethod(typeof(StatsPatch), "Postfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("GetFacilityStats hook failed: " + e.Message); }
            Log.LogInfo("Mirror Readout 1.0.0: " + ok + "/1 hooks");
        }
    }

    static class StatsPatch
    {
        const string Key = "Game.UI.Windows.FacilityInfoWindow.ShadeOrMirrorTemperatureChange";
        static int warned;
        static readonly HashSet<string> logged = new HashSet<string>();
        // tooltips rebuild every frame; keep each result for a second
        static readonly Dictionary<string, KeyValuePair<float, double>> cache = new Dictionary<string, KeyValuePair<float, double>>();

        internal static void Postfix(Facility __2, List<ValueTuple<string, string>> __result)
        {
            var f = __2 as SpaceMirrorOrShadeFacility;
            if (f == null || __result == null) return;
            try
            {
                if (!f.IsMirror()) return;
                var targets = f.Targets;
                if (targets == null || targets.Count < 2) return;
                int row = __result.FindIndex(r => r.Item1 == Key);
                if (row < 0) return;
                ObjectInfo first = targets[0].target;
                var extra = new List<ValueTuple<string, string>>();
                for (int i = 1; i < targets.Count; i++)
                {
                    var t = targets[i];
                    if (t == null || t.allocatedCount <= 0) continue;
                    ObjectInfo oi = t.target;
                    if (oi == null || oi == first) continue;
                    double strength = f.GetFinalStrengthForObject(oi) ?? 0;
                    double delta = Delta(f, t, oi);
                    extra.Add((Label(oi, t.allocatedCount, strength), Value(delta)));
                    Report(f, oi, t.allocatedCount, strength, delta);
                }
                if (extra.Count > 0) __result.InsertRange(row + 1, extra);
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Mirror readout skipped: " + e); }
        }

        static double Delta(SpaceMirrorOrShadeFacility f, SpaceMirrorOrShadeFacility.MirrorTargetInfo t, ObjectInfo oi)
        {
            string ck = f.GetHashCode() + "|" + oi.id + "|" + t.allocatedCount + "|" + f.Enabled;
            KeyValuePair<float, double> hit;
            if (cache.TryGetValue(ck, out hit) && Time.unscaledTime - hit.Key < 1f) return hit.Value;
            double with = Temperature(oi);
            long saved = t.allocatedCount;
            double without;
            try { t.allocatedCount = 0; without = Temperature(oi); }
            finally { t.allocatedCount = saved; }
            double d = with - without;
            if (cache.Count > 200) cache.Clear();
            cache[ck] = new KeyValuePair<float, double>(Time.unscaledTime, d);
            return d;
        }

        static double Temperature(ObjectInfo oi)
        {
            var tc = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.TerraformationConfig;
            var hp = new TerraformationConfig.HabitabilityParametersNew(oi.HabitabilityParameters);
            int n = Math.Max(1, tc.Habitability.mirrorsAndShadesInfluenceEstimationIterationsCount);
            for (int i = 0; i < n; i++) hp.UpdateTemperature(oi);
            return hp.temperature;
        }

        static string Label(ObjectInfo oi, long mirrors, double strength)
        {
            string name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase((oi.ObjectName ?? "?").ToLowerInvariant());
            string text = Language.LEManager.Get(Key, null);
            if (string.IsNullOrEmpty(text) || text == Key) text = "Temperature Change For Primary Body";
            int p = text.IndexOf("Primary Body", StringComparison.OrdinalIgnoreCase);
            text = p >= 0 ? text.Substring(0, p) + name + text.Substring(p + "Primary Body".Length) : text + ": " + name;
            double pc = strength * 100;
            string pct = pc >= 10 ? pc.ToString("0", CultureInfo.InvariantCulture) : pc.ToString("0.#", CultureInfo.InvariantCulture);
            return text + " (" + mirrors + (mirrors == 1 ? " mirror" : " mirrors") + ", +" + pct + "% sunlight)";
        }

        static string Value(double delta)
        {
            try
            {
                string fmt = Language.LEManager.Get("UI.TemperatureFormat", null);
                return "~" + Extensions.MyExtensions.ToPostfixString(delta, fmt, false, false, 0, "<color=white>{0}</color>");
            }
            catch { return "~<color=white>" + delta.ToString("0.#") + "</color><color=#707070>°C</color>"; }
        }

        // one log line per mirror body + target + count, with the inputs of GetFinalStrengthForObject
        static void Report(SpaceMirrorOrShadeFacility f, ObjectInfo oi, long mirrors, double strength, double delta)
        {
            try
            {
                ObjectInfo at = f.ObjectInfoData != null ? f.ObjectInfoData.ObjectInfo : null;
                string k = (at != null ? at.id.ToString() : "?") + ">" + oi.id + "x" + mirrors;
                if (logged.Count > 100 || !logged.Add(k)) return;
                var tc = SerializedMonoBehaviourSingleton<AllScriptableObjectManager>.Instance.TerraformationConfig;
                ObjectInfo parent = oi.ParentObjectInfo;
                Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "Mirror at {0} ({1:0.###} AU) -> {2} ({3:0.###} AU{4}): {5} mirrors, +{6:0.##}% sunlight, {7:+0.##;-0.##;0} C; p={8}, k={9}, iterations={10}",
                    at != null ? at.ObjectName : "?", at != null ? at.DistanceToSunInAU : 0f,
                    oi.ObjectName, oi.DistanceToSunInAU,
                    parent != null ? ", parent " + parent.ObjectName + " " + parent.DistanceToSunInAU.ToString("0.###", CultureInfo.InvariantCulture) + " AU" : "",
                    mirrors, strength * 100, delta, f.facilityDescriptor.specialAbilityParameter,
                    tc.Habitability.temperature.strengthParameterFromDistanceToTarget,
                    tc.Habitability.mirrorsAndShadesInfluenceEstimationIterationsCount));
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Mirror report skipped: " + e.Message); }
        }
    }
}
