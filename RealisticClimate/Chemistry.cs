// Realistic Climate 1.11.0
// Air chemistry: methane and hydrogen do not last in air with oxygen. Once a month, before the game's climate update:
//   CH4 + 2 O2 -> CO2 + 2 H2O,  H2 + 1/2 O2 -> H2O   (mass is conserved; the water snows, rains or stays vapour by the game's own rule)
// Pace (tuned for play, not real time): a share k of the scarcer partner a year, k = Base x sqrt(sunlight / Earth's) x humidity (1-3),
// plus a small constant part so the scarcer gas really runs out. Body-independent: everything comes from the body's own air and light.
//
// Credit: the idea of this chemistry, the humidity reference (1.6% vapour), the autoignition temperatures and the methane
// limits used by Flammable (Habitability.cs) come from Lazy Ranma's Alternative Habitability Model
// (https://github.com/lazyranma/SEAlternativeHabitabilityModel, MIT). The code here is our own. Altered: play pace
// (~100 years on a mirror-lit Titan) instead of Earth-like lifetimes that depend on oxygen pressure; the pace follows the
// scarcer gas and ends; humidity speeds it up 3x, not 40x; fire only above autoignition, no spark fires in colder air.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        const double ChemBase = 0.065;     // per year at Earth's sunlight in dry air: Titan at 0.32 of Earth's light -> ~100 years
        const double ChemTail = 0.001;     // share of all the air's moles added to the scarcer partner, so the reaction ends
        const double ChemHydrogen = 4;     // hydrogen against methane
        const double ChemKeep = 1;         // t of each gas left in the air: an emptied row could upset the game's own sums
        const double IgniteH2 = 773, IgniteCH4 = 853; // K, autoignition

        internal struct Reaction
        {
            public double ch4, h2, o2, water, co2; // t per month
            public double years;                   // until the scarcer partner is used up (longest of the two reactions)
            public bool oxygenShort;
            public double o2Needed, o2Now;         // t: oxygen to burn all the fuel gas, and what the air has
        }

        // Pure arithmetic (t, K): what one month does to the air.
        internal static Reaction React(double ch4, double h2, double o2, double airMoles, double sunlight, double waterShare, double Tmax, double speed)
        {
            var r = new Reaction();
            double nO = Math.Max(0, o2 - ChemKeep) / 32, nC = Math.Max(0, ch4 - ChemKeep) / 16, nH = Math.Max(0, h2 - ChemKeep) / 2;
            double k = ChemBase / 12 * Math.Max(0, speed) * Math.Sqrt(Math.Max(0, sunlight)) * (1 + 2 * Math.Min(1, Math.Max(0, waterShare) / 0.016));
            double tail = ChemTail * airMoles;
            r.oxygenShort = nO < 2 * nC + nH / 2;
            double dH = Extent(Math.Min(nH, 2 * nO), k * ChemHydrogen, tail, speed > 0 && Tmax >= IgniteH2, ref r.years);
            nO -= dH / 2;
            double dC = Extent(Math.Min(nC, nO / 2), k, tail, speed > 0 && Tmax >= IgniteCH4, ref r.years);
            r.h2 = dH * 2; r.ch4 = dC * 16; r.o2 = (dH / 2 + 2 * dC) * 32; r.water = (dH + 2 * dC) * 18; r.co2 = dC * 44;
            return r;
        }
        static double Extent(double limit, double k, double tail, bool hot, ref double years)
        {
            if (!(limit > 0)) return 0;
            if (hot) return limit;
            if (!(k > 0) || !(tail > 0)) return 0;
            years = Math.Max(years, Math.Log((limit + tail) / tail) / k / 12);
            return Math.Min(limit, k * (limit + tail));
        }

        internal static void PatchChemistry(Harmony h, ref int ok)
        {
            try
            {
                h.Patch(AccessTools.Method(typeof(ObjectInfo), "OnEachMonthUpdateHabitabilityAndVisualization"), prefix: new HarmonyMethod(typeof(Climate), "ChemistryPrefix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("air chemistry hook failed: " + e); }
        }

        static readonly Dictionary<ObjectInfo, int> chemMonths = new Dictionary<ObjectInfo, int>();
        static int chemErrors;

        static bool ChemistryOf(ObjectInfo o, out Reaction r)
        {
            r = new Reaction();
            if (!Plugin.Realistic || !Plugin.Chemistry.Value || o == null || o.IsInGameDestroy || IsSun(o) || IsSpace(o)) return false;
            var rows = o.ListRowResourcesData;
            if (rows == null || rows.Count == 0) return false;
            var gases = GasRows(o);
            double ch4 = 0, h2 = 0, o2 = 0, moles = 0, water = 0;
            foreach (var kv in gases)
            {
                string id = ResId(kv.Key);
                double M; if (!Molar.TryGetValue(id, out M)) M = 30;
                moles += kv.Value / M;
                if (id == "fuel") ch4 = kv.Value; else if (id == "hydrogen") h2 = kv.Value; else if (id == "oxygen") o2 = kv.Value; else if (id == "water") water = kv.Value / M;
            }
            if (!(o2 > ChemKeep) || !(ch4 > ChemKeep || h2 > ChemKeep) || !(moles > 0)) return false;
            var hp = o.HabitabilityParameters;
            if (hp == null || !(hp.pressure > 0.001) || GiantHeat(o, hp, gases, hp.pressure).HasValue) return false;
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            r = React(ch4, h2, o2, moles, Sunlight(hp, o) / 1361, water / moles, hp.MaxTemperature - ts.minKelwin, Plugin.ChemistrySpeed.Value);
            r.o2Needed = 4 * ch4 + 8 * h2; r.o2Now = o2;
            return r.o2 > 0 && !double.IsNaN(r.o2) && !double.IsInfinity(r.o2);
        }

        public static void ChemistryPrefix(ObjectInfo __instance)
        {
            var o = __instance;
            try
            {
                Reaction r;
                if (!ChemistryOf(o, out r)) return;
                ResourceDefinition water = WaterDef(o), co2 = r.co2 > 0 ? GasDef("co2") : null;
                if (water == null || (r.co2 > 0 && co2 == null)) return; // never take gas without giving back its products
                TakeGas(o, "fuel", r.ch4); TakeGas(o, "hydrogen", r.h2); TakeGas(o, "oxygen", r.o2);
                AddGas(o, water, r.water);
                if (r.co2 > 0) AddGas(o, co2, r.co2);
                int n; chemMonths.TryGetValue(o, out n);
                if (n % 12 == 0)
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "air chemistry {0}: this month {1:0.#} t methane + {2:0.#} t hydrogen + {3:0.#} t oxygen -> {4:0.#} t water + {5:0.#} t CO2; {6} used up in ~{7:0} years",
                        SafeName(o), r.ch4, r.h2, r.o2, r.water, r.co2, r.oxygenShort ? "oxygen" : "fuel", r.years));
                chemMonths[o] = n + 1;
            }
            catch (Exception e) { if (chemErrors++ < 5) Plugin.Log.LogError("air chemistry for " + SafeName(o) + " skipped: " + e); }
        }

        static ResourceDefinition GasDef(string id)
        {
            foreach (var r in Resources.FindObjectsOfTypeAll<ResourceDefinition>()) if (r != null && ResId(r) == id) return r;
            return null;
        }

        static List<RowResourcesData> RowsOf(ObjectInfo o, string id)
        {
            return o.ListRowResourcesData.Where(r => r != null && r.ResourcesType != null && r.ResourceState == RowResourcesData.EResourceState.Gas && ResId(r.ResourcesType) == id).ToList();
        }

        static void TakeGas(ObjectInfo o, string id, double t)
        {
            if (!(t > 0)) return;
            var rows = RowsOf(o, id);
            double all = rows.Sum(r => Math.Max(0, r.Value));
            if (!(all > 0)) return;
            foreach (var r in rows) if (r.Value > 0) r.Value = Math.Max(0, r.Value - t * r.Value / all);
        }

        static void AddGas(ObjectInfo o, ResourceDefinition def, double t)
        {
            if (!(t > 0)) return;
            var row = RowsOf(o, ResId(def)).FirstOrDefault();
            if (row != null) { row.Value += t; return; }
            // a new gas in this air: the row the game's own condensation step makes (UpdateDepositStates)
            row = new RowResourcesData { ResourceState = RowResourcesData.EResourceState.Gas, MiningFactor = 1f, ResourcesType = def, Value = t };
            row.resourceTypeIDSave = new ResourceDefinitionIDSave { id = def.ID };
            bool explored = false;
            try { var d = o.GetObjectInfoData(Player()); explored = d != null && d.listExploredResourcesRows.All(x => x.Value >= 1); } catch { }
            o.AddDeposit(row, explored);
        }

        // Pressure tooltip, under the gas list.
        static string ChemistryNote(ObjectInfo o)
        {
            Reaction r;
            try { if (!ChemistryOf(o, out r)) return null; } catch { return null; }
            string fuel = r.ch4 > 0 && r.h2 > 0 ? "Methane and hydrogen are" : r.ch4 > 0 ? "Methane is" : "Hydrogen is";
            if (r.years <= 0) return "\n" + fuel + " burning in the hot air.\n";
            return "\n" + fuel + " reacting with oxygen: +" + Mass(r.water * 12) + " water" + (r.co2 > 0 ? ", +" + Mass(r.co2 * 12) + " CO2" : "") + " a year. The " +
                   (r.oxygenShort ? "oxygen" : "fuel gas") + " runs out in about " + F(Math.Max(1, r.years), "0") + " years." +
                   (r.oxygenShort ? " Burning all the " + (r.ch4 > 0 && r.h2 > 0 ? "methane and hydrogen" : r.ch4 > 0 ? "methane" : "hydrogen") + " takes " + Mass(r.o2Needed) + " of oxygen (" + Mass(r.o2Now) + " now)." : "") + "\n";
        }

        // (these lived in Habitability.cs before 1.13.0)
        static bool IsStation(ObjectInfo o)
        {
            try { return o.SpaceStationConstructionFacility || o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility; } catch { return false; }
        }
        static bool IsSpace(ObjectInfo o)
        {
            if (o == null) return false;
            if (IsStation(o)) return true;
            var t = o.objectTypes;
            return t == Data.EObjectTypes.Orbit || t == Data.EObjectTypes.Other || t == Data.EObjectTypes.Spacecraft || t == Data.EObjectTypes.SolarOrbit;
        }
        static Game.Company Player()
        {
            try { return MonoBehaviourSingleton<GameManager>.Instance.Player; } catch { return null; }
        }
    }
}
