// Realistic Climate: habitability (1.3.0, [Habitability] Model = Realistic).
// Replaces the game's six-curve habitability score with one built from what living there does to people:
//   score = 100 - gravity - radiation indoors - 0.5 x gear needed outdoors - 0.25 x radiation outdoors - confinement
// Radiation: cosmic rays (shielded by the air column, g/cm2 = P / g), solar storms (1/d^2), giant-planet belts.
// The score still drives the game's supply curve (TerraformationConfig.habitability.supplyConsumptionModifierFromHabitability).
// * HabitabilityParametersNew.get_Result: a body's score for a plain surface habitat, no shield (stations: station score).
// * ObjectInfoData.GetSupplyDemandPerDay: each colony's own mix of housing (surface, underground, lava tube, cloud city,
//   spin habitat, station) and magnetic-shield coverage (one shield covers ShieldPeople people).
// * Habitability tooltip: outdoor dose and gear, every housing option with its score and supply use, the recommended one.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using Data;
using Data.ScriptableObject.Terraformation;
using Game;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.CompanyScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.ObjectInfoElements;
using Manager;
using ScriptableObjectScripts;
using UnityEngine;

namespace HabitabilityRework
{
    static partial class Hab
    {
        internal enum Housing { Surface, Underground, LavaTube, Cloud, Spin, Station }
        static readonly string[] HousingName = { "Surface habitat", "Underground habitat", "Lava-tube city", "Floating city", "Spin habitat", "Station" };
        static readonly double[] Confinement = { 0, 15, 8, 5, 0, 25 }; // a floating city is a kilometre-wide bubble with parks and farms

        // new content ids (Habitability Rework data mod); absent ids simply never match
        internal const string ResLavaTube = "research_hab_lavatube", ResCloud = "research_hab_aerostat", ResShield = "research_terraforming_magnet1",
            ResDeployable = "research_hab_deployable_shield", ResDrug1 = "research_hab_gravdrug_1", ResDrug2 = "research_hab_gravdrug_2",
            ResUnderground = "research_lifesup_10", ResSpinStations = "research_station_rotating", ResOldMagnet = "research_terraforming_magnet1";
        internal const string FacLavaTube = "build_hab_lavatube", FacCloud = "build_hab_cloudcity";

        static AccessTools.FieldRef<ObjectInfoData, ObjectInfo> oidObject;
        static AccessTools.FieldRef<ObjectInfoData, List<Facility>> oidFacilities;
        static AccessTools.FieldRef<ResearchManager, List<ResearchDefinition>> rmCompleted;
        static System.Reflection.FieldInfo habTipField;

        static readonly Dictionary<TerraformationConfig.HabitabilityParametersNew, ObjectInfo> hpOwner = new Dictionary<TerraformationConfig.HabitabilityParametersNew, ObjectInfo>();
        static readonly Dictionary<TerraformationConfig.HabitabilityParametersNew, KeyValuePair<float, double>> bodyScore = new Dictionary<TerraformationConfig.HabitabilityParametersNew, KeyValuePair<float, double>>();
        static readonly Dictionary<Company, KeyValuePair<float, HashSet<string>>> research = new Dictionary<Company, KeyValuePair<float, HashSet<string>>>();
        static readonly Dictionary<ObjectInfo, string> colonyNote = new Dictionary<ObjectInfo, string>();
        static readonly Dictionary<ObjectInfo, double> habLogged = new Dictionary<ObjectInfo, double>();
        static Dictionary<string, double> belts = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, double> fields = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static HashSet<string> shieldIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<ObjectInfoData, KeyValuePair<float, double>> colonyMult = new Dictionary<ObjectInfoData, KeyValuePair<float, double>>();
        static int habErrors;
        static bool inResult;

        internal static bool HabOn { get { return string.Equals(Plugin.HabModel.Value, "Realistic", StringComparison.OrdinalIgnoreCase); } }

