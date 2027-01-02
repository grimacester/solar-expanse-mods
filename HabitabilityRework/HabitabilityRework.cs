// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Habitability Rework
// Where people live matters: each colony's habitability comes from what living there does to people (gravity,
// radiation dose, the gear needed outdoors, confinement, explosive air, volcanism), scored per kind of housing, and it
// drives supply use and population growth. Ships with the Teddit data (teddit.json + yaml in the same folder) that adds
// magnetic shields, lava-tube and floating cities, gravity countermeasures and water recycling.
// 2.9.4: whether a crew may land, and whether radiation allows a building, goes by the company that flies or builds, not always yours
// The water tooltip shows the sea in proportion: 71% at the ideal amount of water, 36% at half of it.
// 2.9.3: after a load its notice about a floating city no longer comes back as "production stopped".
// 2.9.2: magnetic shields without power no longer protect; where even a shield is not enough for a landing the radiation tooltip says so;
//        spin habitats in a plain orbit no longer lose points for outdoor gear; old generators in an orbit are swapped too; queued crew
//        compartments take no station slot either; the Mars shield contract can be finished with Model = Game.
// 2.9.1: the water tooltip's sea percentage goes on above 100 with the amount of water (twice the ideal = 142%); "habitability -6" no longer breaks across lines.
// 2.9.0: on Earth the oxygen tooltip always shows CO2 and adds the level before industry warmed it (0.00028 atm), a target for fixing Earth.
// 2.8.9: the oxygen tooltip gives oxygen and CO2 in atm instead of kPa, like the pressure tooltip.
// 2.8.8: the pressure tooltip gives both steps: no pressure suit from 0.15 atm, breathable from 0.35 with enough oxygen.
// 2.8.5: the pressure icon turns green at 0.35 atm, where thin air stops costing habitability (was 0.15).
// 2.8.4: floating cities no longer jiggle on worlds far from the Sun, and a see-through veil of cloud lies around their sides (CityView.cs).
// 2.8.3: the Mars shield contract pays 10 million and gives each reward once; no more error when it is finished (HabitabilityLegacy.cs).
// 2.8.0: floating cities are drawn in the clouds of the worlds that have them (CityView.cs).
// 2.7.1: crew compartments no longer take module slots at stations (they still house people).
// 2.7.0: gentle days lift a world above 100; above 100 work there is faster (GentleDays.cs).
// 2.6.0: where hot days or cold nights cost habitability, the temperature tooltip says what can even them out (EvenHints.cs).
// 2.5.2: cold-weather gear from -10 C down (was 0), cooling vest above 35 C (was 30).
// 2.5.1: water tooltip without the farm range.
// 2.5.0: yellow icons really are yellow; radiation and water in color; short water tooltip; pressure icon by suit, temperature icon never green when it costs.
// 2.4.1: the 2.4.0 bonus was never added; now it is, and the tech lists it.
// 2.4.0: Biological Machines raises Agricultural Complex output by 80% (FarmTech.cs).
// 2.3.0: gravity (natural, adjusted, ideal) and temperature tooltips in the same short style, with colors.
// 2.2.0: poisonous CO2 with enough oxygen needs a filter mask (12), without it an oxygen tank (20); oxygen, CO2 and pressure tooltips give totals in Mt.
// 2.1.2: no "Still needed" tons on worlds too small to hold an atmosphere (Realistic Climate 1.17.0 decides which).
// 2.1.0: oxygen meter by partial pressure, pressure icon by the score (OxygenMeter.cs).
// 2.0.0: split out of Realistic Climate 1.12.0 (Habitability.cs, HabitabilityLegacy.cs, Population.cs came from there,
//        histories in their headers). Settings move from realisticclimate.cfg [Habitability] / [Population] to this
//        mod's own cfg, copied once on first start. Works on any temperature model; made with Realistic Climate.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Data.ScriptableObject.Terraformation;
using Game.Info;
using HarmonyLib;
using Manager;
using ScriptableObjectScripts;
using Extensions;
using Game.UI.Windows.Elements.ObjectInfoElements;
using UnityEngine;

