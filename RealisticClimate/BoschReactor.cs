// Realistic Climate 1.15.0
// Bosch reactors (building build_rc_bosch_reactor, shipped as Teddit data in TedditMods\BoschReactor):
//   CO2 + 2 H2 -> C + 2 H2O over iron dust. Hydrogen and metal come from storage, carbon goes to storage, the water leaves
//   as vapour (all of that is in the building's data, run by the game's refinery). This file takes the CO2 out of the
//   body's air and holds the reactor back where the air has little of it.
// Scale, tuned for play: the game's air is ~200 times heavier against its oceans than real air is, so the real 11 t of CO2 per
//   t of hydrogen would drown Venus under ~50 Earth oceans. [BoschReactor] RockShare: for each t of CO2 that becomes carbon
//   and water, this many more react with the wet, iron-rich dust and leave the air as carbonate rock. At 49 a new game's Venus
//   needs ~1.6 Mt of hydrogen and ends with about one Earth ocean. 0 = the bare reaction.
// Works on any body with a surface and CO2 in its air; no body names.
using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Data.ScriptableObject;
using Extensions;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using ScriptableObjectScripts;

namespace RealisticClimate
{
    static partial class Climate
    {
        const string BoschId = "build_rc_bosch_reactor";
        const double BoschCo2PerH2 = 11; // t, 44 / 4

        internal static void PatchBosch(Harmony h, ref int ok)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(RefineryFacility), "GetRefineScaleStatic"), postfix: new HarmonyMethod(typeof(Climate), "BoschScalePostfix"));
                h.Patch(AccessTools.Method(typeof(RefineryFacility), "RefineStatic"), postfix: new HarmonyMethod(typeof(Climate), "BoschRefinePostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("Bosch reactor hook failed: " + e); }
        }

        // Pure arithmetic: share of full speed at a CO2 partial pressure (atm). Reaction speed follows the CO2 it meets.
        internal static double BoschSpeed(double co2Atm, double fullAtm, double stopKPa)
        {
            if (!(co2Atm * Atm / 1000 > stopKPa)) return 0;
            return fullAtm > 0 ? Math.Min(1, co2Atm / fullAtm) : 1;
        }

        static double BoschHydrogen(FacilityBaseDescriptor d)
        {
            var input = d.refinerData != null ? d.refinerData.Input : null;
            if (input != null) foreach (var i in input) if (i.resource != null && ResId(i.resource) == "hydrogen") return i.ratePerDay;
            return 0;
        }

        static bool Co2Of(ObjectInfo o, out double tonnes, out double atm)
        {
            tonnes = atm = 0;
            if (o == null || o.IsInGameDestroy || IsSun(o) || IsSpace(o)) return false;
            var hp = o.HabitabilityParameters;
            if (hp == null || !(hp.pressure > 0)) return false;
            var gases = GasRows(o);
            if (GiantHeat(o, hp, gases, hp.pressure).HasValue) return false;
            double moles = 0;
            foreach (var kv in gases)
            {
                string id = ResId(kv.Key);
                double M; if (!Molar.TryGetValue(id, out M)) M = 30;
                moles += kv.Value / M;
                if (id == "co2") tonnes += kv.Value;
            }
            if (!(tonnes > ChemKeep) || !(moles > 0)) return false;
            atm = tonnes / 44 / moles * hp.pressure;
            return true;
        }

        static double BoschCo2PerDay(FacilityBaseDescriptor d) { return BoschHydrogen(d) * BoschCo2PerH2 * (1 + Math.Max(0, Plugin.BoschRock.Value)); }

        public static void BoschScalePostfix(ref double __result, ObjectInfoData objectInfoData, double days, long enabled, FacilityBaseDescriptor facilityBaseDescriptor)
        {
            if (!(__result > 0) || facilityBaseDescriptor == null || facilityBaseDescriptor.ID != BoschId) return;
            try
            {
                double t, atm, perDay = BoschCo2PerDay(facilityBaseDescriptor);
                if (objectInfoData == null || !(perDay > 0) || !Co2Of(objectInfoData.ObjectInfo, out t, out atm)) { __result = 0; return; }
                double cap = enabled * BoschSpeed(atm, Plugin.BoschFullAtm.Value, Plugin.BoschStopKPa.Value);
                __result = Math.Min(__result, Math.Min(cap, (t - ChemKeep) / (perDay * (days > 0 ? days : 1))));
            }
            catch (Exception e) { __result = 0; if (chemErrors++ < 5) Plugin.Log.LogError("Bosch reactor stopped: " + e); }
        }

        class BoschDay { public DateTime day; public double today, last; public int logYear; }
        static readonly Dictionary<ObjectInfo, BoschDay> boschDays = new Dictionary<ObjectInfo, BoschDay>();

        public static void BoschRefinePostfix(ObjectInfoData objectInfoData, FacilityBaseDescriptor facilityDescriptor, double refineScale, double days, MyExtensions.ResourceBalance resourceBalance, bool fakeRefine)
        {
            if (!(refineScale > 0) || facilityDescriptor == null || facilityDescriptor.ID != BoschId || objectInfoData == null) return;
            try
            {
                var o = objectInfoData.ObjectInfo;
                double t = BoschCo2PerDay(facilityDescriptor) * refineScale;
                var co2 = GasDef("co2");
                if (co2 != null && resourceBalance != null) resourceBalance.Add(MyExtensions.ResourceStorageType.Deposit, co2, -t);
                if (fakeRefine) return;
                t *= days;
                TakeGas(o, "co2", t);
                BoschDay b;
                if (!boschDays.TryGetValue(o, out b)) boschDays[o] = b = new BoschDay();
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                if (now.Date != b.day) { b.last = (now.Date - b.day).TotalDays < 2 ? b.today : 0; b.today = 0; b.day = now.Date; }
                b.today += t;
                if (now.Year != b.logYear)
                {
                    b.logYear = now.Year;
                    double have, atm; Co2Of(o, out have, out atm);
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "Bosch reactors {0}: {1:0.#} t of CO2 out of the air today ({2:0.##} reactors' worth), {3:0.###} Mt left at {4:0.####} atm",
                        SafeName(o), t, refineScale, have / 1e6, atm));
                }
            }
            catch (Exception e) { if (chemErrors++ < 5) Plugin.Log.LogError("Bosch reactor for the air skipped: " + e); }
        }

        // Pressure tooltip, under the gas list.
        static string BoschNote(ObjectInfo o)
        {
            BoschDay b;
            if (!boschDays.TryGetValue(o, out b)) return null;
            try { if (Math.Abs((MonoBehaviourSingleton<TimeController>.Instance.CurrentTime - b.day).TotalDays) > 3) return null; } catch { return null; }
            double t = Math.Max(b.today, b.last);
            return t > 0 ? "\nBosch reactors take " + Mass(t * 365.25) + " of CO2 a year out of the air.\n" : null;
        }
    }
}
