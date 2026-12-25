// Load Climate Fix 1.1.0 (moved here from Realistic Climate 1.18.2, so the Bug Fixes bundle has it too)
// The game skips the whole climate step for worlds under gravityLowerThreshold (0.08 m/s2: Mimas, Phobos, Deimos, Hyperion,
// Puck, Nereid, every asteroid). Their temperature keeps the placeholder it was made with, 0 C for the moons and -130 C for
// asteroids, with no day/night swing. Here they get the temperature every other world gets: the game's own
// UpdateTemperature and UpdateTemperatureSwings (Realistic Climate's changes to them, mirrors and shades included), run on a copy.
// The result goes into the world's own final parameters only: most asteroids share one base parameter object.
// Nothing else changes: no air, no freezing or melting, gravity and radiation stay the game's.
using System;
using System.Runtime.CompilerServices;
using System.Globalization;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Data;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using Manager;
using ScriptableObjectScripts;
using HP = Data.ScriptableObject.Terraformation.TerraformationConfig.HabitabilityParametersNew;

namespace LoadClimateFix
{
    static class SmallWorlds
    {
        sealed class Tiny { public float d, until = -1; public double lum, T, swing; public bool logged; }
        static readonly ConditionalWeakTable<ObjectInfo, Tiny> tiny = new ConditionalWeakTable<ObjectInfo, Tiny>();
        static AccessTools.FieldRef<ObjectInfo, HP> finalHp;
        static AccessTools.FieldRef<ObjectInfo, float?> rotPeriod;
        static Action<HP, ObjectInfo> swings;
        static int errors;
        static ManualLogSource Log;
        static ConfigEntry<bool> on;

        internal static bool Patch(Harmony h, ManualLogSource log, ConfigEntry<bool> enabled)
        {
            Log = log; on = enabled;
            try
            {
                finalHp = AccessTools.FieldRefAccess<ObjectInfo, HP>("finalHabitabilityParameters");
                rotPeriod = AccessTools.FieldRefAccess<ObjectInfo, float?>("rotationPeriod");
                swings = AccessTools.MethodDelegate<Action<HP, ObjectInfo>>(AccessTools.Method(typeof(HP), "UpdateTemperatureSwings"));
                h.Patch(AccessTools.Method(typeof(ObjectInfo), "SumUpHabitabilityParameters"), postfix: new HarmonyMethod(typeof(SmallWorlds), nameof(Postfix)));
                return true;
            }
            catch (Exception e) { Log.LogError("Small world temperature hook failed: " + e); return false; }
        }

        public static void Postfix(ObjectInfo __instance)
        {
            var o = __instance;
            try
            {
                if (!on.Value || o == null || !IsWorld(o)) return;
                HP b = o.baseHabitabilityParameters, f = finalHp(o);
                var cfg = AllScriptableObjectManager.Instance.TerraformationConfig;
                if (b == null || f == null || ReferenceEquals(b, f) || !(b.gravity > 0) || b.gravity >= cfg.Habitability.gravityLowerThreshold) return;
                if (!(o.Mass > 0) || !(o.Radius > 0)) return;
                var sun = ObjectInfoManager.Instance.mainObjectInfoSun;
                if (sun == null || sun.StarType == null || ReferenceEquals(sun, o)) return; // still loading

                float d = o.DistanceToSunInAU;
                double lum = sun.StarType.luminosity;
                var t = tiny.GetOrCreateValue(o);
                var targets = o.SpaceMirrorsAndShadesTargetingThisObject;
                bool lit = targets != null && targets.Count > 0;
                // An airless rock's temperature only moves with its orbit, the star and its mirrors: hundreds of asteroids are
                // redone only every 5 to 15 minutes, not all in the same month (a changed setting of a climate mod gets through).
                float now = UnityEngine.Time.realtimeSinceStartup;
                bool keep = now < t.until && t.d == d && t.lum == lum && !lit && o.objectTypes == EObjectTypes.Asteroid;
                double mirrors = 0, shades = 0;
                if (!keep)
                {
                    // without a rotation the game warns once per asteroid and then uses 1 day; go straight to the 1 day
                    if (!rotPeriod(o).HasValue && o.GetComponent<PlanetsScripts.RotateObject>() == null) rotPeriod(o) = 1f;
                    var c = new HP(b);
                    c.pressure = 0; c.temperature = 0; c.temperatureSwings = 0; c.mirrorsStrength = 0; c.shadesStrength = 0;
                    c.temperatureWithAtmosphereOld = null;
                    c.UpdateTemperature(o);
                    if (!Good(c.temperature) || c.temperature <= cfg.Habitability.temperature.minKelwin) return;
                    c.totalHeatCapacity = c.prevTotalHeatCapacity = c.heatCapacityRock; // bare rock: no sea, no air
                    if (c.heatCapacityRock > 0) swings(c, o);
                    t.T = c.temperature; t.swing = Good(c.temperatureSwings) ? c.temperatureSwings : 0;
                    mirrors = c.mirrorsStrength; shades = c.shadesStrength;
                    t.d = d; t.lum = lum; t.until = lit ? -1 : now + 300 + (o.id & 63) * 10;
                }
                double was = b.temperature;
                f.temperature += t.T - was; // what buildings add stays
                f.temperatureSwings = t.swing;
                f.mirrorsStrength = mirrors; f.shadesStrength = shades;
                if (!t.logged && o.objectTypes != EObjectTypes.Asteroid)
                    Log.LogInfo(Name(o) + ": " + F(t.T, "0.0") + " C, day/night +-" + F(t.swing, "0.0") + " K (the game leaves worlds this small at " + F(was, "0") + " C)");
                t.logged = true;
            }
            catch (Exception e) { if (errors++ < 5) Log.LogWarning("Small world temperature left to the game for " + Name(o) + ": " + e); }
        }

        // Orbits, stations, ships and suns have no surface temperature.
        static bool IsWorld(ObjectInfo o)
        {
            if (o.SpaceStationConstructionFacility || o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility) return false;
            var t = o.objectTypes;
            return t == EObjectTypes.Planet || t == EObjectTypes.Moons || t == EObjectTypes.Asteroid || t == EObjectTypes.Comet || t == EObjectTypes.DwarfPlanet || t == EObjectTypes.Protoplanet;
        }
        static string Name(ObjectInfo o) { try { return o.ObjectName; } catch { return "?"; } }
        static string F(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }
        static bool Good(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }
    }
}