namespace HabitabilityRework
{
    [BepInPlugin("com.grimacester.solarexpanse.habitabilityrework", "Habitability Rework", "2.9.4")]
    [BepInDependency("com.grimacester.solarexpanse.realisticclimate", BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> HabModel, BeltDose, FieldFactor, ShieldIds;
        internal static ConfigEntry<bool> PodHousing;
        internal static ConfigEntry<double> PodExtraShare;
        internal static ConfigEntry<double> VolcanismPenalty;
        internal static ConfigEntry<double> ExplosiveAirPenalty, ShieldPeople, SpaceGcr, SolarStorms, FloatMinLift, FloatMaxTempC, SpinMaxGravity, SupplyMult, UndergroundMinDose, FacilityMaxDose;
        internal static ConfigEntry<bool> SwapOldMagnets;
        internal static ConfigEntry<double> GentleBonus, OutputPerPoint;
        internal static ConfigEntry<bool> HabTooltip, OxygenMeter, PressureMeter;
        internal static ConfigEntry<string> PopModel;
        internal static ConfigEntry<double> PopMaxRate, PopFoodYears, PopHabZero, PopHabFull;
        internal static ConfigEntry<bool> PopLog;
        internal static ConfigEntry<float> ComplexBonus;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            bool freshCfg = !File.Exists(Config.ConfigFilePath);
            HabModel = Config.Bind("Habitability", "Model", "Realistic",
                "Realistic: habitability (and so supply use) comes from gravity, radiation dose (shielded by the air column), the gear " +
                "needed to work outside, and how confined the housing is; each colony is scored by its own mix of housing and " +
                "magnetic-shield coverage. Game: the game's six-curve score (this mod's buildings then do nothing).");
            BeltDose = Config.Bind("Habitability", "BeltDoseSvPerDay", "Io:36, Europa:5.4, Ganymede:0.08, Callisto:0.0001, Jupiter:5.4",
                "Giant-planet radiation belt dose on the bare surface, Sv per day (Ringwald and others). Stations orbiting these bodies get it too (Jupiter: a station at about Europa's distance).");
            FieldFactor = Config.Bind("Habitability", "MagneticFieldFactor", "Earth:0.5",
                "Bodies with their own magnetic field: cosmic-ray dose multiplier. Stations near them are also shielded.");
            ShieldIds = Config.Bind("Habitability", "ShieldFacilities",
                "build_hab_settlement_shield, build_hab_deployed_shield, build_hab_station_shield, module_hab_deployable_shield, build_terraform_magnet, build_terraform_space_magnet",
                "Facility ids that count as one magnetic shield per working unit (the old magnetosphere generators included).");
            ShieldPeople = Config.Bind("Habitability", "ShieldPeople", 500.0, "People one magnetic shield covers.");
            SpaceGcr = Config.Bind("Habitability", "SpaceCosmicRaysMSv", 660.0, "Cosmic-ray dose in open space, mSv per year (Curiosity cruise: 670).");
            ExplosiveAirPenalty = Config.Bind("Habitability", "ExplosiveAirPenalty", 20.0,
                "Habitability lost where the air is explosive (methane 0.25-0.84 or hydrogen 0.2-14 parts per part of oxygen, with at least 12% / 5% oxygen in the air; more fuel than that is too rich to burn): fire and blast risk for everyone, indoors too. Space stations are exempt.");
            VolcanismPenalty = Config.Bind("Habitability", "VolcanismPenalty", 20.0,
                "Habitability lost per unit of the game's volcanism (penalty = (1 - extremeVolcanism) x this; Io 0.52 -> -10). Quakes, lava fields, sulfur frost: serious but local, settlers pick quiet sites. Stations exempt.");
            SolarStorms = Config.Bind("Habitability", "SolarStormsMSvAt1AU", 100.0, "Average solar-storm dose unshielded at 1 AU, mSv per year (falls with 1/d^2).");
            FloatMinLift = Config.Bind("Habitability", "FloatingCityMinLift", 0.4,
                "Floating cities need outside air at least this much denser (kg/m3) than their own 20 C breathable air at the same pressure. " +
                "Titan ~3.6, Venus at 1 bar ~0.5, Earth ~0.");
            PodHousing = Config.Bind("Habitability", "CrewCompartmentHousing", true,
                "Crew compartments unloaded at a body or station house people the habitats cannot, at a supply rate between housed and over-capacity (see CrewCompartmentExtraShare). Habitats fill first; pods do not raise the population cap. false = the game's rule (everyone over capacity pays the full extra share).");
            PodExtraShare = Config.Bind("Habitability", "CrewCompartmentExtraShare", 0.5,
                "Extra supply share for people living in crew compartments, on top of the housed 0.5. Game over-capacity = 1 (3x housed); 0.5 = 2x housed; 0 = like housed.");
            SupplyMult = Config.Bind("Habitability", "SupplyMultiplier", 5.0,
                "Colony supply use x this (game 1). With 5, a 1,000-person colony at habitability ~40 eats about 1 supply a day. " +
                "This mod's life support returns 0.53 water per supply eaten (recycling: 53% of the farm water with no techs, 90% with all hydroponic techs).");
            UndergroundMinDose = Config.Bind("Habitability", "UndergroundMinDoseMSv", 20.0,
                "Underground habitats and lava-tube cities can be built only where a surface habitat would get at least this dose (mSv/yr), " +
                "or where the surface is unlivable. Titan, Earth and Venus-like thick air: no need to dig in. 0 = anywhere.");
            FacilityMaxDose = Config.Bind("Habitability", "FacilityMaxDoseMSv", 1000.0,
                "Facilities the game limits by radiation (farms and the like) can be built where the outdoor dose is below this (mSv/yr), " +
                "using this mod's dose with your shields. 1000 = radiation sickness for field workers over time.");
            SwapOldMagnets = Config.Bind("Habitability", "SwapOldMagnetosphereGenerators", true,
                "Planet-wide magnetosphere generators already built (later start epochs, old saves) become Settlement Magnetic Shields, one for one.");
            FloatMaxTempC = Config.Bind("Habitability", "FloatingCityMaxTempC", 50.0, "Floating cities cannot sit in air hotter than this (cooling a kilometre-wide hull).");
            SpinMaxGravity = Config.Bind("Habitability", "SpinHabitatMaxGravity", 0.5, "Spin habitats are offered where surface gravity is below this (m/s2).");
            HabTooltip = Config.Bind("Habitability", "Tooltip", true, "Habitability tooltip: LIVING HERE section with every housing option and the recommended one.");
            OxygenMeter = Config.Bind("Habitability", "BreathableOxygenMeter", true,
                "The composition icon and tooltip show the oxygen's own pressure (breathable from 0.16 to 0.49 atm) and the tons still needed, instead of the game's 19.5% share of the air. Needs Model = Realistic and Tooltip = true.");
            PressureMeter = Config.Bind("Habitability", "ComfortPressureMeter", true,
                "The pressure icon is red where people need a full pressure suit, yellow where a counterpressure suit or a sealed oxygen mask is enough or the air is too dense, green from 0.35 to 3 atm, where pressure costs no habitability. Needs Model = Realistic and Tooltip = true.");
            GentleBonus = Config.Bind("Habitability", "GentleDaysBonus", 5.0, "Habitability points for a small difference between day and night, where people live on the surface and need no gear outdoors: none at +-20 C, all of them at +-5 C. Can lift a world above 100. 0 = off.");
            OutputPerPoint = Config.Bind("Habitability", "OutputPercentPerPointAbove100", 1.0, "How many percent faster your mines, factories, farms and labs work on a world for each habitability point above 100. 0 = off.");
            PopModel = Config.Bind("Population", "GrowthModel", "Habitability",
                "Habitability: yearly growth = (housing + food + habitability) / 3 x MaxRate. Housing is the game's own term; food = years the stockpile " +
                "lasts / FoodYears (1 whenever intake covers use; negative when empty and short, as in the game); habitability = (score - HabitabilityZero) / " +
                "(HabitabilityFull - HabitabilityZero), -1..1. Comm-sat bonus and minimum population stay the game's. Game: the game's rule " +
                "((housing + food) / 2 x 1%, food = stockpile / the body's year in days + daily surplus; habitability not used).");
            PopMaxRate = Config.Bind("Population", "MaxRate", 0.01, "Growth per year when housing, food and habitability are all at their best (game 0.01; the game has no deaths, so this is net growth). Comm-sats add up to 10% of it.");
            PopFoodYears = Config.Bind("Population", "FoodYears", 5.0, "Years of supply in stock (at the current shortfall) that count as fully fed.");
            PopHabZero = Config.Bind("Population", "HabitabilityZero", 50.0, "Habitability score that adds nothing to growth. Lower scores pull growth down.");
            PopHabFull = Config.Bind("Population", "HabitabilityFull", 100.0, "Habitability score that counts fully.");
            PopLog = Config.Bind("Population", "LogGrowth", true, "Write each colony's yearly growth and its parts to the BepInEx log.");
            ComplexBonus = Config.Bind("Farming", "BiologicalMachinesComplexBonus", 80f, new ConfigDescription(
                "Output bonus (%) the Biological Machines tech gives the Agricultural Complex. 80 = 0.56 water per supply, just under hydroponics with all its techs (0.59). " +
                "Above 88 the 0.53 water returned per supply eaten would create water. 0 = the game's rule (no bonus). Restart the game after changing it.",
                new AcceptableValueRange<float>(0f, 88f)));
            if (freshCfg) CopyFromRealisticClimate();
            Config.SettingChanged += (s, e) => Hab.ReloadHab();
            Hab.ReloadHab();

            int ok = 0;
            var h = new Harmony("com.grimacester.solarexpanse.habitabilityrework");
            try
            {
                // which body owns which climate parameters (Realistic Climate used to tell us this)
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateTemperature");
                h.Patch(m, postfix: new HarmonyMethod(typeof(Plugin), nameof(TempPostfix)) { priority = Priority.Last });
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateTemperature hook failed: " + e); }
            Hab.PatchHab(h, ref ok);
            Hab.PatchPopulation(h, ref ok);
            FarmTech.Patch(h, ref ok);
            Hab.PatchThrive(h, ref ok);
            CityView.Init(Config, h, ref ok);
            Log.LogInfo("Habitability Rework 2.9.4: " + ok + " hooks; habitability " + HabModel.Value + ", supply x" +
                SupplyMult.Value.ToString("0.##", CultureInfo.InvariantCulture) + ", population growth " + PopModel.Value +
                " (max " + (PopMaxRate.Value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%/yr)");
        }

        static void TempPostfix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo)
        {
            if (__instance == null || objectInfo == null) return;
            var m = ObjectInfoManager.Instance;
            if (m != null && ReferenceEquals(objectInfo, m.mainObjectInfoSun)) return;
            try { Hab.RememberOwner(__instance, objectInfo); }
            catch (Exception e) { Log.LogWarning("habitability update for " + Hab.SafeName(objectInfo) + " skipped: " + e.Message); }
        }

        // First start: take the [Habitability] and [Population] values the player had in Realistic Climate's cfg (before 2.0.0
        // they lived there). Only keys this mod knows; anything else in that file is left alone.
        void CopyFromRealisticClimate()
        {
            try
            {
                string rc = Path.Combine(Paths.ConfigPath, "com.grimacester.solarexpanse.realisticclimate.cfg");
                if (!File.Exists(rc)) return;
                string section = null; int n = 0;
                foreach (var raw in File.ReadAllLines(rc))
                {
                    var l = raw.Trim();
                    if (l.StartsWith("[") && l.EndsWith("]")) { section = l.Substring(1, l.Length - 2); continue; }
                    if (l.Length == 0 || l.StartsWith("#") || (section != "Habitability" && section != "Population")) continue;
                    int eq = l.IndexOf('='); if (eq <= 0) continue;
                    var key = l.Substring(0, eq).Trim(); var val = l.Substring(eq + 1).Trim();
                    ConfigEntryBase entry;
                    if (Config.ContainsKey(new ConfigDefinition(section, key)) && (entry = Config[new ConfigDefinition(section, key)]) != null)
                    {
                        try { entry.SetSerializedValue(val); n++; } catch { }
                    }
                }
                Config.Save();
                Log.LogInfo("Settings copied from Realistic Climate's cfg (" + n + " values); they now live in this mod's cfg.");
            }
            catch (Exception e) { Log.LogWarning("Could not copy settings from Realistic Climate's cfg: " + e.Message); }
        }

        // Realistic Climate's extra volcanic heat, for the volcanism tooltip; 0 when it is not installed.
        static System.Reflection.FieldInfo rcVolcanic;
        static bool rcLooked;
        internal static double VolcanicHeatWm2()
        {
            if (!rcLooked)
            {
                rcLooked = true;
                var t = AccessTools.TypeByName("RealisticClimate.Plugin");
                if (t != null) rcVolcanic = AccessTools.Field(t, "VolcanicHeat");
            }
            try { var e = rcVolcanic != null ? rcVolcanic.GetValue(null) as ConfigEntry<double> : null; return e != null ? e.Value : 0; }
            catch { return 0; }
        }
    }

    // Small helpers the climate mod used to provide.
    static partial class Hab
    {
        // Realistic Climate decides which worlds are too small to hold an atmosphere; without it every world can.
        static Func<ObjectInfo, bool> rcHoldsAir;
        static bool rcHoldsLooked;
        static bool HoldsAir(ObjectInfo o)
        {
            if (!rcHoldsLooked)
            {
                rcHoldsLooked = true;
                var t = AccessTools.TypeByName("RealisticClimate.SmallWorlds");
                var m = t != null ? AccessTools.Method(t, "HoldsAir") : null;
                if (m != null) rcHoldsAir = (Func<ObjectInfo, bool>)Delegate.CreateDelegate(typeof(Func<ObjectInfo, bool>), m);
            }
            return rcHoldsAir == null || rcHoldsAir(o);
        }

        const double Atm = 101325;
        static string F(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }
        static bool IsSun(ObjectInfo o) { var m = ObjectInfoManager.Instance; return m != null && ReferenceEquals(o, m.mainObjectInfoSun); }
        static bool Matches(ObjectInfo o, string name)
        {
            return (o.idTranslation != null && o.idTranslation.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)) ||
                   string.Equals(SafeName(o), name, StringComparison.OrdinalIgnoreCase);
        }

        internal static string SafeName(ObjectInfo o)
        {
            try { return o.ObjectName; } catch { return o.idTranslation ?? "?"; }
        }

        static Dictionary<string, double> NameMap(ConfigEntry<string> e)
        {
            var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in (e.Value ?? "").Split(','))
            {
                var p = item.Split(':');
                double q;
                if (p.Length == 2 && p[0].Trim().Length > 0 && double.TryParse(p[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out q)) d[p[0].Trim()] = q;
                else if (item.Trim().Length > 0) Plugin.Log.LogWarning(e.Definition.Section + "." + e.Definition.Key + ": \"" + item.Trim() + "\" is not name:number");
            }
            return d;
        }

        static List<KeyValuePair<ResourceDefinition, double>> GasRows(ObjectInfo o)
        {
            var gases = new List<KeyValuePair<ResourceDefinition, double>>();
            var rows = o.ListRowResourcesData;
            if (rows != null)
                foreach (var grp in rows.Where(r => r != null && r.ResourceState == RowResourcesData.EResourceState.Gas && r.Value > 0 && r.ResourcesType != null).GroupBy(r => r.ResourcesType))
                    gases.Add(new KeyValuePair<ResourceDefinition, double>(grp.Key, grp.Sum(r => r.Value)));
            return gases;
        }

        static string ResId(ResourceDefinition r)
        {
            string s = null;
            try { s = r.ID; } catch { }
            if (string.IsNullOrEmpty(s)) s = r.name ?? "";
            return s.ToLowerInvariant().Replace("id_resource_", "");
        }
    }
}
