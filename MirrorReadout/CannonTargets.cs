// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.9.0: unassigned Solar Cannons.
// The first row of a mirror's target list is the game's default row: locked on the body it orbits, and every unit without another
// target lands there. For mirrors at Mars that is what you want; for cannons at Mercury it cooks Mercury. A cannon's default row
// therefore has no target: it reads "Unassigned" and heats nothing, and newly built cannons wait there until they are aimed.
//  - Typing a number in a target's row takes what it needs from Unassigned; removing a row puts its cannons back there.
//  - The body the cannons orbit can be picked like any other target.
//  - When some cannons are switched off, the unassigned ones are the first to be off.
//  - Older saves: cannons left on the default row of a stack that aims elsewhere too become unassigned. A stack aimed only at the
//    body it orbits may be meant that way, so it keeps heating it, as an ordinary row that can be changed or removed.
// Base-game mirrors and shades keep the game's own rules.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Game.UI.Windows.Elements.MirrorTargetElements;
using Game.UI.Windows.Windows;
using Data.ScriptableObject;
using Target = Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.SpaceMirrorOrShadeFacility.MirrorTargetInfo;

namespace MirrorReadout
{
    static class CannonTargets
    {
        internal const string Text = "Unassigned";
        const int TooltipId = -42;   // FacilityBaseDescriptor::GetFacilityStats builds a throwaway stack with this id and needs its default target
        static int warned;

        internal static int Init(Harmony h)
        {
            int ok = 0;
            var stack = typeof(SpaceMirrorOrShadeFacility);
            var window = typeof(MirrorTargetingWindow);
            ok += Hook(h, AccessTools.Constructor(stack, new[] { typeof(FacilityBaseDescriptor), typeof(ObjectInfoData), typeof(int) }), null, "NewStack");
            ok += Hook(h, AccessTools.DeclaredMethod(stack, "ResetMirrorsAllocation"), "BeforeReset", null);
            ok += Hook(h, AccessTools.DeclaredMethod(stack, "AllocateMirrorsAcrossTargets"), "Allocate", null);
            ok += Hook(h, AccessTools.DeclaredMethod(window, "SetData"), "BeforeOpen", null);
            ok += Hook(h, AccessTools.DeclaredMethod(window, "MirrorsInputFieldEndEdit"), "BeforeCount", null);
            ok += Hook(h, AccessTools.DeclaredMethod(window, "OnRowTrashClick"), "BeforeTrash", null);
            ok += Hook(h, AccessTools.DeclaredMethod(window, "SearchFieldFilter"), null, "AllowHome");
            ok += Hook(h, AccessTools.DeclaredMethod(typeof(MirrorTargetRow), "SetData"), null, "ShowName");
            return ok;
        }
        internal const int Hooks = 8;

        static int Hook(Harmony h, System.Reflection.MethodBase m, string pre, string post)
        {
            try
            {
                h.Patch(m, prefix: pre == null ? null : new HarmonyMethod(typeof(CannonTargets), pre), postfix: post == null ? null : new HarmonyMethod(typeof(CannonTargets), post));
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogError("Unassigned cannons, hook " + (pre ?? post) + " failed: " + e.Message); return 0; }
        }

