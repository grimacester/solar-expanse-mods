// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Moons 1.5.0: captured asteroids free their belt slot (Frank 2026-12-21).
// The game keeps its belts stocked per asteroid sub-type, not per belt (IL, build 27091798):
// ObjectInfoManager::SpawnAsteroidIfNeed (run from AddDestroyObject, i.e. when something is destroyed, never during a load)
// counts every live Asteroid-typed body of each respawn sub-type (C, D, H, M, S) and, for each sub-type under
// minCountAsteroidAfterThatSpawn (10), creates one new asteroid in the respawn group with the fewest members.
// ObjectInfoManager::ChangeParent (a push into orbit, replayed from listChangeParent on load) already takes the body out of
// its group's member list, but the count above still includes it, so a rock parked at Mars blocks a new one forever.
// Here a captured body (moved by the player, still orbiting a body, home group one of the game's respawn belts) is no
// longer counted, and the game's check runs right after a capture and once after each load, so the belt refills at once.
// The body itself is untouched: it stays in its new parent's moon list (bottom-bar popup) and in favourites (kept by id).
// Outer Belts groups (Kuiper Belt, Centaurs) are not respawn groups; Outer Belts 1.6.0 frees those slots itself.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Data;
using Game.Info;
using ScriptableObjectScripts;

namespace CapturedMoons
{
    static class BeltSlots
    {
        internal static ConfigEntry<bool> On;
        internal static float checkAt = -1;
        static readonly Type tMgr = typeof(Manager.ObjectInfoManager);
        static readonly MethodInfo mCreate = AccessTools.Method(tMgr, "CreateDynamicAsteroid");
        static readonly MethodInfo mGone = AccessTools.Method(typeof(BeltSlots), nameof(Gone));
        static readonly Dictionary<int, ObjectInfoGroups> homeGroup = new Dictionary<int, ObjectInfoGroups>();
        static readonly HashSet<int> logged = new HashSet<int>();
        static HashSet<int> movedCache = new HashSet<int>();
        static int movedFrame = -1;
        static int warned;

        internal static void Setup(Harmony h, ConfigFile cfg)
        {
            On = cfg.Bind("Belts", "FreeBeltSlots", true,
                "An asteroid pushed into orbit around a planet or moon no longer counts as a member of its asteroid belt, so the belt can grow a new random asteroid in its place (the game keeps at least 10 asteroids of each type). The captured asteroid itself stays where you put it. false = the game's own rule (captured asteroids keep counting).");
            if (!On.Value) { Plugin.Log.LogInfo("Captured Moons: FreeBeltSlots off (captured asteroids keep counting toward their belt)"); return; }
            try
            {
                var spawn = AccessTools.Method(tMgr, "SpawnAsteroidIfNeed");
                h.Patch(spawn, transpiler: new HarmonyMethod(typeof(BeltSlots), nameof(Transpiler)));
                var change = AccessTools.Method(tMgr, "ChangeParent");
                h.Patch(change, prefix: new HarmonyMethod(typeof(BeltSlots), nameof(ChangePre)));
                var after = AccessTools.Method(tMgr, "AfterLoadState");
                if (after != null) h.Patch(after, postfix: new HarmonyMethod(typeof(BeltSlots), nameof(AfterLoad)));
                else Plugin.Log.LogWarning("Captured Moons: AfterLoadState not found; freed belt slots refill only after the next capture or destroyed asteroid");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Captured Moons: belt slot hooks failed (game updated?): " + e.Message); }
        }

        // In SpawnAsteroidIfNeed, "is destroyed" becomes "is destroyed or captured out of its belt".
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(ObjectInfo), "IsInGameDestroy");
            int n = 0;
            foreach (var c in instructions)
            {
                if (getter != null && c.Calls(getter)) { c.opcode = OpCodes.Call; c.operand = mGone; n++; }
                yield return c;
            }
            if (n == 1) Plugin.Log.LogInfo("Captured Moons: captured asteroids no longer count toward their belt");
            else Plugin.Log.LogWarning("Captured Moons: belt count hook matched " + n + " places, expected 1 (game updated?)");
        }

        public static bool Gone(ObjectInfo o)
        {
            if (o == null) return true;
            if (o.IsInGameDestroy) return true;
            try { return Freed(o); } catch { return false; }
        }

        // Remember the home group before the game moves a body (a second move clears parentObjectInfoGropup).
        static void ChangePre(ObjectInfo __0)
        {
            try { if (__0 != null && __0.parentObjectInfoGropup != null && !homeGroup.ContainsKey(__0.id)) homeGroup[__0.id] = __0.parentObjectInfoGropup; }
            catch { }
        }

        static void AfterLoad() { checkAt = Time.realtimeSinceStartup + 15f; }   // after Outer Belts has regrouped (~10 s)

