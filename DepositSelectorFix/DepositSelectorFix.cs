// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Deposit Selector Fix 1.2.0 - BepInEx 5 plugin for Solar Expanse.
// 1.2.0: after un-selecting the last deposit, one deposit is marked for mining again (1.1.0 left none marked, so mines stopped).
// 1.1.0: un-selecting the last selected deposit of a resource now returns it to normal mining (Deposit
// Selector's own rule was "none selected = mine none", which stopped the mines).
// Deposit Selector 1.0.0 (workshop 3848335110) never managed to save its choices: on every game save
// its Saved() walks every ObjectInfo and reads ObjectInfo.ListRowResourcesData.Count, but some
// objects (stations, ships and the like) have no deposit list (null), so it threw
// NullReferenceException and wrote neither "<save>.deposit-selector.json" nor its config backup.
// On load there was nothing to restore, so selections reset and mining went back to every deposit
// (e.g. pumping released surface water back up). This rewrites that one call inside Saved() to
// treat a missing list as empty. Nothing else in Deposit Selector or the game is changed.
// Delete the folder to undo.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using Game.Info;
using Game.UI.Windows.Elements.ObjectInfoElements;

namespace DepositSelectorFix
{
    [BepInPlugin("com.grimacester.solarexpanse.depositselectorfix", "Deposit Selector Fix", "1.2.1")]
    [BepInDependency("local.depositselector", BepInDependency.DependencyFlags.HardDependency)]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.depositselectorfix";
        static bool started;
        static int replaced;
        static readonly List<RowResourcesData> Empty = new List<RowResourcesData>();
        static MethodInfo getter;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            getter = AccessTools.PropertyGetter(typeof(ObjectInfo), "ListRowResourcesData");
            var t = AccessTools.TypeByName("DepositSelector.Plugin");
            var saved = t == null ? null : AccessTools.Method(t, "Saved");
            if (saved == null || getter == null) { Logger.LogWarning("Deposit Selector Fix: Deposit Selector's save method not found (mod updated?); not active"); return; }
            var h = new Harmony(HarmonyId);
            h.Patch(saved, transpiler: new HarmonyMethod(typeof(Plugin).GetMethod("Transpile", BindingFlags.Static | BindingFlags.NonPublic)));
            // 1.1.0: un-selecting the last selected deposit of a resource returns that resource to normal mining.
            var sel = AccessTools.TypeByName("DepositSelector.Selector");
            var click = sel == null ? null : AccessTools.Method(sel, "Click");
            mOwner = sel == null ? null : AccessTools.Method(sel, "Owner");
            mIsSel = sel == null ? null : AccessTools.Method(sel, "IsSelected");
            mResKey = sel == null ? null : AccessTools.Method(sel, "ResourceKey");
            var fManual = sel == null ? null : AccessTools.Field(sel, "ManualResources");
            manualResources = fManual != null ? fManual.GetValue(null) as HashSet<string> : null;
            bool autoBack = false;
            if (click != null && mOwner != null && mIsSel != null && mResKey != null && manualResources != null)
            {
                h.Patch(click, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("ClickPost", BindingFlags.Static | BindingFlags.NonPublic)));
                autoBack = true;
            }
            else Logger.LogWarning("Deposit Selector click logic not found (mod updated?); none-selected still means none mined");
            Log = Logger;
            Logger.LogInfo("Deposit Selector Fix 1.2.1 active: " + replaced + " deposit-list reads made null-safe in Deposit Selector's save; none selected = normal mining: " + autoBack);
        }

        static BepInEx.Logging.ManualLogSource Log;
        static MethodInfo mOwner, mIsSel, mResKey;
        static HashSet<string> manualResources;
        static int logs;

        // After a click: if no deposit of that resource is selected any more on this body, drop the
        // resource's manual flag so the game mines it normally again (Deposit Selector stopped mining it).
        // The next click on that resource is then treated as a fresh first click.
        static void ClickPost(RowExploredResourcesData __0)
        {
            try
            {
                if (__0 == null || __0.ObservedData == null) return;
                var owner = mOwner.Invoke(null, new object[] { __0 }) as Game.ObjectInfoDataScripts.ObjectInfoData;
                if (owner == null || owner.ObjectInfo == null) return;
                var body = owner.ObjectInfo;
                var key = mResKey.Invoke(null, new object[] { body, __0.ObservedData }) as string;
                if (key == null || !manualResources.Contains(key)) { if (logs++ < 20) Log.LogInfo("Deposit click on " + body.ObjectName + ": " + (key ?? "?") + " not hand-picked, nothing to do"); return; }
                var rows = owner.listExploredResourcesRows;
                if (rows == null) return;
                foreach (var r in rows)
                    if (r != null && r.ObservedData != null && r.ResourceType == __0.ResourceType && (bool)mIsSel.Invoke(null, new object[] { body, r.ObservedData }))
                    { if (logs++ < 20) Log.LogInfo("Deposit click on " + body.ObjectName + ": " + key + " still has a deposit selected"); return; }
                manualResources.Remove(key);
                // 1.2.0: the game mines a resource only through a row marked SelectedToMine; 1.1.0 cleared
                // them all, which stopped the mines. Restore the game's own state: one explored deposit of
                // that resource marked (the first explored one, as the game does when exploring).
                RowExploredResourcesData pick = null;
                foreach (var r in rows)
                {
                    if (r == null || r.ResourceType != __0.ResourceType) continue;
                    r.SelectedToMine = false;
                    if (pick == null && r.ObservedData != null && r.ExploredFullyOrPreliminary) pick = r;
                }
                if (pick != null) pick.SelectedToMine = true;
                owner.ClearResourceDepositsCaches();
                if (logs++ < 20) Log.LogInfo("No " + key + " deposit selected: back to normal mining");
            }
            catch (Exception e) { if (logs++ < 20) Log.LogWarning("Deposit auto-reset skipped: " + (e.InnerException ?? e).Message); }
        }

        static List<RowResourcesData> SafeRows(ObjectInfo o)
        {
            var l = o != null ? o.ListRowResourcesData : null;
            return l ?? Empty;
        }

        static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> code)
        {
            var safe = typeof(Plugin).GetMethod("SafeRows", BindingFlags.Static | BindingFlags.NonPublic);
            foreach (var ci in code)
            {
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo m && m == getter)
                {
                    replaced++;
                    var n = new CodeInstruction(OpCodes.Call, safe);
                    n.labels.AddRange(ci.labels);
                    n.blocks.AddRange(ci.blocks);
                    yield return n;
                }
                else yield return ci;
            }
        }
    }
}
