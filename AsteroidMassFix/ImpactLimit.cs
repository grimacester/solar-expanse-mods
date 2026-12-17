// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Asteroid Mass Fix: crash size limit.
// The game lets any pushed asteroid be crashed into any planet or moon, whatever its size, and the crash does
// nothing to the people living there. Real impacts scale with energy per square metre of the target's surface:
// about 1e11 J/m2 (a rock-vapour atmosphere at ~2,000 K for months, the top of the oceans boils) sterilises the
// surface, domes and shallow tunnels included. That is an asteroid of roughly 60-130 km on any body from Earth
// down to Luna, so one size limit (default 60 km, the safe end) stands for it. Asteroids at or above the limit can still be
// pushed into orbit; only the crash is refused. Every randomly spawned rock (largest ~36 km) stays crashable.
// The refusal uses the game's own impact check (PMMissionParameter.CheckAsteroidImpactEndGame), so the planner
// shows it the way it shows the Earth-threat contract, with our reason in the schedule tooltip.
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UIPlanMissionElements;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Windows;

namespace AsteroidMassFix
{
    static class ImpactLimit
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<double> MaxKm, WarnKm;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind("CrashLimit", "Enabled", true,
                "Asteroids at or above MaxCrashSizeKm cannot be crashed into a planet or moon. They can still be pushed into orbit.");
            MaxKm = c.Bind("CrashLimit", "MaxCrashSizeKm", 60.0,
                "Asteroids this size (diameter, km) or larger cannot be crashed. 60-130 km sterilises a planet's surface (rock-vapour atmosphere) on bodies from Earth down to Luna; 60 km is the safe end.");
            WarnKm = c.Bind("CrashLimit", "WarnSizeKm", 20.0,
                "From this asteroid size (km) up to the limit, the tooltip warns of a Chicxulub-class impact (global firestorm and impact winter on the target). 0 = no warning.");
        }

        static readonly AccessTools.FieldRef<ObjectInfo, float?> fDiameter = AccessTools.FieldRefAccess<ObjectInfo, float?>("diameter");
        static readonly AccessTools.FieldRef<PMMissionParameter, CargoAll> fCargo = AccessTools.FieldRefAccess<PMMissionParameter, CargoAll>("cargoAll");

        // Physical asteroid size in km: the body's own radius (real for built-in bodies, set by RealisticMass for spawned ones).
        internal static double SizeKm(ObjectInfo o)
        {
            if (o == null) return 0;
            RealisticMass.Ensure(o);
            var sb = o.SolarBody;
            if (sb != null && sb.radiusKm > 0) return 2.0 * sb.radiusKm;
            var d = fDiameter(o);
            return d.HasValue ? d.Value : 0;
        }

        static bool IsAsteroid(ObjectInfo o)
        {
            int type = (int)Traverse.Create(o).Field("objectTypes").GetValue<Data.EObjectTypes>();
            return type == 2 || type == 7;   // Asteroid, Comet
        }

        // True when this plan crashes an asteroid at or above the limit (target is a body, not its orbit).
        internal static bool Blocks(PMMissionParameter p, out ObjectInfo ast, out double km)
        {
            ast = null; km = 0;
            if (Enabled == null || !Enabled.Value || p == null) return false;
            var cargo = fCargo(p);
            if (cargo == null || !cargo.entireAsteroid) return false;
            var target = p.Target;
            if (target == null) return false;
            int tType = (int)Traverse.Create(target).Field("objectTypes").GetValue<Data.EObjectTypes>();
            if (tType == 4) return false;   // Orbit: the asteroid is captured, not crashed
            var data = p.StartData;
            ast = data == null ? null : data.ObjectInfo;
            if (ast == null) return false;
            km = SizeKm(ast);
            return km >= MaxKm.Value;
        }

        internal static string Reason(ObjectInfo ast, double km)
        {
            return string.Format("{0} is too large to crash: {1:N0} km asteroid size, limit {2:N0} km. Push it into orbit instead.",
                ast == null ? "This asteroid" : ast.ObjectName, km, MaxKm.Value);
        }

        // Line under the Atlas count in the asteroid's mass tooltip.
        internal static string TooltipLine(ObjectInfo o)
        {
            try
            {
                if (Enabled == null || !Enabled.Value || o == null || !IsAsteroid(o)) return null;
                double km = SizeKm(o);
                if (km <= 0) return null;
                if (km >= MaxKm.Value)
                    return string.Format("\n<color=#E05555>Too large to crash ({0:N0} km, limit {1:N0} km): orbit only</color>", km, MaxKm.Value);
                if (WarnKm.Value > 0 && km >= WarnKm.Value)
                    return string.Format("\n<color=#E8D44D>Can be crashed ({0:N0} km, limit {1:N0} km). Warning: impact winter and global firestorms on the target</color>", km, MaxKm.Value);
                return string.Format("\n<color=#9AA0A6>Can be crashed ({0:N0} km, limit {1:N0} km)</color>", km, MaxKm.Value);
            }
            catch { return null; }
        }

        // Plans our check refused (so the tooltip only swaps the game's text when the refusal is ours).
        internal static readonly ConditionalWeakTable<PMMissionParameter, object> refused = new ConditionalWeakTable<PMMissionParameter, object>();
        internal static readonly HashSet<string> logged = new HashSet<string>();
    }

    [HarmonyPatch(typeof(PMMissionParameter), "CheckAsteroidImpactEndGame")]
    static class CrashCheckPatch
    {
        static int warned;
        static void Postfix(PMMissionParameter __instance, ref bool __result)
        {
            try
            {
                ImpactLimit.refused.Remove(__instance);
                if (!__result) return;   // the game already refused (Earth-threat contract)
                ObjectInfo ast; double km;
                if (!ImpactLimit.Blocks(__instance, out ast, out km)) return;
                __result = false;
                ImpactLimit.refused.Add(__instance, null);
                string key = (ast == null ? "?" : ast.ObjectName) + ">" + (__instance.Target == null ? "?" : __instance.Target.ObjectName);
                if (ImpactLimit.logged.Add(key))
                    Plugin.Log.LogInfo(string.Format("Crash refused: {0} ({1:N0} km) into {2}; limit {3:N0} km",
                        ast == null ? "?" : ast.ObjectName, km, __instance.Target == null ? "?" : __instance.Target.ObjectName, ImpactLimit.MaxKm.Value));
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Crash limit check skipped: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(PMTabSchedule), "GetTextToltip")]
    static class CrashTooltipPatch
    {
        static int warned;
        static void Postfix(PMMissionParameter __0, ref string __result)
        {
            try
            {
                object dummy;
                if (__0 == null || !ImpactLimit.refused.TryGetValue(__0, out dummy)) return;
                ObjectInfo ast; double km;
                if (!ImpactLimit.Blocks(__0, out ast, out km)) return;
                string ours = ImpactLimit.Reason(ast, km);
                string game = Language.LEManager.Get("PlanMissionWindow.Tooltip.AsteroidImpactEndGameOK", null);
                if (__result == null) __result = ours;
                else if (!string.IsNullOrEmpty(game) && __result.Contains(game)) __result = __result.Replace(game, ours);
                else if (!__result.Contains(ours)) __result = __result + Environment.NewLine + " " + ours;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Crash limit tooltip skipped: " + e.Message); }
        }
    }
}
