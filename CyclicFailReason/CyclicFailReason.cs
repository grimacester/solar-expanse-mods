// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Cyclic Fail Reason 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// "Cyclical mission could not be created" said nothing about which route or why.
// The game already knows: its plan check returns a set of reasons (e.g. "needs more fuel than the tanks
// hold", "no fuel at the start and none to buy"). This adds the route, the ship and those reasons, in
// plain words, under the notification text, and writes the same line to the BepInEx log.
// The game itself keeps the route and tries the leg again later; it shows this notification at most once
// per ship per 365 game days (reset after a leg plans fine). Nothing about that is changed.
// 1.1.0: for a fuel-storage failure, says how much propellant the leg wants and how much the start's storage holds.
// To remove: delete the plugin folder.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.Info;
using Game.UI.Windows.Elements.PlanMissionElements;
using ScriptableObjectScripts;

namespace CyclicFailReason
{
    [BepInPlugin("com.grimacester.solarexpanse.cyclicfailreason", "Cyclic Fail Reason", "1.1.2")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.cyclicfailreason";
        static bool started;
        static ManualLogSource Log;
        static string pending;
        static int logs;
        static readonly AccessTools.FieldRef<SpaceCraftCyclicalMissionController, CustomUpdate.Spacecraft> fSc =
            AccessTools.FieldRefAccess<SpaceCraftCyclicalMissionController, CustomUpdate.Spacecraft>("sc");
        static readonly AccessTools.FieldRef<PMMissionParameter, double> fNeed = AccessTools.FieldRefAccess<PMMissionParameter, double>("fuelNeed");
        static readonly System.Reflection.MethodInfo mHermes = AccessTools.PropertyGetter(typeof(PMMissionParameter), "StartHermesCase");
        static readonly System.Reflection.MethodInfo mFuelType = AccessTools.PropertyGetter(typeof(PMMissionParameter), "FuelNeedToStart");

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Say which route and leg failed, and why, in the \"cyclical mission could not be created\" notification. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Cyclic Fail Reason is switched off in its config"); return; }
            var h = new Harmony(HarmonyId);
            int n = 0;
            var show = AccessTools.Method(typeof(SpaceCraftCyclicalMissionController), "ShowNotification");
            var show2 = AccessTools.Method(typeof(Manager.NotificationManager), "ShowNotification2");
            if (show != null) { h.Patch(show, prefix: new HarmonyMethod(typeof(Plugin), "ShowPre"), finalizer: new HarmonyMethod(typeof(Plugin), "ShowFin")); n++; }
            if (show2 != null) { h.Patch(show2, prefix: new HarmonyMethod(typeof(Plugin), "Show2Pre")); n++; }
            Log.LogInfo("Cyclic Fail Reason 1.1.2 active: " + n + "/2 hooks");
        }

        static readonly KeyValuePair<PMMissionParameter.EPlanMissionResult, string>[] Words =
        {
            P(PMMissionParameter.EPlanMissionResult.WrongMaxCapacityFuelOk, "the leg needs more fuel than the ship's tanks hold"),
            P(PMMissionParameter.EPlanMissionResult.WrongScNoLVFuelOk, "not enough fuel for the ship to make the leg on its own"),
            P(PMMissionParameter.EPlanMissionResult.NoFuelCantBuy, "not enough fuel at the start, and none can be bought"),
            P(PMMissionParameter.EPlanMissionResult.WrongRemoveFuel, "the fuel can't be taken from the start's storage"),
            P(PMMissionParameter.EPlanMissionResult.WrongThrust, "the ship's thrust is too low"),
            P(PMMissionParameter.EPlanMissionResult.WrongLifeSupport, "life support won't last the flight"),
            P(PMMissionParameter.EPlanMissionResult.WrongResourcesCargoStartHaveResource, "the cargo isn't available at the start"),
            P(PMMissionParameter.EPlanMissionResult.WrongResourcesCargoLoadLimit, "the cargo is over the ship's load limit"),
            P(PMMissionParameter.EPlanMissionResult.WrongSC, "the ship can't fly this leg"),
            P(PMMissionParameter.EPlanMissionResult.WrongLV, "launch vehicle problem"),
            P(PMMissionParameter.EPlanMissionResult.WrongCheckLvOk, "launch vehicle check failed"),
            P(PMMissionParameter.EPlanMissionResult.WrongSolarDistanceOk, "too close to or too far from the Sun for this ship"),
            P(PMMissionParameter.EPlanMissionResult.WrongTransferLambertOK, "no workable transfer found"),
            P(PMMissionParameter.EPlanMissionResult.WrongAsteroidImpactEndGameOK, "asteroid impact rule"),
        };
        static KeyValuePair<PMMissionParameter.EPlanMissionResult, string> P(PMMissionParameter.EPlanMissionResult r, string s)
        { return new KeyValuePair<PMMissionParameter.EPlanMissionResult, string>(r, s); }

        static string Name(ObjectInfo o) { try { return o != null ? o.ObjectName : "?"; } catch { return "?"; } }

        static void ShowPre(SpaceCraftCyclicalMissionController __instance, ObjectInfo __0, PMMissionParameter __1)
        {
            pending = null;
            try
            {
                if (__1 == null) return;
                var sc = fSc(__instance);
                var cd = sc != null ? sc.CycleMissionsData : null;
                string route = cd != null ? Name(cd.A) + " <-> " + Name(cd.B) : "?";
                string ship = "?";
                try { ship = sc != null ? sc.GetTypeSpaceCraft().name : "?"; } catch { }
                string leg = Name(__0) + " -> " + Name(__1.Target);
                var res = __1.CheckCanPlanMission();
                var flags = res.planMissionResult;
                var why = new List<string>();
                foreach (var w in Words) if ((flags & w.Key) != 0) why.Add(w.Value);
                if (why.Count == 0) why.Add("game reason " + flags);
                string fuel = "";
                try
                {
                    if ((flags & (PMMissionParameter.EPlanMissionResult.WrongMaxCapacityFuelOk | PMMissionParameter.EPlanMissionResult.WrongScNoLVFuelOk)) != 0 && sc != null)
                        fuel = " (needs " + res.allFuelNeed.ToString("0") + ", tanks hold " + (sc.GetTypeSpaceCraft().GetFuelCapacity(__1.FlyCompany) * __1.SCCount).ToString("0") + ")";
                    else if ((flags & (PMMissionParameter.EPlanMissionResult.WrongRemoveFuel | PMMissionParameter.EPlanMissionResult.NoFuelCantBuy)) != 0)
                    {
                        var at = mHermes != null ? mHermes.Invoke(__1, null) as ObjectInfo : null;
                        if (at == null) at = __1.Start;
                        var ft = mFuelType != null ? mFuelType.Invoke(__1, null) as ResourceDefinition : null;
                        var data = at != null ? at.GetObjectInfoData(__1.FlyCompany) : null;
                        double need = fNeed(__1);
                        if (data != null && ft != null)
                            fuel = " (the leg wants " + need.ToString("N0") + " t of " + ft.name + " for " + __1.SCCount + " ship(s); " + Name(at) + " holds " + Convert.ToDouble(data.CheckResources(ft)).ToString("N0") + " t)";
                    }
                }
                catch { }
                pending = "Route " + route + ", leg " + leg + ": " + string.Join("; ", why.ToArray()) + fuel + ". The game will try again later.";
                if (logs++ < 50) Log.LogInfo("Cyclic leg not planned. " + pending + " [" + flags + ", ship " + ship + "]");
            }
            catch (Exception e) { if (logs++ < 50) Log.LogWarning("Cyclic reason not worked out: " + e.Message); }
        }

        static Exception ShowFin(Exception __exception) { pending = null; return __exception; }

        // The game passes its own (usually empty) extra text; put the reason there and let the card show it.
        static void Show2Pre(ref string __0, NotificationData __1)
        {
            if (pending == null || __1 == null) return;
            __0 = string.IsNullOrEmpty(__0) ? pending : __0 + Environment.NewLine + pending;
            __1.addExtraText = true;
            pending = null;
        }
    }
}
