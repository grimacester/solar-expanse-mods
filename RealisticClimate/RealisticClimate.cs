// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Realistic Climate
// Replaces the greenhouse part of the game's temperature model, and its fixed albedo, so planets settle at their
// real temperatures (Earth 15 C instead of 62 C, Venus 464 C, Mars -61 C, Titan -178 C, giant planets at their 1 bar
// temperatures) and respond to changes in their air, water and ice the way real planets do.
//
// The game (HabitabilityParametersNew::UpdateTemperature, build 0.26.12.2.15):
//   T = T_eq x (1 + c x sum tau_i)^1/4, T_eq from sunlight (incl. mirrors and shades), a fixed albedo and internal heat,
//   tau_i = curve_i(p_i) x (p_i / g)^k, one hand-drawn curve per gas. Its water vapour curve peaks around 10 kPa, so
//   on a wet planet more vapour -> hotter -> more vapour (loop gain ~1.6 at Earth); Earth runs away to ~62 C, the
//   gas giants to thousands of degrees. The albedo never changes.
// This mod (test harness: node sim\run.js; fit: node sim\fit.js):
//   Greenhouse, per gas: A ln(1 + u/U) (P / 1 atm)^n, u = p_i / g (gas column, kg/m2): absorption bands that saturate
//     (doubling CO2 adds a fixed amount); plus collision-induced absorption of gas pairs, (P_atm P_Pa / g) sum_ij
//     x_i x_j b_ij, b_ij = (B_i + B_j) / 2 unless the pair has its own number (N2-CH4 is ~15x N2-N2: most of Titan's
//     greenhouse is methane, as McKay et al. 1991 found); plus the infrared effect of water clouds.
//   Albedo, layer by layer across the solar spectrum: organic haze from methane (needs CH4 / (CO2 + O2) > 0.1; it
//     absorbs sunlight high up: Titan's -9 K anti-greenhouse); a sulfuric acid deck on bodies that have one (Venus;
//     it scales with the air column, since its sulfur goes with the air); water clouds (cover from the vapour column,
//     Earth 67%); Rayleigh scattering (per-gas cross-sections, lambda^-4); the surface: ocean 0.06, ice and snow 0.5
//     where the latitude temperature profile is below -10 C (needs water, and air for weather), land. Earth, Venus,
//     Mars and Titan are calibrated so their real state gives the game's albedo; airless bodies keep the game's.
//   T^4 = T_eq^4 (1 - gamma/2) (1 + 3/4 tau), gamma = share of absorbed sunlight taken up by haze.
//   Giant planets (no surface) report the temperature at the 1 bar level: T_eff from sunlight plus their real
//     internal heat, and the opacity of the gas column above 1 bar.
// Fitted to Earth 15 C, Venus 464 C, Mars -63 C, Titan -179 C (-188 C with no methane, +9 K without haze),
// 2.9 K per CO2 doubling (real ~3 K), Earth clear-sky albedo ~0.17 (all-sky 0.29), cloud effect -43 / +28 W/m2.
// Condensation (HabitabilityParametersNew::UpdateDepositStates) is the game's (vapour at saturation for the mean
// temperature; its water numbers give about half the real vapour pressure, the ~50% humidity of real air), except:
//   * giant planets skip it: their gases are mixed through a hot interior. Giants.ThawFrozenGases puts gas the game
//     froze out of them back in the air;
//   * a gas above its critical temperature cannot be liquid or ice (H2 33 K, N2 126 K, CH4 191 K, CO2 304 K ...);
//   * Phases.RealBoilingPoints: methane boils at Phases.MethaneBoilingK (124 K: half the real vapour pressure, like
//     the game's water; real 111.7 K, game 88 K so it could never rain on Titan), melts at 90.7 K, triple point
//     0.115 atm; CO2 sublimes at 194.7 K at 1 atm (game used its 217 K triple point).
// To force a gas to evaporate, the mod stores a huge saturation pressure for it before the game's condensation step
// (the game lets a stored value fall only 10% per update, so the gas share goes to 100%) and removes it after.
// 1.2.6: GASES section in the Pressure tooltip, each gas by volume and mass (GasList.cs).
// 1.12.1: the Magnetospheres map layer shows every body's field (MagnetosphereLayer.cs).
// 1.12.0: shades and mirrors shrink the day/night swing (WaterAndSwing.cs). Idea of this and of 1.11.0: Lazy Ranma, see README, Credits.
// 1.11.0: air chemistry (Chemistry.cs): methane and hydrogen react with oxygen into water and CO2; explosive air counts
//        hydrogen and has an upper (too rich) limit.
// 1.2.4: fuel (methane) liquid down to Phases.MethaneMeltingK 75 K, a methane-ethane-nitrogen lake mix (Titan's
//        lakes froze solid at 86 K with pure methane's 90.7 K).
// 1.2.3: WATER section in the Temperature tooltip; realistic day/night swing (WaterAndSwing.cs).
// 1.2.0: albedo from air, clouds, haze, ice and oceans; gas pairs (N2-CH4); haze anti-greenhouse; critical
//        temperatures; giant planets thaw their frozen gases; methane boils at 124 K.
// 1.1.1: the Sun keeps the game's numbers. 1.1.0: giants keep their gases, real boiling points. 1.0.0: first version.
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
    [BepInPlugin("com.grimacester.solarexpanse.realisticclimate", "Realistic Climate", "1.12.1")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> MagnetLayer;
        internal static ConfigEntry<string> Model, GiantPlanets, Pairs, LandAlbedo, DarkIce, Clouds, Sulfuric, Haze;
        internal static ConfigEntry<double> Broadening, GiantMinAtm, GiantOpacity, GiantOpacityTempExp, LogChangeK, OceanAlbedo, IceAlbedo, MethaneBoilingK, MethaneMeltingK;
        internal static ConfigEntry<bool> LogTemps, GiantsKeepGases, GiantsThaw, RealBoiling, CriticalPoint, DynamicAlbedo, SaturationNow;
        internal static ConfigEntry<double> RainSpeed, ThermalInertia, MaxSwingShare;
        internal static ConfigEntry<bool> DaySwing, SwingLight, WaterTooltip, GasTooltip;
        internal static ConfigEntry<string> HabModel, BeltDose, FieldFactor, ShieldIds;
        internal static ConfigEntry<bool> PodHousing;
        internal static ConfigEntry<double> PodExtraShare;
        internal static ConfigEntry<double> VolcanismPenalty, VolcanicHeat;
        internal static ConfigEntry<double> ExplosiveAirPenalty, ShieldPeople, SpaceGcr, SolarStorms, FloatMinLift, FloatMaxTempC, SpinMaxGravity, SupplyMult, UndergroundMinDose, FacilityMaxDose;
        internal static ConfigEntry<bool> SwapOldMagnets;
        internal static ConfigEntry<bool> HabTooltip;
        internal static ConfigEntry<string> PopModel;
        internal static ConfigEntry<double> PopMaxRate, PopFoodYears, PopHabZero, PopHabFull;
        internal static ConfigEntry<bool> PopLog, Chemistry;
        internal static ConfigEntry<double> ChemistrySpeed;
        internal static ConfigEntry<string> SolarDays, ReleaseMt;
        internal static IEnumerable<double> ReleaseAmounts()
        {
            foreach (var p in (ReleaseMt.Value ?? "").Split(','))
            {
                double v;
                if (double.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) yield return v;
            }
        }
        internal static readonly Dictionary<string, ConfigEntry<string>> GasEntries = new Dictionary<string, ConfigEntry<string>>();
        internal static bool Realistic => string.Equals(Model.Value, "Realistic", StringComparison.OrdinalIgnoreCase);

        // cfg key, game resource id (without id_resource_), default "A, U, B" (sim\fitted.json)
        static readonly string[][] Gases =
        {
            new[] { "CO2", "co2", "0.04199, 0.0352, 1.448e-6" },
            new[] { "Water", "water", "0.1613, 11.84, 1.0e-5" },
            new[] { "Nitrogen", "nitrogen", "0, 1, 1.94e-6" },
            new[] { "Methane", "fuel", "0.02, 0.01, 0" },
            new[] { "Hydrogen", "hydrogen", "0, 1, 4.0e-6" },
            new[] { "Oxygen", "oxygen", "0, 1, 1.0e-7" },
            new[] { "NobleGas", "noblegas", "0, 1, 0" },
            new[] { "Helium3", "hel3", "0, 1, 0" },
        };

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Model = Config.Bind("Climate", "Model", "Realistic",
                "Realistic = greenhouse effect and albedo fitted to real planets (Earth 15 C, Venus 464 C, Mars -61 C, Titan -178 C, " +
                "giant planets at their 1 bar temperatures), with the condensation changes below. Game = the game's own model, " +
                "unchanged. Takes effect at the next climate update (a game day or so).");
            foreach (var g in Gases)
                GasEntries[g[1]] = Config.Bind("Gases", g[0], g[2],
                    "A, U, B for " + g[0] + ". Band absorption = A ln(1 + u/U) (P/1 atm)^PressureBroadening, u = partial pressure / gravity " +
                    "(kg/m2), P = surface pressure (atm). B = collision-induced absorption; a pair of gases uses the mean of their B " +
                    "unless Pairs gives it. " + GasNote(g[1]));
            Pairs = Config.Bind("Gases", "Pairs", "fuel+nitrogen: 5.916e-5, nitrogen+nitrogen: 4.115e-6",
                "Collision-induced absorption of gas pairs (resource ids; fuel = methane). Optical depth = (P_atm x P_Pa / g) x " +
                "sum over pairs of x_i x_j b_ij (x = mole fraction). N2-CH4 (with the H2 methane makes) is most of Titan's greenhouse.");
            Broadening = Config.Bind("Gases", "PressureBroadening", 0.33,
                "Exponent n: how much a thicker atmosphere widens the absorption bands (A term).");
            DynamicAlbedo = Config.Bind("Albedo", "Dynamic", true,
                "Albedo from the body's air, clouds, haze, oceans and ice (true) or the game's fixed number (false; Titan's " +
                "haze still absorbs sunlight high up).");
            OceanAlbedo = Config.Bind("Albedo", "Ocean", 0.06, "Albedo of open water.");
            IceAlbedo = Config.Bind("Albedo", "IceAndSnow", 0.50, "Albedo of ice and snow (sea ice and snow mixed).");
            LandAlbedo = Config.Bind("Albedo", "Land", "Earth:0.20, Venus:0.15, Titan:0.20",
                "Bare-ground albedo of bodies whose game albedo includes clouds or haze. Other bodies: the game's albedo.");
            DarkIce = Config.Bind("Albedo", "DarkIce", "Titan:0.20",
                "Bodies whose ice is coated (Titan: organic haze fallout), with its albedo.");
            Clouds = Config.Bind("Albedo", "WaterClouds", "0.85, 0.269, 0.5, 0.32, 0.24, 0.28",
                "cMax, K, a, R, tauIR, irExp. Cloud cover = cMax x^a / (x^a + K), x = water vapour column / Earth's (67% at Earth); " +
                "R = reflectance of a cloudy column; infrared optical depth = tauIR (cover / Earth's) x^irExp.");
            Sulfuric = Config.Bind("Albedo", "SulfuricClouds", "Venus:30",
                "Bodies with a sulfuric acid cloud deck, and its optical depth with their real air (the deck scales with the air left).");
            Haze = Config.Bind("Albedo", "OrganicHaze", "0.40, 0.10",
                "absorb, reflect: share of sunlight a full methane haze absorbs high up and reflects (Titan). It forms when " +
                "CH4 / (CO2 + O2) > 0.1 and is full above 0.2.");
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
            GiantsThaw = Config.Bind("Giants", "ThawFrozenGases", true,
                "Realistic model, with KeepGasesMixed: gas the game froze out of a giant planet (its ice and liquid rows) goes " +
                "back into its air at the next climate update.");
            RealBoiling = Config.Bind("Phases", "RealBoilingPoints", true,
                "Realistic model: methane (the game's fuel gas) boils at MethaneBoilingK, melts at MethaneMeltingK, triple point 0.115 atm " +
                "(game 88 K, 65 K, 0.15 atm: it could never rain or pool on Titan); CO2 sublimes at 194.7 K at 1 atm (game 217 K). " +
                "Only the game's condensation step reads these numbers.");
            MethaneBoilingK = Config.Bind("Phases", "MethaneBoilingK", 124.0,
                "Methane boiling point the condensation step uses. 124 K holds methane at about half its real vapour pressure " +
                "(0.08 atm at 94 K, real 0.16): the ~50% humidity of real air (Titan: 45-50%), as the game's water numbers do. " +
                "Real boiling point 111.7 K.");
            MethaneMeltingK = Config.Bind("Phases", "MethaneMeltingK", 75.0,
                "Melting point the condensation step uses for the game's fuel (methane) liquid. Titan's lakes and rain are a " +
                "methane-ethane-nitrogen mix that stays liquid well below pure methane's 90.7 K (eutectic about 72 K, " +
                "lab studies 2016-2024), so 75 K. Set 90.7 for pure methane (lakes freeze below -182.5 C).");
            CriticalPoint = Config.Bind("Phases", "CriticalTemperatures", true,
                "Realistic model: a gas above its critical temperature cannot be liquid or ice at any pressure " +
                "(H2 33 K, N2 126 K, Ar 151 K, O2 155 K, CH4 191 K, CO2 304 K, water 647 K). The game condenses any gas above " +
                "its saturation pressure.");
            SaturationNow = Config.Bind("Phases", "SaturationFollowsTemperature", true,
                "Realistic model: each gas's saturation pressure follows the current temperature at once. The game lets the stored " +
                "value move only 10% per climate update (about a month), so after a big change (switching to this model, mirrors, " +
                "shades) rain and evaporation wait for years: Luna, cooled from 296 C to 34 C, would hold its excess water vapour " +
                "about 7 more years. The speed at which vapour then rains out or evaporates is still the game's.");
            RainSpeed = Config.Bind("Phases", "RainSpeed", 5.0,
                "Realistic model: multiplies how fast vapour rains or snows out of the air, and how fast water evaporates, " +
                "toward the saturation pressure (the game's effectiveAtmosphereForVaporizationParameter). 1 = the game's speed: " +
                "Earth's excess vapour shrinks by about 63% every 4 years. Real air takes days to weeks; 5 = under a year.");
            DaySwing = Config.Bind("DayNight", "RealisticSwing", true,
                "Realistic model: the day/night temperature swing (the tooltip's minimum and maximum, and how much water stays liquid) " +
                "uses the solar day (sunrise to sunrise; the game gives moons 1 day and Venus half its spin) and shrinks when the air " +
                "carries heat to the night side: a thick or heavy atmosphere evens out day and night (Venus at 92 atm: about 3 K, Titan " +
                "about 1 K). Never larger than the game's for thin air. Earth's stays the game's.");
            SwingLight = Config.Bind("DayNight", "ShadesAndMirrors", true,
                "Realistic swing: shades take sunlight off the day side and mirrors light both sides alike, so both shrink the day/night swing. " +
                "The average temperature does not change. Idea from Lazy Ranma's Alternative Habitability Model. Off = the swing ignores them.");
            SolarDays = Config.Bind("DayNight", "SolarDays",
                "Mercury:175.94, Venus:116.75, Earth:1, Luna:29.53, Mars:1.0275, Phobos:0.319, Deimos:1.262, Ceres:0.378, Vesta:0.223, " +
                "Io:1.769, Europa:3.551, Ganymede:7.155, Callisto:16.69, Mimas:0.942, Enceladus:1.370, Tethys:1.888, Dione:2.737, Rhea:4.518, " +
                "Titan:15.95, Iapetus:79.33, Miranda:1.413, Ariel:2.520, Umbriel:4.144, Titania:8.706, Oberon:13.46, Triton:5.877, " +
                "Pluto:6.387, Charon:6.387, Eris:15.79, Haumea:0.163, Makemake:0.95",
                "Solar day in Earth days (sunrise to sunrise; tidally locked moons: their orbit). Bodies not listed: from the game's " +
                "rotation and the body's year.");
            ThermalInertia = Config.Bind("DayNight", "ThermalInertia", 2000.0,
                "Ground thermal inertia (J m-2 K-1 s-1/2; rock and soil 1000-2500) for the heat the ground stores over a day, " +
                "against which the air's heat transport is weighed.");
            MaxSwingShare = Config.Bind("DayNight", "MaxSwingShare", 0.6,
                "The swing is at most this share of the mean temperature in kelvin (0 = no limit). An airless slow rotator heats " +
                "toward its noon equilibrium and cools toward a cold night, not by more (the game gave Mercury +-608 K).");
            WaterTooltip = Config.Bind("Tooltip", "WaterSection", true,
                "Realistic model: a WATER section in the Temperature tooltip: melting and boiling points at this pressure, the vapour the " +
                "air holds, and where the temperature settles if you release water (ReleaseAmountsMt), with how much stays liquid.");
            GasTooltip = Config.Bind("Tooltip", "GasesSection", true,
                "A GASES section in the Pressure tooltip: each gas in the air with its share by volume (as real air is described: " +
                "Earth N2 78%, O2 21%) and by mass in brackets. Shown with either climate model.");
            ReleaseMt = Config.Bind("Tooltip", "ReleaseAmountsMt", "1, 10", "Water releases the WATER section forecasts, in Mt.");
            LogTemps = Config.Bind("Debug", "LogTemperatures", true,
                "Write each body's temperature (this mod's and the game's) to the BepInEx log after loading and whenever it " +
                "moves by more than LogChangeK.");
            LogChangeK = Config.Bind("Debug", "LogChangeK", 5.0, "See LogTemperatures.");
            HabModel = Config.Bind("Habitability", "Model", "Realistic",
                "Realistic: habitability (and so supply use) comes from gravity, radiation dose (shielded by the air column), the gear " +
                "needed to work outside, and how confined the housing is; each colony is scored by its own mix of housing and " +
                "magnetic-shield coverage. Game: the game's six-curve score. Needs [Climate] Model = Realistic.");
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
            VolcanicHeat = Config.Bind("Climate", "VolcanicHeatWm2", 4.4,
                "Extra internal heat from tidal and volcanic activity, W/m2, times (1 - extremeVolcanism). 4.4 gives Io 0.4 + 2.1 = 2.5 W/m2 (measured). 0 = off.");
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
                "Habitability Rework returns 0.53 water per supply eaten (recycling: 53% of the farm water with no techs, 90% with all hydroponic techs).");
            UndergroundMinDose = Config.Bind("Habitability", "UndergroundMinDoseMSv", 20.0,
                "Underground habitats and lava-tube cities can be built only where a surface habitat would get at least this dose (mSv/yr), " +
                "or where the surface is unlivable. Titan, Earth and Venus-like thick air: no need to dig in. 0 = anywhere.");
            FacilityMaxDose = Config.Bind("Habitability", "FacilityMaxDoseMSv", 1000.0,
                "Facilities the game limits by radiation (farms and the like) can be built where the outdoor dose is below this (mSv/yr), " +
                "using Realistic Climate's dose with your shields. 1000 = radiation sickness for field workers over time.");
            SwapOldMagnets = Config.Bind("Habitability", "SwapOldMagnetosphereGenerators", true,
                "Planet-wide magnetosphere generators already built (later start epochs, old saves) become Settlement Magnetic Shields, one for one.");
            FloatMaxTempC = Config.Bind("Habitability", "FloatingCityMaxTempC", 50.0, "Floating cities cannot sit in air hotter than this (cooling a kilometre-wide hull).");
            SpinMaxGravity = Config.Bind("Habitability", "SpinHabitatMaxGravity", 0.5, "Spin habitats are offered where surface gravity is below this (m/s2).");
            MagnetLayer = Config.Bind("Display", "MagnetosphereLayer", true, "The Magnetospheres map layer shows and hides the magnetic field of every body (in the game the button can do nothing).");
            HabTooltip = Config.Bind("Habitability", "Tooltip", true, "Habitability tooltip: LIVING HERE section with every housing option and the recommended one.");
            Chemistry = Config.Bind("Chemistry", "Enabled", true,
                "Realistic model: methane (the game's fuel gas) and hydrogen in the air react with oxygen and become water and CO2, a little every " +
                "month (sunlight drives it; the pace is set for play, real air takes far longer in the cold). 1 t methane + 4 t oxygen = 2.25 t water + 2.75 t CO2; " +
                "1 t hydrogen + 8 t oxygen = 9 t water. Air above 500 C (hydrogen) or 580 C (methane) burns within a month. Giant planets are left alone. Idea from Lazy Ranma's Alternative Habitability Model, reworked.");
            ChemistrySpeed = Config.Bind("Chemistry", "Speed", 1.0,
                "Speed of the reaction. 1 = about 100 years until the scarcer gas is used up at a third of Earth's sunlight in dry air (Titan with ~28x sunlight from mirrors). " +
                "Four times the light doubles the pace, humid air up to triples it, hydrogen goes four times faster than methane. 2 = twice as fast.");
            PopModel = Config.Bind("Population", "GrowthModel", "Habitability",
                "Habitability: yearly growth = (housing + food + habitability) / 3 x MaxRate. Housing is the game's own term; food = years the stockpile " +
                "lasts / FoodYears (1 whenever intake covers use; negative when empty and short, as in the game); habitability = (score - HabitabilityZero) / " +
                "(HabitabilityFull - HabitabilityZero), -1..1. Comm-sat bonus and minimum population stay the game's. Game: the game's rule " +
                "((housing + food) / 2 x 1%, food = stockpile / the body's year in days + daily surplus; habitability not used).");
            PopMaxRate = Config.Bind("Population", "MaxRate", 0.01, "Growth per year when housing, food and habitability are all at their best (game 0.01; the game has no deaths, so this is net growth). Comm-sats add up to 10% of it.");
            var popMigrated = Config.Bind("Population", "DefaultsUpdated1101", false, "Set by the mod once it has moved MaxRate from the 1.10.0 default (0.02) to 0.01. Leave it.");
            if (!popMigrated.Value) { popMigrated.Value = true; if (Math.Abs(PopMaxRate.Value - 0.02) < 1e-9) { PopMaxRate.Value = 0.01; Logger.LogInfo("Population MaxRate: 1.10.0 default 0.02 changed to the new default 0.01"); } }
            PopFoodYears = Config.Bind("Population", "FoodYears", 5.0, "Years of supply in stock (at the current shortfall) that count as fully fed.");
            PopHabZero = Config.Bind("Population", "HabitabilityZero", 50.0, "Habitability score that adds nothing to growth. Lower scores pull growth down.");
            PopHabFull = Config.Bind("Population", "HabitabilityFull", 100.0, "Habitability score that counts fully.");
            PopLog = Config.Bind("Population", "LogGrowth", true, "Write each colony's yearly growth and its parts to the BepInEx log.");
            Config.SettingChanged += (s, e) => { Climate.Reload(); Climate.ReloadSwing(); Climate.ReloadHab(); Phases.Apply(); };
            Climate.Reload();
            Climate.ReloadHab();
            Climate.ReloadSwing();

            int ok = 0;
            var h = new Harmony("com.grimacester.solarexpanse.realisticclimate");
            try
            {
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateTemperature");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Climate), "TempPrefix"), postfix: new HarmonyMethod(typeof(Climate), "Postfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateTemperature hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateDepositStates");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Climate), "DepositPrefix"), postfix: new HarmonyMethod(typeof(Climate), "DepositPostfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateDepositStates hook failed: " + e); }
            try
            {
                h.Patch(AccessTools.PropertySetter(typeof(RowResourcesData), "Value"), prefix: new HarmonyMethod(typeof(Climate), "RowValuePre"));
                h.Patch(AccessTools.PropertySetter(typeof(RowResourcesData), "MiningFactor"), prefix: new HarmonyMethod(typeof(Climate), "RowMfPre"));
            }
            catch (Exception e) { Log.LogError("NaN guard hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(TerraformationConfig.HabitabilityParametersNew), "UpdateTemperatureSwings");
                h.Patch(m, postfix: new HarmonyMethod(typeof(Climate), "SwingPostfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("UpdateTemperatureSwings hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(UIBasicInfoHabitabilityParameters), "FillInfo");
                h.Patch(m, postfix: new HarmonyMethod(typeof(Climate), "FillInfoPostfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("Temperature tooltip hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(UIBasicInfoHabitabilityParameters), "FillInfo");
                h.Patch(m, postfix: new HarmonyMethod(typeof(Climate), "GasListPostfix"));
                ok++;
            }
            catch (Exception e) { Log.LogError("Pressure tooltip hook failed: " + e); }
            Climate.PatchHab(h, ref ok);
            Climate.PatchChemistry(h, ref ok);
            Climate.PatchPopulation(h, ref ok);
            MagnetosphereLayer.Patch(h, ref ok);
            Log.LogInfo("Realistic Climate 1.12.1: " + ok + (MagnetLayer.Value ? "/17" : "/15") + " hooks; air chemistry " + (Chemistry.Value ? "x" + ChemistrySpeed.Value.ToString("0.##", CultureInfo.InvariantCulture) : "off") + "; population growth " + PopModel.Value + " (max " + (PopMaxRate.Value * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%/yr, food " + PopFoodYears.Value + " yr); habitability " + HabModel.Value + " (supply x" + SupplyMult.Value + "); model " + Model.Value + "; dynamic albedo " + DynamicAlbedo.Value +
                "; giants keep gases " + GiantsKeepGases.Value + " (thaw " + GiantsThaw.Value + "); real boiling points " + RealBoiling.Value +
                "; critical temperatures " + CriticalPoint.Value + "; saturation follows temperature " + SaturationNow.Value + "; rain speed x" + RainSpeed.Value +
                "; realistic day/night swing " + DaySwing.Value + " (shades and mirrors " + SwingLight.Value + ")" + "; water tooltip " + WaterTooltip.Value + "; gas tooltip " + GasTooltip.Value);
        }

        static string GasNote(string id)
        {
            switch (id)
            {
                case "co2": return "Fitted to Earth (415 ppm), Mars and Venus.";
                case "water": return "Fitted to Earth (15 C with the game's evaporation rule and clouds); ~2.9 C per CO2 doubling.";
                case "nitrogen": return "Collision absorption only (see Pairs).";
                case "fuel": return "The game's fuel gas is methane (16 g/mol).";
                default: return "";
            }
        }
    }

    static partial class Climate
    {
        const double Atm = 101325, Coupling = 0.75; // T^4 = T_eq^4 (1 + 3/4 tau), Eddington grey atmosphere
        const double EarthR = 6371, OceanRef = 14.64e6, IceLine = 263.15, LatContrast = 0.35, LatColumn = 10330, WeatherAtm = 0.003;
        const double RayleighTauEarth = 0.0963, CloudVapourRef = 88.5, MethaneHazeHalf = 2000;
        static readonly double NEarth = Atm / (9.80665 * 0.02897); // mol/m2 in Earth's air column
        struct Coef { public double A, U, B; }
        static Dictionary<string, Coef> coefs = new Dictionary<string, Coef>();
        static Dictionary<string, double> pairs = new Dictionary<string, double>();
        static Dictionary<string, double> giants = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, double> land = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, double> darkIce = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, double> sulfuric = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static double cMax = 0.85, cK = 0.269, cA = 0.5, cR = 0.32, cTauIR = 0.24, cIrExp = 0.28, hazeAbsorb = 0.40, hazeReflect = 0.10;
        static readonly Dictionary<ObjectInfo, double?> giantHeat = new Dictionary<ObjectInfo, double?>();
        static readonly Dictionary<ObjectInfo, double> lastLogged = new Dictionary<ObjectInfo, double>();
        static readonly Dictionary<ObjectInfo, double> refAlbedo = new Dictionary<ObjectInfo, double>();
        static readonly Dictionary<ObjectInfo, string> keys = new Dictionary<ObjectInfo, string>();
        static readonly HashSet<ObjectInfo> giantLogged = new HashSet<ObjectInfo>(), thawLogged = new HashSet<ObjectInfo>();
        static readonly HashSet<string> satLogged = new HashSet<string>();
        static readonly HashSet<string> errors = new HashSet<string>();

        // by resource id: molar mass g/mol, Rayleigh cross-section relative to air, critical temperature K
        static readonly Dictionary<string, double> Molar = new Dictionary<string, double>
        { { "nitrogen", 28 }, { "oxygen", 32 }, { "co2", 44 }, { "water", 18 }, { "noblegas", 40 }, { "hydrogen", 2 }, { "hel3", 3 }, { "fuel", 16 } };
        static readonly Dictionary<string, double> Rayleigh = new Dictionary<string, double>
        { { "nitrogen", 1.02 }, { "oxygen", 0.90 }, { "noblegas", 0.877 }, { "co2", 2.57 }, { "water", 0.73 }, { "fuel", 2.19 }, { "hydrogen", 0.214 }, { "hel3", 0.0143 } };
        static readonly Dictionary<string, double> CriticalT = new Dictionary<string, double>
        { { "water", 647.1 }, { "co2", 304.13 }, { "fuel", 190.56 }, { "nitrogen", 126.19 }, { "oxygen", 154.58 }, { "noblegas", 150.69 }, { "hydrogen", 33.15 }, { "hel3", 3.32 } };

        // Real state of bodies whose game albedo includes their air (water in new-game amounts), for calibration.
        class Ref { public double P, T, Liquid, Solid; public bool Water; public Dictionary<string, double> X; }
        static readonly Dictionary<string, Ref> Refs = new Dictionary<string, Ref>(StringComparer.OrdinalIgnoreCase)
        {
            { "Earth", new Ref { P = 1.0, T = 288, Liquid = 14.64e6, Solid = 0.4635e6, Water = true,
                X = new Dictionary<string, double> { { "nitrogen", 0.7808 }, { "oxygen", 0.2095 }, { "noblegas", 0.0093 }, { "co2", 415e-6 } } } },
            { "Venus", new Ref { P = 92.0 / 1.01325, T = 737, X = new Dictionary<string, double> { { "co2", 0.965 }, { "nitrogen", 0.035 } } } },
            { "Mars", new Ref { P = 0.00610 / 1.01325, T = 210, Solid = 69130, Water = true,
                X = new Dictionary<string, double> { { "co2", 0.9532 }, { "nitrogen", 0.026 }, { "noblegas", 0.019 }, { "oxygen", 0.0017 } } } },
            { "Titan", new Ref { P = 1.467 / 1.01325, T = 94, Solid = 8.58e6,
                X = new Dictionary<string, double> { { "nitrogen", 0.95 }, { "fuel", 0.049 }, { "hydrogen", 0.001 } } } },
        };

        // solar spectrum (5778 K black body, 0.2-4 um, 80 bins): weight and (0.55 um / lambda)^4
        static readonly double[] specW = new double[80], specK = new double[80];
        static Climate()
        {
            double sum = 0;
            for (int i = 0; i < 80; i++)
            {
                double l = 0.2 * Math.Pow(20, i / 79.0), dl = l * Math.Log(20) / 79;
                specW[i] = dl / (Math.Pow(l, 5) * (Math.Exp(14388 / (l * 5778)) - 1));
                specK[i] = Math.Pow(0.55 / l, 4);
                sum += specW[i];
            }
            for (int i = 0; i < 80; i++) specW[i] /= sum;
        }

        static double[] Nums(string s, int n)
        {
            var p = (s ?? "").Split(',').Select(x => x.Trim()).ToArray();
            if (p.Length != n) return null;
            var r = new double[n];
            for (int i = 0; i < n; i++) if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out r[i])) return null;
            return r;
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

        internal static void Reload()
        {
            var c = new Dictionary<string, Coef>();
            foreach (var kv in Plugin.GasEntries)
            {
                var p = Nums(kv.Value.Value, 3);
                if (p != null && p[1] > 0) c[kv.Key] = new Coef { A = p[0], U = p[1], B = p[2] };
                else Plugin.Log.LogWarning("Gases." + kv.Key + " = \"" + kv.Value.Value + "\" is not \"A, U, B\" (U > 0); that gas keeps the game's optical depth");
            }
            coefs = c;
            var pr = new Dictionary<string, double>();
            foreach (var kv in NameMap(Plugin.Pairs))
            {
                var ids = kv.Key.ToLowerInvariant().Split('+').Select(x => x.Trim()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                if (ids.Length == 2) pr[ids[0] + "+" + ids[1]] = kv.Value;
                else Plugin.Log.LogWarning("Gases.Pairs: \"" + kv.Key + "\" is not gas+gas");
            }
            pairs = pr;
            giants = NameMap(Plugin.GiantPlanets);
            land = NameMap(Plugin.LandAlbedo);
            darkIce = NameMap(Plugin.DarkIce);
            sulfuric = NameMap(Plugin.Sulfuric);
            var cl = Nums(Plugin.Clouds.Value, 6);
            if (cl != null) { cMax = cl[0]; cK = cl[1]; cA = cl[2]; cR = cl[3]; cTauIR = cl[4]; cIrExp = cl[5]; }
            else Plugin.Log.LogWarning("Albedo.WaterClouds is not 6 numbers; using the defaults");
            var hz = Nums(Plugin.Haze.Value, 2);
            if (hz != null) { hazeAbsorb = hz[0]; hazeReflect = hz[1]; }
            else Plugin.Log.LogWarning("Albedo.OrganicHaze is not 2 numbers; using the defaults");
            giantHeat.Clear();
            lastLogged.Clear();
            giantLogged.Clear();
            thawLogged.Clear();
            refAlbedo.Clear();
            keys.Clear();
        }

        // ---------- temperature ----------
        // The temperature this mod set last update (the game overwrites it): where the albedo iteration starts.
        public static void TempPrefix(TerraformationConfig.HabitabilityParametersNew __instance, out double __state)
        {
            __state = double.NaN;
            try { if (__instance != null && __instance.temperatureWithAtmosphereOld.HasValue) __state = __instance.temperatureWithAtmosphereOld.Value; } catch { }
        }

        // Runs after the game's UpdateTemperature, which has already summed mirrors and shades into
        // mirrorsStrength / shadesStrength (Realistic Mirrors and Shades changes those, not this).
        public static void Postfix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo, double __state)
        {
            if (!Plugin.Realistic || __instance == null || objectInfo == null || IsSun(objectInfo)) return;
            Phases.Apply();
            RememberOwner(__instance, objectInfo);
            try { Apply(__instance, objectInfo, __state); }
            catch (Exception e)
            {
                string key = e.GetType().Name + e.Message;
                if (errors.Count < 20 && errors.Add(key)) Plugin.Log.LogError("temperature for " + SafeName(objectInfo) + " left to the game: " + e);
            }
        }

        struct Air
        {
            public Dictionary<string, double> pp; // partial pressures, Pa, by resource id ("?id": a gas that keeps the game's optical depth)
            public double P, g, liquid, solid;    // P atm; water on the surface (game units)
        }
        struct AlbedoResult { public double A, gamma, clouds, ice, ocean, haze, deck, tauCloudIR; }

        // What one temperature step needs besides the air (1.2.3: shared with the water forecast).
        struct Ctx { public ObjectInfo o; public string key; public double k, gameAlbedo, S, sigma, internalFlux, volcFlux; }

        // Sunlight on the body, exactly as the game does.
        static double Sunlight(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o)
        {
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double lum = ts.solarFlux * ObjectInfoManager.Instance.mainObjectInfoSun.StarType.luminosity;
            double d = MyExtensions.AuToMeters(o.DistanceToSunInAU);
            return (lum + lum * hp.mirrorsStrength) * (1 - hp.shadesStrength) / (4 * Math.PI * d * d);
        }

        static Ctx Context(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o, double S, double sigma)
        {
            var c = new Ctx { o = o, key = BodyKey(o), k = 1, gameAlbedo = hp.albedo, S = S, sigma = sigma, internalFlux = hp.internalFlux, volcFlux = Math.Max(0, 1 - Math.Min(1, (double)hp.extremeVolcanism)) * Math.Max(0, Plugin.VolcanicHeat.Value) };
            if (Plugin.DynamicAlbedo.Value)
            {
                double ra;
                if (!refAlbedo.TryGetValue(o, out ra)) { ra = ReferenceAlbedo(o, c.key, hp.albedo, hp.gravity); refAlbedo[o] = ra; }
                if (ra > 0) c.k = hp.albedo / ra;
            }
            return c;
        }

        // Partial pressures (Pa) of the gases, the game's way; returns the optical depth of gases we have no numbers for.
        static double FillAir(ref Air air, List<KeyValuePair<ResourceDefinition, double>> gases, double molar, double atmMass)
        {
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double gameTau = 0;
            foreach (var kv in gases)
            {
                var info = kv.Key.TerraformationInfo;
                if (!(info.resourceMolarMass > 0) || !(kv.Value > 0)) continue; // TerraformationInfoDef is a struct
                double p = kv.Value * molar / (atmMass * info.resourceMolarMass) * air.P * Atm; // the game's own partial pressure
                string id = ResId(kv.Key);
                if (coefs.ContainsKey(id)) { double v; air.pp.TryGetValue(id, out v); air.pp[id] = v + p; }
                else // a gas we have no numbers for: the game's own optical depth, in our units
                {
                    double t = (info.resourceOpticalDepthParameter != null ? info.resourceOpticalDepthParameter.Evaluate((float)p) : 0) *
                        Math.Pow(p / air.g, ts.opticalDepthParameter) * ts.greenhouseCouplingCoefficient / Coupling;
                    if (!double.IsNaN(t) && !double.IsInfinity(t) && t > 0) gameTau += t;
                    double v; air.pp.TryGetValue("?" + id, out v); air.pp["?" + id] = v + p;
                }
            }
            return gameTau;
        }

        // The model's temperature for the body if it were at temperature T (ice, clouds and haze depend on T).
        static double Step(ref Ctx c, Air air, double gasTau, double T, out AlbedoResult al, out double A, out double teff, out double tau)
        {
            al = AlbedoOf(c.key, c.gameAlbedo, c.o, air, T);
            A = Plugin.DynamicAlbedo.Value ? Math.Max(0.02, Math.Min(0.95, c.k * al.A)) : c.gameAlbedo;
            teff = Math.Pow(Math.Max(c.S * (1 - A) / (4 * c.sigma), c.internalFlux / (4 * c.sigma)) + c.volcFlux / c.sigma, 0.25);   // volcanic heat adds to sunlight (whole surface, so no /4)
            tau = gasTau + al.tauCloudIR;
            return teff * Math.Pow(Math.Max(0, 1 - al.gamma / 2) * (1 + Coupling * tau), 0.25);
        }

        static void Apply(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o, double prevT)
        {
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double g = hp.gravity, sigma = ts.stefanBoltzmanConstant;
            if (!(g > 0) || !(sigma > 0)) return;
            double gameT = hp.temperature;

            double S = Sunlight(hp, o);
            double P = hp.pressure;

            // Gases as the game collects them.
            double atmMass = o.CurrentAtmosphereMass;
            var gases = atmMass > 0 ? GasRows(o) : new List<KeyValuePair<ResourceDefinition, double>>();

            double T, tau, teff;
            string detail;
            double? heat = GiantHeat(o, hp, gases, P);
            if (heat.HasValue)
            {
                // Giant planet: temperature at the 1 bar level (the game's albedo).
                teff = Math.Pow((S * (1 - hp.albedo) / 4 + heat.Value) / sigma, 0.25);
                tau = Plugin.GiantOpacity.Value * (Atm / g) * Math.Pow(teff / 100, Plugin.GiantOpacityTempExp.Value);
                T = teff * Math.Pow(1 + Coupling * tau, 0.25);
                detail = "giant, T_eff " + F(teff, "0.0") + " K (internal heat " + F(heat.Value, "0.##") + " W/m2), tau above 1 bar " + F(tau, "0.00");
            }
            else
            {
                var air = new Air { pp = new Dictionary<string, double>(), P = P, g = g };
                double gameTau = gases.Count > 0 ? FillAir(ref air, gases, o.CurrentAtmosphereMolarMass, atmMass) : 0;
                WaterOnSurface(o, out air.liquid, out air.solid);
                var gasParts = new Dictionary<string, double>();
                double gasTau = GasTau(air, gasParts) + gameTau;

                // Albedo and temperature together: ice and clouds depend on the temperature.
                var c = Context(hp, o, S, sigma);
                T = prevT > 2 && prevT < 5000 ? prevT : Math.Max(gameT - ts.minKelwin, 30);
                var al = default(AlbedoResult);
                double A = hp.albedo;
                teff = 0; tau = gasTau;
                for (int i = 0; i < 40; i++)
                {
                    double nT = Step(ref c, air, gasTau, T, out al, out A, out teff, out tau);
                    if (double.IsNaN(nT) || double.IsInfinity(nT)) { T = nT; break; }
                    if (Math.Abs(nT - T) < 0.01) { T = nT; break; }
                    T += 0.5 * (nT - T);
                }
                var parts = new StringBuilder();
                foreach (var kv in gasParts) if (kv.Value >= 0.005) Part(parts, kv.Key, kv.Value);
                if (al.tauCloudIR >= 0.005) Part(parts, "clouds", al.tauCloudIR);
                if (gameTau >= 0.005) Part(parts, "other", gameTau);
                var surf = new StringBuilder();
                if (al.clouds >= 0.005) surf.Append(", clouds ").Append(Pct(al.clouds));
                if (al.ice >= 0.005) surf.Append(", ice ").Append(Pct(al.ice));
                if (al.ocean >= 0.005) surf.Append(", ocean ").Append(Pct(al.ocean));
                if (al.haze >= 0.005) surf.Append(", haze ").Append(F(al.haze, "0.00")).Append(" (absorbs ").Append(Pct(al.gamma)).Append(" of sunlight high up)");
                if (al.deck >= 0.005) surf.Append(", sulfuric deck R ").Append(F(al.deck, "0.00"));
                detail = "albedo " + F(A, "0.00") + " (game " + F(hp.albedo, "0.00") + surf + "), T_eq " + F(teff, "0.0") + " K, tau " +
                         F(tau, tau < 10 ? "0.00" : "0") + (parts.Length > 0 ? " (" + parts + ")" : "");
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

        static string F(double v, string f) { return v.ToString(f, CultureInfo.InvariantCulture); }
        static string Pct(double v) { return F(v * 100, "0") + "%"; }
        static void Part(StringBuilder sb, string name, double v) { sb.Append(sb.Length > 0 ? ", " : "").Append(name).Append(' ').Append(F(v, v < 10 ? "0.00" : "0")); }

        // Optical depth of the gases: saturating bands + collision-induced pairs.
        static double GasTau(Air air, Dictionary<string, double> parts)
        {
            double Ptot = 0;
            foreach (var v in air.pp.Values) Ptot += v;
            if (!(Ptot > 0)) return 0;
            double broad = Math.Pow(Math.Max(air.P, 1e-12), Plugin.Broadening.Value), scale = air.P * air.P * Atm / air.g, tau = 0;
            foreach (var a in air.pp)
            {
                Coef ca;
                if (!coefs.TryGetValue(a.Key, out ca)) continue;
                double u = a.Value / air.g, xa = a.Value / Ptot, cia = 0;
                double t = ca.A > 0 ? ca.A * Math.Log(1 + u / ca.U) * broad : 0;
                foreach (var b in air.pp)
                {
                    Coef cb;
                    if (!coefs.TryGetValue(b.Key, out cb)) continue;
                    string pk = string.CompareOrdinal(a.Key, b.Key) <= 0 ? a.Key + "+" + b.Key : b.Key + "+" + a.Key;
                    double bij;
                    if (!pairs.TryGetValue(pk, out bij)) bij = (ca.B + cb.B) / 2;
                    cia += xa * (b.Value / Ptot) * bij;
                }
                t += cia * scale;
                if (double.IsNaN(t) || double.IsInfinity(t) || t < 0) t = 0;
                if (parts != null) parts[a.Key] = t;
                tau += t;
            }
            return tau;
        }

        // ---------- albedo ----------
        // two-stream reflectance of a conservative scattering layer; adding two layers
        static double LayerR(double tau, double gAsym) { double s = 0.75 * tau * (1 - gAsym); return s / (1 + s); }
        static void Add(ref double R1, ref double T1, double R2, double T2) { double dd = 1 - R1 * R2; double nr = R1 + T1 * T1 * R2 / dd; T1 = T1 * T2 / dd; R1 = nr; }
        static double Column(double Rs, bool cloud, double Rr, double As)
        {
            double R = Rs, Tr = 1 - Rs;
            if (cloud) Add(ref R, ref Tr, cR, 1 - cR);
            Add(ref R, ref Tr, Rr, 1 - Rr);
            return R + Tr * Tr * As / (1 - R * As);
        }

        static AlbedoResult AlbedoOf(string key, double gameAlbedo, ObjectInfo o, Air air, double T)
        {
            var r = new AlbedoResult();
            double g = air.g, P = air.P;
            // surface: ocean and ice cover from the water on the surface (Earth's ocean -> 71%)
            double radius = 0;
            try { radius = o != null ? o.RadiusKM : 0; } catch { }
            if (!(radius > 0)) radius = EarthR;
            double area = (radius / EarthR) * (radius / EarthR);
            double dl = air.liquid / OceanRef / area, dt = (air.liquid + air.solid) / OceanRef / area;
            double fo = 1 - Math.Exp(-1.238 * dl), snow = 1 - Math.Exp(-3.33 * dt);
            double column = P * Atm / g, dT = LatContrast * T / (1 + column / LatColumn), T2 = -dT / 1.5, fcold;
            if (T2 > -1e-6) fcold = T < IceLine ? 1 : 0;
            else { double y = (IceLine - T) / T2; fcold = y >= 1 ? 0 : y <= -0.5 ? 1 : 1 - Math.Sqrt((2 * y + 1) / 3); }
            double fi = fcold * snow * (P / (P + WeatherAtm)); // ice and snow from weather need air; airless ice is in the game's albedo
            double ld, di;
            if (!land.TryGetValue(key, out ld)) ld = gameAlbedo;
            double ice = darkIce.TryGetValue(key, out di) ? di : Math.Max(Plugin.IceAlbedo.Value, ld);
            double As = fi * ice + (1 - fi) * (fo * Plugin.OceanAlbedo.Value + (1 - fo) * ld);
            r.ice = fi; r.ocean = fo * (1 - fi);

            // air columns (mol/m2), Rayleigh scattering, mole fractions
            double N = 0, tr = 0, Ptot = 0;
            foreach (var kv in air.pp)
            {
                string id = kv.Key.StartsWith("?") ? kv.Key.Substring(1) : kv.Key;
                double M; if (!Molar.TryGetValue(id, out M)) M = 30;
                double ray; if (!Rayleigh.TryGetValue(id, out ray)) ray = 1;
                double Ni = kv.Value / (g * M / 1000);
                N += Ni; tr += Ni * ray; Ptot += kv.Value;
            }
            if (!(Ptot > 0)) { r.A = As; return r; }
            double tauR = RayleighTauEarth * tr / NEarth;
            double pw, pf, pc, po;
            air.pp.TryGetValue("water", out pw); air.pp.TryGetValue("fuel", out pf);
            air.pp.TryGetValue("co2", out pc); air.pp.TryGetValue("oxygen", out po);

            // water clouds
            double xw = pw / g / CloudVapourRef, c = 0;
            if (xw > 0) { double xa = Math.Pow(xw, cA); c = cMax * xa / (xa + cK); r.tauCloudIR = cTauIR * (c / (cMax / (1 + cK))) * Math.Pow(xw, cIrExp); }
            r.clouds = c;
            // sulfuric acid deck, scaled by the air column against the body's real one
            double Rs = 0, s0;
            if (sulfuric.TryGetValue(key, out s0))
            {
                Ref rf; double Nref = N;
                if (Refs.TryGetValue(key, out rf)) Nref = RefColumn(rf, g);
                Rs = LayerR(s0 * N / Nref, 0.7);
            }
            r.deck = Rs;
            // organic haze from methane photochemistry (needs a reducing atmosphere)
            double ratio = pf / Math.Max(pc + po, 1e-12 * Ptot);
            double fr = Math.Max(0, Math.Min(1, (ratio - 0.1) / 0.1));
            double h = fr * (1 - Math.Exp(-pf / (g * 0.016) / MethaneHazeHalf));
            r.haze = h;
            double ah = hazeAbsorb * h, Rh = hazeReflect * h, Th = 1 - ah - Rh;

            double A = 0, hazeAbs = 0;
            for (int i = 0; i < 80; i++)
            {
                double Rr = LayerR(tauR * specK[i], 0);
                double clear = Column(Rs, false, Rr, As), cloudy = c > 0 ? Column(Rs, true, Rr, As) : 0;
                double Ab = (1 - c) * clear + c * cloudy;
                A += specW[i] * (Rh + Th * Th * Ab / (1 - Rh * Ab));
                hazeAbs += specW[i] * ah * (1 + Th * Ab / (1 - Rh * Ab));
            }
            r.A = A;
            r.gamma = hazeAbs / Math.Max(1 - A, 1e-6);
            return r;
        }

        static double RefColumn(Ref rf, double g)
        {
            double m = 0;
            foreach (var kv in rf.X) { double M; if (!Molar.TryGetValue(kv.Key, out M)) M = 30; m += kv.Value * M; }
            return rf.P * Atm / g / (m / 1000);
        }

        // The model's albedo for the body in its real state (bodies with a reference), or 0 (no calibration).
        static double ReferenceAlbedo(ObjectInfo o, string key, double gameAlbedo, double g)
        {
            Ref rf;
            if (key == null || !Refs.TryGetValue(key, out rf)) return 0;
            var air = new Air { pp = new Dictionary<string, double>(), P = rf.P, g = g, liquid = rf.Liquid, solid = rf.Solid };
            foreach (var kv in rf.X) air.pp[kv.Key] = kv.Value * rf.P * Atm;
            if (rf.Water) air.pp["water"] = Math.Min(Atm * Math.Exp(-50000 / 8.314 * (1 / rf.T - 1 / 373.0)), rf.P * Atm); // the game's vapour rule
            return AlbedoOf(key, gameAlbedo, o, air, rf.T).A;
        }

        static void WaterOnSurface(ObjectInfo o, out double liquid, out double solid)
        {
            liquid = 0; solid = 0;
            var rows = o.ListRowResourcesData;
            if (rows == null) return;
            foreach (var r in rows)
            {
                if (r == null || r.ResourcesType == null || !(r.Value > 0) || ResId(r.ResourcesType) != "water") continue;
                if (r.ResourceState == RowResourcesData.EResourceState.Liquid) liquid += r.Value;
                else if (r.ResourceState == RowResourcesData.EResourceState.Solid) solid += r.Value;
            }
        }

        // Earth / Venus / Mars / Titan ...: the matching name of a reference or cfg list, else the body's name
        static string BodyKey(ObjectInfo o)
        {
            string k;
            if (keys.TryGetValue(o, out k)) return k;
            k = null;
            foreach (var name in Refs.Keys.Concat(land.Keys).Concat(darkIce.Keys).Concat(sulfuric.Keys))
                if (Matches(o, name)) { k = name; break; }
            if (k == null) k = SafeName(o) ?? "";
            keys[o] = k;
            return k;
        }
        static bool Matches(ObjectInfo o, string name)
        {
            return (o.idTranslation != null && o.idTranslation.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)) ||
                   string.Equals(SafeName(o), name, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- condensation ----------
        // The game's condensation step. Giant planets skip it, or (thaw) run it once with every volatile forced to
        // evaporate; gases above their critical temperature are forced to stay gas.
        public static bool DepositPrefix(TerraformationConfig.HabitabilityParametersNew __instance, ObjectInfo objectInfo, ref bool __result, out List<ResourceDefinition> __state)
        {
            __state = null;
            if (__instance != null && objectInfo != null) Snapshot(__instance, objectInfo);
            if (!Plugin.Realistic || __instance == null || objectInfo == null || IsSun(objectInfo)) return true;
            try
            {
                Phases.Apply();
                var rows = objectInfo.ListRowResourcesData;
                if (Plugin.GiantsKeepGases.Value && GiantHeat(objectInfo, __instance, null, __instance.pressure).HasValue)
                {
                    if (giantLogged.Add(objectInfo)) Plugin.Log.LogInfo(SafeName(objectInfo) + ": giant planet, gases stay mixed (condensation step skipped)");
                    var frozen = new List<ResourceDefinition>();
                    if (Plugin.GiantsThaw.Value && rows != null)
                        foreach (var r in rows)
                            if (r != null && r.ResourcesType != null && r.Value > 0 && !frozen.Contains(r.ResourcesType) && CriticalT.ContainsKey(ResId(r.ResourcesType)) &&
                                (r.ResourceState == RowResourcesData.EResourceState.Solid || r.ResourceState == RowResourcesData.EResourceState.Liquid))
                                frozen.Add(r.ResourcesType);
                    if (frozen.Count == 0) { __result = false; return false; }
                    var all = new List<ResourceDefinition>(frozen);
                    foreach (var r in rows) // and every other volatile there, so the game's step freezes nothing new
                        if (r != null && r.ResourcesType != null && r.ResourceState != RowResourcesData.EResourceState.Underground &&
                            !all.Contains(r.ResourcesType) && CriticalT.ContainsKey(ResId(r.ResourcesType)))
                            all.Add(r.ResourcesType);
                    Force(__instance, all);
                    __state = all;
                    if (thawLogged.Add(objectInfo))
                        Plugin.Log.LogInfo(SafeName(objectInfo) + ": thawing gas the game froze out back into the air (" + string.Join(", ", frozen.Select(ResId).ToArray()) + ")");
                    return true;
                }
                if (Plugin.CriticalPoint.Value && rows != null)
                {
                    var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
                    double T = __instance.temperature - ts.minKelwin; // the mean temperature the game's step uses
                    var hot = new List<ResourceDefinition>();
                    foreach (var r in rows)
                    {
                        if (r == null || r.ResourcesType == null || r.ResourceState == RowResourcesData.EResourceState.Underground || hot.Contains(r.ResourcesType)) continue;
                        double tc;
                        if (CriticalT.TryGetValue(ResId(r.ResourcesType), out tc) && T > tc) hot.Add(r.ResourcesType);
                    }
                    if (hot.Count > 0) { Force(__instance, hot); __state = hot; }
                }
                if (Plugin.SaturationNow.Value) Resync(__instance, objectInfo, __state);
                return true;
            }
            catch (Exception e)
            {
                string key = "dep" + e.GetType().Name + e.Message;
                if (errors.Count < 20 && errors.Add(key)) Plugin.Log.LogError("condensation check for " + SafeName(objectInfo) + " left to the game: " + e);
                return true;
            }
        }

        // 1.2.1: set each stored saturation pressure to the game's own target for the current temperature
        // (p_sat = earthPressure exp(-L/R (1/T - 1/Tb)), the formula UpdateDepositStates clamps toward by 10% per update).
        static void Resync(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o, List<ResourceDefinition> skip)
        {
            var d = hp.saturationPressureForBoilingOld;
            if (d == null || d.Count == 0) return;
            var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
            double T = hp.temperature - ts.minKelwin, p0 = ts.earthPressure;
            if (!(T > 1) || !(p0 > 0)) return;
            foreach (var r in d.Keys.ToList())
            {
                if (r == null || (skip != null && skip.Contains(r))) continue;
                var info = r.TerraformationInfo;
                double L = info.vaporizationLatentHeat, Tb = info.baseTemperatureBoiling;
                if (!(L > 0) || !(Tb > 0)) continue;
                double want = p0 * Math.Exp(-L / 8.314 * (1 / T - 1 / Tb)), old = d[r];
                if (double.IsNaN(want) || double.IsInfinity(want)) continue;
                if (old > want * 1.25 || old < want / 1.25)
                {
                    d[r] = want;
                    if (satLogged.Add(SafeName(o) + "/" + ResId(r)))
                        Plugin.Log.LogInfo(string.Format("{0}: {1} saturation pressure {2:G3} -> {3:G3} atm (now matches {4:0.0} C)", SafeName(o), ResId(r), old, want, T + ts.minKelwin));
                }
            }
        }

        // A huge stored saturation pressure: the game lets it fall only 10% per update, so the gas share goes to 100%.
        static void Force(TerraformationConfig.HabitabilityParametersNew hp, List<ResourceDefinition> res)
        {
            if (hp.saturationPressureForBoilingOld == null) hp.saturationPressureForBoilingOld = new Dictionary<ResourceDefinition, double>();
            foreach (var r in res) hp.saturationPressureForBoilingOld[r] = 1e30;
        }

        // Take the forced numbers out again (the game stores a new dictionary at the end of its step).
        // ---- 1.9.16: NaN guard (Triton heated by a solar cannon, every deposit went NaN and most rows vanished) ----
        class RowSnap { public RowResourcesData row; public double value; public object mf; public RowResourcesData.EResourceState state; public ResourceDefinition type; public bool primary; }
        class Snap { public ObjectInfo o; public List<RowResourcesData> list; public List<RowSnap> rows; public double T, swing, P; }
        static readonly Dictionary<TerraformationConfig.HabitabilityParametersNew, Snap> snaps = new Dictionary<TerraformationConfig.HabitabilityParametersNew, Snap>();
        static readonly System.Reflection.PropertyInfo pMf = AccessTools.Property(typeof(RowResourcesData), "MiningFactor");
        static readonly System.Reflection.PropertyInfo pPrimary = AccessTools.Property(typeof(RowResourcesData), "ForcePrimary");
        static int nanLogs;
        static bool Bad(double v) { return double.IsNaN(v) || double.IsInfinity(v); }
        static bool BadMf(object mf) { if (mf == null) return false; try { return Bad(Convert.ToDouble(mf)); } catch { return false; } }
        static void Snapshot(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o)
        {
            try
            {
                var list = o.ListRowResourcesData; if (list == null) { snaps.Remove(hp); return; }
                var sn = new Snap { o = o, list = new List<RowResourcesData>(list), rows = new List<RowSnap>(), T = hp.temperature, swing = hp.temperatureSwings, P = hp.pressure };
                foreach (var row in list)
                {
                    if (row == null) continue;
                    if (Bad(row.Value) || BadMf(pMf != null ? pMf.GetValue(row, null) : null)) { snaps.Remove(hp); return; }   // already broken: nothing good to keep
                    sn.rows.Add(new RowSnap { row = row, value = row.Value, mf = pMf != null ? pMf.GetValue(row, null) : null, state = row.ResourceState, type = row.ResourcesType, primary = pPrimary != null && Convert.ToBoolean(pPrimary.GetValue(row, null)) });
                }
                snaps[hp] = sn;
            }
            catch { snaps.Remove(hp); }
        }
        // 1.9.17: refuse NaN/Infinity at the source, so no listener (mining, stockpiles, power) ever sees it; log where it came from.
        static int setLogs;
        public static bool RowValuePre(RowResourcesData __instance, double __0)
        {
            if (!double.IsNaN(__0) && !double.IsInfinity(__0)) return true;
            if (setLogs++ < 6)
                Plugin.Log.LogWarning("NaN guard: refused " + __0 + " for " + (__instance.ResourcesType != null ? ResId(__instance.ResourcesType) : "?") + "/" + __instance.ResourceState + " (kept " + __instance.Value + "). Source:\n" + Environment.StackTrace);
            return false;
        }
        public static bool RowMfPre(RowResourcesData __instance, float? __0)
        {
            if (!__0.HasValue || (!float.IsNaN(__0.Value) && !float.IsInfinity(__0.Value))) return true;
            if (setLogs++ < 6)
                Plugin.Log.LogWarning("NaN guard: refused quality " + __0.Value + " for " + (__instance.ResourcesType != null ? ResId(__instance.ResourcesType) : "?") + "/" + __instance.ResourceState + ". Source:\n" + Environment.StackTrace);
            return false;
        }
        static void NanGuard(TerraformationConfig.HabitabilityParametersNew hp)
        {
            Snap sn;
            if (hp == null || !snaps.TryGetValue(hp, out sn)) return;
            snaps.Remove(hp);
            var list = sn.o != null ? sn.o.ListRowResourcesData : null;
            if (list == null) return;
            var bad = new List<string>();
            foreach (var row in list)
                if (row != null && (Bad(row.Value) || BadMf(pMf != null ? pMf.GetValue(row, null) : null)))
                    bad.Add((row.ResourcesType != null ? ResId(row.ResourcesType) : "?") + "/" + row.ResourceState + "=" + row.Value);
            if (bad.Count == 0 && !Bad(hp.temperature) && !Bad(hp.pressure)) return;
            if (nanLogs++ < 10)
            {
                var sb = new StringBuilder();
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0}: the game's condensation step produced NaN ({1}); bad values reset. Before: T {2:0.###} C, swing {3:0.###} K, P {4:G4} atm; rows:",
                    SafeName(sn.o), string.Join(", ", bad.ToArray()), sn.T, sn.swing, sn.P);
                foreach (var x in sn.rows) sb.AppendFormat(CultureInfo.InvariantCulture, " {0}/{1}={2:G6} q{3}", x.type != null ? ResId(x.type) : "?", x.state, x.value, x.mf);
                var d = hp.saturationPressureForBoilingOld;
                if (d != null) foreach (var kv in d) if (kv.Key != null) sb.AppendFormat(CultureInfo.InvariantCulture, " sat[{0}]={1:G4}", ResId(kv.Key), kv.Value);
                try
                {
                    foreach (var x in sn.rows.Select(y => y.type).Where(t => t != null).Distinct())
                    {
                        var ti = x.TerraformationInfo;
                        sb.AppendFormat(CultureInfo.InvariantCulture, " info[{0}] L={1} Tb={2} Tm={3} Ptp={4} M={5}", ResId(x), ti.vaporizationLatentHeat, ti.baseTemperatureBoiling, ti.temperatureMelting, ti.pressureTriplePoint, ti.resourceMolarMass);
                    }
                }
                catch { }
                Plugin.Log.LogWarning(sb.ToString());
            }
            foreach (var row in list)
            {
                if (row == null) continue;
                if (Bad(row.Value)) { var old = sn.rows.FirstOrDefault(x => x.row == row); row.Value = old != null ? old.value : 0; }
                try { if (pMf != null && BadMf(pMf.GetValue(row, null))) pMf.SetValue(row, (float?)1f, null); } catch { }
            }
            if (Bad(hp.temperature)) hp.temperature = sn.T;
            if (Bad(hp.pressure)) hp.pressure = sn.P;
            if (Bad(hp.temperatureSwings)) hp.temperatureSwings = sn.swing;
            try { sn.o.UpdatePrimaryResourceCache(); } catch { }
        }

        public static void DepositPostfix(TerraformationConfig.HabitabilityParametersNew __instance, List<ResourceDefinition> __state)
        {
            NanGuard(__instance);
            if (__state == null || __instance == null) return;
            try
            {
                var d = __instance.saturationPressureForBoilingOld;
                if (d != null) foreach (var r in __state) d.Remove(r);
            }
            catch { }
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

        // Internal heat (W/m2) if the body is a giant planet, else null.
        static double? GiantHeat(ObjectInfo o, TerraformationConfig.HabitabilityParametersNew hp, List<KeyValuePair<ResourceDefinition, double>> gases, double P)
        {
            double? named;
            if (!giantHeat.TryGetValue(o, out named))
            {
                named = null;
                foreach (var kv in giants)
                    if (Matches(o, kv.Key)) { named = kv.Value; break; }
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

        // The star: the game gives it a placeholder atmosphere (pressures up to 1e12 atm); leave it alone.
        static bool IsSun(ObjectInfo o)
        {
            var m = ObjectInfoManager.Instance;
            return m != null && ReferenceEquals(o, m.mainObjectInfoSun);
        }

        // the save id ("id_resource_co2") without its prefix; asset name as a fallback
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
        static string applied;
        static bool failed;

        // 1.2.2: rain speed (the game's vapour flux constant, a shared setting: original kept, restored at x1 or off)
        static double rainOriginal = double.NaN; static string rainApplied;
        static void ApplyRain()
        {
            try
            {
                var ts = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.temperature;
                if (ts == null) return;
                if (double.IsNaN(rainOriginal)) rainOriginal = ts.effectiveAtmosphereForVaporizationParameter;
                double k = Plugin.Realistic && Plugin.RainSpeed.Value > 0 ? Plugin.RainSpeed.Value : 1.0;
                string state = k.ToString(CultureInfo.InvariantCulture);
                if (rainApplied == state) return;
                ts.effectiveAtmosphereForVaporizationParameter = rainOriginal * k;
                rainApplied = state;
                Plugin.Log.LogInfo("Rain speed x" + state + " (vapour flux constant " + rainOriginal.ToString("G3", CultureInfo.InvariantCulture) + " -> " + ts.effectiveAtmosphereForVaporizationParameter.ToString("G3", CultureInfo.InvariantCulture) + ")");
            }
            catch { }
        }

        internal static void Apply()
        {
            ApplyRain();
            bool want = Plugin.Realistic && Plugin.RealBoiling.Value;
            double tb = Plugin.MethaneBoilingK.Value > 20 ? Plugin.MethaneBoilingK.Value : 124;
            double tm = Plugin.MethaneMeltingK.Value > 20 && Plugin.MethaneMeltingK.Value < tb ? Plugin.MethaneMeltingK.Value : 75;
            string state = want ? "on " + tb.ToString(CultureInfo.InvariantCulture) + "/" + tm.ToString(CultureInfo.InvariantCulture) : "off";
            if (failed || applied == state || field == null) return;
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
                    if (want && id == "fuel") { info.baseTemperatureBoiling = tb; info.temperatureMelting = tm; info.pressureTriplePoint = 0.115; }
                    if (want && id == "co2") info.baseTemperatureBoiling = 194.7;
                    field.SetValue(r, info);
                    n++;
                }
                if (n == 0) return; // resources not loaded yet: try again next update
                applied = state;
                Plugin.Log.LogInfo(want ? "Real boiling points on: methane boils at " + tb.ToString(CultureInfo.InvariantCulture) + " K (half the real vapour pressure), liquid down to " + tm.ToString(CultureInfo.InvariantCulture) + " K (methane-ethane-nitrogen mix; pure methane 90.7 K), triple point 0.115 atm; CO2 sublimes at 194.7 K (" + n + " resources)"
                                        : "Real boiling points off: the game's numbers are back (" + n + " resources)");
            }
            catch (Exception e) { failed = true; Plugin.Log.LogError("real boiling points not applied: " + e); }
        }
    }
}
