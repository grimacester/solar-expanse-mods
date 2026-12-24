// Realistic Climate 1.17.0
// Worlds too small to hold an atmosphere cannot be given one.
// A gas stays only if hardly any of its molecules reach the world's escape speed, sqrt(2 G M / R). Warm oxygen or nitrogen
// needs about 2 km/s: Luna, Titan and the four big moons of Jupiter hold it for millions of years, Triton (1.45) and Pluto (1.2)
// only while they are cold, Ceres (0.5) not at all. The limit is [SmallWorlds] MinEscapeSpeedKmS against the body's own mass
// and radius; no body names. Below it:
//   * releasing gas is refused with a message, so nothing is lost by accident;
//   * exhaust gas (coal plants, reactors) escapes instead of collecting;
//   * warmed ice stays in the ground instead of becoming air. A trace is allowed (TraceAtm per gas), so the natural wisps of
//     Pluto and Triton keep working;
//   * a crashed asteroid's gases end up in the ground (Impact Materials asks HoldsAir too);
//   * the pressure tooltip says so.
// Air that is already there is never removed. It can still freeze out, by the game's own rule.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using Data.ScriptableObject;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;

namespace RealisticClimate
{
    public static class SmallWorlds
    {
        internal const string TooSmall = "Gravity is too low to hold an atmosphere.";
        const double G = 6.674e-11, TraceAtm = 2e-4;
        static int errors;
        static readonly HashSet<ObjectInfo> logged = new HashSet<ObjectInfo>();
        static readonly System.Reflection.FieldInfo listData = AccessTools.Field(typeof(UIResorcesList), "objectInfoDataCurrent");
        static readonly AccessTools.FieldRef<FacilityBaseDescriptor, FacilityBaseDescriptor.Byproduct[]> byproducts =
            AccessTools.FieldRefAccess<FacilityBaseDescriptor, FacilityBaseDescriptor.Byproduct[]>("byproducts");
        static readonly Regex IdealP = new Regex(@"Ideal Atmospheric Pressure: [^\n]*");

        // km/s; NaN when the game has no mass or radius for the body (yet)
        internal static double EscapeSpeed(ObjectInfo o)
        {
            double m = o.Mass, r = o.Radius;
            return m > 1e3 && r > 1 ? Math.Sqrt(2 * G * m / r) / 1000 : double.NaN;
        }

        // False only for a body that is known to be too small. Orbits, stations and the Sun are not judged.
        // Habitability Rework and Impact Materials call this by name.
        public static bool HoldsAir(ObjectInfo o)
        {
            try
            {
                if (!Plugin.SmallWorldsOn.Value || o == null || Climate.NotABody(o)) return true;
                return !(EscapeSpeed(o) < Plugin.MinEscape.Value);
            }
            catch (Exception e) { Warn("size check", e); return true; }
        }

