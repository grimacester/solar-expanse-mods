// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Facility Order 1.7.0 - BepInEx 5 plugin for Solar Expanse.
// 1.7.0: the headquarters comes first on the page, before the modules (domingo's suggestion on the Workshop).
// It is a group of its own, "hq", in the order option, so it can be moved. Before, it was filed under production.
// 1.6.0: one-time projects (such as the super greenhouse gas project) come right after the modules, before
// the population buildings. A project is a terraforming building with no upkeep, power, crew or off switch.
// 1.5.0: group order, modules-first and the per-building log are config options (BepInEx\config).
// 1.4.0: buildings under construction or waiting for resources are no longer re-sorted by group. Their
// order is the build order (being built first, then the resource queue), and sorting them broke
// re-arranging it.
// 1.3.0: hydroponics/food and vehicle assembly moved to just after research.
// 1.2.2: real cause found in the 1.2.1 log: every building has a (mostly empty) lab-data block, so
// everything was filed as "research lab" and only shop order was left. Labs are now picked by
// the Lab ability flag only, and refineries by the Refiner flag.
// 1.2.1: special-ability flags are only trusted when the value is sane (a descriptor with every flag
// set would make everything look like terraforming, leaving plain shop order; suspected); each
// facility's group is logged once to BepInEx\LogOutput.log for checking.
// The planet/station page lists facilities and modules in the order they were built, so every
// body looks different. This sorts that list the same way everywhere (default order, configurable):
//   0 Headquarters
//   1 Automated modules (construction equipment first, then the rest by the groups below), then one-time projects
//   2 Habitation  3 Power  4 Surface transport (mass drivers, rails, launch facilities)
//   5 Research labs  6 Hydroponics / food  7 Vehicle assembly  8 Mining  9 Production  10 Everything else
//   11 Terraforming (magnetic field generators, mirrors/shades, terraforming facilities), always last
// 1.2.0: the game recycles tiles from a pool and a recycled tile keeps its old screen position, so
// the sorted list was drawn out of order. Tiles are now put in list order after every fill.
// Inside a group, items follow the game's own construction-menu order (sortingShop), not names.
// Anything still under construction stays at the end, as in the base game.
// 1.1.0: hooks the game's own sort inside ObjectInfoWindow.RefreshFacilityList (1.0.0 hooked the
// list widget, whose window link is empty on the planet page, so it never sorted).
// Display only: the save and the game's own facility list are not reordered. Delete the folder to undo.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Data.ScriptableObject;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Windows;

namespace FacilityOrder
{
    [BepInPlugin("com.grimacester.solarexpanse.facilityorder", "Facility Order", "1.7.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.facilityorder";
        static ManualLogSource Log;
        static bool started;
        static FieldInfo fMine, fSorting, fRefOut, fItemRes, fWorkers;
        static readonly Dictionary<FacilityBaseDescriptor, int> groupCache = new Dictionary<FacilityBaseDescriptor, int>();
        static readonly HashSet<string> FoodIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id_resource_supply", "id_resource_realfood", "id_resource_algaefood" };
        static readonly string[] FoodWords = { "hydroponic", "greenhouse", "farm", "food", "algae" };
        static int replaced;
        static bool warned;

        const int Ability_Refiner = 2, Ability_BuildSpacecraft = 4, Ability_CrewCapacity = 8, Ability_Lab = 16, Ability_EnergyProduction = 32,
                  Ability_EnergyStorage = 64, Ability_Mining = 1024, Ability_ConstructionEquipment = 4096, Ability_CrewTransport = 8192, Ability_MirrorOrShade = 16384;

        // Kind numbers: 0 construction, 1 habitation, 2 headquarters, 3 power, 4 transport, 5 research, 6 food,
        // 7 vehicle assembly, 8 mining, 9 production, 10 other. The config order maps each
        // kind to a rank. Modules get +0, facilities +100 when ModulesFirst is on.
        static readonly string[] KindNames = { "construction", "habitation", "hq", "power", "transport", "research", "food", "assembly", "mining", "production", "other" };
        const int KindHq = 2;
        const string OrderBefore17 = "construction,habitation,power,transport,research,food,assembly,mining,production,other";
        const string DefaultOrder = "hq,construction,habitation,power,transport,research,food,assembly,mining,production,other";
        static readonly int[] rank = new int[11];
        static bool modulesFirst = true, projectsEarly = true, hqTop = true, verbose;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            // 1.5.0: the group order, the modules-first split and the per-building log are config options.
            var groups = Config.Bind("Order", "Groups", DefaultOrder, "Group order for finished buildings, comma separated. Names: " + string.Join(", ", KindNames) + ". Groups left out go after the listed ones, except hq. With hq at the start of the list, or left out, the headquarters is the very first building, before the modules; anywhere else it takes that place among the ground facilities. Terraforming is always last, except one-time projects (see ProjectsAfterModules).");
            if (groups.Value.Replace(" ", "") == OrderBefore17) groups.Value = DefaultOrder;   // never changed by the player: show hq in the list
            string order = groups.Value;
            modulesFirst = Config.Bind("Order", "ModulesFirst", true, "Show station / automated modules before ground facilities").Value;
            projectsEarly = Config.Bind("Order", "ProjectsAfterModules", true, "Show one-time projects (terraforming buildings with no upkeep, power, crew or off switch) right after the modules. Off: they stay last with the other terraforming buildings").Value;
            verbose = Config.Bind("Debug", "LogGroups", false, "Write each building's group to the BepInEx log once").Value;
            for (int i = 0; i < rank.Length; i++) rank[i] = 40 + i;
            int pos = 0;
            foreach (var raw in order.Split(','))
            {
                int idx = Array.IndexOf(KindNames, raw.Trim().ToLowerInvariant());
                if (idx >= 0 && rank[idx] >= 40) rank[idx] = pos++;
                else if (raw.Trim().Length > 0) Log.LogWarning("Facility Order: unknown group '" + raw.Trim() + "' in config, ignored");
            }
            hqTop = rank[KindHq] == 0 || rank[KindHq] >= 40;
            fMine = AccessTools.Field(typeof(FacilityBaseDescriptor), "resourcesToMine");
            fSorting = AccessTools.Field(typeof(FacilityBaseDescriptor), "sortingShop");
            fWorkers = AccessTools.Field(typeof(FacilityBaseDescriptor), "needWorkersToWork");
            if (fWorkers == null) Log.LogWarning("needWorkersToWork not found (game updated?); one-time projects stay last");
            fRefOut = AccessTools.Field(typeof(RefinerData), "output");
            fItemRes = AccessTools.Field(AccessTools.TypeByName("Data.ScriptableObject.RefinerData+RefineryDataItem"), "resource");
            var target = AccessTools.Method(typeof(ObjectInfoWindow), "RefreshFacilityList");
            if (target == null) { Log.LogWarning("RefreshFacilityList not found (game updated?); not active"); return; }
            new Harmony(HarmonyId).Patch(target, transpiler: new HarmonyMethod(typeof(Plugin).GetMethod("Transpiler", BindingFlags.Static | BindingFlags.NonPublic)));
            var setData = AccessTools.Method(typeof(Game.UI.Windows.Elements.ObjectInfoElements.UIFacilityList), "SetData", new[] { typeof(List<Facility>) });
            if (setData != null) new Harmony(HarmonyId).Patch(setData, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("SetDataPost", BindingFlags.Static | BindingFlags.NonPublic)));
            else Log.LogWarning("UIFacilityList.SetData not found; tile positions not fixed");
            if (replaced == 1) Log.LogInfo("Facility Order 1.7.0 active");
            else Log.LogWarning("Facility Order: expected 1 sort step, found " + replaced + " (game updated?)");
        }

