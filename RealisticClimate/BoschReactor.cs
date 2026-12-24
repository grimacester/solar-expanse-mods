// Realistic Climate 1.15.1
// Bosch reactors (building build_rc_bosch_reactor, shipped as Teddit data in TedditMods\BoschReactor):
//   CO2 + 2 H2 -> C + 2 H2O over iron dust. Hydrogen and metal come from storage. Some carbon goes to storage, the rest lands as
//   a carbon deposit; the water leaves as vapour (all of that is in the building's data, run by the game's refinery). This file
//   takes the CO2 out of the body's air (44/12 t for each t of carbon made) and holds the reactor back where the air has little.
// Scale, tuned for play: the game's air is ~200 times heavier against its oceans than real air is. If all the oxygen became water,
//   a new game's Venus would need 82 Mt of hydrogen and drown under ~50 Earth oceans. Instead most of the steam rusts the hot
//   iron-rich ground and dust (3 Fe + 4 H2O -> Fe3O4 + 4 H2) and gives its hydrogen back. So all the carbon is real, water and
//   hydrogen keep their real 9:1, and only the oxygen in the rust leaves the game. Venus ends near the water the game wants.
// Works on any body with a surface and CO2 in its air; no body names.
using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using Data.ScriptableObject;
using Extensions;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using ScriptableObjectScripts;

namespace RealisticClimate
{
    static partial class Climate
    {
        const string BoschId = "build_rc_bosch_reactor";
        static readonly System.Reflection.FieldInfo refinerOutput = AccessTools.Field(typeof(RefinerData), "output");

