// Realistic Climate 1.18.1
// Super greenhouse gas projects (building build_rc_super_gas, shipped as Teddit data in TedditMods\BoschReactor):
//   each finished project fills a world's air with its share of fluorine gases (perfluorocarbons, SF6), once and for good. They
//   last for centuries or longer and a trace is enough, so nothing is added to the air's mass or pressure: the finished projects
//   standing on the body are the gas. No upkeep, nothing extra in the save; without this mod the buildings and their warming are gone.
// Scale, tuned for play: the first project adds [SuperGas] FirstProjectTau of optical depth, each later one 15% less (NextProjectShare), up to MaxProjects. All ten = 2.5,
//   about 3 kg/m2 of the best mix on the curve tau = 0.56 ln(1 + u / 0.03), fitted to Marinova, McKay and Hashimoto 2005 (Mars: 1 Pa
//   warms by ~38 K; doses above 1 Pa are extrapolated). On that curve the first of ten equal doses does 41% of the work and the last 2%; here 19% and 4% (design choice: diminishing, but milder than real).
// Works on any body with a surface; no body names. It cannot be started on giants or on worlds too small to hold an atmosphere (SmallWorlds).
using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;

namespace RealisticClimate
{
    static partial class Climate
    {
        const string SuperGasId = "build_rc_super_gas";
        static AccessTools.FieldRef<ObjectInfo, List<ObjectInfoData>> companiesHere;
        static AccessTools.FieldRef<ObjectInfoData, List<Facility>> facilitiesOf;
        static int superErrors;

        internal static void PatchSuperGas(Harmony h, ref int ok)
        {
            try
            {
                companiesHere = AccessTools.FieldRefAccess<ObjectInfo, List<ObjectInfoData>>("objectsInfoData");
                facilitiesOf = AccessTools.FieldRefAccess<ObjectInfoData, List<Facility>>("listFacility");
                h.Patch(AccessTools.Method(typeof(FacilityBaseDescriptor), "GetFacilityStats"), postfix: new HarmonyMethod(typeof(Climate), "SuperGasStatsPostfix"));
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "CanBuild", new[] { typeof(ObjectInfoData), typeof(FacilityBaseDescriptor), typeof(bool) }), postfix: new HarmonyMethod(typeof(Climate), "SuperGasCanBuildPostfix"));
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "GetText", new[] { typeof(ObjectInfo), typeof(FacilityBaseDescriptor) }), postfix: new HarmonyMethod(typeof(Climate), "SuperGasWhyNotPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("Super greenhouse gas hook failed: " + e); }
        }

        // Why a project cannot be started here, or null.
        static string SuperGasRefusal(ObjectInfo o)
        {
            if (o == null) return null;
            if (!SmallWorlds.HoldsAir(o)) return SmallWorlds.TooSmall;
            var hp = o.HabitabilityParameters;
            if (hp != null && !IsSpace(o) && !IsSun(o) && GiantHeat(o, hp, GasRows(o), hp.pressure).HasValue) return "Giant planets have no surface to warm.";
            return null;
        }

        public static void SuperGasCanBuildPostfix(ref bool __result, ObjectInfoData __0, FacilityBaseDescriptor __1)
        {
            if (!__result || __0 == null || __1 == null || __1.ID != SuperGasId) return;
            try { if (SuperGasRefusal(__0.ObjectInfo) != null) __result = false; }
            catch (Exception e) { if (superErrors++ < 5) Plugin.Log.LogError("Super greenhouse gas build check left to the game: " + e); }
        }

        public static void SuperGasWhyNotPostfix(ref string __result, ObjectInfo __0, FacilityBaseDescriptor __1)
        {
            if (__0 == null || __1 == null || __1.ID != SuperGasId) return;
            try { string why = SuperGasRefusal(__0); if (why != null) __result = why; }
            catch (Exception e) { if (superErrors++ < 5) Plugin.Log.LogError("Super greenhouse gas build check left to the game: " + e); }
        }

        // Finished projects on the body, all companies together.
        internal static int SuperGasProjects(ObjectInfo o)
        {
            if (o == null || companiesHere == null || facilitiesOf == null) return 0;
            long n = 0;
            try
            {
                var all = companiesHere(o);
                if (all == null) return 0;
                foreach (var d in all)
                {
                    var facs = d != null ? facilitiesOf(d) : null;
                    if (facs == null) continue;
                    foreach (var f in facs)
                        if (f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == SuperGasId) n += Math.Max(0, f.Quantity);
                }
            }
            catch (Exception e) { if (superErrors++ < 5) Plugin.Log.LogError("Super greenhouse gas not counted on " + SafeName(o) + ": " + e); }
            return (int)Math.Min(n, 1000);
        }

        internal static double SuperGasTau(int projects)
        {
            double tau = 0, step = Math.Max(0, Plugin.SuperGasFirst.Value), share = Math.Max(0, Math.Min(1, Plugin.SuperGasShare.Value));
            for (int i = Math.Min(projects, Plugin.SuperGasMax.Value); i > 0; i--) { tau += step; step *= share; }
            return tau;
        }

