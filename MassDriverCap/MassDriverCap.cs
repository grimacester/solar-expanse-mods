// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Mass Driver Cap 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// On low-gravity bodies a mass driver's (electromagnetic catapult's) full load is huge, so cyclic routes
// set to "wait for cargo to fill" sat idle for ages, while "fly with what is available" keeps draining
// production-chain inputs to zero. This caps what counts as a FULL load for mass drivers at
// MaxFullLoadTonnes (default 5,000 t): the route launches once that much is waiting (split between the
// route's resources in the game's own proportions) and takes no more than that per launch.
// Only mass drivers, and by default only routes set to wait for a full load. Delete the folder to undo.
// 1.1.0: 1.0.0 only looked for catapult ships, but a surface-to-orbit mass driver route (e.g. Mimas ->
// Mimas [orbit]) flies an orbital container launched by the mass driver facility, whose payload at low
// gravity is huge. Now also capped when the route's launcher is the mass driver facility.
// 1.6.0: a capped load is split evenly again when the route carries several resources; OnlyWaitForFullRoutes = false works; with
// Cyclic Fastest Fix, which leaves a reserve behind itself, this mod adds none of its own (it was 20 t instead of 10).
// 1.2.0: also the magnetic rails and the rotary (spin) launcher; the list is in config (Launchers).
using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using CustomUpdate;
using Game.ObjectInfoDataScripts;
using Game.UI.Windows.Elements.PlanMissionElements;
using Game.UI.Windows.Elements.SpaceCraftConstructElements;

namespace MassDriverCap
{
    [BepInPlugin("com.grimacester.solarexpanse.massdrivercap", "Mass Driver Cap", "1.6.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.massdrivercap";
        static bool started;
        static ManualLogSource Log;
        static ConfigEntry<double> cfgMax;
        static ConfigEntry<bool> cfgOnlyWait;
        static string[] launchers = new string[0];
        static ConfigEntry<bool> cfgRebalance;
        static ConfigEntry<double> cfgReserve;
        static ConfigEntry<bool> cfgReserveAny;
        static int anyLogs;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            cfgMax = Config.Bind("MassDriver", "MaxFullLoadTonnes", 5000.0, "Largest load a mass driver waits for / launches (tonnes, all resources together); 0 = game default");
            cfgOnlyWait = Config.Bind("MassDriver", "OnlyWaitForFullRoutes", true, "Apply only to routes set to wait for a full load (routes that fly with what is available are unchanged)");
            launchers = Config.Bind("MassDriver", "Launchers", "massdriver,catapult,magrails,spin", "Launch buildings whose surface-to-orbit loads are capped (parts of the facility ID: massdriver, catapult = magnetic catapult, magrails = magnetic rails, spin = rotary launcher, elevator = space elevator, pad = launch pad)").Value.ToLowerInvariant().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            cfgRebalance = Config.Bind("MassDriver", "RebalanceScarceInputs", true, "When the route's resources together have the capped load waiting but one of them is short, fill the load from the others instead of waiting for the short one");
            cfgReserve = Config.Bind("MassDriver", "ReserveTonnes", 10.0, "Tonnes of each resource always left behind on the body (so production using it is not starved)");
            cfgReserveAny = Config.Bind("MassDriver", "ReserveOnAnyAvailableRoutes", true, "Also leave ReserveTonnes behind on mass-driver routes set to fly with what is available");
            var target = AccessTools.Method(typeof(ObjectInfoData), "ResourcePriceToLoad");
            if (target == null) { Log.LogWarning("Mass Driver Cap: game method not found (game updated?); not active"); return; }
            new Harmony(HarmonyId).Patch(target, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("Post", BindingFlags.Static | BindingFlags.NonPublic)));
            Log.LogInfo("Mass Driver Cap 1.6.0 active: full load capped at " + cfgMax.Value + " t" + (cfgOnlyWait.Value ? " (wait-for-full routes only)" : ""));
        }

