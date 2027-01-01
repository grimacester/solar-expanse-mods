// Realistic Climate 1.2.3
// * Temperature tooltip, WATER section: where water melts and boils at this pressure, how much vapour the air holds,
//   and what releasing water would do: the model is run with the extra water (vapour at saturation, the rest liquid
//   or ice by the game's own rule) until the temperature settles. Vapour is a greenhouse gas, so a warm planet can run
//   away: the water warms it, the warmer air holds more vapour, until no liquid is left (real Venus).
// * Day/night swing (the game's UpdateTemperatureSwings: Earth's swing x sqrt(rotation period) x sqrt(rock heat
//   capacity / total) ..., the tooltip's minimum and maximum, and the liquid share of water and other condensates):
//   - the solar day (sunrise to sunrise) instead of the game's rotation period (the game gives moons 1 day);
//   - the air carries heat to the night side. Surface heat balance against a day-long cycle: the ground relaxes by
//     radiation (4 sigma T^3) and stores heat in its daily skin (thermal inertia I x sqrt(omega)); the air adds a
//     heat exchange h = column heat capacity / time for heat to cross the planet (radius / (N H), N H = buoyancy
//     wave speed). Damping = |lambda + i I sqrt(w)| / |lambda + h + i I sqrt(w)|, relative to real Earth's, never
//     more than 1 (thin air keeps the game's swing). Venus at 92 atm: ~3 K (real: almost none); Titan ~1 K;
//   - 1.12.0: shades and mirrors (LightFactor). A shade takes sunlight off the day side, so the day/night contrast falls with
//     it, and a warmer ground evens out faster (4 sigma T^3). 1.14.0: mirrors light the night side first, until it gets
//     75% of the day side's light, the rest lights both sides alike (before: all of it both sides alike, which
//     helped far less). 1.16.0: solar cannons heat the day side only, like
//     sunlight (1.16.3: so do mirrors aimed from another planet): the swing grows with (1 + cannons)^1/4, what the game gives the same body closer to the Sun with that much light. The idea that shades and mirrors should change the swing comes from Lazy
//     Ranma's Alternative Habitability Model (https://github.com/lazyranma/SEAlternativeHabitabilityModel, MIT);
//     altered: its model works out separate day and night temperatures and replaces the game's swing, this is one factor
//     on top of the swing above, equal up and down;
//   - at most MaxSwingShare of the mean temperature in kelvin (an airless slow rotator: the game gave Mercury +-608 K).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace RealisticClimate
{
    static partial class Climate
    {
        const double Rgas = 8.314, Sigma = 5.670374e-8;

        // ---------- water forecast ----------
        static ResourceDefinition waterDef;
        static readonly Dictionary<ObjectInfo, KeyValuePair<float, string>> waterCache = new Dictionary<ObjectInfo, KeyValuePair<float, string>>();
        static System.Reflection.FieldInfo tempElemField, tooltipField;
        static System.Reflection.PropertyInfo customText;
        static int tipErrors;

        public static void FillInfoPostfix(UIBasicInfoHabitabilityParameters __instance, ObjectInfo __0)
        {
            if (__instance == null || __0 == null || !Plugin.Realistic || !Plugin.WaterTooltip.Value) return;
            try
            {
                string add = WaterSection(__0);
                if (string.IsNullOrEmpty(add)) return;
                if (tempElemField == null) tempElemField = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), "temperature");
                var elem = tempElemField != null ? tempElemField.GetValue(__instance) : null;
                if (elem == null) return;
                if (tooltipField == null) tooltipField = AccessTools.Field(elem.GetType(), "tooltip");
                var tip = tooltipField != null ? tooltipField.GetValue(elem) : null;
                if (tip == null) return;
                if (customText == null) customText = AccessTools.Property(tip.GetType(), "CustomTextFromCode");
                string cur = customText.GetValue(tip, null) as string ?? "";
                if (!cur.Contains(SectionTag)) customText.SetValue(tip, cur + add, null);
            }
            catch (Exception e) { if (tipErrors++ < 3) Plugin.Log.LogWarning("water tooltip skipped: " + e); }
        }

        const string SectionTag = "<link=\"rcwater\"></link>";

        static string WaterSection(ObjectInfo o)
        {
            KeyValuePair<float, string> hit;
            if (waterCache.TryGetValue(o, out hit) && Time.unscaledTime - hit.Key < 2f) return hit.Value;
            string s = null;
            try { s = BuildWaterSection(o); }
            catch (Exception e) { if (tipErrors++ < 3) Plugin.Log.LogWarning("water forecast for " + SafeName(o) + " failed: " + e); }
            if (waterCache.Count > 100) waterCache.Clear();
            waterCache[o] = new KeyValuePair<float, string>(Time.unscaledTime, s);
            return s;
        }

        static ResourceDefinition WaterDef(ObjectInfo o)
        {
            if (waterDef != null) return waterDef;
            var rows = o.ListRowResourcesData;
            if (rows != null) foreach (var r in rows) if (r != null && r.ResourcesType != null && ResId(r.ResourcesType) == "water") return waterDef = r.ResourcesType;
            foreach (var r in Resources.FindObjectsOfTypeAll<ResourceDefinition>()) if (r != null && ResId(r) == "water") return waterDef = r;
            return null;
        }

        // The game's liquid share (UpdateDepositStates): the part of the day/night cycle between melting and boiling,
        // plus 90% of the rest of what has condensed; none below the triple point or above the boiling point.
        static double LiquidShare(double T, double sw, double P, double psat, double Tm, double Tb, double pTr, double gasFrac)
        {
            if (!(P >= pTr) || T + sw < Tm || T - sw > Tb || P < psat) return 0;
            sw = Math.Max(sw, 1e-6);
            double a = (Math.Asin(Clamp((Tb - T) / sw, -1, 1)) - Math.Asin(Clamp((Tm - T) / sw, -1, 1))) / Math.PI;
            return Clamp(a + 0.9 * (1 - gasFrac - a), 0, Math.Max(0, 1 - gasFrac));
        }
        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }

        class WaterCase
        {
            public ObjectInfo o; public Ctx c; public double g, sw, L, Tb0, Tm, pTr, eP, Mw, perAtm, dryMass, nDry;
            public List<KeyValuePair<ResourceDefinition, double>> dry; public ResourceDefinition water;
            public double Psat(double T) { return eP * Math.Exp(-L / Rgas * (1 / T - 1 / Tb0)); } // atm, the game's rule
            public double Boil(double P)
            {
                if (!(P > 0)) return Tb0;
                double inv = 1 / Tb0 - Rgas / L * Math.Log(P / eP);
                return inv > 0 ? 1 / inv : double.PositiveInfinity;
            }
            public double Pressure(double m) { return (dryMass + m) / perAtm; }
            public double Pw(double m) { double nw = m / Mw; return nDry + nw > 0 ? nw / (nDry + nw) * Pressure(m) : 0; }
            // vapour (game units) the air holds at temperature T, at most avail
            public double Vapour(double T, double avail)
            {
                double ps = Psat(T);
                if (Pw(avail) <= ps) return avail;
                double lo = 0, hi = avail;
                for (int i = 0; i < 60; i++) { double mid = (lo + hi) / 2; if (Pw(mid) < ps) lo = mid; else hi = mid; }
                return lo;
            }
        }

        struct WaterState { public double T, vapour, liquid, ice, P; }

        // The model's temperature if the body were at T, with total water W: vapour at saturation, the rest liquid or ice.
        static double WaterStep(WaterCase k, double T, double W, out WaterState st)
        {
            st = new WaterState { T = T };
            double m = k.Vapour(T, W), P = k.Pressure(m);
            st.vapour = m; st.P = P;
            var air = new Air { pp = new Dictionary<string, double>(), P = P, g = k.g };
            double gameTau = 0;
            if (k.dryMass + m > 0)
            {
                var gases = new List<KeyValuePair<ResourceDefinition, double>>(k.dry);
                if (m > 0) gases.Add(new KeyValuePair<ResourceDefinition, double>(k.water, m));
                double n = k.nDry + m / k.Mw;
                gameTau = FillAir(ref air, gases, (k.dryMass + m) / n, k.dryMass + m);
            }
            double cond = Math.Max(0, W - m);
            double share = W > 0 ? LiquidShare(T, k.sw, P, k.Psat(T), k.Tm, k.Boil(P), k.pTr, m / W) : 0;
            st.liquid = Math.Min(cond, share * W); st.ice = cond - st.liquid;
            air.liquid = st.liquid; air.solid = st.ice;
            double gasTau = GasTau(air, null) + gameTau;
            AlbedoResult al; double A, teff, tau;
            return Step(ref k.c, air, gasTau, T, out al, out A, out teff, out tau);
        }

        // Where the temperature settles from T0: the first stable point in the direction it moves.
        static WaterState Settle(WaterCase k, double T0, double W)
        {
            WaterState st;
            double f0 = WaterStep(k, T0, W, out st) - T0;
            if (double.IsNaN(f0)) return st;
            if (Math.Abs(f0) < 0.05) return st;
            double dir = Math.Sign(f0), a = T0, b = T0;
            bool found = false;
            for (int i = 0; i < 300; i++)
            {
                b = a + dir * 2;
                if (b < 20 || b > 2000) break;
                double fb = WaterStep(k, b, W, out st) - b;
                if (double.IsNaN(fb)) break;
                if (Math.Sign(fb) != dir) { found = true; break; }
                a = b;
            }
            if (!found) { WaterStep(k, a, W, out st); return st; }
            for (int i = 0; i < 16; i++)
            {
                double mid = (a + b) / 2, fm = WaterStep(k, mid, W, out st) - mid;
                if (Math.Sign(fm) == dir) a = mid; else b = mid;
            }
            WaterStep(k, (a + b) / 2, W, out st);
            return st;
        }

        // 1.19.1: Realistic Mirrors and Shades uses only as many shades as hold the ideal temperature; 1.19.2: mirrors and cannons too
        // (its AutoShade class, 1.11.0+). SunRange: least and most sunlight it can give (1 = bare sunlight), and the temperature it holds.
        static Func<ObjectInfo, double[]> sunRange;
        static bool sunLooked;
        static double[] SunRange(ObjectInfo o)
        {
            if (!sunLooked)
            {
                sunLooked = true;
                try
                {
                    var t = AccessTools.TypeByName("MirrorReadout.AutoShade");
                    var m = t != null ? AccessTools.Method(t, "SunRange") : null;
                    if (m != null) sunRange = AccessTools.MethodDelegate<Func<ObjectInfo, double[]>>(m);
                }
                catch (Exception e) { sunRange = null; Plugin.Log.LogWarning("water forecast: light control not readable: " + e.Message); }
            }
            var r = sunRange != null ? sunRange(o) : null;
            return r != null && r.Length == 3 && r[2] > 2 ? r : null;
        }

        // Settle, with shades, mirrors and cannons that adjust themselves: the goal temperature if they can hold it with this much
        // water, else where it settles with the least (too hot) or the most (too cold) light. sun = bare sunlight.
        static WaterState SettleHeld(WaterCase k, double T, double W, double sun, double[] range)
        {
            if (range == null) return Settle(k, T, W);
            WaterState st;
            double goal = range[2];
            k.c.S = sun * range[1];
            if (WaterStep(k, goal, W, out st) < goal) return Settle(k, T, W);
            k.c.S = sun * range[0];
            if (WaterStep(k, goal, W, out st) > goal) return Settle(k, T, W);
            return st;
        }

        // 1.20.0, for Realistic Mirrors and Shades: the sunlight (1 = bare sunlight, no mirrors, no shades) that holds this temperature (K)
        // once the vapour is in balance with it. NaN: unknown.
        public static double SettledSun(ObjectInfo o, double goal)
        {
            var hp = o != null && !IsSun(o) ? o.baseHabitabilityParameters : null;
            if (hp == null || !(hp.gravity > 0) || !(goal > 2)) return double.NaN;
            var gases = GasRows(o);
            if (GiantHeat(o, hp, gases, hp.pressure).HasValue) return double.NaN;
            double vap, liq, ice;
            var k = NewWaterCase(o, hp, gases, out vap);
            if (k == null || !(k.perAtm > 0)) return double.NaN;
            WaterOnSurface(o, out liq, out ice);
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double light = (1 + hp.mirrorsStrength) * (1 - hp.shadesStrength);
            if (!(light > 0)) return double.NaN;
            k.c = Context(hp, o, Sunlight(hp, o), ts.stefanBoltzmanConstant > 0 ? ts.stefanBoltzmanConstant : Sigma);
            double bare = k.c.S / light, W = vap + liq + ice, lo = 0, hi = light * 4;
            WaterState st;
            k.c.S = bare * hi;
            if (!(WaterStep(k, goal, W, out st) >= goal)) return double.NaN;
            for (int i = 0; i < 30; i++)
            {
                double mid = (lo + hi) / 2;
                k.c.S = bare * mid;
                if (WaterStep(k, goal, W, out st) >= goal) hi = mid; else lo = mid;
            }
            return (lo + hi) / 2;
        }

        static string BuildWaterSection(ObjectInfo o)
        {
            if (IsSun(o)) return null;
            var hp = o.HabitabilityParameters;
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            if (hp == null || ts == null || !(hp.gravity > 0)) return null;
            var gases = GasRows(o);
            double P = hp.pressure;
            if (GiantHeat(o, hp, gases, P).HasValue) return null;
            double vapNow;
            var k = NewWaterCase(o, hp, gases, out vapNow);
            if (k == null) return null;
            double liqNow, iceNow;
            WaterOnSurface(o, out liqNow, out iceNow);
            double T = hp.temperature - ts.minKelwin, minK = ts.minKelwin;

            var sb = new StringBuilder();
            sb.Append(SectionTag).Append("\n\n<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>WATER</color></b></font></size>\n");
            if (!SmallWorlds.HoldsAir(o)) return sb.Append(SmallWorlds.TooSmall).Append(" Water can't be liquid here.").ToString();
            if (!(P >= k.pTr))
                sb.Append("Air below ").Append(F(k.pTr, "0.###")).Append(" atm: water can't be liquid here, it boils off or freezes\n");
            else
            {
                double tb = k.Boil(P);
                sb.Append("Freezes at ").Append(F(k.Tm + minK, "0")).Append("°C, boils at ")
                  .Append(double.IsInfinity(tb) ? "-" : F(tb + minK, "0")).Append("°C (at ").Append(F(P, P < 0.1 ? "0.###" : "0.##")).Append(" atm)\n");
            }
            if (!(k.perAtm > 0)) return sb.ToString();
            k.c = Context(hp, o, Sunlight(hp, o), ts.stefanBoltzmanConstant > 0 ? ts.stefanBoltzmanConstant : Sigma);
            double cap = k.Vapour(T, Math.Max(1, k.dryMass) * 1e6);
            sb.Append("Air holds up to ").Append(Mass(cap)).Append(" of vapour at ").Append(F(T + minK, "0")).Append("°C (has ").Append(Mass(vapNow)).Append(")\n");

            double have = vapNow + liqNow + iceNow;
            var range = hp.shadesStrength < 1 && hp.mirrorsStrength >= 0 ? SunRange(o) : null;
            double sun = range != null ? k.c.S / ((1 + hp.mirrorsStrength) * (1 - hp.shadesStrength)) : k.c.S;
            foreach (double mt in Plugin.ReleaseAmounts())
            {
                double add = mt * 1e6, W = have + add;
                var st = SettleHeld(k, T, W, sun, range);
                if (double.IsNaN(st.T)) continue;
                double v = W > 0 ? st.vapour / W : 0, l = W > 0 ? st.liquid / W : 0, i = W > 0 ? st.ice / W : 0;
                string verdict = v >= 0.9 ? "<color=#ff7a6b>all vapour</color>" : l >= 0.5 ? "<color=#7fd67f>stays liquid</color>"
                               : i >= 0.5 ? "<color=#8fc7ff>freezes</color>" : "mixed";
                sb.Append("Release ").Append(Mass(add)).Append(": ").Append(verdict).Append(", settles at ").Append(F(st.T + minK, "0")).Append("°C\n")
                  .Append("   ").Append(have > 0 ? "all water " : "").Append(Pct(l)).Append(" liquid, ").Append(Pct(i)).Append(" ice, ").Append(Pct(v)).Append(" vapour\n");
            }
            return sb.ToString().TrimEnd('\n');
        }

        // The body's dry air and the game's water numbers, for Settle. Null: no water numbers. perAtm 0: no air to work with.
        static WaterCase NewWaterCase(ObjectInfo o, TerraformationConfig.HabitabilityParametersNew hp, List<KeyValuePair<ResourceDefinition, double>> gases, out double vapNow)
        {
            vapNow = 0;
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double P = hp.pressure;
            var w = WaterDef(o);
            if (w == null) return null;
            var info = w.TerraformationInfo;
            if (!(info.vaporizationLatentHeat > 0) || !(info.baseTemperatureBoiling > 0) || !(info.resourceMolarMass > 0)) return null;

            var k = new WaterCase
            {
                o = o, g = hp.gravity, sw = Math.Max(hp.temperatureSwings, 0), L = info.vaporizationLatentHeat, Tb0 = info.baseTemperatureBoiling,
                Tm = info.temperatureMelting, pTr = info.pressureTriplePoint, eP = ts.earthPressure > 0 ? ts.earthPressure : 1, Mw = info.resourceMolarMass,
                water = w, dry = new List<KeyValuePair<ResourceDefinition, double>>()
            };
            foreach (var kv in gases)
            {
                if (ResId(kv.Key) == "water") { vapNow += kv.Value; continue; }
                double M = kv.Key.TerraformationInfo.resourceMolarMass;
                if (!(M > 0)) continue;
                k.dry.Add(kv); k.dryMass += kv.Value; k.nDry += kv.Value / M;
            }
            double atmMass = o.CurrentAtmosphereMass;
            k.perAtm = P > 1e-6 && atmMass > 0 ? atmMass / P : 0;
            if (!(k.perAtm > 0)) { try { if (o.DesiredPressure > 0) k.perAtm = o.IdealAtmosphereMass / o.DesiredPressure; } catch { } }
            return k;
        }

        static string Mass(double t)
        {
            if (t >= 1e6) return F(t / 1e6, t >= 1e8 ? "0" : t >= 1e7 ? "0.#" : "0.##") + " Mt";
            if (t >= 1e3) return F(t / 1e3, "0") + " kt";
            return F(t, "0") + " t";
        }

        // ---------- day/night swing ----------
        static Dictionary<string, double> solarDays = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<ObjectInfo, double> swingLogged = new Dictionary<ObjectInfo, double>();
        static readonly Dictionary<ObjectInfo, double?> solarDayOf = new Dictionary<ObjectInfo, double?>();
        static double dEarth = double.NaN;

        internal static void ReloadSwing()
        {
            solarDays = NameMap(Plugin.SolarDays);
            solarDayOf.Clear();
            swingLogged.Clear();
            dEarth = Damping(288, 1, 9.81, 0.029, 6371, 1);
        }

        // |lambda + i I sqrt(w)| / |lambda + h + i I sqrt(w)|: how much the air's heat transport shrinks the day/night swing.
        static double Damping(double T, double Patm, double g, double M, double Rkm, double dayDays)
        {
            double lam = 4 * Sigma * T * T * T, w = 2 * Math.PI / (dayDays * 86400), store = Plugin.ThermalInertia.Value * Math.Sqrt(w);
            double h = 0;
            if (Patm > 1e-6 && g > 0 && M > 0 && Rkm > 0)
            {
                double cp = (M < 0.035 ? 29.1 : 37.1) / M;          // J/kg/K: diatomic or CO2-like air
                double column = cp * Patm * 101325 / g;               // J/m2/K
                double N = g / Math.Sqrt(cp * T), H = Rgas * T / (M * g);
                h = column / (Rkm * 1000 / (N * H));                  // W/m2/K
            }
            double d = Math.Sqrt(lam * lam + store * store) / Math.Sqrt((lam + h) * (lam + h) + store * store);
            return double.IsNaN(d) ? 1 : d;
        }

        // Mirrors aimed at the night side can take away at most this share of the day/night contrast (the night side then gets 75%
        // of the day side's light; a short dark night stays). Same number as PlanetLight.cs in Realistic Mirrors and Shades.
        const double MirrorEvenShare = 0.75;

        // The planet (or dwarf planet, asteroid...) whose system an object belongs to: skip orbits and moons. Same rule as Realistic
        // Mirrors and Shades' Physics.Root, so both mods agree on which mirrors are at home.
        static ObjectInfo Root(ObjectInfo o)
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

        // Share of mirrorsStrength that reaches the day side only: solar cannons, and (1.16.3) mirrors aimed from another planet's
        // system, as the base game allows; their light comes from about the Sun's side.
        static double CannonStrength(ObjectInfo o)
        {
            double sum = 0;
            foreach (var id in o.SpaceMirrorsAndShadesTargetingThisObject)
            {
                var f = (object)id != null ? id.Object as Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.SpaceMirrorOrShadeFacility : null;
                if (f == null || f.facilityDescriptor == null) continue;
                if (f.facilityDescriptor.ID != "build_terraform_solar_cannon")
                {
                    var at = f.ObjectInfoData != null ? f.ObjectInfoData.ObjectInfo : null;
                    if (f.facilityDescriptor.specialAbilityParameter < 0 || at == null || Root(at) == Root(o)) continue; // shade, or a mirror at home
                }
                double v = f.GetFinalStrengthForObject(o) ?? 0;
                if (v > 0 && !double.IsInfinity(v)) sum += v;
            }
            return sum;
        }

        // 1.12.0: what shades and mirrors do to the swing: contrast (1 - shade) x (1 - night mirrors) x ground response at this temperature against
        // the response without them (same air, T ~ sunlight^1/4). 1 when there are none.
        internal static double LightFactor(double T, double mirrors, double cannons, double shades, double dayDays, double inertia)
        {
            // cannons add to the day side like sunlight: the game's swing goes with distance^-1/2 = sunlight^1/4, so the body swings
            // as if it were where the Sun gives that much; mirrors and shades then work against that day side
            cannons = Math.Max(0, Math.Min(cannons, mirrors));
            double dayLight = 1 + cannons, night = Math.Max(0, mirrors - cannons) / dayLight, closer = Math.Pow(dayLight, 0.25);
            double open = 1 - Math.Min(0.99, Math.Max(0, shades)), light = (1 + night) * open;
            double store = inertia * Math.Sqrt(2 * Math.PI / (dayDays * 86400)), lam = 4 * Sigma * T * T * T, lam0 = lam * Math.Pow(light, -0.75);
            double contrast = open * (1 - Math.Min(MirrorEvenShare, night));
            double f = contrast * Math.Sqrt(lam0 * lam0 + store * store) / Math.Sqrt(lam * lam + store * store);
            return double.IsNaN(f) || double.IsInfinity(f) ? 1 : closer * Math.Min(1, f);
        }

        // 1.21.0, for Habitability Rework's temperature tooltip: the day/night swing with this much more of a gas in the air, as a share of
        // today's (0.9 = 10% smaller). 1 where gas changes nothing or the world cannot hold it.
        public static double SwingWithGas(ObjectInfo o, string gas, double atm)
        {
            var hp = o != null && !IsSun(o) ? o.HabitabilityParameters : null;
            if (hp == null || !Plugin.Realistic || !Plugin.DaySwing.Value || !(hp.gravity > 0) || !SmallWorlds.HoldsAir(o)) return 1;
            if (GiantHeat(o, hp, null, hp.pressure).HasValue) return 1;
            double T = hp.temperature - AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature.minKelwin, Mg = GasMolar(gas), rot = o.RotationPeriod;
            if (!(T > 1) || !(Mg > 0) || !(rot > 0)) return 1;
            double P = hp.pressure, mass = o.CurrentAtmosphereMass, M = o.CurrentAtmosphereMolarMass;
            double perAtm = P > 1e-6 && mass > 0 ? mass / P : o.DesiredPressure > 0 ? o.IdealAtmosphereMass / o.DesiredPressure : 0;
            if (!(perAtm > 0)) return 1;
            if (!(mass > 0) || !(M > 0)) { mass = 0; M = 29; }
            double add = atm * perAtm, M2 = (mass + add) / (mass / M + add / Mg), day = SolarDay(o, rot);
            double now = Math.Min(1, Damping(T, P, hp.gravity, M / 1000, o.RadiusKM, day) / dEarth), then = Math.Min(1, Damping(T, P + atm, hp.gravity, M2 / 1000, o.RadiusKM, day) / dEarth);
            return now > 0 && !double.IsNaN(then) ? then / now : 1;
        }

        static readonly Dictionary<string, double> gasMolar = new Dictionary<string, double>();
        static double GasMolar(string gas)
        {
            double m;
            if (gasMolar.TryGetValue(gas, out m)) return m;
            foreach (var r in Resources.FindObjectsOfTypeAll<ResourceDefinition>()) if (r != null && ResId(r) == gas && r.TerraformationInfo.resourceMolarMass > 0) return gasMolar[gas] = r.TerraformationInfo.resourceMolarMass;
            return 0;
        }

        static double SolarDay(ObjectInfo o, double rot)
        {
            double? cached;
            if (solarDayOf.TryGetValue(o, out cached)) return cached ?? rot;
            double? day = null;
            foreach (var kv in solarDays) if (kv.Value > 0 && Matches(o, kv.Key)) { day = kv.Value; break; }
            if (!day.HasValue)
            {
                double orbit = Math.Pow(Math.Max(o.DistanceToSunInAU, 0.01), 1.5) * 365.25; // days around the Sun
                if (rot > 0 && rot < orbit) day = 1 / (1 / rot - 1 / orbit);
            }
            solarDayOf[o] = day;
            return day ?? rot;
        }

        public static void SwingPostfix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo __0)
        {
            var hp = __instance; var o = __0;
            if (!Plugin.Realistic || !Plugin.DaySwing.Value || hp == null || o == null || IsSun(o)) return;
            try
            {
                var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
                if (GiantHeat(o, hp, null, hp.pressure).HasValue) return;
                double game = hp.temperatureSwings, rot = o.RotationPeriod;
                if (!(game > 0) || !(rot > 0)) return;
                double T = hp.temperature - ts.minKelwin;
                if (!(T > 1)) return;
                double day = SolarDay(o, rot);
                double M = o.CurrentAtmosphereMolarMass; if (M > 1) M /= 1000; if (!(M > 0)) M = 0.029;
                double R = 0; try { R = o.RadiusKM; } catch { }
                double damp = Math.Min(1, Damping(T, hp.pressure, hp.gravity, M, R, day) / dEarth);
                double light = Plugin.SwingLight.Value ? LightFactor(T, hp.mirrorsStrength, hp.mirrorsStrength > 0 ? CannonStrength(o) : 0, hp.shadesStrength, day, Plugin.ThermalInertia.Value) : 1;
                double sw = game * Math.Sqrt(day / rot) * damp * light;
                double cap = Plugin.MaxSwingShare.Value > 0 ? Plugin.MaxSwingShare.Value * T : double.MaxValue;
                sw = Math.Max(Math.Min(sw, cap), ts.minTemperatureSwings);
                if (double.IsNaN(sw) || double.IsInfinity(sw)) return;
                hp.temperatureSwings = sw;

                if (Plugin.LogTemps.Value && ReferenceEquals(hp, o.baseHabitabilityParameters))
                {
                    double last;
                    if (!swingLogged.TryGetValue(o, out last) || Math.Abs(last - sw) >= Plugin.LogChangeK.Value)
                    {
                        swingLogged[o] = sw;
                        Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                            "{0}: day/night swing +-{1:0.0} K (game +-{2:0.0} K; rotation {3:0.###} d, solar day {4:0.###} d, air damping x{5:0.###}, P {6:0.###} atm, shades and mirrors x{7:0.###})",
                            SafeName(o), sw, game, rot, day, damp, hp.pressure, light));
                    }
                }
            }
            catch (Exception e)
            {
                string key = "swing" + e.GetType().Name + e.Message;
                if (errors.Count < 20 && errors.Add(key)) Plugin.Log.LogError("day/night swing for " + SafeName(o) + " left to the game: " + e);
            }
        }
    }
}
