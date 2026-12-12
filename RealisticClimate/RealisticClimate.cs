// Realistic Climate
// Replaces the greenhouse part of the game's temperature model so planets settle at their real temperatures
// (Earth 15 C instead of 62 C, Venus 464 C, Mars -60 C, Titan -179 C, giant planets at their 1 bar temperatures).
//
// The game (HabitabilityParametersNew::UpdateTemperature, build 0.26.12.2.15):
//   T = T_eq x (1 + c x sum tau_i)^1/4, T_eq from sunlight (incl. mirrors and shades), albedo and internal heat,
//   tau_i = curve_i(p_i) x (p_i / g)^k, one hand-drawn curve per gas. Its water vapour curve peaks around 10 kPa, so
//   on a wet planet more vapour -> hotter -> more vapour (loop gain ~1.6 at Earth); Earth runs away to ~62 C, the
//   gas giants to thousands of degrees.
// This mod keeps the game's T_eq and the grey-atmosphere law T^4 = T_eq^4 (1 + 3/4 tau), and replaces each gas's
// optical depth with a two-part formula fitted to real planets:
//   tau_i = A ln(1 + u/U) (P / 1 atm)^n  +  B u P,   u = p_i / g (gas column, kg/m2), P = surface pressure (atm)
//   * the log term is band absorption that saturates (doubling CO2 adds a fixed amount: ~1.2 C on its own,
//     ~2.2 C with the water vapour feedback), widened by pressure;
//   * the B term is pressure-induced (collision) absorption: what makes Venus 464 C and Titan 94 K.
// Giant planets (no surface) report the temperature at the 1 bar level: T_eff from sunlight plus their real
// internal heat, and the opacity of the gas column above 1 bar.
// Water vapour keeps the game's own evaporation rule (vapour = saturation at the mean temperature with L = 50 kJ/mol,
// about half of real saturation at 0-30 C: Earth's air-column average humidity); with these numbers it is a
// feedback, not a runaway. Condensation (HabitabilityParametersNew::UpdateDepositStates) is the game's, except:
//   * giant planets skip it: their gases are mixed through a hot interior. The game compares their million-atm
//     partial pressures with each gas's saturation pressure and freezes them out (slowly even at the game's 4000 C;
//     at real temperatures water, methane, nitrogen and hydrogen would all freeze);
//   * Phases.RealBoilingPoints (default on): methane boils at 111.7 K (game 88 K, so it could never rain on Titan),
//     melts at 90.7 K, triple point 0.115 atm; CO2 sublimes at 194.7 K at 1 atm (game used its 217 K triple point).
// A test harness in sim\ (node sim\run.js) reproduces the game's model and this one on real and in-game air.
// Gases this mod has no numbers for keep the game's own optical depth.
// 1.1.1: the Sun keeps the game's numbers (it has a placeholder atmosphere; the formula gave it millions of degrees).
// 1.1.0: giants keep their gases (no condensation), real boiling points for methane and CO2. 1.0.0: first version.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Data.ScriptableObject.Terraformation;
using Extensions;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace RealisticClimate
{
    [BepInPlugin("com.grimacester.solarexpanse.realisticclimate", "Realistic Climate", "1.1.1")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> Model, GiantPlanets;
        internal static ConfigEntry<double> Broadening, GiantMinAtm, GiantOpacity, GiantOpacityTempExp, LogChangeK;
        internal static ConfigEntry<bool> LogTemps, GiantsKeepGases, RealBoiling;
        internal static readonly Dictionary<string, ConfigEntry<string>> GasEntries = new Dictionary<string, ConfigEntry<string>>();
        internal static bool Realistic => string.Equals(Model.Value, "Realistic", StringComparison.OrdinalIgnoreCase);

        // cfg key, game resource id (without id_resource_), default "A, U, B"
        static readonly string[][] Gases =
        {
            new[] { "CO2", "co2", "0.052, 0.0352, 1.4e-6" },
            new[] { "Water", "water", "0.20, 6.16, 1.0e-5" },
            new[] { "Nitrogen", "nitrogen", "0, 1, 1.94e-6" },
            new[] { "Methane", "fuel", "0.02, 0.01, 0" },
            new[] { "Hydrogen", "hydrogen", "0, 1, 4.0e-6" },
            new[] { "Oxygen", "oxygen", "0, 1, 1.0e-7" },
            new[] { "NobleGas", "noblegas", "0, 1, 0" },
            new[] { "Helium3", "hel3", "0, 1, 0" },
        };

        void Awake()
        {
            Log = Logger;
            Model = Config.Bind("Climate", "Model", "Realistic",
                "Realistic = greenhouse effect fitted to real planets (Earth 15 C, Venus 464 C, Mars -60 C, Titan -179 C, " +
                "giant planets at their 1 bar temperatures). Game = the game's own model, unchanged. Takes effect at the next " +
                "climate update (a game day or so).");
            foreach (var g in Gases)
                GasEntries[g[1]] = Config.Bind("Gases", g[0], g[2],
                    "A, U, B for " + g[0] + ". Optical depth = A ln(1 + u/U) (P/1 atm)^PressureBroadening + B u P, " +
                    "u = partial pressure / gravity (kg/m2), P = surface pressure (atm). " + GasNote(g[1]));
            Broadening = Config.Bind("Gases", "PressureBroadening", 0.33,
                "Exponent n: how much a thicker atmosphere widens the absorption bands (A term).");
            GiantPlanets = Config.Bind("Giants", "GiantPlanets", "Jupiter:5.4, Saturn:2.0, Uranus:0.04, Neptune:0.43",
                "Bodies treated as giant planets (no surface; temperature reported at the 1 bar level), with their real " +
                "internal heat in W/m2. A body not listed with more than half its air hydrogen and helium above " +
                "GiantMinPressureAtm is treated as a giant too, with the game's internal heat.");
            GiantMinAtm = Config.Bind("Giants", "GiantMinPressureAtm", 10.0, "See GiantPlanets.");
            GiantOpacity = Config.Bind("Giants", "GiantOpacity", 4.66e-4,
                "Giant planets: optical depth above the 1 bar level = GiantOpacity x (1 atm / g) x (T_eff / 100 K)^GiantOpacityTempExp. " +
                "Fitted to the measured 1 bar temperatures of Jupiter 165 K, Saturn 134 K, Uranus 76 K, Neptune 72 K.");
            GiantOpacityTempExp = Config.Bind("Giants", "GiantOpacityTempExp", 1.69, "See GiantOpacity.");
            GiantsKeepGases = Config.Bind("Giants", "KeepGasesMixed", true,
                "Realistic model: giant planets skip the game's condensation step. Their gases are mixed through a hot interior; " +
                "the 1 bar temperature would otherwise freeze out their water, methane, nitrogen and hydrogen.");
            RealBoiling = Config.Bind("Phases", "RealBoilingPoints", true,
                "Realistic model: methane (the game's fuel gas) boils at 111.7 K, melts at 90.7 K, triple point 0.115 atm " +
                "(game 88 K, 65 K, 0.15 atm: it could never rain or pool on Titan); CO2 sublimes at 194.7 K at 1 atm (game 217 K). " +
                "Only the game's condensation step reads these numbers.");
            LogTemps = Config.Bind("Debug", "LogTemperatures", true,
                "Write each body's temperature (this mod's and the game's) to the BepInEx log after loading and whenever it " +
                "moves by more than LogChangeK.");
            LogChangeK = Config.Bind("Debug", "LogChangeK", 5.0, "See LogTemperatures.");
            Config.SettingChanged += (s, e) => { Climate.Reload(); Phases.Apply(); };
            Climate.Reload();

            int ok = 0;
            var h = new Harmony("com.grimacester.solarexpanse.realisticclimate");
            try
            {
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateTemperature");
                h.Patch(m, postfix: new HarmonyMethod(typeof(Climate), "Postfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateTemperature hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateDepositStates");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Climate), "DepositPrefix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateDepositStates hook failed: " + e); }
            Log.LogInfo("Realistic Climate 1.1.1: " + ok + "/2 hooks; model " + Model.Value + "; giants keep gases " + GiantsKeepGases.Value + "; real boiling points " + RealBoiling.Value);
        }

        static string GasNote(string id)
        {
            switch (id)
            {
                case "co2": return "Fitted to Earth (415 ppm), Mars and Venus.";
                case "water": return "Fitted to Earth (15 C at the game's evaporation rule); gives ~2.2 C per CO2 doubling.";
                case "nitrogen": return "Collision absorption only; fitted to Titan (with Methane) and Venus.";
                case "fuel": return "The game's fuel gas is methane (16 g/mol).";
                default: return "";
            }
        }
    }

    static class Climate
    {
        const double Atm = 101325, Coupling = 0.75; // T^4 = T_eq^4 (1 + 3/4 tau), Eddington grey atmosphere
        struct Coef { public double A, U, B; }
        static Dictionary<string, Coef> coefs = new Dictionary<string, Coef>();
        static Dictionary<string, double> giants = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<ObjectInfo, double?> giantHeat = new Dictionary<ObjectInfo, double?>();
        static readonly Dictionary<ObjectInfo, double> lastLogged = new Dictionary<ObjectInfo, double>();
        static readonly HashSet<ObjectInfo> giantLogged = new HashSet<ObjectInfo>();
        static readonly HashSet<string> errors = new HashSet<string>();

        internal static void Reload()
        {
            var c = new Dictionary<string, Coef>();
            foreach (var kv in Plugin.GasEntries)
            {
                var p = kv.Value.Value.Split(',').Select(x => x.Trim()).ToArray();
                double a, u, b;
                if (p.Length == 3 && double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                    double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out u) &&
                    double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b) && u > 0)
                    c[kv.Key] = new Coef { A = a, U = u, B = b };
                else Plugin.Log.LogWarning("Gases." + kv.Key + " = \"" + kv.Value.Value + "\" is not \"A, U, B\" (U > 0); that gas keeps the game's optical depth");
            }
            coefs = c;
            var g = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in (Plugin.GiantPlanets.Value ?? "").Split(','))
            {
                var p = item.Split(':');
                double q;
                if (p.Length == 2 && p[0].Trim().Length > 0 && double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out q)) g[p[0].Trim()] = q;
                else if (item.Trim().Length > 0) Plugin.Log.LogWarning("Giants.GiantPlanets: \"" + item.Trim() + "\" is not Name:heat");
            }
            giants = g;
            giantHeat.Clear();
            lastLogged.Clear();
            giantLogged.Clear();
        }

        // Runs after the game's UpdateTemperature, which has already summed mirrors and shades into
        // mirrorsStrength / shadesStrength (Realistic Mirrors and Shades changes those, not this).
        public static void Postfix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo)
        {
            if (!Plugin.Realistic || __instance == null || objectInfo == null || IsSun(objectInfo)) return;
            Phases.Apply();
            try { Apply(__instance, objectInfo); }
            catch (Exception e)
            {
                string key = e.GetType().Name + e.Message;
                if (errors.Count < 20 && errors.Add(key)) Plugin.Log.LogError("temperature for " + SafeName(objectInfo) + " left to the game: " + e);
            }
        }

        // The game's condensation step. Giant planets skip it (see the header).
        public static bool DepositPrefix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo, ref bool __result)
        {
            if (!Plugin.Realistic || !Plugin.GiantsKeepGases.Value || __instance == null || objectInfo == null || IsSun(objectInfo)) return true;
            try
            {
                Phases.Apply();
                double? heat = GiantHeat(objectInfo, __instance, null, __instance.pressure);
                if (!heat.HasValue) return true;
                if (giantLogged.Add(objectInfo)) Plugin.Log.LogInfo(SafeName(objectInfo) + ": giant planet, gases stay mixed (condensation step skipped)");
                __result = false;
                return false;
            }
            catch (Exception e)
            {
                string key = "dep" + e.GetType().Name + e.Message;
                if (errors.Count < 20 && errors.Add(key)) Plugin.Log.LogError("condensation check for " + SafeName(objectInfo) + " left to the game: " + e);
                return true;
            }
        }

        // Gases as the game collects them: rows in the gas state, grouped by resource.
        static List<KeyValuePair<ResourceDefinition, double>> GasRows(ObjectInfo o)
        {
            var gases = new List<KeyValuePair<ResourceDefinition, double>>();
            var rows = o.ListRowResourcesData;
            if (rows != null)
                foreach (var grp in rows.Where(r => r != null && r.ResourceState == RowResourcesData.EResourceState.Gas && r.Value > 0 && r.ResourcesType != null).GroupBy(r => r.ResourcesType))
                    gases.Add(new KeyValuePair<ResourceDefinition, double>(grp.Key, grp.Sum(r => r.Value)));
            return gases;
        }

        static void Apply(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o)
        {
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double g = hp.gravity, sigma = ts.stefanBoltzmanConstant;
            if (!(g > 0) || !(sigma > 0)) return;
            double gameT = hp.temperature;

            // Sunlight and equilibrium temperature, exactly as the game does.
            double lum = ts.solarFlux * ObjectInfoManager.Instance.mainObjectInfoSun.StarType.luminosity;
            double d = MyExtensions.AuToMeters(o.DistanceToSunInAU);
            double absorbed = (lum + lum * hp.mirrorsStrength) * (1 - hp.shadesStrength) / (4 * Math.PI * d * d) * (1 - hp.albedo);
            double P = hp.pressure;

            // Partial pressure = mole fraction x P, as the game computes it.
            double atmMass = o.CurrentAtmosphereMass;
            var gases = atmMass > 0 ? GasRows(o) : new List<KeyValuePair<ResourceDefinition, double>>();

            double T, tau = 0, teff;
            string detail;
            double? heat = GiantHeat(o, hp, gases, P);
            if (heat.HasValue)
            {
                // Giant planet: temperature at the 1 bar level.
                teff = Math.Pow((absorbed / 4 + heat.Value) / sigma, 0.25);
                tau = Plugin.GiantOpacity.Value * (Atm / g) * Math.Pow(teff / 100, Plugin.GiantOpacityTempExp.Value);
                T = teff * Math.Pow(1 + Coupling * tau, 0.25);
                detail = "giant, T_eff " + teff.ToString("0.0", CultureInfo.InvariantCulture) + " K (internal heat " + heat.Value.ToString("0.##", CultureInfo.InvariantCulture) + " W/m2), tau above 1 bar " + tau.ToString("0.00", CultureInfo.InvariantCulture);
            }
            else
            {
                teff = Math.Pow(Math.Max(absorbed / (4 * sigma), hp.internalFlux / (4 * sigma)), 0.25);
                var parts = new StringBuilder();
                if (gases.Count > 0)
                {
                    double molar = o.CurrentAtmosphereMolarMass, broad = Math.Pow(Math.Max(P, 1e-12), Plugin.Broadening.Value);
                    foreach (var kv in gases)
                    {
                        var info = kv.Key.TerraformationInfo;
                        if (!(info.resourceMolarMass > 0)) continue; // TerraformationInfoDef is a struct
                        double p = kv.Value * molar / (atmMass * info.resourceMolarMass) * P * Atm; // the game's own partial pressure
                        string id = ResId(kv.Key);
                        Coef c;
                        double t;
                        if (coefs.TryGetValue(id, out c))
                        {
                            double u = p / g;
                            t = (c.A > 0 ? c.A * Math.Log(1 + u / c.U) * broad : 0) + c.B * u * P;
                        }
                        else // a gas we have no numbers for: the game's own optical depth, in our units
                            t = (info.resourceOpticalDepthParameter != null ? info.resourceOpticalDepthParameter.Evaluate((float)p) : 0) *
                                Math.Pow(p / g, ts.opticalDepthParameter) * ts.greenhouseCouplingCoefficient / Coupling;
                        if (double.IsNaN(t) || double.IsInfinity(t) || t < 0) t = 0;
                        tau += t;
                        if (t >= 0.005) parts.Append(parts.Length > 0 ? ", " : "").Append(id).Append(' ').Append(t.ToString(t < 10 ? "0.00" : "0", CultureInfo.InvariantCulture));
                    }
                }
                T = teff * Math.Pow(1 + Coupling * tau, 0.25);
                detail = "T_eq " + teff.ToString("0.0", CultureInfo.InvariantCulture) + " K, tau " + tau.ToString(tau < 10 ? "0.00" : "0", CultureInfo.InvariantCulture) + (parts.Length > 0 ? " (" + parts + ")" : "");
            }
            if (double.IsNaN(T) || double.IsInfinity(T)) return;
            T = Math.Max(0, T);
            hp.temperatureWithAtmosphereOld = T;
            hp.temperature = T + ts.minKelwin;

            // Log the body's own climate (not the copies the facility tooltips make).
            if (Plugin.LogTemps.Value && ReferenceEquals(hp, o.baseHabitabilityParameters))
            {
                double last;
                if (!lastLogged.TryGetValue(o, out last) || Math.Abs(last - T) >= Plugin.LogChangeK.Value)
                {
                    lastLogged[o] = T;
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.0} C (game model {2:0.0} C) | {3} | P {4:0.####} atm",
                        SafeName(o), hp.temperature, gameT, detail, P));
                }
            }
        }

        // Internal heat (W/m2) if the body is a giant planet, else null.
        static double? GiantHeat(ObjectInfo o, TerraformationConfig.HabitabilityParametersNew hp, List<KeyValuePair<ResourceDefinition, double>> gases, double P)
        {
            double? named;
            if (!giantHeat.TryGetValue(o, out named))
            {
                named = null;
                foreach (var kv in giants)
                    if ((o.idTranslation != null && o.idTranslation.EndsWith("." + kv.Key, StringComparison.OrdinalIgnoreCase)) ||
                        string.Equals(SafeName(o), kv.Key, StringComparison.OrdinalIgnoreCase))
                    { named = kv.Value; break; }
                giantHeat[o] = named;
            }
            if (named.HasValue) return named;
            if (!(P > Plugin.GiantMinAtm.Value)) return null;
            if (gases == null) gases = GasRows(o);
            if (gases.Count == 0) return null;
            double light = 0, all = 0;
            foreach (var kv in gases)
            {
                var info = kv.Key.TerraformationInfo;
                double mol = kv.Value / (info.resourceMolarMass > 0 ? info.resourceMolarMass : 30);
                all += mol;
                string id = ResId(kv.Key);
                if (id == "hydrogen" || id == "hel3") light += mol;
            }
            return all > 0 && light / all > 0.5 ? hp.internalFlux : (double?)null;
        }

        // the save id ("id_resource_co2") without its prefix; asset name as a fallback
        // The star: the game gives it a placeholder atmosphere (pressures up to 1e12 atm); leave it alone.
        static bool IsSun(ObjectInfo o)
        {
            var m = ObjectInfoManager.Instance;
            return m != null && ReferenceEquals(o, m.mainObjectInfoSun);
        }

        internal static string ResId(ResourceDefinition r)
        {
            string s = null;
            try { s = r.ID; } catch { }
            if (string.IsNullOrEmpty(s)) s = r.name ?? "";
            return s.ToLowerInvariant().Replace("id_resource_", "");
        }

        static string SafeName(ObjectInfo o)
        {
            try { return o.ObjectName; } catch { return o.idTranslation ?? "?"; }
        }
    }

    // Real boiling points for methane and CO2 (Phases.RealBoilingPoints, Realistic model only). Only the game's
    // condensation step (UpdateDepositStates) reads these ResourceDefinition.terraformationInfo numbers; the
    // originals are kept and put back when the option or the model is switched off.
    static class Phases
    {
        static readonly Dictionary<ResourceDefinition, ResourceDefinition.TerraformationInfoDef> originals = new Dictionary<ResourceDefinition, ResourceDefinition.TerraformationInfoDef>();
        static readonly System.Reflection.FieldInfo field = AccessTools.Field(typeof(ResourceDefinition), "terraformationInfo");
        static bool? applied;
        static bool failed;

        internal static void Apply()
        {
            bool want = Plugin.Realistic && Plugin.RealBoiling.Value;
            if (failed || applied == want || field == null) return;
            try
            {
                int n = 0;
                foreach (var r in Resources.FindObjectsOfTypeAll<ResourceDefinition>())
                {
                    if (r == null) continue;
                    string id = Climate.ResId(r);
                    if (id != "fuel" && id != "co2") continue;
                    if (!originals.ContainsKey(r)) originals[r] = (ResourceDefinition.TerraformationInfoDef)field.GetValue(r);
                    var info = originals[r];
                    if (want && id == "fuel") { info.baseTemperatureBoiling = 111.7; info.temperatureMelting = 90.7; info.pressureTriplePoint = 0.115; }
                    if (want && id == "co2") info.baseTemperatureBoiling = 194.7;
                    field.SetValue(r, info);
                    n++;
                }
                if (n == 0) return; // resources not loaded yet: try again next update
                applied = want;
                Plugin.Log.LogInfo(want ? "Real boiling points on: methane boils 111.7 K, melts 90.7 K, triple point 0.115 atm; CO2 sublimes at 194.7 K (" + n + " resources)"
                                        : "Real boiling points off: the game's numbers are back (" + n + " resources)");
            }
            catch (Exception e) { failed = true; Plugin.Log.LogError("real boiling points not applied: " + e); }
        }
    }
}
