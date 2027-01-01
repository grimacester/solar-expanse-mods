// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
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
// 1.17.2: mirror and cannon rings alternate all the way round, also with an odd number of models (one open place instead of unequal rings).
// 1.17.1: Stripes is the default pattern.
// 1.17.0: the mirror sheets are set in a pattern (Woven, Stripes or Wave) instead of at random, the upright ones flash too with the Sun behind the camera, the film shows the planet in its own colours, half the red lamps at 30% of their light.
// 1.16.0: orbital mirrors have their own model, a tall frame of 288 mirror sheets that flash in the Sun (MirrorModel.cs). Cannons keep the old one.
// 1.19.4: after a load the notice about converted mirrors no longer comes back as "production stopped"; planet light no longer skips a body once.
// 1.19.3: cannons are drawn also where no mirror or shade is; each playthrough is converted on its own; new cannons at a world that is
// too cold count at once; the revert before unsubscribing finds every cannon (Convert.cs).
// 1.19.2: new icons for the mirror and the cannon, and the info window shows their new models (ModelView.cs).
// 1.19.1: solar cannons aim near the plane the planets move in; their panels reflect half as much again, their red lamps are dimmer and eight fewer.
// 1.19.0: only the fins of the barrel in use glow, the radiator ring on the back glows with them and both light up the back of the panels; brighter, more frequent thrusters;
//        rings are filled evenly without a gap; rings and shades no longer make a half turn twice a year; less work every two seconds with many models.
// 1.18.1: solar cannons have their own model too: a wedge of panels with a gun that aims, a beam, glowing fins and thrusters (SolarCannonModel.cs; [Model] NewCannonModel = false brings the old one back).
// 1.15.2: while no game is loaded, the planet light no longer searches the whole scene every frame, which slowed the loading screen.
// 1.15.1: the night glow is worked out in light, not in screen values, which drew small amounts too dark; mirrors aimed from another planet's
//        system light the day side, as in the climate (PlanetLight.cs).
// 1.15.0: mirrors sit half as far behind and their rings form a dome, outer rings nearer the body (MirrorBehind.cs). The night side is
//        lit in proportion to the light the mirrors really add (PlanetLight.cs).
// 1.14.0: mirrors are drawn behind the body, where gravity and sunlight would balance, at a distance shrunk like the game's moons, and
//        light the whole night side but a thin dark sliver from pole to pole (MirrorBehind.cs, PlanetLight.cs). Display only.
// 1.13.0: mirrors light the night side of worlds that need shades, the shades cancel their heat (EvenOut.cs, AutoShade.cs).
// 1.12.1: the revert switch clears full power ticks in every case; a ticked row without a target is no longer labelled Unassigned.
// 1.12.0: tidier tooltips (a header per world for cannons, colours), full power switch per cannon target (FullPower.cs, AutoShade.cs).
// 1.11.0: mirrors and Solar Cannons ease off too, one control with the shades, and the tooltips say how many are used and wasted (AutoShade.cs).
// 1.10.1: the mirror tooltip says a mirror can only light the body it orbits (with MirrorsStayHome on).
// 1.10.0: a world with more shades than it needs uses only as many as needed to hold the ideal temperature (AutoShade.cs).
// 1.9.1: orbital mirrors always light the body they orbit, no targeting button (MirrorLock.cs).
// 1.9.0: Solar Cannons without a target are "Unassigned" and heat nothing, instead of the body they orbit (CannonTargets.cs).
// 1.8.2: worlds 10% brighter overall (Earth 1.1x the game's look, setting EarthBrightness).
// 1.8.1: cannons brighten worlds less (a world lit by cannons looks like one that gets that much sunlight); city lights fade where
//        mirrors light the night side.
// 1.8.0: planets show how much light they get: darker far from the Sun, brighter with cannons, dimmer with shades, and mirrors
//        stretch the light into the night side (PlanetLight.cs). Display only.
// 1.7.1: Solar Cannons point their barrel away from the Sun (Cannon.BarrelAwayFromSun), and an odd number of cannons or mirrors
//        no longer overlaps where the ring closes (StationKeeping.cs).
// 1.7.0: mirrors aimed at other planets in an existing game become Solar Cannons once (Convert.cs); the Solar Cannon data ships in this mod's folder.
// 1.6.6: models no longer vanish when magnetic field lines are drawn at the body (StationKeeping.cs).
// 1.6.5: models no longer jump while a ship is dragged over the map (StationKeeping.cs).
// 1.6.4: less work per frame for the drawn models, and a log line when models jump (StationKeeping.cs, MoveWatch.cs).
// 1.6.3: cannon models are named as cannons (1.6.2 drew one, laid out and tilted as a mirror, and never the second).
// 1.6.2: readout = one row per aimed body (count + expected change only); cannons with no model get one drawn (StationKeeping).
// 1.6.1: cannon model copied before the save loads (1.6.0 only on tooltip: no cannons drawn); also spaceStationModuleType.
// 1.6.0: Solar Cannon (Teddit folder SolarCannon, facility build_terraform_solar_cannon): its own strength, a beam that does not
//        spread: strength = cannons x MirrorAreaKm2 x Cannon.Efficiency x (dT/dM)^2 / (pi R^2). The cannon gets the mirror's
//        model, sits flat to the Sun in its own ring outside the mirrors (Cannon.OrbitRadii, default 2.25 radii). Readout says "cannons".
// 1.5.0: mirror ring at 7.5 body radii (just outside Deimos at Mars); only as many rings as the mirrors need
//        (MirrorRings 0 = no limit), and the ring stagger centres on the rings in use, so a single ring sits on the terminator.
// 1.4.1: mirrors in up to 3 rings (Formation.MirrorRings), every shade drawn (Formation.MaxShadeModels 0).
// 1.4.0: Mirror Station Keeping merged in (StationKeeping.cs): one model per shade/mirror, held sunward / in a
//        terminator ring at true size. Its settings move into this config (copied once from its old file, which is
//        renamed .old). If the separate Mirror Station Keeping is still installed, it keeps doing that and this part stays off.
// 1.3.0: mirrors and shades twice the area (twice the strength): 950,000 / 956,000 km2.
// 1.2.1: published as "Realistic Mirrors and Shades" (plugin id and cfg file unchanged); Physics.Model default Realistic. Label is just "Temperature Change For <target>"; "5x, +6% sun  ~2°C" in the value column; the primary row is dropped when it has 0 mirrors and other targets have some.
// 1.2.0: realistic shades (fixed area out of the body's disc). 1.1.0: optional realistic mirror physics (cfg Physics.Model = Realistic, default Game): see class Physics.
using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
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
    [BepInPlugin("com.grimacester.solarexpanse.mirrorreadout", "Realistic Mirrors and Shades", "1.19.4")]
    [BepInDependency(OldStationKeeping, BepInDependency.DependencyFlags.SoftDependency)] // so it loads first when present
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> Model;
        internal static ConfigEntry<double> AreaKm2, ShadeAreaKm2, CannonEfficiency;
        internal static ConfigEntry<float> CannonOrbitRadii;
        internal static ConfigEntry<bool> CannonBarrelAway;
        internal const string CannonId = "build_terraform_solar_cannon", MirrorId = "build_terraform_space_mirror";
        internal static bool IsCannon(FacilityBaseDescriptor d) { return d != null && d.ID == CannonId; }
        bool placing;
        void Update() { if (placing) { MirrorStationKeeping.MoveWatch.Tick(); MirrorStationKeeping.ExtraModelsPatch.Tick(); } PlanetLight.Tick(); MirrorConvert.Tick(); }
        const string OldStationKeeping = "com.grimacester.solarexpanse.mirrorstationkeeping";
        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Model = Config.Bind("Physics", "Model", "Realistic",
                "How strongly a mirror heats its target. Game = the game's own rule (a share of the target's sunlight, " +
                "stronger the closer the mirror is to the Sun). Realistic = each mirror has a fixed area; the power it " +
                "reflects spreads at the Sun's apparent width, the part that hits the target is shared over the target's " +
                "disc. Mirrors near their target deliver all their power (small bodies warm more); far mirrors (Mercury " +
                "aimed at Jupiter's moons) deliver almost nothing.");
            AreaKm2 = Config.Bind("Physics", "MirrorAreaKm2", 950000.0,
                "Realistic model: reflecting area of one mirror, km2. 950000 (~1100 km across) makes one mirror orbiting " +
                "Europa give +12% sunlight, twice what one Mercury mirror gives Europa in the game's model (1.2: 475000).");
            ShadeAreaKm2 = Config.Bind("Physics", "ShadeAreaKm2", 956000.0,
                "Realistic model: blocking area of one shade, km2 (956000 = a 978 km square; 1.2: 478000). Each working shade blocks this " +
                "area out of its body's sunlit disc (pi R^2), so small bodies need fewer shades. Game rule: a flat 0.6% each.");
            CannonEfficiency = Config.Bind("Cannon", "Efficiency", 0.1935,
                "Solar Cannon (Realistic model): share of the sunlight falling on its collector (MirrorAreaKm2) that arrives at the target as heat. " +
                "The beam does not spread, so every target gets all of it. 0.1935 = about 3x one mirror at Mars when built at Mercury (0.387 AU); built farther from the Sun it sends less.");
            CannonOrbitRadii = Config.Bind("Cannon", "OrbitRadii", 2.25f,
                "Solar Cannon ring distance from the body's centre, in body radii (display only). If the body's mirror rings reach farther, the cannons sit just outside them.");
            CannonBarrelAway = Config.Bind("Cannon", "BarrelAwayFromSun", true,
                "Solar Cannon models: the barrel end points away from the Sun (display only). Off = toward the Sun.");
            MirrorConvert.Bind(Config);
            var h = new Harmony("com.grimacester.solarexpanse.mirrorreadout");
            int ok = 0;
            try
            {
                h.Patch(AccessTools.Method(typeof(ObjectInfo), "CreateObjectOnOrbit"), prefix: new HarmonyMethod(typeof(CannonModel), "Prefix"));
                // 1.6.1: copy the model before the game loads the save (1.6.0 copied it only when a tooltip was opened,
                // after the load had already skipped the cannon: Mercury showed no cannons)
                foreach (var m in typeof(ObjectInfoData).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    if (m.Name == "OnLoad" || m.Name == "OnAfterLoad" || m.Name == "Create3dModelIfNeed" || m.Name == "AddFacility")
                        h.Patch(m, prefix: new HarmonyMethod(typeof(CannonModel), "Early"), postfix: new HarmonyMethod(typeof(MirrorStationKeeping.ExtraModelsPatch), "Track"));
                ok++;
            }
            catch (Exception e) { Log.LogError("CreateObjectOnOrbit hook failed: " + e.Message); }
            try
            {
                var m = AccessTools.Method(typeof(FacilityBaseDescriptor), "GetFacilityStats");
                h.Patch(m, postfix: new HarmonyMethod(typeof(StatsPatch), "Postfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("GetFacilityStats hook failed: " + e.Message); }
            try
            {
                var m = AccessTools.Method(typeof(SpaceMirrorOrShadeFacility), "GetFinalStrengthForObject");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Physics), "Prefix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("GetFinalStrengthForObject hook failed: " + e.Message); }
            Log.LogInfo("Realistic Mirrors and Shades (Mirror Readout) 1.19.4: " + ok + "/3 hooks, unassigned cannons " + CannonTargets.Init(h) + "/" + CannonTargets.Hooks + ", icons and info window " + ModelView.Init(h) + "/" + ModelView.Hooks + ", mirror lock " + MirrorLock.Init(Config, h) + "/" + MirrorLock.Hooks + ", light control " + (AutoShade.Init(Config, h) ? "1/1" : "0/1") + ", full power " + FullPower.Init(h) + "/2" + ", grouped rows " + StatBlocks.Init(h) + "/1" + ", mirror and shade text " + EvenOut.Init(Config, h) + "/1" + "; solar cannon efficiency " + CannonEfficiency.Value.ToString("0.####", CultureInfo.InvariantCulture) + "; mirror model " + Model.Value +
                (Physics.Realistic ? ", " + AreaKm2.Value.ToString("N0", CultureInfo.InvariantCulture) + " km2 per mirror, " + ShadeAreaKm2.Value.ToString("N0", CultureInfo.InvariantCulture) + " km2 per shade" : ""));

            PlanetLight.Init(Config, Log);

            if (BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(OldStationKeeping))
            {
                Log.LogWarning("The separate Mirror Station Keeping mod is installed; it keeps placing shades and mirrors and this copy of station keeping stays off. It is part of this mod now: remove or unsubscribe it.");
                return;
            }
            try { MirrorStationKeeping.Plugin.Init(Config, Log); MigrateOldConfig(); placing = true; }
            catch (Exception e) { Log.LogError("Station keeping failed to start: " + e); }
        }

        // Copy the old Mirror Station Keeping settings into this config once, then rename its file to .old.
        void MigrateOldConfig()
        {
            string old = System.IO.Path.Combine(Paths.ConfigPath, OldStationKeeping + ".cfg");
            if (!System.IO.File.Exists(old)) return;
            string section = ""; int n = 0;
            foreach (var raw in System.IO.File.ReadAllLines(old))
            {
                string line = raw.Trim();
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var def = new ConfigDefinition(section, line.Substring(0, eq).Trim());
                if (!Config.ContainsKey(def)) continue;
                Config[def].SetSerializedValue(line.Substring(eq + 1).Trim());
                n++;
            }
            Config.Save();
            string moved = old + ".old";
            if (System.IO.File.Exists(moved)) moved = old + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".old";
            System.IO.File.Move(old, moved);
            Log.LogInfo("Station keeping: " + n + " settings copied from " + System.IO.Path.GetFileName(old) + " (renamed " + System.IO.Path.GetFileName(moved) + ")");
        }
    }

    // Realistic mirror strength. The game multiplies the target's sunlight by (1 + strength), so strength =
    // extra average flux / target's own flux = captured power / (pi R^2 x S_target).
    // Captured power = A x S_mirror x capture; the beam's half-angle is the Sun's angular radius at the mirror
    // (R_sun / dM), so at separation s its spot radius is R_sun x s / dM and capture = min(1, (R / spot)^2).
    // Separation: mirror and target in the same planet system (orbiting the target, its planet or a sibling
    // moon) count as near (capture 1). Otherwise s = |dT - dM| (closest approach of the two orbits, best case).
    static class Physics
    {
        const double SunRadiusKm = 696000, AuKm = 1.495978707e8;
        internal static bool Realistic { get { return string.Equals(Plugin.Model.Value, "Realistic", StringComparison.OrdinalIgnoreCase); } }
        static int warned;

        internal static bool Prefix(SpaceMirrorOrShadeFacility __instance, ObjectInfo __0, ref double? __result)
        {
            MirrorConvert.Check(__instance);   // 1.7.0: converts only with Realistic; the revert switch works with either model
            if (__0 == null || __instance.facilityDescriptor == null || (!Realistic && __instance.IsMirror())) return true;
            try
            {
                if (__instance.facilityDescriptor.specialAbilityParameter < 0)
                {
                    // shade: blocks its area out of the body's sunlit disc (it sits between the body and the Sun)
                    // 1.10.0: only as many as the world needs (AutoShade.Ease, after this)
                    __result = AutoShade.ShadeStrength(__instance, __0);
                    return false;
                }
                SpaceMirrorOrShadeFacility.MirrorTargetInfo t = null;
                foreach (var x in __instance.Targets) { if (x != null && (ObjectInfo)x.target == __0) { t = x; break; } }
                if (t == null && Plugin.IsCannon(__instance.facilityDescriptor)) { __result = 0; return false; }   // 1.9.0: no longer aimed here
                if (t == null) return true; // let the game log its own error
                ObjectInfo at = __instance.ObjectInfoData != null ? __instance.ObjectInfoData.ObjectInfo : null;
                if (at == null) return true;
                __result = Plugin.IsCannon(__instance.facilityDescriptor) ? CannonStrength(at, __0, t.allocatedCount) : Strength(at, __0, t.allocatedCount);
                return false;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Realistic mirror strength skipped: " + e.Message); return true; }
        }

        internal static double Strength(ObjectInfo mirrorAt, ObjectInfo target, long mirrors)
        {
            if (mirrors <= 0) return 0;
            double dM = mirrorAt.DistanceToSunInAU, dT = target.DistanceToSunInAU;
            double rKm = target.Radius / 1000.0;
            if (dM <= 0 || dT <= 0 || rKm <= 0) return 0;
            double capture = 1;
            if (Root(mirrorAt) != Root(target))
            {
                double sKm = Math.Max(Math.Abs(dT - dM), 0.001) * AuKm;
                double spotKm = SunRadiusKm * sKm / (dM * AuKm);
                if (spotKm > rKm) capture = (rKm / spotKm) * (rKm / spotKm);
            }
            return mirrors * Plugin.AreaKm2.Value * (dT / dM) * (dT / dM) * capture / (Math.PI * rKm * rKm);
        }

        // Solar Cannon: collector area x sunlight at the cannon x efficiency, all of it delivered (the beam does not spread),
        // over the target's disc and its own sunlight.
        internal static double CannonStrength(ObjectInfo at, ObjectInfo target, long cannons)
        {
            if (cannons <= 0) return 0;
            double dM = at.DistanceToSunInAU, dT = target.DistanceToSunInAU, rKm = target.Radius / 1000.0;
            if (dM <= 0 || dT <= 0 || rKm <= 0) return 0;
            return cannons * Plugin.AreaKm2.Value * Math.Max(0, Plugin.CannonEfficiency.Value) * (dT / dM) * (dT / dM) / (Math.PI * rKm * rKm);
        }

        // the planet (or dwarf planet, asteroid...) whose system an object belongs to: skip orbits and moons
        internal static ObjectInfo Root(ObjectInfo o)
        {
            for (int i = 0; i < 10 && o != null; i++)
            {
                int type = (int)o.objectTypes;
                if (type != 4 && type != 1) return o; // 4 Orbit, 1 Moons
                if (o.ParentObjectInfo == null) return o;
                o = o.ParentObjectInfo;
            }
            return o;
        }
    }

    static class StatsPatch
    {
        const string Key = "Game.UI.Windows.FacilityInfoWindow.ShadeOrMirrorTemperatureChange";
        static int warned;
        static readonly HashSet<string> logged = new HashSet<string>();
        // tooltips rebuild every frame; keep each result for a second
        static readonly Dictionary<string, KeyValuePair<float, double>> cache = new Dictionary<string, KeyValuePair<float, double>>();

        internal static void Postfix(FacilityBaseDescriptor __instance, ObjectInfo __1, Facility __2, bool __3, List<ValueTuple<string, string>> __result)
        {
            if (Plugin.IsCannon(__instance)) CannonModel.Ensure(__instance);
            // 1.10.1: mirrors that stay home say so
            if (__result != null && __instance != null && __instance.ID == Plugin.MirrorId && MirrorLock.On && !__result.Exists(x => x.Item1 == MirrorLock.AimLabel)) __result.Add((MirrorLock.AimLabel, MirrorLock.AimText));
            var f = __2 as SpaceMirrorOrShadeFacility;
            // 1.9.0: a cannon not built yet starts unassigned, so the game's "warms the body it would orbit" row does not apply
            if (f == null && __result != null && Plugin.IsCannon(__instance)) __result.RemoveAll(r => r.Item1 == Key);
            if (f == null && __2 == null && __result != null && __result.Exists(r => r.Item1 == Key)) __result.AddRange(AutoShade.BuildRows(__instance, __1));
            if (f == null || __result == null) return;
            try
            {
                if (!f.IsMirror())
                {
                    int at = __result.FindIndex(r => r.Item1 == Key);
                    if (f.Targets != null && f.Targets.Count > 0 && f.Targets[0] != null) __result.InsertRange(at < 0 ? __result.Count : at + 1, AutoShade.Rows(f, f.Targets[0].target, __3));
                    return;
                }
                var targets = f.Targets;
                if (targets == null || targets.Count == 0) return;
                int row = __result.FindIndex(r => r.Item1 == Key);
                bool cannon = Plugin.IsCannon(f.facilityDescriptor);
                if (row < 0 && !cannon) return;   // the game writes no row when the default row has no target (unassigned cannons)
                // 1.6.2: one row per body that has units aimed at it, "Temp. change for Titan (2 cannons)" and the
                // expected change only; the sunlight share went to the log. The game's own row (first target only) is replaced.
                var rows = new List<ValueTuple<string, string>>();
                var seen = new HashSet<ObjectInfo>();
                foreach (var t in targets)
                {
                    if (t == null || t.allocatedCount <= 0) continue;
                    ObjectInfo oi = t.target;
                    if (oi == null || !seen.Add(oi)) continue;
                    if (cannon && !__3) { rows.Add(AutoShade.CannonHover(oi, t.allocatedCount)); continue; }   // 1.12.0: details only in the full window
                    double strength = f.GetFinalStrengthForObject(oi) ?? 0;
                    double delta = Delta(f, t, oi);
                    if (cannon) rows.AddRange(AutoShade.CannonBlock(oi, t.allocatedCount, Value(delta)));
                    else
                    {
                        rows.Add((Label(oi, t.allocatedCount, cannon), Value(delta)));
                        rows.AddRange(AutoShade.Rows(f, oi, __3));   // 1.11.0: how many of them it uses
                    }
                    Report(f, oi, t.allocatedCount, strength, delta);
                }
                long idle = CannonTargets.Unassigned(f);
                if (idle > 0) rows.Add((CannonTargets.Text, "<color=white>" + idle + "</color> " + (idle == 1 ? "cannon" : "cannons")));
                if (rows.Count == 0) return;   // nothing aimed: keep the game's row
                if (row >= 0) __result.RemoveAt(row); else row = __result.Count;
                __result.InsertRange(row, rows);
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

        static string Label(ObjectInfo oi, long units, bool cannon)
        {
            string name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase((oi.ObjectName ?? "?").ToLowerInvariant());
            string what = cannon ? (units == 1 ? "cannon" : "cannons") : (units == 1 ? "mirror" : "mirrors");
            return "Temp. change for " + name + " (" + units + " " + what + ")";
        }

        // 1.2.1: mirror count and sunlight go in the value column; in the label they ran over the number
        static string Sun(long mirrors, double strength, bool cannon = false)
        {
            double pc = strength * 100;
            string pct = pc >= 10 ? pc.ToString("0", CultureInfo.InvariantCulture) : pc.ToString("0.#", CultureInfo.InvariantCulture);
            return cannon ? mirrors + (mirrors == 1 ? " cannon, +" : " cannons, +") + pct + "% sun  " : mirrors + "x, +" + pct + "% sun  ";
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
                    (Plugin.IsCannon(f.facilityDescriptor) ? "Solar cannon" : "Mirror") + " at {0} ({1:0.###} AU) -> {2} ({3:0.###} AU{4}): {5} units, +{6:0.##}% sunlight, {7:+0.##;-0.##;0} C; p={8}, k={9}, iterations={10}, model {11}, target radius {12:0} km",
                    at != null ? at.ObjectName : "?", at != null ? at.DistanceToSunInAU : 0f,
                    oi.ObjectName, oi.DistanceToSunInAU,
                    parent != null ? ", parent " + parent.ObjectName + " " + parent.DistanceToSunInAU.ToString("0.###", CultureInfo.InvariantCulture) + " AU" : "",
                    mirrors, strength * 100, delta, f.facilityDescriptor.specialAbilityParameter,
                    tc.Habitability.temperature.strengthParameterFromDistanceToTarget,
                    tc.Habitability.mirrorsAndShadesInfluenceEstimationIterationsCount, Plugin.Model.Value, oi.Radius / 1000.0));
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Mirror report skipped: " + e.Message); }
        }
    }
}

namespace MirrorReadout
{
    // The Solar Cannon is a new Teddit facility with no model of its own: before the game draws it, give it the mirror's
    // models and their scale settings (every Unity object field the cannon lacks, and the scalePrefab* fields).
    static class CannonModel
    {
        static bool done;
        internal static void Prefix(object __0) { if (!done && __0 is FacilityBaseDescriptor d && Plugin.IsCannon(d)) Ensure(d); }
        static float lookAt = -99f;
        internal static void Early()
        {
            if (done || Time.realtimeSinceStartup - lookAt < 0.5f) return;
            lookAt = Time.realtimeSinceStartup;
            foreach (var d in Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>()) if (d != null && Plugin.IsCannon(d)) { Ensure(d); return; }
        }
        internal static void Ensure(FacilityBaseDescriptor cannon)
        {
            if (done || cannon == null) return;
            done = true;
            try
            {
                FacilityBaseDescriptor mirror = null;
                foreach (var d in Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>()) if (d != null && d.ID == Plugin.MirrorId) { mirror = d; break; }
                if (mirror == null) { Plugin.Log.LogWarning("Solar cannon: mirror descriptor not found, no model"); return; }
                int n = 0; var names = new List<string>();
                for (var t = cannon.GetType(); t != null && t != typeof(ScriptableObject) && t != typeof(object); t = t.BaseType)
                    foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        if (!f.DeclaringType.IsAssignableFrom(mirror.GetType())) continue;
                        bool unity = typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType);
                        bool scale = f.Name.IndexOf("scalePrefab", StringComparison.OrdinalIgnoreCase) >= 0
                                  || f.Name == "spaceStationModuleType" || f.Name.IndexOf("DistanceOnOrbit", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!unity && !scale) continue;
                        if (f.Name.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0 || f.Name.IndexOf("sprite", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        var mine = f.GetValue(cannon); var theirs = f.GetValue(mirror);
                        if (theirs == null) continue;
                        if (unity && (mine as UnityEngine.Object) != null) continue;
                        if (!unity && Equals(mine, theirs)) continue;
                        f.SetValue(cannon, theirs); n++; names.Add(f.Name);
                    }
                Plugin.Log.LogInfo("Solar cannon: copied " + n + " model fields from the mirror (" + string.Join(", ", names.ToArray()) + ")");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Solar cannon model copy failed: " + e.Message); }
        }
    }
}