        internal static void ReloadHab()
        {
            belts = NameMap(Plugin.BeltDose);
            fields = NameMap(Plugin.FieldFactor);
            shieldIds = new HashSet<string>((Plugin.ShieldIds.Value ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            bodyScore.Clear(); research.Clear(); colonyNote.Clear(); colonyMult.Clear(); cloudWarned.Clear(); thrive.Clear();
        }

        internal static void PatchHab(Harmony h, ref int ok)
        {
            try
            {
                oidObject = AccessTools.FieldRefAccess<ObjectInfoData, ObjectInfo>("objectInfo");
                oidFacilities = AccessTools.FieldRefAccess<ObjectInfoData, List<Facility>>("listFacility");
                rmCompleted = AccessTools.FieldRefAccess<ResearchManager, List<ResearchDefinition>>("completedResearch");
                habTipField = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), "habitabilityTooltip");
            }
            catch (Exception e) { Plugin.Log.LogError("habitability field access failed: " + e); return; }
            try
            {
                h.Patch(AccessTools.PropertyGetter(typeof(TerraformationConfig.HabitabilityParametersNew), "Result"),
                    postfix: new HarmonyMethod(typeof(Hab), "ResultPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability score hook failed: " + e); }
            try
            {
                h.Patch(AccessTools.Method(typeof(UIBasicInfoPlanetCharacteristic), "FillInfo"), postfix: new HarmonyMethod(typeof(Hab), "CharTipPostfix"));
            }
            catch (Exception e) { Plugin.Log.LogError("characteristic tooltip hook failed: " + e); }
            try
            {
                h.Patch(AccessTools.Method(typeof(ObjectInfoData), "GetSupplyDemandPerDay"), postfix: new HarmonyMethod(typeof(Hab), "SupplyPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability supply hook failed: " + e); }
            try
            {
                var m = AccessTools.Method(typeof(UIBasicInfoHabitabilityParameters), "FillInfo");
                h.Patch(m, prefix: new HarmonyMethod(typeof(Hab), "HabTipPrefix"), postfix: new HarmonyMethod(typeof(Hab), "HabTipPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability tooltip hook failed: " + e); }
            try
            {
                // Every facility's "radiation too high" check reads the game's old R value; judge it by Realistic Climate's dose instead.
                h.Patch(AccessTools.Method(typeof(CanBuildParameter.TerraformParameterOneCanBuild), "Check"),
                    prefix: new HarmonyMethod(typeof(Hab), "RadCheckPrefix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability radiation build check hook failed: " + e); }
            try
            {
                // Crew compartments are Surface/Orbit modules, so the game parks them inactive at space stations.
                h.Patch(AccessTools.Method(typeof(ObjectInfoData), "CanAddFacility"), postfix: new HarmonyMethod(typeof(Hab), "PodStationPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("crew compartment station hook failed: " + e); }
            try
            {
                podValid = AccessTools.FieldRefAccess<Facility, bool>("validCanAddFacility");
                var pre = new HarmonyMethod(typeof(Hab), "PodSlotPrefix"); var prePlan = new HarmonyMethod(typeof(Hab), "PodPlanPrefix"); var fin = new HarmonyMethod(typeof(Hab), "PodSlotFinalizer");
                h.Patch(AccessTools.Method(typeof(UIFacilityList), "GetSpaceStationModuleCountModuleMaxCount"), prefix: pre, finalizer: fin);
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "HowManyCanBuild"), prefix: prePlan, finalizer: fin);
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("crew compartment slot hook failed: " + e); }
            try
            {
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "CanBuildCheckHabitabilityParametersAndPlanetCharacteristic"),
                    prefix: new HarmonyMethod(typeof(Hab), "GatePrefix"), finalizer: new HarmonyMethod(typeof(Hab), "GateDone"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability build-gate hook failed: " + e); }
            try
            {
                pmTarget = AccessTools.Field(typeof(PMMissionParameter), "target");
                pmCargo = AccessTools.Field(typeof(PMMissionParameter), "cargoAll");
                pmCrewReason = AccessTools.Field(typeof(PMMissionParameter), "checkHabitabilityReasonCantLaunchWithCrew");
                h.Patch(AccessTools.Method(typeof(PMMissionParameter), "CheckCanLaunchHabitabilityParametersAndPlanetCharacteristic"),
                    postfix: new HarmonyMethod(typeof(Hab), "LandingPostfix"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogError("habitability landing hook failed: " + e); }
            PatchLegacy(h, ref ok);
        }

        static System.Reflection.FieldInfo pmTarget, pmCargo, pmCrewReason, pmCantLaunch = AccessTools.Field(typeof(PMMissionParameter), "checkHabitabilityReasonCantLaunch");
        static readonly HashSet<string> landLogged = new HashSet<string>();

        // switched on, and only as far as they get power (1 = all they need)
        // The game sets that share only where there is some power or a working consumer; without either it stays at 1.
        static double Running(Facility f, ObjectInfoData d)
        {
            if (f.Enabled <= 0) return 0;
            if (f.facilityDescriptor.EnergyConsumption > 0 && d.EnergyProduction < 1e-6 && d.EnergyMaxCapacityBattery < 1e-6) return 0;
            return f.Enabled * Math.Max(0, Math.Min(1, f.SinglePowerProductionMultiplier));
        }

        internal static double CountShields(ObjectInfoData d, ObjectInfo o)
        {
            double n = 0;
            var facs = d != null ? oidFacilities(d) : null;
            bool station = o != null && IsStation(o); // carried modules (deployable shield) do not work on stations, like RTGs
            if (facs != null) foreach (var f in facs) if (f != null && f.facilityDescriptor != null && shieldIds.Contains(f.facilityDescriptor.ID ?? "") && !(station && (f.facilityDescriptor.ID ?? "").StartsWith("module_", StringComparison.Ordinal))) n += Running(f, d);
            if (d != null && o != null && !IsStation(o) && ObjectInfoManager.Instance != null)
                try
                {
                    foreach (var od in ObjectInfoManager.Instance.allObjectInfos)
                        if (od != null && od.objectTypes == EObjectTypes.Orbit && od.ParentObjectInfo == o && !IsStation(od))
                        {
                            var data = od.GetObjectInfoData(d.company);
                            var of = data != null ? oidFacilities(data) : null;
                            if (of != null) foreach (var f in of) if (f != null && f.facilityDescriptor != null && shieldIds.Contains(f.facilityDescriptor.ID ?? "")) n += Running(f, data);
                        }
                }
                catch { }
            return n;
        }

        // Build gates for housing: the radiation window (underground only where it is bad, surface only where it is mild) is
        // replaced by "outdoor work must not be lethal" (with the colony's own shields); 0g habitats up to SpinMaxGravity;
        // cloud cities only where a floating band exists. Other limits (gravity, pressure) stay the game's.
        static readonly HashSet<string> radLogged = new HashSet<string>();
        static readonly Dictionary<ObjectInfoData, KeyValuePair<float, double>> radCache = new Dictionary<ObjectInfoData, KeyValuePair<float, double>>();
        static Company builder;   // who asks "can this be built here" right now; the check below it only knows the place
        static int podLogs;
        static void PodStationPostfix(ObjectInfoData __instance, Data.ScriptableObject.FacilityBaseDescriptor __0, ref bool __result)
        {
            if (__result || !Plugin.PodHousing.Value || __instance == null || __0 == null || (int)__0.specialAbilityFacilityNew != 8192) return;
            try
            {
                var o = __instance.ObjectInfo;
                if (o == null || !IsStation(o)) return;
                __result = true;
                if (podLogs++ < 3) Plugin.Log.LogInfo("habitability: crew compartment " + __0.ID + " allowed at station " + SafeName(o));
            }
            catch { }
        }

        // 2.7.1: a crew compartment takes no module slot at a station. The game counts every module that may be there, and it does
        // not count compartments only because it treats them as not allowed; letting people live in them (above) made 12
        // compartments fill 12 of a station's 20 slots. Both slot counts now see them the way the game does by itself.
        static AccessTools.FieldRef<Facility, bool> podValid;
        static int podSlotLogs;
        class Hidden { public readonly List<Facility> built = new List<Facility>(); public readonly List<KeyValuePair<Data.ScriptableObject.MyIDScriptableObjectProductionItemCountToBuild, int>> queued = new List<KeyValuePair<Data.ScriptableObject.MyIDScriptableObjectProductionItemCountToBuild, int>>(); }
        static bool IsPod(Data.ScriptableObject.FacilityBaseDescriptor d) { return d != null && (int)d.specialAbilityFacilityNew == 8192; }
        static void HidePods(ObjectInfo o, Company company, ref Hidden hidden)
        {
            if (o == null || !IsStation(o)) return;
            var d = o.GetObjectInfoData(company);
            if (d == null || d.ListFacility == null) return;
            foreach (var f in d.ListFacility)
            {
                if (f == null || !IsPod(f.facilityDescriptor) || !podValid(f)) continue;
                if (hidden == null) hidden = new Hidden();
                hidden.built.Add(f);
                podValid(f) = false;
            }
            // 2.9.2: also those that still wait for resources
            if (d.ListProductionQuery != null) foreach (var q in d.ListProductionQuery)
            {
                if (q == null || q.countToBuild <= 0 || !IsPod(q.MyIDScriptableObjectProductionItem as Data.ScriptableObject.FacilityBaseDescriptor)) continue;
                if (hidden == null) hidden = new Hidden();
                hidden.queued.Add(new KeyValuePair<Data.ScriptableObject.MyIDScriptableObjectProductionItemCountToBuild, int>(q, q.countToBuild));
                q.countToBuild = 0;
                FacilityToConstructNotYetPay w;
                if (d.DictionaryFacilityNotYetPayCash != null && d.DictionaryFacilityNotYetPayCash.TryGetValue(q, out w) && w != null && podValid(w)) { hidden.built.Add(w); podValid(w) = false; }
            }
        }

        static void PodSlotPrefix(ObjectInfo __0, Company __1, ref Hidden __state)
        {
            try { HidePods(__0, __1, ref __state); } catch (Exception e) { PodSlotWarn(e); }
        }

        // The game asks "how many modules of any kind" with no building named; a limit shared by all stations of a planet looks at all of them.
        static void PodPlanPrefix(CanBuildParameter __instance, ObjectInfoData __0, Data.ScriptableObject.FacilityBaseDescriptor __1, ref Hidden __state)
        {
            if (__1 != null || __0 == null) return;
            try
            {
                var o = __0.ObjectInfo;
                HidePods(o, __0.company, ref __state);
                if ((int)__instance.canBuildBy == 9 && o != null && o.parentObjectInfo != null)
                    foreach (var c in o.parentObjectInfo.ChildrensObjectInfo) if (c != o) HidePods(c, __0.company, ref __state);
            }
            catch (Exception e) { PodSlotWarn(e); }
        }

        static void PodSlotFinalizer(Hidden __state)
        {
            if (__state == null) return;
            foreach (var f in __state.built) podValid(f) = true;
            foreach (var q in __state.queued) q.Key.countToBuild = q.Value;
        }

        static void PodSlotWarn(Exception e) { if (podSlotLogs++ < 3) Plugin.Log.LogWarning("crew compartment slots: " + e.Message); }

        static bool RadCheckPrefix(CanBuildParameter.TerraformParameterOneCanBuild __instance, ObjectInfo __0, Data.ScriptableObject.FacilityBaseDescriptor __1,
                                   ref CanBuildParameter.TerraformParameterOneCanBuild.CheckResult __result)
        {
            // __1 is null for the mission launch/landing checks (FlightConfig): those stay the game's, crews are judged in LandingPostfix.
            if (!HabOn || __instance == null || __0 == null || __1 == null) return true;
            try
            {
                if (Convert.ToInt32(__instance.terraformParameterSettingsCanBuild) != 5) return true;
                KeyValuePair<float, double> hit; double outdoor;
                var who = builder ?? Player();
                var d = who != null ? __0.GetObjectInfoData(who) : null;
                if (d != null && radCache.TryGetValue(d, out hit) && Time.unscaledTime - hit.Key < 2f) outdoor = hit.Value;
                else
                {
                    var e = EnvOf(__0, __0.HabitabilityParameters);
                    outdoor = ScoreOf(e, e.station ? Housing.Station : Housing.Surface, d != null && CountShields(d, __0) > 0, Done(who)).outdoor;
                    if (radCache.Count > 500) radCache.Clear();
                    if (d != null) radCache[d] = new KeyValuePair<float, double>(Time.unscaledTime, outdoor);
                }
                var sc = new Score { outdoor = outdoor };
                bool tooHigh = sc.outdoor > Plugin.FacilityMaxDose.Value;
                __result = (CanBuildParameter.TerraformParameterOneCanBuild.CheckResult)(tooHigh ? 1 : 0);
                string key = (__1 != null ? __1.ID : "?") + "@" + SafeName(__0) + (who == null || who == Player() ? "" : " for " + who.ID);
                if (radLogged.Count < 200 && radLogged.Add(key))
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "habitability: build check for {0}: outdoor {1:0.#} mSv/yr vs limit {2:0} -> {3} (game R limit {4:0.##}, game R {5:0.##})",
                        key, sc.outdoor, Plugin.FacilityMaxDose.Value, tooHigh ? "too high" : "ok", __instance.max, __0.HabitabilityParameters != null ? __0.HabitabilityParameters.radiation : double.NaN));
                return false;
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability radiation build check left to the game: " + ex.Message); return true; }
        }

        static void GateDone() { builder = null; }

        static bool GatePrefix(CanBuildParameter __instance, ObjectInfoData __0, Data.ScriptableObject.FacilityBaseDescriptor __1, ref bool __result)
        {
            builder = __0 != null ? __0.company : null;
            if (!HabOn || __0 == null || __1 == null || oidObject == null) return true;
            try
            {
                string id = __1.ID ?? "";
                if (id == "build_terraform_magnet" || id == "build_terraform_space_magnet") { __result = false; return false; }
                bool housing = (int)__1.specialAbilityFacilityNew == 8 || id == FacLavaTube || id == FacCloud;
                if (!housing) return true;
                var o = __0.ObjectInfo;
                if (o == null || IsStation(o) || o.objectTypes == EObjectTypes.Orbit) return true;
                var hp = o.HabitabilityParameters;
                var e = EnvOf(o, hp);
                bool zeroG = id.StartsWith("build_space_0g", StringComparison.Ordinal);
                bool ok = true;
                if (id == FacCloud) ok = e.cloudOk;
                else
                {
                    var tp = __instance.terraformParameterCanBuild;
                    if (tp != null && tp.list != null)
                        foreach (var one in tp.list)
                        {
                            int param = Convert.ToInt32(one.terraformParameterSettingsCanBuild);
                            if (param == 5 || (param == 3 && zeroG)) continue;
                            if (Convert.ToInt32(one.Check(o, __1)) != 0) { ok = false; break; }
                        }
                    if (zeroG && !(hp.gravity < Plugin.SpinMaxGravity.Value)) ok = false;
                    if (id == FacLavaTube && (hp.gravity < 0.08 || hp.pressure > 30)) ok = false;
                    Housing kind = id == "build_habitatunder" ? Housing.Underground : id == FacLavaTube ? Housing.LavaTube : zeroG ? Housing.Spin : Housing.Surface;
                    if (ok && ScoreOf(e, kind, CountShields(__0, o) > 0, Done(__0.company)).blocked) ok = false;
                    if (ok && (kind == Housing.Underground || kind == Housing.LavaTube))
                    {
                        // digging in only where the sky is a problem: enough radiation, or a surface nobody can live on
                        var surf = ScoreOf(e, Housing.Surface, false, Done(__0.company));
                        if (!surf.blocked && surf.indoor < Plugin.UndergroundMinDose.Value) ok = false;
                    }
                }
                __result = ok;
                return false;
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability build gate left to the game: " + ex); return true; }
        }

        // Crews cannot land where outdoor work is lethal, until a magnetic shield is on the surface.
        // 2.9.4: judged by the buildings and techs of the company that flies, not always the player's.
        static void LandingPostfix(PMMissionParameter __instance, bool __0, ref bool __result)
        {
            if (!HabOn || __instance == null || pmTarget == null || pmCargo == null) return;
            try
            {
                var target = pmTarget.GetValue(__instance) as ObjectInfo;
                if (target == null || IsStation(target) || target.objectTypes == EObjectTypes.Orbit || IsSun(target)) return;
                var cargo = pmCargo.GetValue(__instance) as CargoAll;
                bool crew = cargo != null && cargo.HowMuchCrew() > 0;
                // 1.9.15: the game sets its "can't take crew there" flag when the destination is picked (no crew loaded yet, so
                // this hook used to skip it); the Destination tab warning and the cargo step read that flag directly (Io, 2026-12-18).
                bool flagged = pmCrewReason != null && Convert.ToBoolean(pmCrewReason.GetValue(__instance));
                if (!crew && !flagged) return;
                if (__0 && !flagged) return;
                var who = __instance.FlyCompany ?? Player();
                var d = who != null ? target.GetObjectInfoData(who) : null;
                var e = EnvOf(target, target.HabitabilityParameters);
                var done = Done(who);
                string flies = who == null || who == Player() ? "" : " for " + who.ID;
                Housing hb;
                bool livable = !ReadyScore(d, e, done, out hb).blocked;
                bool floating = hb == Housing.Cloud;
                if (livable)
                {
                    // the game's own fixed-radiation/heat check may have said no: our model says yes
                    if (flagged)
                    {
                        pmCrewReason.SetValue(__instance, false);
                        if (crew && !__0) __result = !Convert.ToBoolean(pmCantLaunch.GetValue(__instance));   // crew was the only "no"
                        if (landLogged.Add(SafeName(target) + flies)) Plugin.Log.LogInfo("habitability: crewed landing on " + SafeName(target) + " allowed" + flies + (floating ? " (floating city)" : ""));
                    }
                    return;
                }
                if (!crew || __0 || !__result) return;
                if (pmCrewReason != null) pmCrewReason.SetValue(__instance, true);
                __result = false;
                if (landLogged.Add(SafeName(target) + flies)) Plugin.Log.LogInfo("habitability: crewed landing on " + SafeName(target) + " blocked" + flies + " (outdoor work lethal; ship a magnetic shield first)");
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability landing check skipped: " + ex); }
        }

        // RC's temperature Postfix tells us which body owns which parameters.
        internal static void RememberOwner(TerraformationConfig.HabitabilityParametersNew hp, ObjectInfo o)
        {
            if (hp != null && o != null && ReferenceEquals(hp, o.baseHabitabilityParameters))
            {
                hpOwner[hp] = o;
                if (HabOn) { CloudCheck(o, hp); LegacyPass(o); }
                else FixContracts();   // the old generator cannot be researched any more, whatever the model
            }
        }

        // ---------- for CityView: how many stand on this world (all companies), and does its air carry them ----------
        internal static long FloatingCities(ObjectInfo o)
        {
            long n = 0;
            var all = o.ObjectsInfoData;
            if (all == null || oidFacilities == null) return 0;
            for (int i = 0; i < all.Count; i++)
            {
                var facs = all[i] != null ? oidFacilities(all[i]) : null;
                if (facs == null) continue;
                for (int k = 0; k < facs.Count; k++)
                    if (facs[k] != null && facs[k].facilityDescriptor != null && facs[k].facilityDescriptor.ID == FacCloud) n += Math.Max(facs[k].Quantity, facs[k].Enabled);
            }
            return n;
        }

        internal static bool CitiesAfloat(ObjectInfo o, out float pressure)
        {
            var hp = o.HabitabilityParameters;
            pressure = 0;
            if (hp == null) return false;
            var e = EnvOf(o, hp);
            pressure = (float)e.P;
            return e.cloudOk;
        }

        // ---------- cloud cities: checked with the game's monthly climate update ----------
        static readonly Dictionary<ObjectInfo, DateTime> cloudWarned = new Dictionary<ObjectInfo, DateTime>();
        static NotificationData cloudNote;
        static System.Reflection.FieldInfo noteText;

        static void CloudCheck(ObjectInfo o, TerraformationConfig.HabitabilityParametersNew hp)
        {
            try
            {
                var player = Player();
                var d = player != null ? o.GetObjectInfoData(player) : null;
                var facs = d != null && oidFacilities != null ? oidFacilities(d) : null;
                if (facs == null) return;
                long n = 0;
                foreach (var f in facs) if (f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == FacCloud) n += Math.Max(f.Quantity, f.Enabled);
                if (n <= 0) return;
                var e = EnvOf(o, hp);
                if (e.cloudOk) return;
                DateTime now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime, last;
                if (cloudWarned.TryGetValue(o, out last) && (now - last).TotalDays < 25) return;
                cloudWarned[o] = now;
                string text = string.Format(CultureInfo.InvariantCulture,
                    "{0} floating {1} on {2} can no longer stay up: the air is too thin, too light or too hot to lift them (lift {3:0.00} kg/m3, needs {4:0.00}). " +
                    "Their residents now live as if on the surface, so supply use is up. Replace them with surface or underground housing.",
                    n, n == 1 ? "city" : "cities", SafeName(o), e.lift, Plugin.FloatMinLift.Value);
                Plugin.Log.LogWarning("habitability: " + text);
                var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
                if (nm == null) return;
                if (cloudNote == null)
                {
                    var src = nm.GetNotification((ENotificationActionAfterClick)30); // the life-support warning: its icon and sound
                    if (src == null) return;
                    cloudNote = UnityEngine.Object.Instantiate(src);
                    noteText = AccessTools.Field(typeof(NotificationData), "notification");
                }
                if (noteText != null) noteText.SetValue(cloudNote, text.Replace("{", "(").Replace("}", ")"));
                cloudNote.addExtraText = false;
                UnsavedNotice.Show(nm, cloudNote, player, o, SafeName(o));
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("floating city check skipped: " + ex); }
        }

        // ---------- environment ----------
        internal struct Env
        {
            public double P, g, X, O2, CO2, CH4, H2, Tmin, Tmax, Tmean, gcr, spe, belt, d;
            public bool station, cloudOk, rotary; public double cloudP, lift, volc;
        }

        static bool IsStation(ObjectInfo o)
        {
            try { return o.SpaceStationConstructionFacility || o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility; } catch { return false; }
        }

        // Stations, plain orbits and other non-surface objects: people there live in open space.
        static bool IsSpace(ObjectInfo o)
        {
            if (o == null) return false;
            if (IsStation(o)) return true;
            var t = o.objectTypes;
            return t == EObjectTypes.Orbit || t == EObjectTypes.Other || t == EObjectTypes.Spacecraft || t == EObjectTypes.SolarOrbit;
        }

        // A rotary station (built from station_rotary_construction): big spinning rings, roomier than a modular station.
        static System.Reflection.PropertyInfo ssConstruction;
        static bool IsRotary(ObjectInfo o)
        {
            try
            {
                if (ssConstruction == null) ssConstruction = AccessTools.Property(typeof(ObjectInfo), "SpaceStationConstructionFacility");
                var f = ssConstruction != null ? ssConstruction.GetValue(o, null) as Facility : null;
                return f != null && f.facilityDescriptor != null && (f.facilityDescriptor.ID ?? "").StartsWith("station_rotary", StringComparison.Ordinal);
            }
            catch { return false; }
        }

        // Confinement: a rotary station's rings are roomy, about half a modular station's, as a lava tube is to small underground habitats.
        internal const double RotaryConfinement = 13;
        internal static double ConfOf(Env e, Housing h) { return h == Housing.Station && e.rotary ? RotaryConfinement : Confinement[(int)h]; }

        static ObjectInfo HostBody(ObjectInfo o)
        {
            var p = o;
            for (int i = 0; i < 6 && p != null && IsSpace(p); i++) p = p.ParentObjectInfo;
            return p;
        }

        static double Lookup(Dictionary<string, double> map, ObjectInfo o, double dflt)
        {
            if (o == null) return dflt;
            foreach (var kv in map) if (Matches(o, kv.Key)) return kv.Value;
            return dflt;
        }

        // Cosmic-ray dose (mSv/yr) on a surface under X g/cm2 of air: Luna 450, real Mars (18) 230, 250 -> 40, Earth (1030) 0.8
        static readonly double[,] GcrKeys = { { 0, 450 }, { 18, 230 }, { 250, 40 }, { 1030, 0.8 } };
        static double Gcr(double X)
        {
            if (!(X > 0)) return GcrKeys[0, 1];
            int n = GcrKeys.GetLength(0);
            for (int i = 1; i < n; i++)
                if (X <= GcrKeys[i, 0])
                {
                    double t = (X - GcrKeys[i - 1, 0]) / (GcrKeys[i, 0] - GcrKeys[i - 1, 0]);
                    return Math.Exp(Math.Log(GcrKeys[i - 1, 1]) + t * (Math.Log(GcrKeys[i, 1]) - Math.Log(GcrKeys[i - 1, 1])));
                }
            double slope = (Math.Log(GcrKeys[n - 1, 1]) - Math.Log(GcrKeys[n - 2, 1])) / (GcrKeys[n - 1, 0] - GcrKeys[n - 2, 0]);
            return Math.Max(0.01, Math.Exp(Math.Log(GcrKeys[n - 1, 1]) + slope * (X - GcrKeys[n - 1, 0])));
        }

        static Env EnvOf(ObjectInfo o, TerraformationConfig.HabitabilityParametersNew hp)
        {
            var e = new Env();
            e.station = IsSpace(o);
            e.volc = 1;
            try { if (!e.station && hp != null) e.volc = Math.Max(0, Math.Min(1, (double)hp.extremeVolcanism)); } catch { }
            e.rotary = e.station && IsRotary(o);
            var body = e.station ? HostBody(o) : o;
            double d = 1;
            try { d = o.DistanceToSunInAU; if (!(d > 0.05) && body != null) d = body.DistanceToSunInAU; } catch { }
            e.d = d > 0.05 ? d : 1;
            double field = Lookup(fields, body, 1);
            double beltSvDay = Lookup(belts, body, 0);
            if (e.station)
            {
                // open space: the whole sky; near a magnetised planet its field and shadow help a lot (ISS ~150 mSv/yr inside)
                bool nearField = field < 1;
                e.gcr = Plugin.SpaceGcr.Value * (nearField ? 0.3 : 1);
                e.spe = Plugin.SolarStorms.Value / (e.d * e.d) * (nearField ? 0.1 : 1);
                e.belt = beltSvDay * 365000;
                e.Tmin = -150; e.Tmax = 120; e.Tmean = 20;
                return e;
            }
            e.P = Math.Max(0, hp.pressure);
            e.g = Math.Max(0.01, hp.gravity);
            e.X = e.P * Atm / e.g / 10; // g/cm2
            e.gcr = Gcr(e.X) * field;
            e.spe = Plugin.SolarStorms.Value / (e.d * e.d) * Math.Exp(-e.X / 15);
            e.belt = beltSvDay * 365000 * Math.Exp(-e.X / 3);
            e.Tmean = hp.temperature;
            try { e.Tmin = hp.MinTemperature; e.Tmax = hp.MaxTemperature; } catch { e.Tmin = e.Tmax = hp.temperature; }
            // oxygen and CO2 partial pressures (kPa), the game's way
            double atmMass = 0, molar = 0;
            try { atmMass = o.CurrentAtmosphereMass; molar = o.CurrentAtmosphereMolarMass; } catch { }
            if (atmMass > 0 && molar > 0 && e.P > 0)
                foreach (var kv in GasRows(o))
                {
                    var info = kv.Key.TerraformationInfo;
                    if (!(info.resourceMolarMass > 0)) continue;
                    double kPa = kv.Value * molar / (atmMass * info.resourceMolarMass) * e.P * Atm / 1000;
                    string id = ResId(kv.Key);
                    if (id == "oxygen") e.O2 += kPa; else if (id == "co2") e.CO2 += kPa; else if (id == "hydrogen") e.H2 += kPa; else if (id == "fuel") e.CH4 += kPa;   // 1.9.13: the game's gas "fuel" = methane (Titan)
                }
            // floating city: a sphere of warm breathable air (20 C, outside pressure) floats where the outside air is
            // denser by FloatingCityMinLift kg/m3. Dense air = high pressure, heavy molecules, cold (rho = P M / R T).
            // It sits at the deepest level that is 0.5-3 atm and not hotter than FloatingCityMaxTempC (dry adiabat T = Ts (P/Ps)^0.19).
            double Ts = e.Tmean + 273.15, Ps = e.P, Mout = molar > 1 ? molar / 1000 : molar;
            if (Ps >= 0.5 && Mout > 0 && Ts > 0)
            {
                double tMax = Plugin.FloatMaxTempC.Value + 273.15;
                double pf = Math.Min(3, Ps);
                if (Ts > tMax) pf = Math.Min(pf, Ps * Math.Pow(tMax / Ts, 1 / 0.19));
                if (pf >= 0.5)
                {
                    double Tf = Ts * Math.Pow(pf / Ps, 0.19);
                    e.lift = pf * Atm / 8.314 * (Mout / Tf - 0.029 / 293.15);
                    e.cloudP = pf;
                    e.cloudOk = e.lift >= Plugin.FloatMinLift.Value;
                }
            }
            return e;
        }

        // ---------- penalties ----------
        static readonly double[,] DoseKeys = { { 2.4, 0 }, { 20, 3 }, { 100, 10 }, { 250, 18 }, { 1000, 32 }, { 10000, 45 }, { 55000, 55 }, { 1e6, 100 } };
        internal static double DosePen(double mSv)
        {
            if (!(mSv > DoseKeys[0, 0])) return 0;
            int n = DoseKeys.GetLength(0);
            for (int i = 1; i < n; i++)
                if (mSv <= DoseKeys[i, 0])
                {
                    double t = (Math.Log(mSv) - Math.Log(DoseKeys[i - 1, 0])) / (Math.Log(DoseKeys[i, 0]) - Math.Log(DoseKeys[i - 1, 0]));
                    return DoseKeys[i - 1, 1] + t * (DoseKeys[i, 1] - DoseKeys[i - 1, 1]);
                }
            return 100;
        }

        static readonly double[,] GravKeys = { { 0, 40 }, { 0.16, 30 }, { 0.38, 20 }, { 0.5, 12 }, { 0.67, 5 }, { 0.8, 0 }, { 1.2, 0 }, { 1.5, 10 }, { 2.5, 45 }, { 3, 100 } };
        internal static double GravPen(double ratio)
        {
            if (ratio <= 0) return GravKeys[0, 1];
            int n = GravKeys.GetLength(0);
            for (int i = 1; i < n; i++)
                if (ratio <= GravKeys[i, 0])
                {
                    double t = (ratio - GravKeys[i - 1, 0]) / (GravKeys[i, 0] - GravKeys[i - 1, 0]);
                    return GravKeys[i - 1, 1] + t * (GravKeys[i, 1] - GravKeys[i - 1, 1]);
                }
            return 100;
        }

        // Gear needed to work outdoors: the worst single need wins.
        // Gear needed to work outdoors, by need: 0 pressure, 1 air (O2/CO2), 2 temperature.
        // 2.5.2 (playtest): a light frost needs a winter coat and a hot day summer clothes, not special gear (was 0 and 30).
        // 35 C is about skin temperature: hotter air no longer cools the body.
        internal const double ColdNightC = -10, HotDayC = 35;
        internal static double GearPart(Env e, int part, out string why)
        {
            double kPa = e.P * Atm / 1000, g = 0; string w0 = "none";
            Action<double, string> need = (v, w) => { if (v > g) { g = v; w0 = w; } };
            if (part == 0)
            {
                if (kPa < 6.3) need(35, "full pressure suit");
                else if (kPa < SuitKPa) need(25, "counterpressure suit");
                else if (kPa < OpenAirKPa) need(20, "sealed oxygen mask");
                else if (e.P > 30) need(100, "pressure too high to go outside");
                else if (e.P > NarcosisAtm) need(10 + (e.P - 3) / 27 * 20, "mixed-gas breathing gear (narcosis)");
            }
            else if (part == 1)
            {
                if (kPa >= 6.3)
                {
                    if (e.O2 < O2Sealed) need(20, "oxygen tank and sealed mask");
                    else if (e.O2 < O2Breathable) need(5, "loose oxygen mask");
                    else if (e.O2 > O2Toxic) need(20, "sealed mask (oxygen toxicity)");
                    // 1.9.13: methane is not toxic (it only displaces oxygen, counted above), but with oxygen it burns (see Flammable)
                    if (Flammable(e)) need(25, "spark-proof gear (flammable air)");
                    if (e.CO2 >= CO2Toxic) need(e.O2 < O2Breathable ? 20 : 12, e.O2 < O2Breathable ? "oxygen tank (CO2)" : "filter mask (CO2)"); // 2.2.0: enough oxygen = a filter is all it takes
                    else if (e.CO2 >= CO2Mask) need(8, "filter mask on long shifts (CO2)");
                }
            }
            else
            {
                if (e.Tmax > 100) { if (e.Tmin < 60) need(40, "work only at night (heat)"); else need(100, "too hot to go outside"); }
                else if (e.Tmax > 80) need(35, "heavy cooling suit");
                else if (e.Tmax > 45) need(25, "cooling suit");
                else if (e.Tmax > HotDayC) need(8, "cooling vest");
                if (e.Tmin < -60) { if (e.P >= 0.1) need(30, "heated cold suit"); else need(8, "cold-weather gear"); }
                else if (e.Tmin < ColdNightC) need(8, "cold-weather gear");
            }
            why = w0;
            return g;
        }

        // Gear needed to work outdoors: the worst single need wins.
        internal static double Gear(Env e, out string why)
        {
            double g = 0; why = "none";
            for (int i = 0; i < 3; i++) { string w; double v = GearPart(e, i, out w); if (v > g) { g = v; why = w; } }
            return g;
        }

        // Radiation's habitability cost: indoor dose, plus a quarter of the outdoor dose for outdoor workers (none on stations).
        internal static double RadHit(Score a, Housing h) { return DosePen(a.indoor) + (a.space || h == Housing.Station ? 0 : 0.25 * DosePen(a.outdoor)); }

        internal struct Score { public double s, indoor, outdoor, gear, grav; public bool blocked, space; public string why; }

        // Score of one kind of housing here, with or without a magnetic shield.
        internal static Score ScoreOf(Env e, Housing h, bool shield, HashSet<string> done)
        {
            var r = new Score();
            double ratio = e.g / 9.80665;
            if (h == Housing.Station) ratio = 0;
            int drugs = (done.Contains(ResDrug1) ? 1 : 0) + (done.Contains(ResDrug2) ? 1 : 0);
            double shift = Math.Min(Math.Abs(1 - ratio), 0.2 * drugs);
            ratio += ratio < 1 ? shift : -shift;
            bool spin = h == Housing.Spin || (h == Housing.Station && done.Contains(ResSpinStations));
            r.grav = spin ? 0 : GravPen(ratio);

            Env outdoor = e;
            if (h == Housing.Cloud)
            {
                outdoor.X = e.cloudP * Atm / Math.Max(0.01, e.g) / 10;
                outdoor.gcr = Gcr(outdoor.X) * (e.gcr / Math.Max(1e-9, Gcr(e.X)));
                outdoor.spe = Plugin.SolarStorms.Value / (e.d * e.d) * Math.Exp(-outdoor.X / 15);
            }
            double[] wall = h == Housing.Underground || h == Housing.LavaTube ? new[] { 0.05, 0, 0 } : new[] { 0.7, 0.1, 0.02 };
            double[] sh = shield ? new[] { 0.6, 0.05, 0.01 } : new[] { 1.0, 1, 1 };
            r.indoor = outdoor.gcr * wall[0] * sh[0] + outdoor.spe * wall[1] * sh[1] + outdoor.belt * wall[2] * sh[2];
            r.outdoor = outdoor.gcr * sh[0] + outdoor.spe * 0.5 * sh[1] + outdoor.belt * 0.5 * sh[2];
            bool space = h == Housing.Station || e.station && h == Housing.Spin;   // a spin habitat in an orbit: nobody lives outdoors there either
            r.space = space;
            if (space) { r.gear = 0; r.why = "none (occasional spacewalks)"; }
            else if (h == Housing.Cloud) { r.gear = 10; r.why = "sealed suits for hull crews only"; } // people live and work inside
            else r.gear = Gear(e, out r.why);
            r.blocked = (space ? r.indoor : r.outdoor) > 55000 || r.gear >= 100 || (h == Housing.Cloud && !e.cloudOk);
            r.s = 100 - r.grav - RadHit(r, h) - 0.5 * r.gear - ConfOf(e, h) - BlastHit(e, h) - VolcHit(e, h);
            if (r.blocked) r.s = Math.Min(r.s, -50);
            r.s += Gentle(e, h, r.gear); // 2.7.0: can lift a world above 100 (GentleDays.cs)
            r.s = Math.Max(-100, Math.Min(MaxScore, r.s));
            return r;
        }

        // ---------- research ----------
        static readonly HashSet<string> NoResearch = new HashSet<string>();
        internal static HashSet<string> Done(Company c)
        {
            if (c == null) return NoResearch;
            KeyValuePair<float, HashSet<string>> hit;
            if (research.TryGetValue(c, out hit) && Time.unscaledTime - hit.Key < 5f) return hit.Value;
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var list = rmCompleted != null && c.ResearchManager != null ? rmCompleted(c.ResearchManager) : null;
                if (list != null) foreach (var r in list) if (r != null) set.Add(r.ID);
            }
            catch { }
            research[c] = new KeyValuePair<float, HashSet<string>>(Time.unscaledTime, set);
            return set;
        }

        static Company Player()
        {
            try { return MonoBehaviourSingleton<GameManager>.Instance.Player; } catch { return null; }
        }

        // ---------- hooks ----------
        static void ResultPostfix(TerraformationConfig.HabitabilityParametersNew __instance, ref double __result)
        {
            if (inResult || !HabOn || __instance == null) return;
            ObjectInfo o;
            if (!hpOwner.TryGetValue(__instance, out o) || o == null) return;
            KeyValuePair<float, double> hit;
            if (bodyScore.TryGetValue(__instance, out hit) && Time.unscaledTime - hit.Key < 1f) { __result = hit.Value; return; }
            inResult = true;
            try
            {
                var e = EnvOf(o, __instance);
                var sc = ScoreOf(e, e.station ? Housing.Station : Housing.Surface, false, Done(Player()));
                double shown = sc.s;
                var player = Player();
                var pd = player != null ? o.GetObjectInfoData(player) : null;
                if (pd != null)
                {
                    try { Env ce; var c = ColonyOf(pd, out ce); if (c.pop > 0) shown = c.score; else { Housing hb; shown = ReadyScore(pd, e, Done(player), out hb).s; } } catch { }
                }
                bodyScore[__instance] = new KeyValuePair<float, double>(Time.unscaledTime, shown);
                __result = shown;
                double last;
                if (!habLogged.TryGetValue(o, out last) || Math.Abs(last - shown) >= 5)
                {
                    habLogged[o] = shown;
                    Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                        "habitability {0}: {1:0} (game {2:0}) | gravity -{3:0}, indoor {4:0.#} mSv/yr, outdoor {5:0.#} mSv/yr, gear: {6}{7} | floating band {8}{9}",
                        SafeName(o), sc.s, VanillaResult(__instance), sc.grav, sc.indoor, sc.outdoor, sc.why, sc.blocked ? " | LANDING BLOCKED" : "",
                        e.cloudOk ? "ok" : "no", Math.Abs(shown - sc.s) >= 0.5 ? string.Format(CultureInfo.InvariantCulture, " | with your buildings: {0:0}", shown) : ""));
                }
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability score for " + SafeName(o) + " left to the game: " + ex); }
            finally { inResult = false; }
        }

        // 1.9.19: planet-characteristic tooltips say what OUR model does with them, not the game's "decreases habitability by X%".
        static void SetCharTip(object single, string text)
        {
            if (single == null) return;
            var tip = Traverse.Create(single).Field("tooltip").GetValue() as ShowToolTip;
            if (tip != null) tip.CustomTextFromCode = text;
        }
        static void CharTipPostfix(UIBasicInfoPlanetCharacteristic __instance, ObjectInfo __0)
        {
            if (!HabOn || __instance == null || __0 == null) return;
            try
            {
                var hp = __0.HabitabilityParameters; if (hp == null) return;
                var t = Traverse.Create(__instance);
                double v = Math.Max(0, Math.Min(1, (double)hp.extremeVolcanism));
                if (v < 0.999)
                    SetCharTip(t.Field("extremeVolcanism").GetValue(), string.Format(CultureInfo.InvariantCulture,
                        "Extreme volcanic activity on this object. Costs {0:0} habitability (quakes, lava fields, sulfur frost; settlers pick quiet sites) and adds {1:0.0} W/m² of internal heat. Can be used to produce energy.",
                        (1 - v) * Math.Max(0, Plugin.VolcanismPenalty.Value), (1 - v) * Math.Max(0, Plugin.VolcanicHeatWm2())));
                SetCharTip(t.Field("environmentalToxicity").GetValue(),
                    "Toxic materials on this object. No separate habitability cost: toxic or unbreathable air is counted through the breathing gear people need outdoors.");
                SetCharTip(t.Field("cryoVolcanism").GetValue(),
                    "Cryovolcanic activity: cold eruptions of water, ammonia and nitrogen. No habitability cost.");
                SetCharTip(t.Field("hydroCarbonLakes").GetValue(),
                    "Lakes of liquid hydrocarbons. No habitability cost by themselves; methane in the air counts if it makes the air explosive.");
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("characteristic tooltip: " + ex.Message); }
        }

        static double VanillaResult(TerraformationConfig.HabitabilityParametersNew hp)
        {
            bool was = inResult; inResult = true;
            try { return hp.Result; } catch { return double.NaN; } finally { inResult = was; }
        }

        static Housing HousingOf(Facility f, bool station)
        {
            string id = f.facilityDescriptor != null ? f.facilityDescriptor.ID ?? "" : "";
            if (id.StartsWith("build_space_0g", StringComparison.Ordinal)) return Housing.Spin;
            if (station) return Housing.Station;
            if (id == "build_habitatunder") return Housing.Underground;
            if (id == FacLavaTube) return Housing.LavaTube;
            if (id == FacCloud) return Housing.Cloud;
            return Housing.Surface;
        }

        static AnimationCurve SupplyCurve() { return AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.supplyConsumptionModifierFromHabitability; }

        internal struct Colony { public double pop, shields, coverage, mult, score; public double[] cap, occ; }

        internal static Colony ColonyOf(ObjectInfoData d, out Env e)
        {
            var o = oidObject(d);
            var hp = o.HabitabilityParameters;
            e = EnvOf(o, hp);
            var c = new Colony { cap = new double[6] };
            c.pop = Math.Max(0, d.GetPopulationHabitats().Item1);
            c.shields = CountShields(d, o);
            var facs = oidFacilities(d);
            if (facs != null)
                foreach (var f in facs)
                    if (f != null && f.facilityDescriptor != null && (int)f.facilityDescriptor.specialAbilityFacilityNew == 8 && f.Enabled > 0)
                        c.cap[(int)HousingOf(f, e.station)] += f.facilityDescriptor.specialAbilityParameter * f.Enabled;
            if (c.cap[(int)Housing.Cloud] > 0 && !e.cloudOk) c.cap[(int)Housing.Cloud] = 0; // a cloud city with no band houses nobody
            double total = c.cap.Sum();
            c.coverage = e.station ? (c.shields > 0 ? 1 : 0) // one station shield covers the whole station
                : c.pop > 0 ? Math.Min(1, c.shields * Plugin.ShieldPeople.Value / c.pop) : (c.shields > 0 ? 1 : 0);
            var done = Done(d.company);
            var curve = SupplyCurve();
            double housed = Math.Min(c.pop, total), mult = 0, score = 0, weight = 0;
            // people move into the best housing first; the rest fill the next best
            var share6 = new double[6]; double left = housed;
            var rank = new double[6]; var order = new List<int>();
            for (int i = 0; i < 6; i++)
                if (c.cap[i] > 0) { rank[i] = c.coverage * ScoreOf(e, (Housing)i, true, done).s + (1 - c.coverage) * ScoreOf(e, (Housing)i, false, done).s; order.Add(i); }
            order.Sort((x, y) => rank[y].CompareTo(rank[x]));
            foreach (int i in order) { double take = Math.Min(left, c.cap[i]); share6[i] = take; left -= take; }
            c.occ = share6;
            for (int i = 0; i < 6; i++)
            {
                double share = share6[i];
                if (i == (int)(e.station ? Housing.Station : Housing.Surface)) share += c.pop - housed; // nobody housed: tents and landers
                if (!(share > 0)) continue;
                var a = ScoreOf(e, (Housing)i, true, done); var b = ScoreOf(e, (Housing)i, false, done);
                mult += share * (c.coverage * curve.Evaluate((float)Math.Min(100, a.s)) + (1 - c.coverage) * curve.Evaluate((float)Math.Min(100, b.s)));
                score += share * (c.coverage * a.s + (1 - c.coverage) * b.s);
                weight += share;
            }
            c.mult = weight > 0 ? mult / weight : curve.Evaluate((float)Math.Min(100, ScoreOf(e, e.station ? Housing.Station : Housing.Surface, false, done).s));
            c.score = weight > 0 ? score / weight : double.NaN;
            return c;
        }

        // Best place a crew could live here right now: your running housing (a floating city only where it floats)
        // under your shields. Building is what makes a world livable; research alone does not.
        internal static Score ReadyScore(ObjectInfoData d, Env e, HashSet<string> done, out Housing best)
        {
            best = e.station ? Housing.Station : Housing.Surface;
            if (d == null) return ScoreOf(e, best, false, done);
            Env ce; var c = ColonyOf(d, out ce);
            bool sh = c.shields > 0;
            double total = c.cap.Sum();
            if (!(total > 0)) return ScoreOf(e, best, sh, done); // nothing built yet: landers and tents
            Score r = new Score(); double big = -1, s = 0; bool allBlocked = true;
            for (int i = 0; i < 6; i++)
                if (c.cap[i] > 0)
                {
                    var t = ScoreOf(e, (Housing)i, sh, done);
                    s += t.s * c.cap[i] / total;
                    if (!t.blocked) allBlocked = false;
                    if (c.cap[i] > big) { big = c.cap[i]; r = t; best = (Housing)i; } // the main housing gives the doses and gear
                }
            r.s = s; r.blocked = allBlocked;
            if (r.blocked) r.s = Math.Min(r.s, -50);
            return r;
        }

        // Crew compartments unloaded at a body (modules with CrewTransport: 5 / 20 / 100 seats) house the people the habitats
        // cannot: the game bills everyone over habitat capacity an extra full share (0.5 + 1 instead of 0.5); people in pods
        // pay half that extra (cfg CrewCompartmentExtraShare 0.5: 1.0 share, between housed 0.5 and overflow 1.5). Habitats fill first. Pods do not raise the population cap (GetPopulationHabitats untouched).
        // The game caches "can be here" per facility (Facility.validCanAddFacility, set when the module was added or loaded);
        // pods added while stations refused them stay disabled with a locked slider. Unlock them once and switch them on.
        static readonly HashSet<Facility> podsUnlocked = new HashSet<Facility>();
        static void UnlockPods(ObjectInfoData d)
        {
            var o = d.ObjectInfo;
            if (o == null || !IsStation(o)) return;
            var facs = d.ListFacility;
            if (facs == null) return;
            foreach (var f in facs)
            {
                if (f == null || f.facilityDescriptor == null || (int)f.facilityDescriptor.specialAbilityFacilityNew != 8192 || f.ValidCanAddFacility || podsUnlocked.Contains(f)) continue;
                podsUnlocked.Add(f);
                f.ValidCanAddFacility = true;
                f.Enabled = f.Quantity;
                Plugin.Log.LogInfo("habitability: unlocked " + f.Quantity + " crew compartment(s) " + f.facilityDescriptor.ID + " at station " + SafeName(o) + ", enabled " + f.Enabled);
            }
        }

        static readonly Dictionary<ObjectInfoData, string> podNote = new Dictionary<ObjectInfoData, string>();
        internal static double PodRatio(ObjectInfoData d)
        {
            if (d == null || !Plugin.PodHousing.Value) return 1;
            try { UnlockPods(d); } catch (Exception e) { if (podLogs++ < 3) Plugin.Log.LogWarning("crew compartment unlock: " + e.Message); }
            try
            {
                var ph = d.GetPopulationHabitats();
                double pop = Math.Max(0, ph.Item1), over = Math.Max(0, ph.Item1 - ph.Item2);
                if (!(over > 0)) return 1;
                double pods = 0;
                var facs = d.ListFacility;
                if (facs != null) foreach (var f in facs)
                    if (f != null && f.facilityDescriptor != null && (int)f.facilityDescriptor.specialAbilityFacilityNew == 8192)
                        pods += f.facilityDescriptor.specialAbilityParameter * Math.Max(0, f.Enabled);   // switched-off pods house nobody
                if (!(pods > 0)) return 1;
                double inPods = Math.Min(over, pods), after = over - inPods;
                double extra = Math.Max(0, Math.Min(1, Plugin.PodExtraShare.Value)); // game: 1 extra share over capacity; pods: 0.5 (between housed and overflow)
                double ratio = (pop * 0.5 + after + inPods * extra) / (pop * 0.5 + over);
                podNote[d] = string.Format(CultureInfo.InvariantCulture, "; housing {0:0} beds, {1:0} over: {2:0} in pods ({3:0} seats), {4:0} unhoused; pods cut supply x{5:0.00}", ph.Item2, over, inPods, pods, after, ratio);
                return ratio;
            }
            catch { return 1; }
        }

        static void SupplyPostfix(ObjectInfoData __instance, ref double __result)
        {
            if (!HabOn || __instance == null || !(__result > 0) || oidObject == null) return;
            try
            {
                var o = oidObject(__instance);
                if (o == null) return;
                var hp = o.HabitabilityParameters;
                if (hp == null) return;
                float used = SupplyCurve().Evaluate((float)hp.Result); // what the game just used (our body score where we know the body)
                if (!(used > 0)) return;
                KeyValuePair<float, double> hit;
                double mult;
                if (colonyMult.TryGetValue(__instance, out hit) && Time.unscaledTime - hit.Key < 2f) mult = hit.Value;
                else
                {
                    Env e;
                    var c = ColonyOf(__instance, out e);
                    mult = c.mult;
                    if (colonyMult.Count > 2000) colonyMult.Clear();
                    colonyMult[__instance] = new KeyValuePair<float, double>(Time.unscaledTime, mult);
                    if (__instance.company == Player() && !double.IsNaN(c.score))
                        colonyNote[o] = string.Format(CultureInfo.InvariantCulture, "Your colony: {0:0} people{1}",
                            c.pop, c.shields > 0 ? string.Format(CultureInfo.InvariantCulture, ", magnetic shields cover {0:0}%", c.coverage * 100) : "");
                }
                if (!(mult > 0)) return;
                __result = __result / used * mult * Math.Max(0, Plugin.SupplyMult.Value); // colonies need more than food: see SupplyMultiplier
                __result *= PodRatio(__instance);
                if (__instance.company == Player())
                {
                    double popNow = 0; try { popNow = __instance.GetPopulationHabitats().Item1; } catch { }
                    double lastPop;
                    if (popNow > 0 && (!colonyLogged.TryGetValue(o, out lastPop) || Math.Abs(popNow - lastPop) > 0.1 * lastPop))
                    {
                        colonyLogged[o] = popNow;
                        Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "habitability colony {0}: {1:0} people, habitability {2:0}, supply {3:0.00}/day (x{4:0.##} of the game's base)",
                            SafeName(o), popNow, ColonyOf(__instance, out var env).score, __result, mult / Math.Max(1e-9, used) * Plugin.SupplyMult.Value) + (podNote.TryGetValue(__instance, out var pn) ? pn : ""));
                    }
                }
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability supply left to the game: " + ex); }
        }

        static readonly Dictionary<ObjectInfo, double> colonyLogged = new Dictionary<ObjectInfo, double>();

        static void HabTipPrefix(ObjectInfo __0)
        {
            try { if (__0 != null) { var hp = __0.HabitabilityParameters; if (hp != null) hpOwner[hp] = __0; } } catch { }
        }

        const string HabHeader = "LIVING HERE</color>", NoteMark = "<color=#9fc9c9>People: ";
        static System.Reflection.FieldInfo paramTip;

        static void HabTipPostfix(UIBasicInfoHabitabilityParameters __instance, ObjectInfo __0)
        {
            if (!HabOn || !Plugin.HabTooltip.Value || __instance == null || __0 == null || habTipField == null) return;
            try
            {
                var o = __0; var hp = o.HabitabilityParameters;
                var e = EnvOf(o, hp);
                var done = Done(Player());
                var tip = habTipField.GetValue(__instance) as ShowToolTip;
                if (tip != null)
                {
                    string cur = tip.CustomTextFromCode ?? "";
                    if (!cur.Contains(HabHeader)) tip.CustomTextFromCode = cur + HabSection(o, e, done);
                }
                SetRadiation(__instance, o, e, done);
                bool spinSt = e.station && done.Contains(ResSpinStations);
                SetGravity(__instance, e, spinSt, done);
                if (e.station)
                {
                    AddNote(__instance, "temperature", "The station keeps its own climate inside (no habitability cost).");
                    AddNote(__instance, "composition", "People breathe the station's own recycled air (no habitability cost).");
                    AddNote(__instance, "pressure", "Normal pressure inside. Only the occasional maintenance spacewalk needs a pressure suit (no habitability cost).");
                    AddNote(__instance, "gravity", spinSt ? "The station spins: people feel about 1 g (no habitability cost)."
                        : "Weightless: bones and muscles waste fast; hours of exercise every day (" + Pen(GravPen(0)) + ").");
                    return;
                }
                SetTemperature(__instance, e);
                SetOxygen(__instance, o, e);
                SetPressure(__instance, o, e);
                SetWater(__instance, o);
                Housing hb; var pl = Player();
                ReadyScore(pl != null ? o.GetObjectInfoData(pl) : null, e, done, out hb);
                if (hb == Housing.Cloud)
                {
                    // your floating city sidesteps the ground: heat, crushing air and poison stay outside the hull
                    double cp = e.cloudP * Atm / 101325;
                    double Tf = (e.Tmean + 273.15) * Math.Pow(Math.Max(1e-9, e.cloudP / Math.Max(1e-9, e.P)), 0.19); // dry adiabat, as the float check uses
                    Negate(__instance, "temperature"); Negate(__instance, "composition"); Negate(__instance, "pressure");
                    AddNote(__instance, "temperature", "Your floating city floats at about " + F(cp, "0.#") + " atm, " + F(Tf - 273.15, "0") + " C outside; its own heated air keeps people comfortable and the ground does not matter (no habitability cost).");
                    AddNote(__instance, "composition", "People breathe the city's own air; the outside air only lifts it. Hull crews wear sealed suits (habitability -5, counted once).");
                    AddNote(__instance, "pressure", "Outside the hull the pressure is about " + F(cp, "0.#") + " atm; the surface pressure does not matter (no habitability cost).");
                }
                else
                {
                    AddEvenHints(__instance, o, e);
                    AddNote(__instance, "temperature", TempNote(e));
                    AddNote(__instance, "composition", AirNote(e));
                    AddNote(__instance, "pressure", PressureNote(e));
                }
                string gnote = GravityNote(e, done);
                try
                {
                    var gd = pl != null ? o.GetObjectInfoData(pl) : null;
                    if (gd != null)
                    {
                        Env ge; var gc = ColonyOf(gd, out ge);
                        double spin = gc.cap[(int)Housing.Spin], all = gc.cap.Sum();
                        if (spin > 0)
                            gnote = spin >= all ? "Your spin-gravity habitats give people about 1 g (no habitability cost)."
                                : "In your spin-gravity habitats people feel about 1 g (no habitability cost). Elsewhere: " + gnote;
                    }
                }
                catch { }
                AddNote(__instance, "gravity", gnote);
            }
            catch (Exception ex) { if (habErrors++ < 5) Plugin.Log.LogWarning("habitability tooltip skipped: " + ex); }
        }

        // The game's own "Habitability: -40%" line in a parameter tooltip, shown as negated.
        static readonly System.Text.RegularExpressions.Regex GameHab = new System.Text.RegularExpressions.Regex(@"Habitability: .*?<color=#00FFE9>%</color>");
        static void Negate(UIBasicInfoHabitabilityParameters ui, string field)
        {
            var elem = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), field)?.GetValue(ui);
            if (elem == null) return;
            if (paramTip == null) paramTip = AccessTools.Field(elem.GetType(), "tooltip");
            var tip = paramTip != null ? paramTip.GetValue(elem) as ShowToolTip : null;
            if (tip == null || string.IsNullOrEmpty(tip.CustomTextFromCode) || tip.CustomTextFromCode.Contains(NoteMark)) return;
            tip.CustomTextFromCode = GameHab.Replace(tip.CustomTextFromCode, "Habitability: 0<color=#00FFE9>%</color> (floating city)");
        }

        static void AddNote(UIBasicInfoHabitabilityParameters ui, string field, string note)
        {
            if (string.IsNullOrEmpty(note)) return;
            var elem = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), field)?.GetValue(ui);
            if (elem == null) return;
            if (paramTip == null) paramTip = AccessTools.Field(elem.GetType(), "tooltip");
            var tip = paramTip != null ? paramTip.GetValue(elem) as ShowToolTip : null;
            if (tip == null) return;
            string cur = tip.CustomTextFromCode ?? "";
            if (cur.Contains(NoteMark)) return;
            tip.CustomTextFromCode = cur + "\n\n" + NoteMark + note + "</color>";
        }

        static string Pen(double v) { return v >= 100 ? "unlivable" : "<nobr>habitability -" + F(v, "0") + "</nobr>"; }

        // Gear: only the heaviest single need costs habitability. Hit text for one need (0 pressure, 1 air, 2 temperature).
        static string GearHit(Env e, int part, double v)
        {
            string worst; double g = Gear(e, out worst);
            for (int i = 0; i < part; i++) { string w; if (GearPart(e, i, out w) >= g) return " (no extra cost: only the heaviest gear counts, the " + worst + ")"; }
            return v < g ? " (no extra cost: only the heaviest gear counts, the " + worst + ")" : " (" + Pen(v * 0.5) + ")";
        }

        static string TempNote(Env e)
        {
            string w; double v = GearPart(e, 2, out w);
            if (v <= 0) return MildNote(e);
            string p = GearHit(e, 2, v);
            switch (w)
            {
                case "work only at night (heat)": return "Outdoor work only at night" + p + ": days are deadly hot.";
                case "too hot to go outside": return "Nobody can go outside" + p + ": even the nights would cook a suited worker.";
                case "heavy cooling suit": return "Outdoors they need heavy cooling suits" + p + ". Heatstroke is a constant danger.";
                case "cooling suit": return "Outdoors they need cooling suits" + p + ". The heat is exhausting.";
                case "cooling vest": return "Hot days: outdoor workers wear cooling vests" + p + ".";
                case "heated cold suit": return "Outdoors they need heated suits" + p + ". Thick, frigid air drains body heat fast.";
                default: return "Outdoors they need cold-weather gear" + p + ".";
            }
        }

        // 1.9.14: explosive air costs habitability on top of the gear: fire and blast risk indoors too (stations exempt)
        // 1.9.18: volcanism from the game's own extremeVolcanism value (1 = none, lower = more), so new volcanic worlds work by default.
        internal static double VolcHit(Env e, Housing h) { return h == Housing.Station ? 0 : Math.Max(0, 1 - e.volc) * Math.Max(0, Plugin.VolcanismPenalty.Value); }
        internal static double BlastHit(Env e, Housing h) { return h == Housing.Station || !Flammable(e) ? 0 : Math.Max(0, Plugin.ExplosiveAirPenalty.Value); }

        internal static bool Flammable(Env e)
        {
            double kPa = e.P * Atm / 1000;
            return kPa > 0 && (Burns(e.CH4, e.O2, kPa, 0.25, 0.84, 0.12) || Burns(e.H2, e.O2, kPa, 0.2, 14.3, 0.05));
        }
        // 1.11.0 (methane numbers and the fuel-per-oxygen form: Lazy Ranma, see Chemistry.cs): limits in air (methane 5-15%, hydrogen 4-75%) as fuel per oxygen, and the least oxygen that keeps a
        // flame going. Below the range too lean, above it too rich to burn.
        static bool Burns(double fuel, double o2, double all, double lean, double rich, double minO2)
        {
            return fuel > 0 && o2 / all >= minO2 && fuel / o2 >= lean && fuel / o2 <= rich;
        }

        static string AirNote(Env e)
        {
            string w0; double v0 = GearPart(e, 0, out w0);
            if (e.P * Atm / 1000 < 6.3) return "No breathable air; the pressure suit supplies oxygen (counted under pressure).";
            if (v0 >= 100) return "Nobody breathes this air: the pressure keeps everyone inside.";
            string w; double v = GearPart(e, 1, out w);
            string ch4 = e.CH4 >= 0.1 && !Flammable(e) ? " Methane (" + (100 * e.CH4 / (e.P * Atm / 1000)).ToString("0.#") + "% of the air) is not poisonous; " + (e.O2 / (e.P * Atm / 1000) >= 0.12 && e.CH4 / e.O2 > 0.84 ? "there is too much of it to burn in this air." : "it only burns with enough oxygen.") : "";
            if (v <= 0) return (e.CO2 >= 0.1 ? "People can breathe the air; homes run CO2 scrubbers (no habitability cost)." : "People can breathe the air (no habitability cost).") + ch4;
            string p = GearHit(e, 1, v);
            switch (w)
            {
                case "oxygen tank and sealed mask": return "Too little oxygen to breathe: people carry oxygen tanks outdoors" + p + "." + ch4;
                case "loose oxygen mask": return "Thin oxygen: outdoor workers wear light oxygen masks" + p + ".";
                case "sealed mask (oxygen toxicity)": return "So much oxygen it is toxic: sealed masks outdoors" + p + ".";
                case "oxygen tank (CO2)": return "Poisonous CO2 and thin oxygen: people carry oxygen tanks outdoors" + p + ".";
                case "filter mask (CO2)": return "Enough oxygen but poisonous CO2: people wear filter masks outdoors" + p + ".";
                case "spark-proof gear (flammable air)": return (Burns(e.CH4, e.O2, e.P * Atm / 1000, 0.25, 0.84, 0.12) ? "Methane" : "Hydrogen") + " and oxygen together make the air explosive: spark-proof tools and sealed masks outdoors" + p + "; fire and blast risk everywhere (" + Pen(Math.Max(0, Plugin.ExplosiveAirPenalty.Value)) + ").";
                default: return "CO2 causes headaches over a long shift: outdoor workers carry filter masks" + p + ".";
            }
        }

        static string PressureNote(Env e)
        {
            string w; double v = GearPart(e, 0, out w);
            if (v <= 0) return "People can go outside without a pressure suit (no habitability cost).";
            string p = GearHit(e, 0, v);
            switch (w)
            {
                case "full pressure suit": return "Outdoors they need a full pressure suit" + p + ". Without one, their blood would boil.";
                case "counterpressure suit": return "Outdoors they need a tight counterpressure suit" + p + ".";
                case "sealed oxygen mask": return "Air this thin needs a sealed oxygen mask outdoors" + p + ".";
                case "pressure too high to go outside": return "Crushing pressure: nobody can go outside" + p + ".";
                default: return "Dense air: outdoor workers need divers' mixed-gas gear against narcosis" + p + ".";
            }
        }

        static string GravityNote(Env e, HashSet<string> done)
        {
            double eff = AdjustedG(e.g / 9.80665, done);
            double pen = GravPen(eff);
            string fx = eff < 0.1 ? "Near weightless: bones and muscles waste fast, and going back to a planet is hard"
                      : eff < 0.3 ? "Bones and muscles waste away; hours of exercise every day"
                      : eff < 0.8 ? "Slow bone and muscle loss; daily exercise needed"
                      : eff <= 1.2 ? "No health effects"
                      : eff < 1.6 ? "Heavy: aching joints and backs, quick fatigue"
                      : eff < 2.5 ? "Hearts strain; people tire fast and age early"
                      : "Crushing: nobody can live here long";
            return fx + (pen > 0 ? " (" + Pen(pen) + ")." : ".");
        }

        static System.Reflection.FieldInfo paramIcon;

        static string Level(double d)
        {
            return d < 2.4 ? "harmless" : d < 20 ? "within worker limits" : d < 250 ? "raised cancer risk"
                : d < 10000 ? "radiation sickness over time" : d < 55000 ? "lethal within a year" : "lethal within a month";
        }

        // The radiation icon and tooltip show Realistic Climate's dose model instead of the game's fixed R value.
        static void SetRadiation(UIBasicInfoHabitabilityParameters ui, ObjectInfo o, Env e, HashSet<string> done)
        {
            var elem = AccessTools.Field(typeof(UIBasicInfoHabitabilityParameters), "radiation")?.GetValue(ui);
            if (elem == null) return;
            if (paramTip == null) paramTip = AccessTools.Field(elem.GetType(), "tooltip");
            if (paramIcon == null) paramIcon = AccessTools.Field(elem.GetType(), "icon");
            var player = Player();
            var d = player != null ? o.GetObjectInfoData(player) : null;
            double coverage = 0;
            Colony col = new Colony { cap = new double[6] };
            if (d != null) try { Env ce; col = ColonyOf(d, out ce); coverage = col.shields > 0 ? col.coverage : 0; } catch { }
            Housing h;
            var sc = ReadyScore(d, e, done, out h); // your shields and your best housing protect your people
            var sb = new StringBuilder();
            sb.Append("<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>RADIATION</color></b></font></size>\n\n");
            double hit, worstIn;
            int kinds = 0; for (int i = 0; i < 6; i++) if (col.cap[i] > 0) kinds++;
            if (kinds > 0)
            {
                // where your people actually live, weighted by housing capacity (as the colony score is)
                double w = 0; hit = 0; worstIn = 0; string lines = ""; double outd = sc.outdoor;
                for (int i = 0; i < 6; i++)
                {
                    if (!(col.cap[i] > 0)) continue;
                    var a = ScoreOf(e, (Housing)i, coverage > 0, done);
                    double wt = col.pop > 0 && col.occ != null ? col.occ[i] : col.cap[i];
                    if (!(wt > 0)) continue;
                    hit += wt * RadHit(a, (Housing)i); w += wt;
                    worstIn = Math.Max(worstIn, a.indoor); if ((Housing)i != Housing.Cloud) outd = a.outdoor;
                    lines += "Indoors (" + HousingLabel((Housing)i) + "): " + DoseTint(a.indoor) + "\n";
                }
                hit = w > 0 ? hit / w : 0;
                sb.Append(e.station ? "Outside the hull (spacewalks only): " : "Outdoors: ").Append(DoseTint(outd)).Append('\n').Append(lines).Append('\n');
                sc.outdoor = outd;
            }
            else
            {
                sb.Append(e.station ? "Outside the hull (spacewalks only): " : "Outdoors: ").Append(DoseTint(sc.outdoor)).Append('\n');
                sb.Append("Indoors").Append(h == Housing.Surface || h == Housing.Station ? "" : " (" + HousingLabel(h) + ")").Append(": ").Append(DoseTint(sc.indoor)).Append("\n\n");
                hit = RadHit(sc, h); worstIn = sc.indoor;
            }
            sc.indoor = worstIn;
            string lin = Level(sc.indoor), lout = Level(sc.outdoor);
            sb.Append(char.ToUpper(lin[0])).Append(lin.Substring(1));
            if (lout != lin && !e.station) sb.Append("; ").Append(lout).Append(" for outdoor workers");
            sb.Append(hit >= 0.5 ? " (" + Pen(hit) + ")." : ".");
            if (coverage > 0) sb.Append("\nYour magnetic shields cover ").Append(F(coverage * 100, "0")).Append("% of colonists.");
            if (sc.outdoor > 55000) sb.Append(ScoreOf(e, h, true, done).outdoor > 55000
                ? "\n<color=#ff7a6b>Crews cannot land: a magnetic shield is not enough here, this world needs thicker air too.</color>"
                : "\n<color=#ff7a6b>Crews cannot land until a magnetic shield is running here.</color>");
            var tip = paramTip != null ? paramTip.GetValue(elem) as ShowToolTip : null;
            if (tip != null) tip.CustomTextFromCode = sb.ToString();
            try
            {
                var mag = AllScriptableObjectManager.Instance.TerraformationConfig.Habitability.magnetosphere;
                SetIcon(elem, mag, Math.Min(DoseLevel(sc.indoor), hit >= 0.5 ? 1 : 2)); // where people live; never green when it costs habitability
            }
            catch { }
        }

        static string HousingLabel(Housing h)
        {
            switch (h)
            {
                case Housing.Underground: return "underground";
                case Housing.LavaTube: return "lava tube";
                case Housing.Cloud: return "floating city";
                case Housing.Spin: return "spin-gravity habitats";
                case Housing.Station: return "station";
                default: return "surface habitats";
            }
        }

        static string DoseTint(double mSv) { return Tinted(DoseLevel(mSv), Dose(mSv)); }
        static string Dose(double mSv)
        {
            return mSv >= 1000 ? F(mSv / 1000, mSv >= 10000 ? "0" : "0.0") + " Sv/yr" : F(mSv, mSv >= 10 ? "0" : "0.0") + " mSv/yr";
        }

        static string HabSection(ObjectInfo o, Env e, HashSet<string> done)
        {
            var sb = new StringBuilder();
            sb.Append("\n\n<size=14><font=\"Oxanium-Medium SDF\"><b><color=white>").Append(HabHeader).Append("</b></font></size>\n");
            Housing hb;
            var player = Player();
            var sc = ReadyScore(player != null ? o.GetObjectInfoData(player) : null, e, done, out hb);
            if (e.station) sb.Append("Lives and works inside the station; maintenance crews make the occasional spacewalk.\n");
            else if (hb == Housing.Cloud) sb.Append("Lives and works in a floating city; hull crews wear sealed suits.\n");
            else
            {
                var parts = new List<string>();
                string w; double v;
                v = GearPart(e, 0, out w); if (v > 0 && v < 100) parts.Add(w);
                if (e.P * Atm / 1000 >= 6.3) { v = GearPart(e, 1, out w); if (v > 0) parts.Add(w); }
                v = GearPart(e, 2, out w); if (v > 0 && v < 100) parts.Add(w == "work only at night (heat)" ? "works only at night" : w);
                bool inside = sc.gear >= 100 && hb != Housing.Cloud;
                string w0, w1, w2;
                double p0 = GearPart(e, 0, out w0), p1 = GearPart(e, 1, out w1), p2 = GearPart(e, 2, out w2);
                bool closed = p0 > 0 || p1 >= 20 || p2 >= 30;
                var homes = new List<string>();
                if (!closed)
                {
                    if (e.Tmax > 30) homes.Add("air conditioning");
                    if (e.Tmin < 0) homes.Add("heating");
                    if (e.CO2 >= 0.1) homes.Add("CO2 scrubbers");
                    if (Flammable(e)) homes.Add("gas alarms");
                    if (p1 > 0 && e.O2 < 16) homes.Add("oxygen-enriched air");
                }
                string home = closed ? "Lives in sealed habitats" : homes.Count > 0 ? "Lives in ordinary buildings with " + string.Join(" and ", homes.ToArray()) : "Lives in ordinary buildings";
                if (inside) sb.Append("Nobody can go outside.\n");
                else if (parts.Count == 0) sb.Append(home == "Lives in ordinary buildings" ? "Lives and works in the open.\n" : home + ".\n");
                else sb.Append(home).Append(". Outdoors: ").Append(string.Join(", ", parts.ToArray())).Append(".\n");
            }
            double conf = ConfOf(e, hb);
            if (conf > 0)
                sb.Append(hb == Housing.Station ? (e.rotary ? "The rotary station's rings are roomy, but still closed in" : "Station life is cramped and closed in") : hb == Housing.Underground ? "Living underground is confining"
                    : hb == Housing.LavaTube ? "Lava-tube life is closed in, if roomy" : "City life under a dome in the sky is a little closed in")
                  .Append(" (").Append(Pen(conf)).Append(").\n");
            if (sc.blocked) sb.Append("<color=#ff7a6b>Not livable: crews cannot land here until the right buildings are running.</color>\n");
            string note;
            if (colonyNote.TryGetValue(o, out note)) sb.Append(note).Append('\n');
            double work = player != null ? Thrive(o.GetObjectInfoData(player)) : 0;
            if (work >= 0.005) sb.Append(Tinted(2, "People thrive here: mines, factories, farms and labs work " + F(work * 100, "0") + "% faster.")).Append('\n');
            return sb.ToString();
        }
    }
}
