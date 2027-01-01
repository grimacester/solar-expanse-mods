// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Asteroid Mass Fix: crash limit.
// The game lets any pushed asteroid be crashed into any planet or moon, whatever its size, and the crash does
// nothing to the people living there. Real impacts scale with energy (1/2 m v^2) per square metre of the target's
// surface: about 1e11 J/m2 (a rock-vapour atmosphere at ~2,000 K for months, the top of the oceans boils)
// sterilises the surface, domes and shallow tunnels included. That is a rock of roughly 60-130 km on bodies from
// Earth down to Luna. The limit is a MASS (energy goes with mass, so an ice ball may be bigger than a rock),
// default = a 60 km rock at 2,000 kg/m3. Heavier asteroids can still be pushed into orbit; only the crash is refused.
// Techs (Teddit data mod "Asteroid Impact Techs") raise it: Precision De-orbit x2 (impact at orbital speed, about
// half the energy), Tidal Breakup Delivery to a fixed cap (a ~135 km rock). Warnings scale with the limit.
// The refusal uses the game's own impact check (PMMissionParameter.CheckAsteroidImpactEndGame), so the planner
// shows it the way it shows the Earth-threat contract, with our reason in the schedule tooltip.
using System;
using System.Collections;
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
        internal static ConfigEntry<double> MaxKg, WarnKg, DeorbitFactor, RocheKg;
        internal static ConfigEntry<string> DeorbitTech, RocheTech;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind("CrashLimit", "Enabled", true,
                "Asteroids heavier than the crash limit cannot be crashed into a planet or moon. They can still be pushed into orbit.");
            MaxKg = c.Bind("CrashLimit", "MaxCrashMassKg", 2.26e17,
                "Crash limit before any tech (kg). 2.26e17 = a 60 km rock at 2,000 kg/m3; heavier impacts sterilise the target's surface (rock-vapour atmosphere).");
            WarnKg = c.Bind("CrashLimit", "WarnMassKg", 8.38e15,
                "Warning line before any tech (kg). 8.38e15 = a 20 km rock: Chicxulub-class, global firestorms and impact winter (no game effect). Scales with the limit. 0 = no warning.");
            DeorbitTech = c.Bind("CrashLimit", "DeorbitTech", "research_impact_deorbit", "Research id that multiplies the limit by DeorbitFactor.");
            DeorbitFactor = c.Bind("CrashLimit", "DeorbitFactor", 2.0,
                "Precision De-orbit: impact from low orbit at about orbital speed, about half the energy, so twice the mass (about +25% asteroid size).");
            RocheTech = c.Bind("CrashLimit", "RocheTech", "research_impact_roche", "Research id that raises the limit to RocheMassKg.");
            RocheKg = c.Bind("CrashLimit", "RocheMassKg", 2.5e18,
                "Tidal Breakup Delivery limit (kg). 2.5e18 = a ~135 km rock; the lightest Kuiper giants (~2.6e18) stay orbit-only.");
        }

        static readonly AccessTools.FieldRef<PMMissionParameter, CargoAll> fCargo = AccessTools.FieldRefAccess<PMMissionParameter, CargoAll>("cargoAll");

        // ---- player's research, cached ----
        static float researchAt = -10; static readonly HashSet<string> research = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static int researchWarned;
        static bool Has(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            float now = UnityEngine.Time.unscaledTime;
            if (now - researchAt > 2f)
            {
                researchAt = now; research.Clear();
                try
                {
                    var gm = AccessTools.Property(typeof(Manager.GameManager).BaseType, "Instance").GetValue(null, null);
                    var player = gm == null ? null : Traverse.Create(gm).Property("Player").GetValue();
                    var rm = player == null ? null : Traverse.Create(player).Property("ResearchManager").GetValue();
                    var list = rm == null ? null : Traverse.Create(rm).Field("completedResearch").GetValue() as IEnumerable;
                    if (list != null) foreach (var r in list) if (r != null) { var rid = Traverse.Create(r).Property("ID").GetValue<string>(); if (rid != null) research.Add(rid); }
                }
                catch (Exception e) { if (researchWarned++ < 3) Plugin.Log.LogWarning("Crash limit research read failed: " + e.Message); }
            }
            return research.Contains(id);
        }

        // Current limit and warning (kg) for the player, and the name of the tech that set it.
        internal static double Limit(out double warn, out string by)
        {
            double lim = MaxKg.Value; by = null;
            if (Has(DeorbitTech.Value)) { lim *= DeorbitFactor.Value; by = "Precision De-orbit"; }
            if (Has(RocheTech.Value) && RocheKg.Value > lim) { lim = RocheKg.Value; by = "Tidal Breakup Delivery"; }
            warn = WarnKg.Value <= 0 || MaxKg.Value <= 0 ? 0 : WarnKg.Value * lim / MaxKg.Value;
            return lim;
        }

        internal static double MassKg(ObjectInfo o)
        {
            if (o == null) return 0;
            RealisticMass.Ensure(o);
            return o.Mass;
        }

        static bool IsAsteroid(ObjectInfo o)
        {
            int type = (int)Traverse.Create(o).Field("objectTypes").GetValue<Data.EObjectTypes>();
            return type == 2 || type == 7;   // Asteroid, Comet
        }

        // True when this plan crashes an asteroid over the limit (target is a body, not its orbit).
        internal static bool Blocks(PMMissionParameter p, out ObjectInfo ast, out double kg, out double lim)
        {
            ast = null; kg = 0; lim = 0;
            if (Enabled == null || !Enabled.Value || p == null) return false;
            var cargo = fCargo(p);
            if (cargo == null || !cargo.entireAsteroid) return false;
            var target = p.Target;
            if (target == null) return false;
            int tType = (int)Traverse.Create(target).Field("objectTypes").GetValue<Data.EObjectTypes>();
            if (tType == 4) return false;   // Orbit: the asteroid is captured, not crashed
            if (tType == 12 || tType == 13) return false;   // another star system or a solar orbit: nothing to crash into
            var data = p.StartData;
            ast = data == null ? null : data.ObjectInfo;
            if (ast == null) return false;
            kg = MassKg(ast);
            double warn; string by;
            lim = Limit(out warn, out by);
            return kg > lim;
        }

        static string Kg(double kg) { return kg.ToString("0.0E+0") + " kg"; }

        internal static string Reason(ObjectInfo ast, double kg, double lim)
        {
            return string.Format("{0} is too heavy to crash: {1}, limit {2}. Push it into orbit instead.",
                ast == null ? "This asteroid" : ast.ObjectName, Kg(kg), Kg(lim));
        }

        // Line under the Atlas count in the asteroid's mass tooltip.
        internal static string TooltipLine(ObjectInfo o)
        {
            try
            {
                if (Enabled == null || !Enabled.Value || o == null || !IsAsteroid(o)) return null;
                double kg = MassKg(o);
                if (kg <= 0) return null;
                double warn; string by;
                double lim = Limit(out warn, out by);
                string limit = "limit " + Kg(lim) + (by == null ? "" : ", " + by);
                if (kg > lim)
                    return string.Format("\n<color=#E05555>Too heavy to crash ({0}, {1}): orbit only</color>", Kg(kg), limit);
                if (warn > 0 && kg >= warn)
                    return string.Format("\n<color=#E8D44D>Can be crashed ({0}, {1}). Impact winter and global firestorms on the target (no game effect)</color>", Kg(kg), limit);
                return string.Format("\n<color=#9AA0A6>Can be crashed ({0}, {1})</color>", Kg(kg), limit);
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
                ObjectInfo ast; double kg, lim;
                if (!ImpactLimit.Blocks(__instance, out ast, out kg, out lim)) return;
                __result = false;
                ImpactLimit.refused.Add(__instance, null);
                string key = (ast == null ? "?" : ast.ObjectName) + ">" + (__instance.Target == null ? "?" : __instance.Target.ObjectName) + ">" + lim;
                if (ImpactLimit.logged.Add(key))
                    Plugin.Log.LogInfo(string.Format("Crash refused: {0} ({1:E2} kg) into {2}; limit {3:E2} kg",
                        ast == null ? "?" : ast.ObjectName, kg, __instance.Target == null ? "?" : __instance.Target.ObjectName, lim));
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
                ObjectInfo ast; double kg, lim;
                if (!ImpactLimit.Blocks(__0, out ast, out kg, out lim)) return;
                string ours = ImpactLimit.Reason(ast, kg, lim);
                string game = Language.LEManager.Get("PlanMissionWindow.Tooltip.AsteroidImpactEndGameOK", null);
                if (__result == null) __result = ours;
                else if (!string.IsNullOrEmpty(game) && __result.Contains(game)) __result = __result.Replace(game, ours);
                else if (!__result.Contains(ours)) __result = __result + Environment.NewLine + " " + ours;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Crash limit tooltip skipped: " + e.Message); }
        }
    }
}
