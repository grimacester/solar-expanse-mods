// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Transmitter Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse.
// The remote power transmitter (planet facility or station module) behaved oddly:
//   - each target's percentage was a share of whatever power was left on the body (capped at the
//     transmitter's 1,000), so on Earth with ~500 spare, 80 % to Luna sent ~400, not 800;
//   - the body's power balance (planet icon, tooltips, Power Tracker, shortage checks) always counted
//     the transmitter's full 1,000 as drawn, even when it sent far less, so the body looked short.
// Now:
//   - a target's percentage is always of the transmitter's full capacity (1 % = 10 of 1,000);
//   - the body counts only the planned draw (capacity x the sum of the target percentages) as used;
//   - if the body can't cover that, every target is cut back in proportion.
// 1.1.0: a target without a working receiver (removed or switched off) no longer counts as used power, and no longer puts the
//   whole transmitter back on the game's rule; the energy transfer window (TargetWindow.cs).
// To remove: delete the plugin folder.
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;

namespace TransmitterFix
{
    [BepInPlugin("com.grimacester.solarexpanse.transmitterfix", "Transmitter Fix", "1.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.transmitterfix";
        static bool started;
        internal static ManualLogSource Log;
        static int logs;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Transmitter percentages are shares of its capacity, and the body counts only the power really sent. This fix ships in several mods; this switches it off whichever of them you have.").Value)
            { enabled = false; Log.LogInfo("Transmitter Fix is switched off in its config"); return; }
            var h = new Harmony(HarmonyId);
            int n = 0;
            var max = AccessTools.PropertyGetter(typeof(ObjectInfoData), "EnergyConsumptionMax");
            var xfer = AccessTools.Method(typeof(EnergyTransferFacility), "TransferEnergyStatic");
            if (max != null) { h.Patch(max, postfix: new HarmonyMethod(typeof(Plugin), "MaxPost")); n++; }
            if (xfer != null) { h.Patch(xfer, prefix: new HarmonyMethod(typeof(Plugin), "TransferPre")); n++; }
            bool window = Config.Bind("General", "TargetWindow", true, "Energy transfer window: the row for the transmitter's own body or orbit can be changed and removed, and targets whose receiver is switched off say so.").Value;
            Log.LogInfo("Transmitter Fix 1.1.0 active: " + n + "/2 hooks, target window " + (window ? TargetWindow.Init(h) + "/" + TargetWindow.Hooks + " hooks" : "off"));
        }

        // The receiver a target's power goes to: the one the game remembers, unless it is off and another one there works. Null = none works.
        static Facility Working(Facility from, EnergyTransferFacility.TransferTargetInfo ti)
        {
            var r = ti.receiverFacility as Facility;
            if (r == null || r.Enabled <= 0)
            {
                r = TargetWindow.Receivers(TargetWindow.Body(ti), from.Company).FirstOrDefault(f => f.Enabled > 0);
                if (r != null) ti.receiverFacility = (IEnergyReceiverFacilityOrModule)r;
            }
            return r != null && r.facilityDescriptor != null && r.facilityDescriptor.energyProductionData != null ? r : null;
        }

        static double RatioSum(Facility f, IEnergyTransferFacilityOrModule t)
        {
            double s = 0;
            var list = t.Targets;
            if (list != null) foreach (var x in list) if (x != null && x.ratio > 0 && Working(f, x) != null) s += x.ratio;
            return Math.Min(1.0, s);
        }

        // Full rated draw the game counts for this transmitter, and what it should count instead.
        static double FullDraw(Facility f) { return f.facilityDescriptor.EnergyConsumption * f.Enabled; }
        static double PlannedDraw(Facility f, IEnergyTransferFacilityOrModule t) { return FullDraw(f) * RatioSum(f, t); }

        static bool Counts(Facility f)
        {
            return f != null && f.facilityDescriptor != null && f.facilityDescriptor.EnergyConsumption > 0 && f.BuildingWorking && f.BuildProgress >= 1f;
        }

        // Body power balance: count the transmitter's planned draw, not its full rating.
        static void MaxPost(ObjectInfoData __instance, ref double __result)
        {
            try
            {
                var list = __instance.ListFacility;
                if (list == null) return;
                foreach (var f in list)
                {
                    var t = f as IEnergyTransferFacilityOrModule;
                    if (t == null || !Counts(f)) continue;
                    __result -= FullDraw(f) - PlannedDraw(f, t);
                }
                if (__result < 0) __result = 0;
            }
            catch { }
        }

        // Replaces the game's split: each target gets capacity x its percentage (up to what its receiver
        // can still take), all cut back together if the body can't supply the total.
        static bool TransferPre(Facility __0, ref double __1)
        {
            try
            {
                var t = __0 as IEnergyTransferFacilityOrModule;
                if (t == null || __0.facilityDescriptor == null || __0.facilityDescriptor.energyProductionData == null) return true;
                if (!(__0.facilityDescriptor.energyProductionData.powerTransferParameter > 0)) return true;
                t.EnergyProductionPrev = __1;
                double cap = t.TransferCapacity;
                // Power left on the body after everything else, plus this transmitter's own planned draw.
                double avail = __0.ObjectInfoData != null ? __0.ObjectInfoData.EnergyAvailable + PlannedDraw(__0, t) : 0;
                double budget = Math.Max(0, Math.Min(cap, avail));
                t.PowerTransfered = 0;
                var sends = new List<KeyValuePair<IEnergyReceiverFacilityOrModule, double>>();
                double total = 0;
                if (budget > 0 && t.Targets != null)
                {
                    foreach (var ti in t.Targets)
                    {
                        if (ti == null || ti.ratio <= 0) continue;
                        var rfac = Working(__0, ti);
                        if (rfac == null) continue;
                        var rcv = ti.receiverFacility;
                        double room = rfac.Enabled * rfac.facilityDescriptor.energyProductionData.powerTransferParameter - rcv.PowerReceived;
                        double want = Math.Max(0, Math.Min(cap * ti.ratio, room));
                        if (want <= 0) continue;
                        sends.Add(new KeyValuePair<IEnergyReceiverFacilityOrModule, double>(rcv, want));
                        total += want;
                    }
                }
                double scale = total > budget && total > 0 ? budget / total : 1.0;
                foreach (var kv in sends)
                {
                    double give = kv.Value * scale;
                    kv.Key.PowerReceived = kv.Key.PowerReceived + give;
                    t.PowerTransfered = t.PowerTransfered + give;
                }
                __1 = Math.Max(0, __1 - t.PowerTransfered);
                if (logs++ < 10 && sends.Count > 0)
                    Log.LogInfo("Transmitter on " + (__0.ObjectInfoData != null && __0.ObjectInfoData.ObjectInfo != null ? __0.ObjectInfoData.ObjectInfo.ObjectName : "?") + ": capacity " + cap.ToString("0") + ", body can give " + avail.ToString("0") + ", asked " + total.ToString("0") + ", sent " + t.PowerTransfered.ToString("0"));
                return false;
            }
            catch (Exception e) { if (logs++ < 10) Log.LogWarning("Transmitter Fix skipped (game logic used): " + e.Message); return true; }
        }
    }
}
