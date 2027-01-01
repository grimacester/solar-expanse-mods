// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Impact Materials
// When an asteroid is crashed into a body (ObjectInfo.ImpactAsteroid), the game copies the asteroid's deposits
// to the target as-is (doubling their mining factor) and silently deletes everything stored on the asteroid.
// This changes what arrives:
//  - Volatiles (resources whose boiling point is below VaporizeBelowKelvin, e.g. water, CO2, nitrogen)
//    vaporize: deposits and stored stock of them go into the target's atmosphere (gas) instead of the ground.
//  - Stored raw materials (resources the game marks as deposit-type) survive as new deposits at 1x quality.
//  - Stored manufactured goods (supplies, electronics, glass, poly, ...) are destroyed, as before.
//  - Ship propellant (hydrogen by default) stored on the asteroid is not vented: it stays with the ships, moved
//    to each company's storage in the target's low orbit, where the game puts the surviving ships.
//  - Buildings are scrapped at the normal scrap return and their materials follow the rules above.
//  - Population and space modules go to the target's low orbit with the ships.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.ObjectInfoElements;
using ScriptableObjectScripts;

namespace ImpactMaterials
{
    [BepInPlugin("com.grimacester.solarexpanse.impactmaterials", "Impact Materials", "1.5.4")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<float> ElevatorQuality;
        internal static ConfigEntry<bool> Vaporize, KeepStoredRaw, DumpResources, CrashNotice, LogBigGains, ElevatorDeposits, ScrapBuildings, CrewToOrbit, ModulesToOrbit;
        internal static ConfigEntry<double> VaporizeBelowK;
        internal static ConfigEntry<float> StoredQuality;
        internal static ConfigEntry<string> ShipResources;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            Vaporize = Config.Bind("Impact", "VaporizeVolatiles", true,
                "Volatile resources (deposits and stored) go into the target's atmosphere as gas.");
            VaporizeBelowK = Config.Bind("Impact", "VaporizeBelowKelvin", 1000.0,
                "A resource counts as volatile if the game gives it a boiling point below this (kelvin).");
            KeepStoredRaw = Config.Bind("Impact", "KeepStoredRawMaterials", true,
                "Stored raw materials become deposits on the target. Manufactured goods are always lost.");
            StoredQuality = Config.Bind("Impact", "StoredDepositQuality", 1f,
                "Quality (mining factor, 0-1, shown as 1x at best) of deposits made from stored raw materials.");
            ShipResources = Config.Bind("Impact", "StayWithShips", "id_resource_hydrogen",
                "Comma-separated resource IDs that belong to the ships (propellant). Stored stock of these is moved to the target's low orbit with the ships, never vented or turned into deposits.");
            ScrapBuildings = Config.Bind("Impact", "ScrapBuildings", true,
                "Buildings on the asteroid are scrapped at the game's normal scrap return, and those materials are handled like stored stock (the game gives nothing back).");
            CrewToOrbit = Config.Bind("Impact", "CrewToOrbit", true,
                "Population on the asteroid moves to the company's storage in the target's low orbit, with the ships (the game kills them).");
            ModulesToOrbit = Config.Bind("Impact", "ModulesToOrbit", true,
                "Space modules on the asteroid (pods, constructors, reactors, ...) move to the target's low orbit with the ships (the game loses all but the pushing modules).");
            DumpResources = Config.Bind("Debug", "LogResourceClasses", true,
                "Log how every resource is classified (volatile / raw / manufactured) once after start.");
            LogBigGains = Config.Bind("Debug", "LogBigStockGains", false,
                "Log every single gain of 1,000 t or more in a stockpile, with the game code that caused it (to trace resources that appear from nowhere).");
            var hm = new Harmony("com.grimacester.solarexpanse.impactmaterials");
            hm.PatchAll();
            // 1.5.0: the no-resend-on-load fix for the base-game bug moved to Elevator Load Fix (Bug Fixes)
            ElevatorDeposits = Config.Bind("Elevator", "CounterweightDepositsToPlanet", true,
                "When a space elevator is built, whatever is left in its counterweight asteroid's deposits moves to the planet as deposits (volatiles too, not into the air), with doubled mining quality (capped at the best grade).");
            ElevatorQuality = Config.Bind("Elevator", "DepositQualityMultiplier", 2f, "Mining quality multiplier for counterweight deposits moved to the planet.");
            if (ElevatorDeposits.Value) ElevatorLoad.Patch(hm);
            CrashNotice = Config.Bind("Notifications", "CrashListsDeposits", true,
                "The 'Asteroid X crashed on Y' notification lists the asteroid's deposits and where each went (air or ground deposit).");
            if (CrashNotice.Value) CrashNote.Patch(hm);
            if (LogBigGains.Value) GainWatch.Patch(hm);
            Log.LogInfo("Impact Materials active: vaporize " + Vaporize.Value + " (< " + VaporizeBelowK.Value + " K), keep stored raw " + KeepStoredRaw.Value);
        }