        static void Warn(string where, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Unassigned cannons (" + where + "): " + e.Message); }

        static bool Ours(SpaceMirrorOrShadeFacility f) { return f != null && f.ID != TooltipId && f.Targets != null && Plugin.IsCannon(f.facilityDescriptor); }
        static ObjectInfo Body(Target t) { return t != null ? (ObjectInfo)t.target : null; }
        static IdForObjectInfo NoBody() { return new IdForObjectInfo((ObjectInfo)null); }
        static Target Idle(SpaceMirrorOrShadeFacility f) { return f.Targets.Count > 0 && f.Targets[0] != null && f.Targets[0].isDefault ? f.Targets[0] : null; }

        internal static long Unassigned(SpaceMirrorOrShadeFacility f)
        {
            var d = Ours(f) ? Idle(f) : null;
            return d != null && Body(d) == null ? Math.Max(0, d.allocatedCount) : 0;
        }

        // ---- the target list ----

        static void NewStack(SpaceMirrorOrShadeFacility __instance, FacilityBaseDescriptor __0, int __2)
        {
            try
            {
                if (__2 == TooltipId || !Plugin.IsCannon(__0) || __instance.Targets == null) return;
                var d = Idle(__instance);
                if (d != null) d.target = NoBody();
            }
            catch (Exception e) { Warn("new stack", e); }
        }

        // Cannon stacks from older saves, and mirrors that Convert.cs turned into cannons, still have the game's default row.
        static void Normalize(SpaceMirrorOrShadeFacility f)
        {
            var d = Idle(f);
            if (d == null) { f.Targets.Insert(0, new Target { target = NoBody(), isDefault = true }); return; }
            var home = Body(d);
            if (home == null) return;
            long n = d.mirrorsCount;
            bool keep = f.Quantity > 0 && n > 0 && !f.Targets.Skip(1).Any(t => Body(t) != null && t.mirrorsCount > 0);
            home.SpaceMirrorsAndShadesTargetingThisObject.Remove(f);
            d.target = NoBody();
            if (keep)
            {
                f.Targets.Insert(1, new Target { target = home, mirrorsCount = n, allocatedCount = d.allocatedCount });
                d.mirrorsCount = d.allocatedCount = 0;
                home.SpaceMirrorsAndShadesTargetingThisObject.Add(f);
            }
            if (f.Quantity > 0)
                Plugin.Log.LogInfo("Solar cannons at " + (f.ObjectInfoData != null && f.ObjectInfoData.ObjectInfo != null ? f.ObjectInfoData.ObjectInfo.ObjectName : "?") + ": " + n + " of " + f.Quantity +
                                   " on " + home.ObjectName + " by default, " + (keep ? "the stack's only target: kept as an ordinary target" : "now unassigned"));
        }

        static void BeforeReset(SpaceMirrorOrShadeFacility __instance)
        {
            try { if (Ours(__instance)) Normalize(__instance); }
            catch (Exception e) { Warn("load", e); }
        }

        // The game's rule shares units out in proportion and rounds up, first row first, and turns a list whose counts add up to 0
        // into negative numbers. For cannons: aimed rows get what they ask for, Unassigned gets the rest.
        static bool Allocate(SpaceMirrorOrShadeFacility __instance, bool __0)
        {
            var f = __instance;
            try
            {
                if (!Ours(f)) return true;
                Normalize(f);
                var idle = f.Targets[0];
                var aimed = f.Targets.Skip(1).Where(t => t != null).ToList();
                var want = aimed.Select(t => Math.Max(0, t.mirrorsCount)).ToList();
                long built = Math.Max(0, f.Quantity), on = Math.Max(0, Math.Min(f.Enabled, built));
                var counts = Share(want, built);
                var active = Share(counts, on);
                for (int i = 0; i < aimed.Count; i++) { aimed[i].mirrorsCount = counts[i]; aimed[i].allocatedCount = active[i]; }
                long left = built - counts.Sum();
                idle.mirrorsCount = __0 ? left : Math.Max(0, Math.Min(idle.mirrorsCount, left));   // false: the window is open and shows the rest as "left"
                idle.allocatedCount = Math.Min(idle.mirrorsCount, on - active.Sum());
                foreach (var t in aimed)
                {
                    var o = Body(t);
                    if (o != null) o.SpaceMirrorsAndShadesTargetingThisObject.Add(f);
                }
                return false;
            }
            catch (Exception e) { Warn("allocation", e); return true; }
        }

        // Everyone gets what they want if there is enough, otherwise a proportional share, rounded up, first row first.
        static List<long> Share(List<long> want, long have)
        {
            long sum = want.Sum(), left = have;
            var got = new List<long>();
            foreach (long w in want)
            {
                long n = sum <= have ? w : Math.Min(left, (long)Math.Ceiling((decimal)w * have / sum));
                left -= n;
                got.Add(n);
            }
            return got;
        }

        // Before the cannons become base-game mirrors: give the default row its body back (Convert.cs, RevertAll).
        internal static void RestoreDefault(SpaceMirrorOrShadeFacility f)
        {
            if (f == null || f.Targets == null) return;
            foreach (var t in f.Targets.Skip(1)) if (t != null) t.isDefault = false;   // full power ticks (FullPower.cs): the base game would lock these rows
            var d = Idle(f);
            var home = d != null && Body(d) == null && f.ObjectInfoData != null && f.ObjectInfoData.ObjectInfo != null ? f.ObjectInfoData.ObjectInfo.ParentObjectInfo : null;
            if (home == null) return;
            foreach (var t in f.Targets.Skip(1).Where(t => Body(t) == home).ToList())
            {
                d.mirrorsCount += t.mirrorsCount; d.allocatedCount += t.allocatedCount;
                f.Targets.Remove(t);
            }
            d.target = new IdForObjectInfo(home);
        }

        // ---- the targeting window ----

        static void BeforeOpen(object __0)
        {
            try { var f = __0 as SpaceMirrorOrShadeFacility; if (Ours(f)) Normalize(f); }
            catch (Exception e) { Warn("window", e); }
        }

        // The game only lets a row grow by what is "left"; take the missing cannons from Unassigned.
        static void BeforeCount(SpaceMirrorOrShadeFacility ___facility, List<MirrorTargetRow> ___mirrorTargetRows, MirrorTargetRow __0, string __1)
        {
            try
            {
                long want;
                if (!Ours(___facility) || !long.TryParse(__1, out want)) return;
                var idle = Idle(___facility);
                if (idle == null || __0.TargetInfo == idle) return;
                long free = ___facility.Quantity - ___facility.Targets.Where(t => t != null && t != __0.TargetInfo).Sum(t => t.mirrorsCount);
                long take = Math.Min(idle.mirrorsCount, want - free);
                if (take <= 0) return;
                idle.mirrorsCount -= take;
                var row = ___mirrorTargetRows.FirstOrDefault(r => r != null && r.TargetInfo == idle);
                if (row != null) row.SetData(idle);
            }
            catch (Exception e) { Warn("count", e); }
        }

        static void BeforeTrash(SpaceMirrorOrShadeFacility ___facility, MirrorTargetRow __0)
        {
            try
            {
                var idle = Ours(___facility) || MirrorLock.Applies(___facility) ? Idle(___facility) : null;   // mirrors: back to the body they orbit
                if (idle != null && __0.TargetInfo != idle) idle.mirrorsCount += Math.Max(0, __0.TargetInfo.mirrorsCount);
            }
            catch (Exception e) { Warn("remove", e); }
        }

        // The game leaves the orbited body out of the picker because its default row already has it.
        static void AllowHome(SpaceMirrorOrShadeFacility ___facility, MirrorTargetRow __0, ObjectInfo __1, ref bool __result)
        {
            try
            {
                if (__result || __1 == null || !Ours(___facility) || ___facility.ObjectInfoData == null) return;
                var at = ___facility.ObjectInfoData.ObjectInfo;
                if (at == null || __1 == at || __1 != at.ParentObjectInfo) return;
                __result = !___facility.Targets.Any(t => t != null && t != __0.TargetInfo && Body(t) == __1);
            }
            catch (Exception e) { Warn("picker", e); }
        }

        static void ShowName(MirrorTargetRow __instance, Target __0)
        {
            try
            {
                if (__0 != null && __0.isDefault && Body(__0) == null && !FullPower.HasBox(__instance)) __instance.TargetSearchField.Input1.SetTextWithoutNotify(Text);
            }
            catch (Exception e) { Warn("row", e); }
        }
    }
}