        static readonly System.Collections.Generic.HashSet<string> seenLv = new System.Collections.Generic.HashSet<string>();
        // The launcher on a surface-to-orbit route is a facility "launch vehicle"; the mass driver one names
        // the mass driver facility (build_launch_massdriver) or itself as a mass driver / catapult.
        static bool IsMassDriverLauncher(CustomUpdate.LaunchVehicle lv)
        {
            if (lv == null) return false;
            var t = lv.GetLaunchVehicleType();
            if (t == null) return false;
            string id = "", fac = "";
            try { id = Traverse.Create(t).Property("ID").GetValue<string>() ?? ""; } catch { }
            try { var fd = Traverse.Create(t).Field("facilityUnlockThis").GetValue(); if (fd != null) fac = Traverse.Create(fd).Property("ID").GetValue<string>() ?? ""; } catch { }
            string key = (id + " " + fac).ToLowerInvariant();
            bool md = launchers.Any(k => k.Length > 0 && key.Contains(k));
            if (seenLv.Add(key) && seenLv.Count < 30) Log.LogInfo("Launcher seen: " + id + " (facility " + fac + ") mass driver=" + md);
            return md;
        }

        // 1.3.0: the game launches only when EVERY resource has its own share waiting, so one scarce resource
        // (Mimas: 194 t of one input next to 7 kt of another) held the launch forever even after the cap.
        // When the route's resources together have at least the cap waiting, move the scarce ones' shortfall
        // onto the plentiful ones (in the game's proportions), so the launch goes with a full capped load.
        // Scarce resources then go with what is there. Below the cap in total, it keeps waiting as before.
        // Cyclic Fastest Fix already takes its own reserve off the stock the game sees here, except for supplies. The larger of the two stays.
        static BepInEx.Configuration.ConfigEntry<double> other; static bool looked;
        static double Reserve(ScriptableObjectScripts.ResourceDefinition rd)
        {
            if (!looked)
            {
                looked = true;
                BepInEx.PluginInfo p;
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("com.grimacester.solarexpanse.cyclicfastestfix", out p) && p.Instance != null)
                    p.Instance.Config.TryGetEntry("CargoReserve", "ReserveTonnes", out other);
            }
            double theirs = other == null || rd != null && rd.ID == "id_resource_supply" ? 0 : Math.Max(0, other.Value);
            return Math.Max(0, cfgReserve.Value - theirs);
        }

        // The cap in equal shares for the route's cargo slots, as the game splits a full load. Null for routes that end after a set amount.
        static ResourcePrice Split(CycleMissionsData d, Game.Info.ObjectInfo start, double max)
        {
            if (d == null || (int)d.Ends == 3) return null;
            var cargo = start == d.A ? d.cargoAllStart : d.cargoAllEnd;
            if (cargo == null || cargo.Tab == null) return null;
            var slots = cargo.Tab.Where(r => r != null).ToList();
            if (slots.Count == 0) return null;
            return new ResourcePrice(slots.GroupBy(r => r).Select(g => new ResourcePriceOne(g.Key, Math.Floor(max * g.Count() / slots.Count))).ToList());
        }

        static string Rebalance(ResourcePrice price, Game.Info.ObjectInfo start, Spacecraft sc, double max)
        {
            if (!cfgRebalance.Value || start == null || sc == null) return "";
            var data = start.GetObjectInfoData(sc.GetCompany());
            if (data == null) return "";
            var list = price.ListResources.Where(r => r != null && r.Price > 0 && r.ResourceDefinition != null).ToList();
            if (list.Count < 1) return "";
            var share = list.Select(r => r.Price).ToArray();
            var avail = list.Select(r => Math.Max(0, data.CheckResources(r.ResourceDefinition) - Reserve(r.ResourceDefinition))).ToArray();   // 1.4.0: always leave ReserveTonnes behind
            if (list.Select((r, i) => avail[i] >= share[i]).All(x => x)) return " (all waiting)";
            if (avail.Sum() < max) return " (waiting: " + avail.Sum().ToString("0") + " t of " + max.ToString("0") + " t here)";
            var take = new double[list.Count];
            for (int i = 0; i < take.Length; i++) take[i] = Math.Min(share[i], avail[i]);
            for (int pass = 0; pass < 8; pass++)
            {
                double left = max - take.Sum();
                if (left < 0.5) break;
                double w = 0;
                for (int i = 0; i < take.Length; i++) if (avail[i] - take[i] > 0.5) w += share[i];
                if (w <= 0) break;
                for (int i = 0; i < take.Length; i++)
                    if (avail[i] - take[i] > 0.5) take[i] = Math.Min(avail[i], take[i] + left * share[i] / w);
            }
            for (int i = 0; i < take.Length; i++) list[i].Price = Math.Floor(take[i]);
            return " (scarce inputs short; load rebalanced onto what is waiting)";
        }

        // ResourcePriceToLoad(ECargoStart, CycleMissionsData, ObjectInfo start, Spacecraft, LaunchVehicle, int countSC)
        // returns the amount of each resource that makes a full load.
        static void Post(ECargoStart __0, CycleMissionsData __1, Game.Info.ObjectInfo __2, Spacecraft __3, CustomUpdate.LaunchVehicle __4, ref ResourcePrice __result)
        {
            try
            {
                double max = cfgMax.Value;
                if (__result == null || max <= 0 || __3 == null) return;
                var type = __3.GetTypeSpaceCraft();
                if (type == null) return;
                if (!type.MagneticCatapult && !IsMassDriverLauncher(__4)) return;
                // 1.5.0: "fly with what is available" routes keep the game's behaviour, except that each
                // resource's load stops ReserveTonnes short of emptying the body.
                if (__0 == ECargoStart.FlyWithWhatIsAvailable)
                {
                    bool hold = cfgReserveAny.Value && cfgReserve.Value > 0;
                    if (!hold && cfgOnlyWait.Value) return;
                    var data = __2 != null ? __2.GetObjectInfoData(__3.GetCompany()) : null;
                    if (data == null) return;
                    var copy = __result * 1.0;   // new object; the game's own result is left untouched
                    int held = 0;
                    foreach (var r in copy.ListResources)
                    {
                        if (r == null || r.ResourceDefinition == null || r.Price <= 0) continue;
                        double room = Math.Max(0, Math.Floor(data.CheckResources(r.ResourceDefinition) - Reserve(r.ResourceDefinition)));
                        if (hold && r.Price > room) { r.Price = room; held++; }
                    }
                    double all = copy.ListResources.Where(r => r != null && r.Price > 0).Sum(r => r.Price);
                    if (!cfgOnlyWait.Value && all > max) copy = copy * (max / all);
                    __result = copy;
                    if (held > 0 && anyLogs++ < 20)
                        Log.LogInfo("Mass driver" + (__1 != null && !string.IsNullOrEmpty(__1.customNameFromPlanMission) ? " " + __1.customNameFromPlanMission : "") + ": any-available load leaves " + cfgReserve.Value.ToString("0") + " t of " + held + " resource(s) behind");
                    return;
                }
                if (cfgOnlyWait.Value && __0 != ECargoStart.WaitForCargoToFill) return;
                double total = 0;
                foreach (var r in __result.ListResources) if (r != null && r.Price > 0) total += r.Price;
                if (total <= max) return;
                __result = Split(__1, __2, max) ?? __result * (max / total);   // new object; the game's own result is left untouched
                string name = __1 != null && !string.IsNullOrEmpty(__1.customNameFromPlanMission) ? " " + __1.customNameFromPlanMission : "";
                string fill = Rebalance(__result, __2, __3, max);
                if (logs++ < 40)
                    Log.LogInfo("Mass driver" + name + ": full load " + total.ToString("0") + " t capped to " + max.ToString("0") + " t" + fill);
            }
            catch (Exception e) { if (logs++ < 20) Log.LogWarning("Mass Driver Cap skipped: " + e.Message); }
        }
    }
}