        internal static void PatchBosch(Harmony h, ref int ok)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(RefineryFacility), "GetRefineScaleStatic"), postfix: new HarmonyMethod(typeof(Climate), "BoschScalePostfix"));
                h.Patch(AccessTools.Method(typeof(RefineryFacility), "RefineStatic"), postfix: new HarmonyMethod(typeof(Climate), "BoschRefinePostfix"));
                h.Patch(AccessTools.Method(typeof(Facility), "GenerateByproducts"), prefix: new HarmonyMethod(typeof(Climate), "BoschSootPrefix"), postfix: new HarmonyMethod(typeof(Climate), "BoschSootPostfix"));
                h.Patch(AccessTools.Method(typeof(FacilityBaseDescriptor), "GetFacilityStats"), postfix: new HarmonyMethod(typeof(Climate), "BoschStatsPostfix"));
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

        // t of CO2 one reactor takes a day at full speed: whatever its carbon came from (before any refinery bonus).
        static double BoschCo2PerDay(FacilityBaseDescriptor d)
        {
            double carbon = 0;
            var made = d.refinerData != null ? refinerOutput.GetValue(d.refinerData) as RefinerData.RefineryDataItem[] : null;
            if (made != null) foreach (var i in made) if (i.resource != null && ResId(i.resource) == "volatile") carbon += i.ratePerDay;
            if (d.Byproducts != null) foreach (var b in d.Byproducts) if (b.resource != null && ResId(b.resource) == "volatile") carbon += b.rate;
            return carbon * 44 / 12;
        }

        // looked up once: tooltips and the daily run ask for it all the time
        static ResourceDefinition co2Def;
        static ResourceDefinition Co2Def() { return co2Def != null ? co2Def : co2Def = GasDef("co2"); }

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
                var co2 = Co2Def();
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

        // The soot falls over the whole surface, so it is a poor deposit of its own ([BoschReactor] CarbonDepositQuality).
        // The game adds byproducts to the richest deposit of that kind, or starts one at quality 1; move the day's soot over.
        static List<RowResourcesData> SolidCarbon(ObjectInfo o)
        {
            var rows = new List<RowResourcesData>();
            if (o != null && o.ListRowResourcesData != null)
                foreach (var r in o.ListRowResourcesData)
                    if (r != null && r.ResourceState == RowResourcesData.EResourceState.Solid && r.ResourcesType != null && ResId(r.ResourcesType) == "volatile") rows.Add(r);
            return rows;
        }

        public static void BoschSootPrefix(Facility __instance, bool dryRun, out Dictionary<RowResourcesData, double> __state)
        {
            __state = null;
            if (dryRun || __instance.facilityDescriptor == null || __instance.facilityDescriptor.ID != BoschId || __instance.ObjectInfoData == null) return;
            __state = new Dictionary<RowResourcesData, double>();
            foreach (var r in SolidCarbon(__instance.ObjectInfoData.ObjectInfo)) __state[r] = r.Value;
        }

        public static void BoschSootPostfix(Facility __instance, Dictionary<RowResourcesData, double> __state)
        {
            if (__state == null) return;
            try
            {
                var o = __instance.ObjectInfoData.ObjectInfo;
                float q = (float)Math.Max(0.001, Plugin.BoschSootQuality.Value);
                RowResourcesData got = null, soot = null;
                double add = 0;
                foreach (var r in SolidCarbon(o))
                {
                    double was;
                    bool old = __state.TryGetValue(r, out was);
                    if (r.Value > was) { got = r; add = r.Value - was; }
                    if (old && r.MiningFactor.HasValue && Math.Abs(r.MiningFactor.Value - q) < q * 0.01f) soot = r;
                }
                if (got == null || got == soot) return;
                if (!__state.ContainsKey(got) && soot == null) { got.MiningFactor = q; return; } // the game just started this deposit
                got.Value -= add;
                if (soot != null) { soot.Value += add; return; }
                var id = new ResourceDefinitionIDSave(); id.id = got.ResourcesType.ID;
                var row = new RowResourcesData();
                row.ResourcesType = got.ResourcesType; row.ResourceState = RowResourcesData.EResourceState.Solid; row.MiningFactor = q; row.resourceTypeIDSave = id; row.Value = add;
                o.AddDeposit(row, true);
            }
            catch (Exception e) { if (chemErrors++ < 5) Plugin.Log.LogError("Bosch reactor soot kept its old deposit: " + e); }
        }

        // Building tooltip: say where things come from and go to ("Extracts (from air):", "Releases (to deposit):", "Releases (to air):").
        // A reactor that is not built yet gets the CO2 row too (the game only knows about it once one runs).
        const string StatExtracts = "Game.UI.Windows.Windows.FacilityInfoWindow.Extracts", StatReleases = "Game.UI.Windows.Windows.FacilityInfoWindow.Releases";
        const string StatItem = "<nobr><link=\"ResourceDefinition:{2}\">{0} <sprite index={1} color=white></link></nobr>"; // the game's own format

        public static void BoschStatsPostfix(FacilityBaseDescriptor __instance, Facility facility, List<ValueTuple<string, string>> __result)
        {
            if (__result == null || __instance.ID != BoschId) return;
            try
            {
                int rel = __result.FindIndex(r => r.Item1 == StatReleases);
                if (rel >= 0 && __instance.Byproducts != null)
                {
                    List<string> air = new List<string>(), ground = new List<string>();
                    foreach (var item in __result[rel].Item2.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        bool gas = false;
                        foreach (var b in __instance.Byproducts)
                            if (b.resource != null && item.Contains(":" + b.resource.ID + "\"")) gas = b.state == RowResourcesData.EResourceState.Gas;
                        (gas ? air : ground).Add(item);
                    }
                    __result.RemoveAt(rel);
                    if (air.Count > 0) __result.Insert(rel, ("Releases (to air):", string.Join(" / ", air.ToArray())));
                    if (ground.Count > 0) __result.Insert(rel, ("Releases (to deposit):", string.Join(" / ", ground.ToArray())));
                }
                int ext = __result.FindIndex(r => r.Item1 == StatExtracts);
                if (ext >= 0) __result[ext] = ("Extracts (from air):", __result[ext].Item2);
                else if (facility == null && rel >= 0)
                {
                    var co2 = Co2Def();
                    if (co2 != null) __result.Insert(rel, ("Extracts (from air):", MyExtensions.ToString(new KeyValuePair<ResourceDefinition, double>(co2, BoschCo2PerDay(__instance)), StatItem, 1)));
                }
            }
            catch (Exception e) { if (tipErrors++ < 3) Plugin.Log.LogWarning("Bosch reactor tooltip skipped: " + e); }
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