        internal static void Patch(Harmony h, ref int ok)
        {
            ok += Hook(h, "gas release", AccessTools.Method(typeof(UIResorcesList), "ShowLeaveResourceDialog"), pre: "ReleasePrefix");
            ok += Hook(h, "exhaust gas", AccessTools.Method(typeof(Facility), "GenerateByproducts"), pre: "ExhaustPrefix", fin: "ExhaustFinalizer");
            // after the climate's own prefix, which may force gases into the air
            ok += Hook(h, "warmed ice", AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateDepositStates"), pre: "VapourPrefix", priority: Priority.Last);
            ok += Hook(h, "impact gases", AccessTools.Method(typeof(ObjectInfo), "ImpactAsteroid"), pre: "ImpactPrefix");
            ok += Hook(h, "pressure tooltip", AccessTools.Method(typeof(UIBasicInfoHabitabilityParameters), "FillInfo"), post: "TipPostfix", priority: Priority.First);
        }

        static int Hook(Harmony h, string what, System.Reflection.MethodBase m, string pre = null, string post = null, string fin = null, int priority = Priority.Normal)
        {
            try
            {
                Func<string, HarmonyMethod> hm = n => n == null ? null : new HarmonyMethod(typeof(SmallWorlds), n) { priority = priority };
                h.Patch(m, prefix: hm(pre), postfix: hm(post), finalizer: hm(fin));
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogError("small worlds, " + what + " hook failed: " + e); return 0; }
        }

        static void Warn(string what, Exception e) { if (errors++ < 5) Plugin.Log.LogWarning("small worlds, " + what + " left to the game: " + e); }

        // a gas at room temperature (water is not: released water is ice there, and stays ice)
        static bool IsGas(ResourceDefinition r)
        {
            double tb = r.TerraformationInfo.baseTemperatureBoiling;
            return tb > 1.5 && tb < 273; // 1 K is the game's placeholder for "no boiling point"
        }

        public static bool ReleasePrefix(UIResorcesList __instance, RowResourcesData rrd)
        {
            try
            {
                var data = listData.GetValue(__instance) as ObjectInfoData;
                if (data == null || rrd == null || rrd.ResourcesType == null || !rrd.ResourcesType.CanBeLeftOnObject || !IsGas(rrd.ResourcesType) || HoldsAir(data.ObjectInfo)) return true;
                SerializedMonoBehaviourSingleton<UIManager>.Instance.ShowPopUP(TooSmall + " The gas would escape into space.", null, true, "", true, false);
                return false;
            }
            catch (Exception e) { Warn("gas release", e); return true; }
        }

        // The game adds a building's exhaust to the body's rows from the descriptor's list; hide the gases while it does.
        public static void ExhaustPrefix(Facility __instance, out FacilityBaseDescriptor.Byproduct[] __state)
        {
            __state = null;
            try
            {
                var d = __instance.facilityDescriptor;
                var all = d != null ? byproducts(d) : null;
                if (all == null || !all.Any(b => b != null && b.state == RowResourcesData.EResourceState.Gas)) return;
                if (__instance.ObjectInfoData == null || HoldsAir(__instance.ObjectInfoData.ObjectInfo)) return;
                __state = all;
                byproducts(d) = all.Where(b => b == null || b.state != RowResourcesData.EResourceState.Gas).ToArray();
            }
            catch (Exception e) { Warn("exhaust gas", e); }
        }
        public static Exception ExhaustFinalizer(Facility __instance, FacilityBaseDescriptor.Byproduct[] __state, Exception __exception)
        {
            if (__state != null) byproducts(__instance.facilityDescriptor) = __state;
            return __exception;
        }

        // The vapour pressure (atm) the condensation step may aim for: what the temperature asks for, but never more than the
        // gas has now, or the trace.
        internal static double Aim(double saturation, double now) { return Math.Min(saturation, Math.Max(now, TraceAtm)); }

        // The game's step moves gas toward a stored saturation pressure that follows the temperature by at most
        // saturationMaxChange an update. Store a number that makes it land on Aim: at or below what the gas has now, so
        // ice cannot add to the air, while frost can still form.
        public static void VapourPrefix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo)
        {
            try
            {
                if (__instance == null || objectInfo == null || HoldsAir(objectInfo)) return;
                var rows = objectInfo.ListRowResourcesData;
                if (rows == null) return;
                var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
                double T = __instance.temperature - ts.minKelwin, p0 = ts.earthPressure, step = 1 + ts.saturationMaxChange;
                if (!(T > 1) || !(p0 > 0)) return;
                double mass = objectInfo.CurrentAtmosphereMass, molar = objectInfo.CurrentAtmosphereMolarMass, P = __instance.pressure;
                if (__instance.saturationPressureForBoilingOld == null) __instance.saturationPressureForBoilingOld = new Dictionary<ResourceDefinition, double>();
                bool held = false;
                foreach (var grp in rows.Where(r => r != null && r.ResourcesType != null && r.Value > 0 && r.ResourceState != RowResourcesData.EResourceState.Underground).GroupBy(r => r.ResourcesType).ToList())
                {
                    var info = grp.Key.TerraformationInfo;
                    double L = info.vaporizationLatentHeat, Tb = info.baseTemperatureBoiling;
                    if (!(L > 0) || !(Tb > 1.5) || !(Tb < 1000) || !(info.resourceMolarMass > 0)) continue; // metals and goods
                    double gas = grp.Where(r => r.ResourceState == RowResourcesData.EResourceState.Gas).Sum(r => r.Value);
                    double now = mass > 0 ? gas * molar / (mass * info.resourceMolarMass) * P : 0; // the game's own partial pressure
                    double want = p0 * Math.Exp(-L / 8.314 * (1 / T - 1 / Tb)), aim = Aim(want, now);
                    if (double.IsNaN(aim) || double.IsInfinity(aim)) continue;
                    __instance.saturationPressureForBoilingOld[grp.Key] = aim < want ? Math.Max(aim / step, want / 1e30) : want;
                    held |= aim < want && gas < grp.Sum(r => r.Value);
                }
                if ((held || P > 0.001) && logged.Add(objectInfo))
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "{0}: escape speed {1:0.00} km/s, too small to hold an atmosphere (limit {2:0.##}): no new gas; {3:0.####} atm there now stays",
                        Climate.SafeName(objectInfo), EscapeSpeed(objectInfo), Plugin.MinEscape.Value, P));
            }
            catch (Exception e) { Warn("warmed ice", e); }
        }

        // Exhaust gas an asteroid collected would be copied to the target as air.
        public static void ImpactPrefix(ObjectInfo __instance, ObjectInfo __1)
        {
            try
            {
                if (__instance == null || __1 == null || __1.ListRowResourcesData == null || HoldsAir(__instance)) return;
                foreach (var r in __1.ListRowResourcesData)
                    if (r != null && r.ResourceState == RowResourcesData.EResourceState.Gas) r.ResourceState = RowResourcesData.EResourceState.Solid;
                Plugin.Log.LogInfo(Climate.SafeName(__instance) + " is too small to hold an atmosphere: the gases of " + Climate.SafeName(__1) + " stay in the ground");
            }
            catch (Exception e) { Warn("impact gases", e); }
        }

        // Runs before the gas list and before Habitability Rework, which write around the same line.
        public static void TipPostfix(UIBasicInfoHabitabilityParameters __instance, ObjectInfo __0)
        {
            try
            {
                if (__instance == null || __0 == null || HoldsAir(__0)) return;
                var tip = Climate.PressureTip(__instance);
                if (tip == null) return;
                string cur = tip.CustomTextFromCode ?? "";
                if (cur.Contains(TooSmall)) return;
                tip.CustomTextFromCode = IdealP.IsMatch(cur) ? IdealP.Replace(cur, TooSmall, 1) : cur + "\n\n" + TooSmall; // other languages: a line of its own
            }
            catch (Exception e) { Warn("pressure tooltip", e); }
        }
    }

    static partial class Climate
    {
        internal static bool NotABody(ObjectInfo o) { return IsSun(o) || IsSpace(o); }

        internal static ShowToolTip PressureTip(UIBasicInfoHabitabilityParameters ui)
        {
            if (pressElemField == null) pressElemField = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), "pressure");
            var elem = pressElemField != null ? pressElemField.GetValue(ui) : null;
            if (elem == null) return null;
            if (tooltipField == null) tooltipField = AccessTools.Field(elem.GetType(), "tooltip");
            return tooltipField != null ? tooltipField.GetValue(elem) as ShowToolTip : null;
        }
    }
}
