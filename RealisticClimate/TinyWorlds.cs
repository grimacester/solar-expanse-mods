// Realistic Climate 1.18.2
// The game skips the whole climate step for worlds under gravityLowerThreshold (0.08 m/s2: Mimas, Phobos, Deimos, Hyperion,
// Puck, Nereid, every asteroid). Their temperature keeps the placeholder it was made with, 0 C for the moons and -130 C for
// asteroids, with no day/night swing. Here they get the temperature every other world gets: the game's own
// UpdateTemperature and UpdateTemperatureSwings (with this mod's changes, mirrors and shades included), run on a copy.
// The result goes into the world's own final parameters only: most asteroids share one base parameter object.
// Nothing else changes: no air, no freezing or melting, gravity and radiation stay the game's.
using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Data;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using Manager;
using ScriptableObjectScripts;
using HP = Data.ScriptableObject.Terraformation.TerraformationConfig.HabitabilityParametersNew;

namespace RealisticClimate
{
    static partial class Climate
    {
        sealed class Tiny { public float d; public double lum, T, swing; public int rev = -1; public bool logged; }
        static ConditionalWeakTable<ObjectInfo, Tiny> tiny = new ConditionalWeakTable<ObjectInfo, Tiny>();
        static AccessTools.FieldRef<ObjectInfo, HP> finalHp;
        static AccessTools.FieldRef<ObjectInfo, float?> rotPeriod;
        static Action<HP, ObjectInfo> swings;
        internal static int tinyRev;
        static int tinyErrors;

        internal static void PatchTiny(Harmony h, ref int ok)
        {
            try
            {
                finalHp = AccessTools.FieldRefAccess<ObjectInfo, HP>("finalHabitabilityParameters");
                rotPeriod = AccessTools.FieldRefAccess<ObjectInfo, float?>("rotationPeriod");
                swings = AccessTools.MethodDelegate<Action<HP, ObjectInfo>>(AccessTools.Method(typeof(HP), "UpdateTemperatureSwings"));
                h.Patch(AccessTools.Method(typeof(ObjectInfo), "SumUpHabitabilityParameters"), postfix: new HarmonyMethod(typeof(Climate), "TinyPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("small world temperature hook failed: " + e); }
        }

        public static void TinyPostfix(ObjectInfo __instance)
        {
            var o = __instance;
            try
            {
                if (!Plugin.Realistic || o == null || IsSun(o) || IsSpace(o) || o.objectTypes == EObjectTypes.SolarSystem || o.objectTypes == EObjectTypes.Belt) return;
                HP b = o.baseHabitabilityParameters, f = finalHp(o);
                var cfg = AllScriptableObjectManager.Instance.TerraformationConfig;
                if (b == null || f == null || ReferenceEquals(b, f) || !(b.gravity > 0) || b.gravity >= cfg.Habitability.gravityLowerThreshold) return;
                if (!(o.Mass > 0) || !(o.Radius > 0)) return;
                var sun = ObjectInfoManager.Instance.mainObjectInfoSun;
                if (sun == null || sun.StarType == null) return; // still loading

                float d = o.DistanceToSunInAU;
                double lum = sun.StarType.luminosity;
                var t = tiny.GetOrCreateValue(o);
                var targets = o.SpaceMirrorsAndShadesTargetingThisObject;
                bool lit = targets != null && targets.Count > 0;
                // An airless rock's temperature only moves with its orbit, the star and its mirrors: hundreds of asteroids are done once.
                bool keep = t.rev == tinyRev && t.d == d && t.lum == lum && !lit && o.objectTypes == EObjectTypes.Asteroid;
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
                    t.d = d; t.lum = lum; t.rev = lit ? -1 : tinyRev;
                }
                double was = b.temperature;
                f.temperature += t.T - was; // what buildings add stays
                f.temperatureSwings = t.swing;
                f.mirrorsStrength = mirrors; f.shadesStrength = shades;
                if (!t.logged && Plugin.LogTemps.Value && o.objectTypes != EObjectTypes.Asteroid)
                    Plugin.Log.LogInfo(SafeName(o) + ": " + F(t.T, "0.0") + " C, day/night +-" + F(t.swing, "0.0") + " K (the game leaves worlds this small at " + F(was, "0") + " C)");
                t.logged = true;
            }
            catch (Exception e) { if (tinyErrors++ < 5) Plugin.Log.LogWarning("small world temperature left to the game for " + SafeName(o) + ": " + e); }
        }

        static bool Good(double v) { return !double.IsNaN(v) && !double.IsInfinity(v); }
    }
}