        // ---------- forecast for the building's tooltip ----------
        class SuperGasForecast { public float at; public int projects; public double here, now, settled; public bool hasSettled; }
        static readonly Dictionary<ObjectInfo, SuperGasForecast> superCache = new Dictionary<ObjectInfo, SuperGasForecast>();

        // Temperature with the air, water and light of this moment, and this much super greenhouse gas.
        static double SolveNow(Ctx c, Air air, double gasTau, double T, double super)
        {
            c.superTau = super;
            for (int i = 0; i < 60; i++)
            {
                AlbedoResult al; double A, teff, tau;
                double nT = Step(ref c, air, gasTau, T, out al, out A, out teff, out tau);
                if (double.IsNaN(nT) || double.IsInfinity(nT)) return double.NaN;
                if (Math.Abs(nT - T) < 0.01) return nT;
                T += 0.5 * (nT - T);
            }
            return T;
        }

        static SuperGasForecast ForecastSuperGas(ObjectInfo o)
        {
            SuperGasForecast r;
            if (superCache.TryGetValue(o, out r) && UnityEngine.Time.unscaledTime - r.at < 2f) return r;
            r = new SuperGasForecast { at = UnityEngine.Time.unscaledTime, projects = SuperGasProjects(o), now = double.NaN };
            if (superCache.Count > 100) superCache.Clear();
            superCache[o] = r;
            var hp = o.HabitabilityParameters;
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            if (hp == null || ts == null || !(hp.gravity > 0)) return r;
            var gases = GasRows(o);
            double P = hp.pressure, T = hp.temperature - ts.minKelwin;
            if (!(T > 1) || GiantHeat(o, hp, gases, P).HasValue) return r;

            var air = new Air { pp = new Dictionary<string, double>(), P = P, g = hp.gravity };
            double atmMass = o.CurrentAtmosphereMass;
            double gasTau = atmMass > 0 && gases.Count > 0 ? FillAir(ref air, gases, o.CurrentAtmosphereMolarMass, atmMass) : 0;
            WaterOnSurface(o, out air.liquid, out air.solid);
            gasTau += GasTau(air, null);
            var c = Context(hp, o, Sunlight(hp, o), ts.stefanBoltzmanConstant > 0 ? ts.stefanBoltzmanConstant : Sigma);
            double have = SuperGasTau(r.projects), next = SuperGasTau(r.projects + 1), T1 = SolveNow(c, air, gasTau, T, have);
            r.here = T1 - SolveNow(c, air, gasTau, T, 0);
            r.now = SolveNow(c, air, gasTau, T, next) - T1;

            // Where the two worlds settle once their water has melted, frozen or evaporated to match.
            double vap, water;
            var k = NewWaterCase(o, hp, gases, out vap);
            if (k == null || !(k.perAtm > 0)) return r;
            water = vap + air.liquid + air.solid;
            if (!(water > 0)) return r;
            k.c = c; k.c.superTau = have;
            double before = Settle(k, T, water).T;
            k.c.superTau = next;
            double after = Settle(k, T, water).T;
            if (double.IsNaN(before) || double.IsNaN(after)) return r;
            r.settled = after - before; r.hasSettled = true;
            return r;
        }

        static string Warmer(double dT)
        {
            double a = Math.Abs(dT);
            return (dT < 0 ? "-" : "+") + F(a, a < 10 ? "0.0" : "0") + "°C";
        }

        public static void SuperGasStatsPostfix(FacilityBaseDescriptor __instance, ObjectInfo objectInfo, List<ValueTuple<string, string>> __result)
        {
            if (__result == null || __instance.ID != SuperGasId || objectInfo == null || IsSpace(objectInfo) || IsSun(objectInfo)) return;
            try
            {
                if (SuperGasRefusal(objectInfo) != null) return;
                if (!Plugin.Realistic) { __result.Add(("Greenhouse gas:", "no effect with the game's own climate model")); return; }
                var f = ForecastSuperGas(objectInfo);
                int max = Plugin.SuperGasMax.Value;
                if (f.projects < max && !double.IsNaN(f.now))
                {
                    __result.Add(("Under current conditions, the next project warms this world by:", "<color=white>" + Warmer(f.now) + "</color>"));
                    if (f.hasSettled && Math.Abs(f.settled - f.now) >= 1)
                        __result.Add(("Once water and ice have adjusted:", "<color=white>about " + Warmer(f.settled) + "</color>"));
                }
                if (f.projects < max && !double.IsNaN(f.now)) __result.Add(("The effect changes as the air, water and light change.", ""));
                __result.Add(("Projects finished here:", "<color=white>" + f.projects + " / " + max + "</color>" +
                    (f.projects > 0 && !double.IsNaN(f.here) ? " (" + Warmer(f.here) + " now)" : "")));
            }
            catch (Exception e) { if (tipErrors++ < 3) Plugin.Log.LogWarning("super greenhouse gas tooltip skipped: " + e); }
        }
    }
}