        IEnumerator Start()
        {
            if (!DumpResources.Value) yield break;
            yield return new WaitForSecondsRealtime(15f);
            try
            {
                foreach (var rd in Resources.FindObjectsOfTypeAll<ResourceDefinition>().OrderBy(r => r.name))
                    Log.LogInfo("Resource " + rd.name + ": " + Classify(rd));
            }
            catch (Exception e) { Log.LogWarning("resource dump failed: " + e.Message); }
        }

        // Ctrl+F10: log the deposits and the deposit panel rows of the body the camera is on.
        void Update()
        {
            if (!Input.GetKeyDown(KeyCode.F10) || !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))) return;
            try
            {
                var camT = AccessTools.TypeByName("MyCameraController");
                var cam = camT == null ? null : FindObjectOfType(camT);
                var o = cam == null ? null : Traverse.Create(cam).Property("TargetObjectInfo").GetValue<ObjectInfo>();
                if (o == null) { Log.LogInfo("Deposit dump: no body selected"); return; }
                Log.LogInfo("Deposit dump for " + o.ObjectName + ": " + o.ListRowResourcesData.Count + " deposits");
                int i = 0;
                foreach (var d in o.ListRowResourcesData)
                    Log.LogInfo(string.Format("  D{0} {1} state {2} value {3:N1} quality {4} (row {5})", i++, d.ResourcesType == null ? "NULL" : d.ResourcesType.name, d.ResourceState, d.Value, d.MiningFactor, d.GetHashCode()));
                foreach (var data in o.ObjectsInfoData)
                {
                    var rows = Traverse.Create(data).Field("listExploredResourcesRows").GetValue<List<RowExploredResourcesData>>();
                    Log.LogInfo("  company " + Traverse.Create(data).Field("company").GetValue() + ": " + (rows == null ? 0 : rows.Count) + " panel rows");
                    if (rows != null) foreach (var r in rows)
                        Log.LogInfo(string.Format("    {0} explored {1} prelim {2} selected {3} -> {4}", r.ResourceType == null ? "NULL" : r.ResourceType.name, r.Value, r.PreliminaryExplored, r.SelectedToMine,
                            r.ObservedData == null ? "no deposit" : (r.ObservedData.ResourcesType == null ? "NULL" : r.ObservedData.ResourcesType.name) + " " + r.ObservedData.ResourceState + " " + r.ObservedData.Value.ToString("N1") + " (row " + r.ObservedData.GetHashCode() + ")"));
                }
            }
            catch (Exception e) { Log.LogWarning("Deposit dump failed: " + e); }
        }

        // 1.5.2: Realistic Climate decides which worlds are too small to hold an atmosphere; there volatiles stay in the ground
        // as deposits, as in the base game. Without that mod every world can have air.
        static Func<ObjectInfo, bool> rcHoldsAir;
        static bool rcLooked;
        internal static bool Vaporizes(ObjectInfo target)
        {
            if (!Vaporize.Value) return false;
            if (!rcLooked)
            {
                rcLooked = true;
                var t = AccessTools.TypeByName("RealisticClimate.SmallWorlds");
                var m = t == null ? null : AccessTools.Method(t, "HoldsAir");
                if (m != null) rcHoldsAir = (Func<ObjectInfo, bool>)Delegate.CreateDelegate(typeof(Func<ObjectInfo, bool>), m);
            }
            return target == null || rcHoldsAir == null || rcHoldsAir(target);
        }

        internal static double Boiling(ResourceDefinition rd)
        {
            if (rd == null) return 0;
            object ti = rd.TerraformationInfo;   // a struct in this game version
            return ti == null ? 0 : rd.TerraformationInfo.baseTemperatureBoiling;
        }
        internal static bool IsShipResource(ResourceDefinition rd)
        {
            if (rd == null) return false;
            foreach (var id in ShipResources.Value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (id.Trim() == rd.name || id.Trim() == rd.ID) return true;
            return false;
        }
        internal static bool IsVolatile(ResourceDefinition rd)
        {
            double b = Boiling(rd);
            return IsRaw(rd) && b > 1.5 && b < VaporizeBelowK.Value;   // 1 K is the game's placeholder for "no boiling point"
        }
        internal static bool IsRaw(ResourceDefinition rd)
        {
            return rd != null && rd.ResourceType == ResourceDefinition.EResourceType.Normal && rd.IsDeposit;
        }
        internal static string Classify(ResourceDefinition rd)
        {
            if (rd.ResourceType != ResourceDefinition.EResourceType.Normal) return "not a material (" + rd.ResourceType + ")";
            string b = ", boils at " + Boiling(rd).ToString("0.#") + " K, deposit-type " + rd.IsDeposit;
            if (IsShipResource(rd)) return "ship propellant -> stays with the ships" + b;
            if (IsVolatile(rd)) return "volatile -> atmosphere" + b;
            if (IsRaw(rd)) return "raw -> deposit when stored" + b;
            return "manufactured -> lost when stored" + b;
        }
    }

    [HarmonyPatch(typeof(ObjectInfo), "ImpactAsteroid")]
    static class ImpactPatch
    {
        static readonly MethodInfo addDeposit = AccessTools.Method(typeof(ObjectInfo), "AddDeposit");
        static readonly MethodInfo mergeDeposit = AccessTools.Method(typeof(ObjectInfo), "MergeDeposit");

        class Pending { public ResourceDefinition rd; public double value; public bool gas; public float quality; public Game.Company ship; public Data.ScriptableObject.SpaceModuleDescriptor module; public long count; }
        static readonly AccessTools.FieldRef<Facility, Data.ScriptableObject.FacilityBaseDescriptor> fDesc =
            AccessTools.FieldRefAccess<Facility, Data.ScriptableObject.FacilityBaseDescriptor>("facilityDescriptor");

        // Stored stock or scrap: ship propellant stays with the ships, volatiles vaporize, raw becomes deposits,
        // manufactured goods are lost. Same resource from several sources is merged into one entry.
        static void Queue(List<Pending> state, ResourceDefinition rd, double value, Game.Company company, bool vaporize)
        {
            if (rd == null || value <= 0 || rd.ResourceType != ResourceDefinition.EResourceType.Normal) return;
            Pending p;
            if (Plugin.IsShipResource(rd)) { if (company == null) return; p = new Pending { rd = rd, ship = company }; }
            else if (vaporize && Plugin.IsVolatile(rd)) p = new Pending { rd = rd, gas = true };
            else if (Plugin.KeepStoredRaw.Value && Plugin.IsRaw(rd)) p = new Pending { rd = rd, quality = Mathf.Clamp01(Plugin.StoredQuality.Value) };
            else return;
            var same = state.FirstOrDefault(x => x.rd == p.rd && x.gas == p.gas && x.ship == p.ship && x.quality == p.quality);
            if (same != null) same.value += value; else { p.value = value; state.Add(p); }
        }

        // Runs before the game copies deposits: pull out volatiles (the game would add them as ground deposits)
        // and collect stored stock, which the game would delete.
        static void Prefix(ObjectInfo __instance, CustomUpdate.Spacecraft __0, ObjectInfo __1, out List<Pending> __state)
        {
            __state = new List<Pending>();
            bool vaporize = Plugin.Vaporizes(__instance);
            try
            {
                var ast = __1; if (ast == null) return;
                var deposits = ast.ListRowResourcesData;
                if (vaporize && deposits != null)
                    for (int i = deposits.Count - 1; i >= 0; i--)
                    {
                        var d = deposits[i];
                        if (d == null || !Plugin.IsVolatile(d.ResourcesType) || Plugin.IsShipResource(d.ResourcesType) || d.Value <= 0) continue;
                        if (d.ResourceState == RowResourcesData.EResourceState.Gas) continue; // already gas: game copies it as gas
                        __state.Add(new Pending { rd = d.ResourcesType, value = d.Value, gas = true });
                        deposits.RemoveAt(i);
                    }
                var all = new List<ObjectInfoData>();
                if (ast.ObjectsInfoData != null) all.AddRange(ast.ObjectsInfoData);
                // 1.5.4: the asteroid's own low orbit is destroyed with it; what is stored there counts too
                var low = ast.LowOrbitCustom == null ? null : ast.LowOrbitCustom.GetObjectInfo();
                if (low != null && low != ast && low.ObjectsInfoData != null) all.AddRange(low.ObjectsInfoData);
                    foreach (var data in all)
                    {
                        if (data == null || data.ListRowResourcesData == null) continue;
                        var company = Traverse.Create(data).Field("company").GetValue<Game.Company>();
                        foreach (var s in data.ListRowResourcesData)
                        {
                            if (s == null || s.Value <= 0 || s.ResourcesType == null) continue;
                            if (s.ResourcesType.ResourceType == ResourceDefinition.EResourceType.Human)
                            { if (Plugin.CrewToOrbit.Value && company != null) __state.Add(new Pending { rd = s.ResourcesType, value = s.Value, ship = company }); }
                            else Queue(__state, s.ResourcesType, s.Value, company, vaporize);
                        }
                        // The game scraps every building here with no refund. Scrap them as the player would
                        // (build price x the game's scrap multiplier) and treat what comes back like stored stock.
                        // Space modules (pods, constructors, reactors, ...) go to the target's low orbit with the ships.
                        // The game already moves the impacting company's asteroid-pushing modules there, so those are left to it.
                        if (Plugin.ModulesToOrbit.Value && company != null && data.ListFacility != null)
                            foreach (var f in data.ListFacility)
                            {
                                var sm = f as SpaceModule;
                                var md = sm == null ? null : sm.ProductionItemType as Data.ScriptableObject.SpaceModuleDescriptor;
                                if (md == null || f.Quantity <= 0) continue;
                                if (md.FacilityItemClass == typeof(AsteroidPullingModule) && __0 != null && __0.GetCompany() == company) continue;
                                __state.Add(new Pending { ship = company, module = md, count = f.Quantity });
                            }
                        if (Plugin.ScrapBuildings.Value && data.ListFacility != null)
                        {
                            double mult = 0;
                            try { mult = MonoBehaviourSingleton<Manager.GameManager>.Instance.Economic.GetScrapFinishedProductionMultiplier(company); } catch { }
                            int n = 0;
                            foreach (var f in data.ListFacility)
                            {
                                if (f == null || f is SpaceModule || f.Quantity <= 0) continue;
                                var desc = fDesc(f); var price = desc == null ? null : desc.Price;
                                if (price == null || price.ListResources == null) continue;
                                foreach (var one in price.ListResources)
                                    if (one != null && one.ResourceDefinition != null && one.Price > 0)
                                        Queue(__state, one.ResourceDefinition, one.Price * mult * f.Quantity, company, vaporize);
                                n += (int)f.Quantity;
                            }
                            if (n > 0) Plugin.Log.LogInfo(string.Format("Impact: {0} buildings of {1} on {2} scrapped at {3:P0} of build price", n, company == null ? "?" : company.name, ast.ObjectName, mult));
                        }
                    }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Impact Materials (before impact) skipped: " + e); __state.Clear(); }
        }

        static void Postfix(ObjectInfo __instance, ObjectInfo __1, List<Pending> __state)
        {
            if (__state == null || __state.Count == 0) return;
            try
            {
                var target = __instance;
                foreach (var p in __state)
                {
                    var rows = target.ListRowResourcesData;
                    if (p.ship != null)
                    {
                        var orbitBody = target.LowOrbitCustom;
                        var orbit = orbitBody == null ? null : orbitBody.GetObjectInfo();
                        var dest = (orbit != null ? orbit : target).GetObjectInfoData(p.ship);
                        if (p.module != null)
                        {
                            for (long k = 0; k < p.count && dest != null; k++) dest.AddSpaceModuleWithValidityCheck(p.module);
                            Plugin.Log.LogInfo(string.Format("Impact on {0}: {1} x module {2} of {3} -> {4}", target.ObjectName, p.count, p.module.name, p.ship.name, dest == null ? "nowhere (FAILED)" : dest.ObjectInfo.ObjectName));
                            continue;
                        }
                        bool ok = dest != null && dest.AddResources(p.rd, p.value);
                        Plugin.Log.LogInfo(string.Format("Impact on {0}: {1:N1} t {2} stays with the ships -> {3} storage at {4}{5}", target.ObjectName, p.value, p.rd.name, p.ship.name,
                            dest == null ? "?" : dest.ObjectInfo.ObjectName, ok ? "" : " (FAILED, no storage row)"));
                        continue;
                    }
                    if (p.gas)
                    {
                        var air = rows == null ? null : rows.FirstOrDefault(r => r != null && r.ResourcesType == p.rd && r.ResourceState == RowResourcesData.EResourceState.Gas);
                        if (air != null) { air.Value += p.value; }
                        else AddRow(target, p.rd, p.value, RowResourcesData.EResourceState.Gas, 0.01f);
                    }
                    else AddRow(target, p.rd, p.value, RowResourcesData.EResourceState.Solid, p.quality);
                    Plugin.Log.LogInfo(string.Format("Impact on {0}: {1:N0} t {2} -> {3}", target.ObjectName, p.value, p.rd.name, p.gas ? "atmosphere" : "deposit " + p.quality + "x"));
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Impact Materials (after impact) failed: " + e); }
        }

        static void AddRow(ObjectInfo target, ResourceDefinition rd, double value, RowResourcesData.EResourceState state, float? quality)
        {
            var row = new RowResourcesData();
            row.ResourcesType = rd;
            row.ResourceState = state;
            row.MiningFactor = quality;
            row.Value = value;
            var ids = new ResourceDefinitionIDSave(); ids.id = rd.ID; row.resourceTypeIDSave = ids;
            addDeposit.Invoke(target, new object[] { row, true });
        }
    }
}

namespace ImpactMaterials
{
    // Diagnostic: who puts big lumps of stock into a stockpile (e.g. NASA storage at VENUS [ORBIT] after an asteroid crash).
    static class CrashNote
    {
        static string pending; static int logs;
        static MethodInfo show2, getMi; static PropertyInfo miStart, miTarget;

        internal static void Patch(Harmony hm)
        {
            var nm = typeof(Manager.NotificationManager);
            var show = AccessTools.Method(nm, "ShowNotification");
            show2 = AccessTools.Method(nm, "ShowNotification2");
            var impact = AccessTools.Method(typeof(CustomUpdate.Spacecraft), "ShowNotificationAsteroidImpact");
            getMi = AccessTools.Method(typeof(CustomUpdate.Spacecraft), "GetMissionInfo", Type.EmptyTypes);
            miStart = getMi == null ? null : AccessTools.Property(getMi.ReturnType, "start");
            miTarget = getMi == null ? null : AccessTools.Property(getMi.ReturnType, "target");
            if (show == null || show2 == null || impact == null || miStart == null) { Plugin.Log.LogWarning("Crash notice: game code not found; not active"); return; }
            hm.Patch(impact, prefix: new HarmonyMethod(typeof(CrashNote), "ImpactPre"), finalizer: new HarmonyMethod(typeof(CrashNote), "ImpactFin"));
            hm.Patch(show, prefix: new HarmonyMethod(typeof(CrashNote), "ShowPre"));
            Plugin.Log.LogInfo("Crash notice: 2/2 hooks");
        }

        // Deposit list of an asteroid, with where Impact Materials sends each one.
        internal static string Build(ObjectInfo ast, bool vaporize)
        {
            var rows = ast == null ? null : ast.ListRowResourcesData;
            if (rows == null) return null;
            var sum = new Dictionary<string, double>(); var air = new HashSet<string>();
            foreach (var d in rows)
            {
                if (d == null || d.ResourcesType == null || d.Value <= 0 || d.ResourcesType.ResourceType != ResourceDefinition.EResourceType.Normal) continue;
                string n = Nice(d.ResourcesType.ID);
                double v; sum.TryGetValue(n, out v); sum[n] = v + d.Value;
                bool gas = d.ResourceState == RowResourcesData.EResourceState.Gas || (vaporize && Plugin.IsVolatile(d.ResourcesType) && !Plugin.IsShipResource(d.ResourcesType));
                if (gas) air.Add(n);
            }
            if (sum.Count == 0) return null;
            var parts = sum.OrderByDescending(kv => kv.Value).Select(kv => string.Format("{0} {1}t{2}", kv.Key, Fmt(kv.Value), air.Contains(kv.Key) ? " (air)" : "")).ToArray();
            return "Deposits: " + string.Join(", ", parts);
        }
        static string Nice(string id)
        {
            var k = (id ?? "").Replace("id_resource_", "").ToLowerInvariant();
            switch (k) { case "hel3": return "He-3"; case "noblegas": return "noble gas"; case "volatile": return "carbon"; case "co2": return "CO2"; case "raremetal": return "rare metal"; case "uran": return "uranium"; default: return k; }
        }
        static string Fmt(double t) { return t >= 1e6 ? (t / 1e6).ToString("0.##") + "M" : t >= 1e3 ? (t / 1e3).ToString("0.#") + "K" : t.ToString("0"); }

        static void ImpactPre(CustomUpdate.Spacecraft __instance)
        {
            pending = null;
            try
            {
                var mi = getMi.Invoke(__instance, null); var ast = mi == null ? null : miStart.GetValue(mi, null) as ObjectInfo;
                if (ast == null) return;
                // the notice comes before the crash itself, so ask here whether the target can hold air
                pending = Build(ast, Plugin.Vaporizes(miTarget == null ? null : miTarget.GetValue(mi, null) as ObjectInfo));
            }
            catch (Exception e) { if (logs++ < 3) Plugin.Log.LogWarning("Crash notice: " + e.Message); }
        }
        static Exception ImpactFin(Exception __exception) { pending = null; return __exception; }

        static bool ShowPre(Manager.NotificationManager __instance, object __0, Game.Company __1, ObjectInfo __2, Action __3, object[] __4)
        {
            if (pending == null) return true;
            var text = pending; pending = null;
            try
            {
                // 1.4.1: the UI adds the extra line only when NotificationData.addExtraText is on (NotificationUI::SetData);
                // the impact notification has it off, so 1.4.0 showed nothing. Other impacts pass no extra text, so this is safe.
                var f = __0 == null ? null : AccessTools.Field(__0.GetType(), "addExtraText");
                if (f != null) f.SetValue(__0, true);
                show2.Invoke(__instance, new object[] { text, __0, __1, __2, __3, __4 });
                Plugin.Log.LogInfo("Crash notice on " + (__2 == null ? "?" : __2.ObjectName) + ": " + text);
                return false;
            }
            catch (Exception e) { if (logs++ < 3) Plugin.Log.LogWarning("Crash notice: " + e.Message); return true; }
        }
    }

    static class ElevatorLoad
    {
        static bool inLoadState;
        internal static void Patch(Harmony hm)
        {
            var load = AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "OnLoadState");
            var built = AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "SpaceElevatorPrefab3dViewAfterBuild");
            if (load == null || built == null) { Plugin.Log.LogWarning("Elevator counterweight deposits: game code not found; not active"); return; }
            hm.Patch(load, prefix: new HarmonyMethod(typeof(ElevatorLoad), "LoadPre"), finalizer: new HarmonyMethod(typeof(ElevatorLoad), "LoadFin"));
            hm.Patch(built, prefix: new HarmonyMethod(typeof(ElevatorLoad), "BuiltPre"));
            Plugin.Log.LogInfo("Elevator: counterweight deposits move to the planet when built (2 hooks; the load resend fix is in Elevator Load Fix)");
        }
        static void LoadPre() { inLoadState = true; }
        static Exception LoadFin(Exception __exception) { inLoadState = false; return __exception; }
        static readonly AccessTools.FieldRef<Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus, ObjectInfo> fAst =
            AccessTools.FieldRefAccess<Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus, ObjectInfo>("asteroid");
        static readonly MethodInfo addDeposit = AccessTools.Method(typeof(ObjectInfo), "AddDeposit");

        // Runs only when the elevator is built (not on load): the counterweight's remaining deposits become planet deposits.
        static void BuiltPre(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus __instance)
        {
            if (inLoadState) return;
            try
            {
                var ast = fAst(__instance); var d = __instance.ObjectInfoData; var planet = d == null ? null : d.ObjectInfo;
                if (ast == null || planet == null || ast == planet) return;
                var rows = ast.ListRowResourcesData; if (rows == null) return;
                float mult = Mathf.Max(0f, Plugin.ElevatorQuality.Value); var moved = new List<string>();
                for (int i = rows.Count - 1; i >= 0; i--)
                {
                    var src = rows[i];
                    if (src == null || src.ResourcesType == null || src.Value <= 0 || src.ResourcesType.ResourceType != ResourceDefinition.EResourceType.Normal) continue;
                    object mfo = src.MiningFactor; float mf = mfo == null ? 0.1f : Convert.ToSingle(mfo);
                    var row = new RowResourcesData();
                    row.ResourcesType = src.ResourcesType;
                    row.ResourceState = src.ResourceState == RowResourcesData.EResourceState.Gas ? RowResourcesData.EResourceState.Solid : src.ResourceState;
                    row.MiningFactor = Mathf.Min(1f, mf * mult);
                    row.Value = src.Value;
                    var ids = new ResourceDefinitionIDSave(); ids.id = src.ResourcesType.ID; row.resourceTypeIDSave = ids;
                    addDeposit.Invoke(planet, new object[] { row, true });
                    moved.Add(string.Format("{0} {1:N0} t (quality {2:0.00} -> {3:0.00})", src.ResourcesType.ID.Replace("id_resource_", ""), src.Value, mf, row.MiningFactor));
                    rows.RemoveAt(i);
                }
                if (moved.Count > 0) Plugin.Log.LogInfo("Elevator on " + planet.ObjectName + ": counterweight " + ast.ObjectName + " deposits moved to the planet: " + string.Join(", ", moved.ToArray()));
            }
            catch (Exception e) { Plugin.Log.LogWarning("Elevator counterweight deposits skipped: " + e.Message); }
        }

    }

    static class GainWatch
    {
        static int depth, logs;
        internal static void Patch(Harmony hm)
        {
            int n = 0;
            var pre = new HarmonyMethod(typeof(GainWatch), "Pre"); var post = new HarmonyMethod(typeof(GainWatch), "Post");
            foreach (var m in typeof(ObjectInfoData).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (m.Name == "AddResources" || m.Name == "AddResourcesAndModules" || m.Name == "SendAllItems" || m.Name == "TransferResourcesTo")
                    try { hm.Patch(m, prefix: pre, postfix: post); n++; } catch (Exception e) { Plugin.Log.LogWarning("gain watch " + m.Name + ": " + e.Message); }
            Plugin.Log.LogInfo("Stock gain watch: " + n + " hooks (logs gains of 1,000 t or more)");
        }
        static double Total(ObjectInfoData d)
        {
            double t = 0; var rows = d == null ? null : d.ListRowResourcesData;
            if (rows != null) foreach (var r in rows) if (r != null && r.ResourcesType != null && r.ResourcesType.ResourceType == ResourceDefinition.EResourceType.Normal && r.Value > 0) t += r.Value;
            return t;
        }
        static Dictionary<string, double> Rows(ObjectInfoData d)
        {
            var o = new Dictionary<string, double>(); var rows = d == null ? null : d.ListRowResourcesData;
            if (rows != null) foreach (var r in rows) if (r != null && r.ResourcesType != null && r.ResourcesType.ResourceType == ResourceDefinition.EResourceType.Normal) { double v; o.TryGetValue(r.ResourcesType.ID, out v); o[r.ResourcesType.ID] = v + r.Value; }
            return o;
        }
        static void Pre(ObjectInfoData __instance, out Dictionary<string, double> __state)
        {
            __state = null;
            try { if (depth++ == 0 && logs <= 200) __state = Rows(__instance); } catch { }   // 1.5.1: no snapshot once the log cap is reached
        }
        static void Post(ObjectInfoData __instance, Dictionary<string, double> __state, MethodBase __originalMethod)
        {
            depth = Math.Max(0, depth - 1);
            if (__state == null || logs > 200) return;
            try
            {
                var now = Rows(__instance); double gain = 0; var parts = new List<string>();
                foreach (var kv in now) { double b; __state.TryGetValue(kv.Key, out b); double dv = kv.Value - b; if (dv > 0.5) { gain += dv; parts.Add(string.Format("{0} +{1:N0}", kv.Key.Replace("id_resource_", ""), dv)); } }
                if (gain < 1000) return;
                logs++;
                var o = __instance.ObjectInfo; string co = "?";
                try { var c = Traverse.Create(__instance).Field("company").GetValue<Game.Company>(); if (c != null) co = c.name; } catch { }
                var st = new System.Diagnostics.StackTrace(2, false); var fr = new List<string>();
                for (int i = 0; i < st.FrameCount && fr.Count < 8; i++) { var mm = st.GetFrame(i).GetMethod(); if (mm == null) continue; var nm = (mm.DeclaringType == null ? "" : mm.DeclaringType.Name + ".") + mm.Name; if (nm.Contains("GainWatch")) continue; fr.Add(nm); }
                bool loading = false; try { loading = Manager.LoadSaveManager.OnExtractAllFromSaveData; } catch { }
                Plugin.Log.LogWarning(string.Format("Stock gain {0:N0} t at {1} ({2}) via {3}{4}: {5} | from {6}", gain, o == null ? "?" : o.ObjectName, co, __originalMethod.Name, loading ? " DURING LOAD" : "", string.Join(", ", parts.ToArray()), string.Join(" < ", fr.ToArray())));
            }
            catch (Exception e) { if (logs++ < 3) Plugin.Log.LogWarning("gain watch: " + e.Message); }
        }
    }
}
