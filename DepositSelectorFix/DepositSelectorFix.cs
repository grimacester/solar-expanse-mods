// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Deposit Selector Fix 1.4.1 - BepInEx 5 plugin for Solar Expanse.
// 1.4.1: a click on a deposit that is not surveyed yet, which Deposit Selector ignores, no longer undoes "stop mining".
// 1.4.0: right-click a resource (deposit list or stored goods) to stop mining it on that body, new deposits included; again to resume (MineSwitch.cs).
// 1.3.0: choices survive a save file that was edited or repaired outside the game (Deposit Selector throws them away when the
// file's checksum changed), and a chosen deposit that vanishes and comes back (a gas that runs out for a while) stays chosen;
// un-selecting the last deposit works after loading a save too (1.2.x looked at a list Deposit Selector had replaced).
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
using System.IO;
using BepInEx;
using HarmonyLib;
using Game.Info;
using Newtonsoft.Json.Linq;
using Game.UI.Windows.Elements.ObjectInfoElements;

namespace DepositSelectorFix
{
    [BepInPlugin("com.grimacester.solarexpanse.depositselectorfix", "Deposit Selector Fix", "1.4.1")]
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
            manualField = fManual;
            KeepChoices.Patch(h, t, sel, Logger);
            bool rightClick = MineSwitch.Patch(h, t, sel, Logger);
            bool autoBack = false;
            if (click != null && mOwner != null && mIsSel != null && mResKey != null && fManual != null)
            {
                h.Patch(click, postfix: new HarmonyMethod(typeof(Plugin).GetMethod("ClickPost", BindingFlags.Static | BindingFlags.NonPublic)));
                autoBack = true;
            }
            else Logger.LogWarning("Deposit Selector click logic not found (mod updated?); none-selected still means none mined");
            Log = Logger;
            Logger.LogInfo("Deposit Selector Fix 1.4.1 active: " + replaced + " deposit-list reads made null-safe in Deposit Selector's save; none selected = normal mining: " + autoBack + "; right-click stops mining a resource: " + rightClick);
        }

        static BepInEx.Logging.ManualLogSource Log;
        static MethodInfo mOwner, mIsSel, mResKey;
        // Deposit Selector puts a new set here on every load, so it is read each time
        static FieldInfo manualField;
        static int logs;

        // After a click: if no deposit of that resource is selected any more on this body, drop the
        // resource's manual flag so the game mines it normally again (Deposit Selector stopped mining it).
        // The next click on that resource is then treated as a fresh first click.
        static void ClickPost(RowExploredResourcesData __0)
        {
            try
            {
                if (__0 == null || __0.ObservedData == null || !__0.ExploredFullyOrPreliminary) return;
                var owner = mOwner.Invoke(null, new object[] { __0 }) as Game.ObjectInfoDataScripts.ObjectInfoData;
                if (owner == null || owner.ObjectInfo == null) return;
                var body = owner.ObjectInfo;
                var key = mResKey.Invoke(null, new object[] { body, __0.ObservedData }) as string;
                var manualResources = manualField.GetValue(null) as HashSet<string>;
                KeepChoices.Clicked(body, __0.ObservedData);
                if (key == null || manualResources == null || !manualResources.Contains(key)) { if (logs++ < 20) Log.LogInfo("Deposit click on " + body.ObjectName + ": " + (key ?? "?") + " not hand-picked, nothing to do"); return; }
                var rows = owner.listExploredResourcesRows;
                if (rows == null) return;
                foreach (var r in rows)
                    if (r != null && r.ObservedData != null && r.ResourceType == __0.ResourceType && (bool)mIsSel.Invoke(null, new object[] { body, r.ObservedData }))
                    { if (logs++ < 20) Log.LogInfo("Deposit click on " + body.ObjectName + ": " + key + " still has a deposit selected"); return; }
                MineSwitch.NormalMining(owner, __0.ResourceType);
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

    // Remembers what kind of deposit was chosen (body, resource, solid/liquid/gas/underground) besides its place in the list.
    static class KeepChoices
    {
        static BepInEx.Logging.ManualLogSource log;
        static Func<ObjectInfo, int, RowResourcesData, string> keyOf;
        static Func<string, string> hashOf, cachePath;
        static FieldInfo fSaved, fManualRes, fManualBodies, fLoadingPath, fLoadError;
        static Dictionary<RowResourcesData, bool> choices;
        static readonly HashSet<string> kinds = new HashSet<string>();
        static int warned, adopted;

        internal static void Patch(Harmony h, Type plugin, Type sel, BepInEx.Logging.ManualLogSource l)
        {
            log = l;
            try
            {
                var mKey = AccessTools.Method(plugin, "Key"); var mHash = AccessTools.Method(plugin, "Hash"); var mCache = AccessTools.Method(plugin, "CachePath");
                var begin = AccessTools.Method(plugin, "BeginLoad"); var write = AccessTools.Method(plugin, "WriteAtomic"); var isSel = sel == null ? null : AccessTools.Method(sel, "IsSelected");
                fLoadingPath = AccessTools.Field(plugin, "LoadingPath"); fLoadError = AccessTools.Field(plugin, "LoadError");
                if (sel != null)
                {
                    fSaved = AccessTools.Field(sel, "SavedSelections"); fManualRes = AccessTools.Field(sel, "ManualResources"); fManualBodies = AccessTools.Field(sel, "ManualBodies");
                    choices = AccessTools.Field(sel, "Choices")?.GetValue(null) as Dictionary<RowResourcesData, bool>;
                }
                if (mKey == null || mHash == null || mCache == null || begin == null || write == null || isSel == null || fLoadingPath == null || fLoadError == null
                    || fSaved == null || fManualRes == null || fManualBodies == null || choices == null)
                { log.LogWarning("Deposit Selector changed: choices are not protected against edited saves"); return; }
                keyOf = AccessTools.MethodDelegate<Func<ObjectInfo, int, RowResourcesData, string>>(mKey);
                hashOf = AccessTools.MethodDelegate<Func<string, string>>(mHash);
                cachePath = AccessTools.MethodDelegate<Func<string, string>>(mCache);
                h.Patch(begin, postfix: new HarmonyMethod(typeof(KeepChoices), nameof(BeginLoadPost)));
                h.Patch(isSel, prefix: new HarmonyMethod(typeof(KeepChoices), nameof(IsSelectedPre)));
                h.Patch(write, prefix: new HarmonyMethod(typeof(KeepChoices), nameof(WritePre)));
            }
            catch (Exception e) { log.LogWarning("Deposit choices are not protected against edited saves: " + e.Message); }
        }

        static HashSet<string> Set(FieldInfo f) { return f.GetValue(null) as HashSet<string>; }

        // "59:5:id_resource_co2:2" (body, place in the list, resource, state) to "59:id_resource_co2:2"
        static string Kind(string key)
        {
            var p = key.Split(':');
            return p.Length == 4 ? p[0] + ":" + p[2] + ":" + p[3] : null;
        }

        static void BeginLoadPost(Manager.SaveGameData __0)
        {
            kinds.Clear(); adopted = 0;
            try
            {
                var path = fLoadingPath.GetValue(null) as string;
                if (__0 != null && !__0.startGameSave && path != null && fLoadError.GetValue(null) == null && File.Exists(path)
                    && Set(fManualRes).Count == 0 && Set(fManualBodies).Count == 0 && Set(fSaved).Count == 0)
                {
                    var side = path + ".deposit-selector.json"; var hash = hashOf(path);
                    if (!File.Exists(cachePath(hash)) && File.Exists(side))
                    {
                        var j = JObject.Parse(File.ReadAllText(side));
                        if ((int?)j["Version"] == 1 && (string)j["SaveHash"] != hash)
                        {
                            fManualBodies.SetValue(null, Strings(j["ManualBodies"]));
                            fManualRes.SetValue(null, Strings(j["ManualResources"]));
                            fSaved.SetValue(null, Strings(j["SelectedDeposits"]));
                            log.LogInfo("This save was changed outside the game; its deposit choices are kept (" + Set(fSaved).Count + " deposits)");
                        }
                    }
                }
                foreach (var k in Set(fSaved)) { var kind = Kind(k); if (kind != null) kinds.Add(kind); }
            }
            catch (Exception e) { if (warned++ < 5) log.LogWarning("Deposit choices of this save not checked: " + e.Message); }
        }

        static HashSet<string> Strings(JToken t)
        {
            var s = new HashSet<string>();
            if (t is JArray a) foreach (var x in a) s.Add((string)x);
            return s;
        }

        // Only for a deposit seen for the first time: chosen by its place in the list, else by its kind when no other one of that kind is chosen.
        static void IsSelectedPre(ObjectInfo __0, RowResourcesData __1)
        {
            if (__1 == null || kinds.Count == 0 || choices.ContainsKey(__1)) return;
            try
            {
                var rows = __0 != null ? __0.ListRowResourcesData : null;
                if (rows == null || __1.ResourcesType == null) return;
                int at = rows.IndexOf(__1);
                if (at < 0) return;
                var kind = Kind(keyOf(__0, at, __1));
                if (kind == null || !kinds.Contains(kind)) return;
                var saved = Set(fSaved);
                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    if (r == null || r.ResourcesType != __1.ResourcesType || r.ResourceState != __1.ResourceState) continue;
                    bool on;
                    if (choices.TryGetValue(r, out on) ? on : saved.Contains(keyOf(__0, i, r))) return;
                }
                choices[__1] = true;
                if (adopted++ < 20) log.LogInfo("Deposit choice kept: " + __0.ObjectName + " " + kind);
            }
            catch (Exception e) { if (warned++ < 5) log.LogWarning("Deposit choice not checked: " + e.Message); }
        }

        // A chosen deposit of this resource that may be gone at the moment.
        internal static bool Remembers(ObjectInfo body, ScriptableObjectScripts.ResourceDefinition res)
        {
            if (kinds.Count == 0) return false;
            var head = body.id + ":" + res.ID + ":";
            foreach (var k in kinds) if (k.StartsWith(head, StringComparison.Ordinal)) return true;
            return false;
        }

        // Also drops the choices read from the save: they go by place in the list, which a new deposit can take over.
        internal static void Forget(ObjectInfo body, ScriptableObjectScripts.ResourceDefinition res)
        {
            var head = body.id + ":" + res.ID + ":";
            kinds.RemoveWhere(k => k.StartsWith(head, StringComparison.Ordinal));
            var saved = fSaved == null ? null : Set(fSaved);
            if (saved != null) saved.RemoveWhere(k => (Kind(k) ?? "").StartsWith(head, StringComparison.Ordinal));
        }

        // The player's click decides again for that resource on that body.
        internal static void Clicked(ObjectInfo body, RowResourcesData row)
        {
            if (keyOf == null || body == null || row == null || row.ResourcesType == null || body.ListRowResourcesData == null) return;
            var head = body.id + ":" + row.ResourcesType.ID + ":";
            kinds.RemoveWhere(k => k.StartsWith(head, StringComparison.Ordinal));
            var rows = body.ListRowResourcesData;
            for (int i = 0; i < rows.Count; i++)
            {
                bool on;
                if (rows[i] != null && rows[i].ResourcesType == row.ResourcesType && choices.TryGetValue(rows[i], out on) && on) kinds.Add(Kind(keyOf(body, i, rows[i])));
            }
        }

        // A chosen deposit that is gone at the moment has no place in the list; it is written with place -1, which Deposit Selector ignores.
        static void WritePre(ref string __1)
        {
            try
            {
                if (kinds.Count == 0) return;
                var j = JObject.Parse(__1);
                var sel = j["SelectedDeposits"] as JArray; if (sel == null) return;
                var manual = Strings(j["ManualResources"]);
                var have = new HashSet<string>(); foreach (var x in sel) have.Add(Kind((string)x));
                bool add = false;
                foreach (var k in kinds)
                {
                    var p = k.Split(':');
                    if (have.Contains(k) || !manual.Contains(p[0] + ":" + p[1])) continue;
                    sel.Add(p[0] + ":-1:" + p[1] + ":" + p[2]); add = true;
                }
                if (add) __1 = j.ToString();
            }
            catch (Exception e) { if (warned++ < 5) log.LogWarning("Absent deposit choices not written: " + e.Message); }
        }
    }
}