        // The game does tmp = tmp.OrderBy(unfinished last).ToList(); swap ToList for our sort.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var mine = typeof(Plugin).GetMethod("Sort", BindingFlags.Static | BindingFlags.NonPublic);
            bool afterOrderBy = false;
            foreach (var ins in instructions)
            {
                var mi = ins.operand as MethodInfo;
                if (mi != null && ins.opcode == OpCodes.Call && mi.DeclaringType == typeof(Enumerable))
                {
                    if (mi.Name == "OrderBy") afterOrderBy = true;
                    else if (afterOrderBy && mi.Name == "ToList" && replaced == 0)
                    {
                        replaced++;
                        afterOrderBy = false;
                        yield return new CodeInstruction(OpCodes.Call, mine).MoveLabelsFrom(ins);
                        continue;
                    }
                }
                yield return ins;
            }
        }

        static List<Facility> Sort(IEnumerable<Facility> source)
        {
            var list = source.ToList();
            try
            {
                return list.Select((f, i) => new { f, i })
                    .OrderBy(x => Done(x.f) ? 0 : 1)
                    // 1.4.0: only finished buildings are grouped. Anything under construction or waiting for
                    // resources keeps the game's own order (build order: being built first, then the resource
                    // queue), so the build order shows correctly and can be re-arranged again.
                    .ThenBy(x => Done(x.f) ? Group(x.f.facilityDescriptor) : 0)
                    .ThenBy(x => Done(x.f) ? Shop(x.f.facilityDescriptor) : 0)
                    .ThenBy(x => Done(x.f) && x.f.facilityDescriptor != null ? x.f.facilityDescriptor.ID : "", StringComparer.Ordinal)
                    .ThenBy(x => x.i)
                    .Select(x => x.f).ToList();
            }
            catch (Exception e) { if (!warned) { warned = true; Log.LogWarning("Sort skipped: " + e.Message); } return list; }
        }

        static bool Done(Facility f) { return f != null && f.FinishConstructionBool; }

        static int Shop(FacilityBaseDescriptor d)
        {
            if (d == null || fSorting == null) return int.MaxValue;
            try { return Convert.ToInt32(fSorting.GetValue(d)); } catch { return int.MaxValue; }
        }

        static int Group(FacilityBaseDescriptor d)
        {
            if (d == null) return 999;
            int g;
            if (groupCache.TryGetValue(d, out g)) return g;
            int k = Kind(d);
            // modules are 0-50 when they come first, ground facilities 100-150; projects go in between
            g = k == KindHq && hqTop ? -10 : projectsEarly && IsProject(d) ? (modulesFirst ? 90 : -1) : IsTerraform(d) ? 900 : (modulesFirst && d.facilityType != FacilityBaseDescriptor.EFacilityType.Module ? 100 : 0) + (k >= 0 && k < rank.Length ? rank[k] : 50);
            groupCache[d] = g;
            if (verbose && groupCache.Count <= 300) Log.LogInfo("Group " + g + " shop " + Shop(d) + " type " + d.facilityType + " ability " + (int)d.specialAbilityFacilityNew + " : " + d.ID);
            return g;
        }

        // Built once and then left alone: nothing to pay, power, staff or switch off.
        static bool IsProject(FacilityBaseDescriptor d)
        {
            return d.facilityType == FacilityBaseDescriptor.EFacilityType.Terraformation
                && !d.CanBeTurnedOff && d.MaintenanceCostPerDay == 0 && d.EnergyConsumption == 0
                && fWorkers != null && Convert.ToInt32(fWorkers.GetValue(d)) == 0;
        }

        static bool IsTerraform(FacilityBaseDescriptor d)
        {
            string id = d.ID ?? "";
            return d.facilityType == FacilityBaseDescriptor.EFacilityType.Terraformation
                || (Ab(d) & Ability_MirrorOrShade) != 0
                || id.IndexOf("magnet", StringComparison.OrdinalIgnoreCase) >= 0
                || id.IndexOf("terraform", StringComparison.OrdinalIgnoreCase) >= 0
                || id.IndexOf("shade", StringComparison.OrdinalIgnoreCase) >= 0
                || id.IndexOf("mirror", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Put every tile at its list position (pooled tiles keep stale positions otherwise).
        static void SetDataPost(Game.UI.Windows.Elements.ObjectInfoElements.UIFacilityList __instance)
        {
            try
            {
                var rows = __instance.CreateRows;
                if (rows == null) return;
                int n = 0;
                foreach (var r in rows) if (r != null) r.transform.SetSiblingIndex(n++);
            }
            catch (Exception e) { if (!warned) { warned = true; Log.LogWarning("Tile order skipped: " + e.Message); } }
        }

        static bool IsFood(FacilityBaseDescriptor d)
        {
            string id = d.ID ?? "";
            if (FoodWords.Any(w => id.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            try
            {
                var outs = d.refinerData != null && fRefOut != null ? fRefOut.GetValue(d.refinerData) as IEnumerable : null;
                if (outs != null && fItemRes != null)
                    foreach (var o in outs)
                    {
                        var res = fItemRes.GetValue(o) as MyIDScriptableObject;
                        if (res != null && FoodIds.Contains(res.ID)) return true;
                    }
            }
            catch { }
            return false;
        }

        // Flags look unreliable on some descriptors (negative = "everything"); ignore those values.
        static int Ab(FacilityBaseDescriptor d)
        {
            int ab = (int)d.specialAbilityFacilityNew;
            if (ab < 0) return 0;
            int bits = 0; for (int v = ab; v != 0; v &= v - 1) bits++;
            return bits > 4 ? 0 : ab;
        }

        // The game marks the headquarters by its id only (build_hq); its type is Other and its ability Refiner.
        static bool IsHq(string id)
        {
            return id.IndexOf("headquarter", StringComparison.OrdinalIgnoreCase) >= 0
                || id.Split('_').Any(w => w.Equals("hq", StringComparison.OrdinalIgnoreCase));
        }

        static int Kind(FacilityBaseDescriptor d)
        {
            int ab = Ab(d);
            string id = d.ID ?? "";
            if (IsHq(id)) return KindHq;
            if ((ab & Ability_ConstructionEquipment) != 0 || id.IndexOf("construction", StringComparison.OrdinalIgnoreCase) >= 0 && id.IndexOf("equip", StringComparison.OrdinalIgnoreCase) >= 0) return 0;
            if ((ab & Ability_Lab) != 0) return 5;
            if (IsFood(d)) return 6;
            if ((ab & Ability_BuildSpacecraft) != 0 || id.IndexOf("veh_assembly", StringComparison.OrdinalIgnoreCase) >= 0) return 7;
            switch (d.facilityType)
            {
                case FacilityBaseDescriptor.EFacilityType.Habitation: return 1;
                case FacilityBaseDescriptor.EFacilityType.Power: return 3;
                case FacilityBaseDescriptor.EFacilityType.LaunchFacility: return 4;
                case FacilityBaseDescriptor.EFacilityType.Mining: return 8;
                case FacilityBaseDescriptor.EFacilityType.Production: return 9;
            }
            if ((ab & (Ability_EnergyProduction | Ability_EnergyStorage)) != 0) return 3;
            var mines = fMine != null ? fMine.GetValue(d) as ICollection : null;
            if ((ab & Ability_Mining) != 0 || (mines != null && mines.Count > 0)) return 8;
            if ((ab & Ability_Refiner) != 0) return 9;
            if ((ab & (Ability_CrewCapacity | Ability_CrewTransport)) != 0) return 1;
            return 10;
        }
    }
}