        internal static void Captured(ObjectInfo o)
        {
            if (On == null || !On.Value || o == null || o.objectTypes != EObjectTypes.Asteroid) return;
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
            checkAt = Time.realtimeSinceStartup + 3f;   // let the landing finish first
        }

        static object Mgr()
        {
            var p = AccessTools.Property(tMgr.BaseType, "Instance");
            return p == null ? null : p.GetValue(null, null);
        }

        // Bodies the player moved: the game's own record, saved and replayed on load.
        static HashSet<int> MovedIds()
        {
            if (movedFrame == Time.frameCount) return movedCache;
            var ids = new HashSet<int>();
            var mgr = Mgr();
            var change = mgr == null ? null : Traverse.Create(mgr).Field("inGameChangeSystemData").GetValue();
            var list = change == null ? null : Traverse.Create(change).Field("listChangeParent").GetValue() as IEnumerable;
            if (list != null) foreach (var e in list) if (e != null) ids.Add(Traverse.Create(e).Field("objectInfoToChangeID").GetValue<int>());
            movedCache = ids; movedFrame = Time.frameCount;
            return ids;
        }

        static ObjectInfoGroups Home(ObjectInfo o)
        {
            if (o.parentObjectInfoGropup != null) return o.parentObjectInfoGropup;
            ObjectInfoGroups g; return homeGroup.TryGetValue(o.id, out g) ? g : null;
        }

        // Moved by the player, still orbiting a body, and its home is one of the game's own respawn belts.
        static bool Freed(ObjectInfo o)
        {
            if (On == null || !On.Value || o.parentObjectInfo == null || !MovedIds().Contains(o.id)) return false;
            var g = Home(o);
            return g != null && g.ISParentSpawnRandomAsteroid;
        }

        internal static void Tick()
        {
            if (checkAt < 0 || Time.realtimeSinceStartup < checkAt) return;
            checkAt = -1;
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) { checkAt = Time.realtimeSinceStartup + 5f; return; }
            try { Refill(); }
            catch (Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Captured Moons: belt slot check failed: " + e); }
        }

        // Log each freed body once, make sure it is out of its group's member list, then do what the game's
        // SpawnAsteroidIfNeed does for the sub-types that captured asteroids were holding back.
        static void Refill()
        {
            var mgr = Mgr();
            if (mgr == null || mCreate == null) return;
            var tm = Traverse.Create(mgr);
            var all = tm.Field("allObjectInfos").GetValue<List<ObjectInfo>>();
            var subTypes = (tm.Field("asteroidSubTypeNeedIfNotSpawn").GetValue() as IEnumerable);
            int min = tm.Field("minCountAsteroidAfterThatSpawn").GetValue<int>();
            if (all == null || subTypes == null) return;
            var freed = all.Where(o => o != null && o.objectTypes == EObjectTypes.Asteroid && !o.IsInGameDestroy && Freed(o)).ToList();
            foreach (var o in freed)
            {
                var g = Home(o);
                var members = Traverse.Create(g).Field("objectInGroup").GetValue<List<ObjectInfo>>();
                if (members != null && members.Remove(o)) Plugin.Log.LogInfo("Captured Moons: took " + o.ObjectName + " out of " + g.ObjectName + "'s member list");
                if (logged.Add(o.id))
                    Plugin.Log.LogInfo("freed belt slot: " + o.ObjectName + " from " + g.ObjectName + " (now orbits " + o.parentObjectInfo.ObjectName + ")");
            }
            if (freed.Count == 0) return;
            foreach (ObjectSubType st in subTypes.Cast<object>().OfType<ObjectSubType>())
            {
                var mine = freed.Where(o => o.ObjectSubType == st).ToList();
                if (mine.Count == 0) continue;
                int count = all.Count(o => o != null && o.objectTypes == EObjectTypes.Asteroid && o.ObjectSubType == st && !Gone(o));
                int make = Math.Min(mine.Count, min - count);
                Plugin.Log.LogInfo(string.Format("Captured Moons: belt asteroids of type {0}: {1} in the belts, {2} captured (not counted), game keeps at least {3}: {4}",
                    st.name, count, mine.Count, min, make > 0 ? "spawning " + make : "none needed"));
                for (int k = 0; k < make; k++)
                {
                    var src = mine[k % mine.Count];
                    var g = Home(src);
                    var args = new object[] { g, st, null, null, -1 };
                    var made = mCreate.Invoke(mgr, args) as ObjectInfo;
                    if (made == null) { Plugin.Log.LogWarning("Captured Moons: could not create an asteroid in " + g.ObjectName); return; }
                    Plugin.Log.LogInfo("Captured Moons: new asteroid " + made.ObjectName + " in " + g.ObjectName + " (slot freed by " + src.ObjectName + ")");
                }
            }
        }
    }
}
