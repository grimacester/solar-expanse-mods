// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Moons 1.5: captured asteroids free their belt slot.
// The game keeps its belts stocked per asteroid sub-type, not per belt (IL, build 27091798):
// ObjectInfoManager::SpawnAsteroidIfNeed (run from AddDestroyObject, i.e. when something is destroyed, never during a load)
// counts every live Asteroid-typed body of each respawn sub-type (C, D, H, M, S) and, for each sub-type under
// minCountAsteroidAfterThatSpawn (10), creates one new asteroid in the respawn group with the fewest members.
// ObjectInfoManager::ChangeParent (a push into orbit, replayed from listChangeParent on load) takes the body out of its
// group's member list, but the count above still includes it.
// cfg [Belts] CapturedReplacement:
//   OneForOne (1.5.1 default, player: "I want the game belts to do the same" as Kuiper/Centaurs): every asteroid captured out
//     of one of the game's respawn belts gets one new random asteroid in that belt. The replacement's name is derived from
//     the captured body (id + name), so a save already holding it is never given a second one (no side file; the game
//     saves the name in listCreatedObject, which it never shrinks).
//   TypeMinimum (1.5.0): captured asteroids stop counting in SpawnAsteroidIfNeed's tally; refills only below 10 of a type.
//   Off: the game's own rule.
// Either way the captured body is untouched: it stays in its new parent's moon list (bottom-bar popup) and in favourites
// (kept by id). Outer Belts groups (Kuiper Belt, Centaurs) are not respawn groups; Outer Belts 1.6.0 frees those itself.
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
        enum Mode { OneForOne, TypeMinimum, Off }
        static Mode mode = Mode.Off;
        internal static float checkAt = -1;
        static readonly Type tMgr = typeof(Manager.ObjectInfoManager);
        static readonly MethodInfo mCreate = AccessTools.Method(tMgr, "CreateDynamicAsteroid");
        static readonly MethodInfo mGone = AccessTools.Method(typeof(BeltSlots), nameof(Gone));
        static readonly Dictionary<int, ObjectInfoGroups> homeGroup = new Dictionary<int, ObjectInfoGroups>();
        static readonly HashSet<int> logged = new HashSet<int>();
        static HashSet<int> movedCache = new HashSet<int>();
        static int movedFrame = -1;
        static int warned;
        static readonly System.Random rng = new System.Random();

        internal static void Setup(Harmony h, ConfigFile cfg)
        {
            var s = cfg.Bind("Belts", "CapturedReplacement", "OneForOne",
                "What happens in an asteroid belt of the game (main belt, NEOs, ...) when you push one of its asteroids into orbit around a planet or moon. "
                + "OneForOne: a new random asteroid appears in that belt for each one captured (once per captured asteroid). "
                + "TypeMinimum: captured asteroids stop counting, but the game only adds new ones while it has fewer than 10 of a type. "
                + "Off: the game's own rule (captured asteroids keep counting). The captured asteroid itself always stays where you put it. "
                + "(Kuiper Belt and Centaurs: Outer Belts' FreeCapturedSlots.)").Value ?? "";
            try { mode = (Mode)Enum.Parse(typeof(Mode), s.Trim(), true); }
            catch { mode = Mode.OneForOne; Plugin.Log.LogWarning("Captured Moons: CapturedReplacement '" + s + "' unknown; using OneForOne"); }
            Plugin.Log.LogInfo("Captured Moons: captured belt asteroids: " + mode);
            if (mode == Mode.Off) return;
            try
            {
                if (mode == Mode.TypeMinimum)
                    h.Patch(AccessTools.Method(tMgr, "SpawnAsteroidIfNeed"), transpiler: new HarmonyMethod(typeof(BeltSlots), nameof(Transpiler)));
                h.Patch(AccessTools.Method(tMgr, "ChangeParent"), prefix: new HarmonyMethod(typeof(BeltSlots), nameof(ChangePre)));
                var after = AccessTools.Method(tMgr, "AfterLoadState");
                if (after != null) h.Patch(after, postfix: new HarmonyMethod(typeof(BeltSlots), nameof(AfterLoad)));
                else Plugin.Log.LogWarning("Captured Moons: AfterLoadState not found; asteroids captured before this load are not replaced");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Captured Moons: belt slot hooks failed (game updated?): " + e.Message); }
        }

        // TypeMinimum: in SpawnAsteroidIfNeed, "is destroyed" becomes "is destroyed or captured out of its belt".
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
            ObjectInfoGroups g;   // a stored group that is gone belongs to a save loaded earlier in this session
            try { if (__0 != null && __0.parentObjectInfoGropup != null && (!homeGroup.TryGetValue(__0.id, out g) || g == null)) homeGroup[__0.id] = __0.parentObjectInfoGropup; }
            catch { }
        }

        static void AfterLoad() { checkAt = Time.realtimeSinceStartup + 15f; }   // after Outer Belts has regrouped (~10 s)

        internal static void Captured(ObjectInfo o)
        {
            if (mode == Mode.Off || o == null || o.objectTypes != EObjectTypes.Asteroid) return;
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

        // Position of each moved body in that record (its latest move): the order of capture, the same after every load.
        internal static Dictionary<int, int> CaptureOrder()
        {
            var d = new Dictionary<int, int>(); int i = 0;
            var mgr = Mgr();
            var change = mgr == null ? null : Traverse.Create(mgr).Field("inGameChangeSystemData").GetValue();
            var list = change == null ? null : Traverse.Create(change).Field("listChangeParent").GetValue() as IEnumerable;
            if (list != null) foreach (var e in list) { if (e != null) d[Traverse.Create(e).Field("objectInfoToChangeID").GetValue<int>()] = i; i++; }
            return d;
        }

        static ObjectInfoGroups Home(ObjectInfo o)
        {
            if (o.parentObjectInfoGropup != null) return o.parentObjectInfoGropup;
            ObjectInfoGroups g; return homeGroup.TryGetValue(o.id, out g) ? g : null;
        }

        // Moved by the player, still orbiting a body, and its home is one of the game's own respawn belts.
        static bool Freed(ObjectInfo o)
        {
            if (mode == Mode.Off || o.parentObjectInfo == null || !MovedIds().Contains(o.id)) return false;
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

        static void Refill()
        {
            var mgr = Mgr();
            if (mgr == null || mCreate == null) return;
            var tm = Traverse.Create(mgr);
            var all = tm.Field("allObjectInfos").GetValue<List<ObjectInfo>>();
            var subTypes = (tm.Field("asteroidSubTypeNeedIfNotSpawn").GetValue() as IEnumerable);
            if (all == null || subTypes == null) return;
            var types = subTypes.Cast<object>().OfType<ObjectSubType>().Where(x => x != null).ToList();
            if (types.Count == 0) return;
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
            if (mode == Mode.OneForOne) OneForOne(mgr, tm, all, freed, types);
            else TypeMinimum(mgr, tm, all, freed, types);
        }

        // ---- OneForOne ----
        static readonly string[] letters = { "AB", "AM", "BG", "DE", "EX", "FL", "KB", "KH", "MP", "PC", "PW", "QI", "LU", "KU", "CE", "RT" };

        // Name of the replacement for a captured body, the same in every session: game style "XX0-0000".
        static string ReplacementName(ObjectInfo o)
        {
            uint h = 2166136261;
            foreach (char c in "beltslot|" + o.id + "|" + o.idTranslation) { h ^= c; h *= 16777619; }
            return letters[h % (uint)letters.Length] + ((h / 16) % 10) + "-" + (1000 + (h / 160) % 9000);
        }

        static HashSet<string> CreatedNames(Traverse tm, List<ObjectInfo> all)
        {
            var names = new HashSet<string>(all.Where(x => x != null && x.idTranslation != null).Select(x => x.idTranslation));
            var change = tm.Field("inGameChangeSystemData").GetValue();
            var list = change == null ? null : Traverse.Create(change).Field("listCreatedObject").GetValue() as IEnumerable;
            if (list != null)
                foreach (var e in list)
                {
                    var d = e == null ? null : Traverse.Create(e).Field("asteroidRandomCreateDynamicData").GetValue();
                    var n = d == null ? null : Traverse.Create(d).Field("nameAsteroid").GetValue<string>();
                    if (!string.IsNullOrEmpty(n)) names.Add(n);
                }
            return names;
        }

        static void OneForOne(object mgr, Traverse tm, List<ObjectInfo> all, List<ObjectInfo> freed, List<ObjectSubType> types)
        {
            var names = CreatedNames(tm, all);
            int minMass = tm.Field("asteroidGenerateMinMass").GetValue<int>(), maxMass = tm.Field("asteroidGenerateMaxMass").GetValue<int>();
            int made = 0;
            foreach (var src in freed)
            {
                var name = ReplacementName(src);
                if (names.Contains(name)) continue;   // replaced before (this session or saved)
                var g = Home(src);
                var st = types.FirstOrDefault(t => t == src.ObjectSubType) ?? types[rng.Next(types.Count)];
                // Same rolls as the game's own CreateDynamicAsteroid, only the name is ours.
                var given = new Manager.ObjectInfoManager.AsteroidRandomCreateDynamicData();
                var tg = Traverse.Create(given);
                tg.Field("aRandom").SetValue(R(0.9f, 1.1f));
                tg.Field("eccRandom").SetValue(R(0f, 0.25f));
                tg.Field("pRandom").SetValue(R(0.9f, 1.1f));
                tg.Field("omega_ucRandom").SetValue(R(0f, 360f));
                tg.Field("omega_lcRandom").SetValue(R(0f, 360f));
                tg.Field("inclinationRandom").SetValue(R(0f, 15f));
                tg.Field("massRandom").SetValue(maxMass > minMass ? UnityEngine.Random.Range(minMass, maxMass) : minMass);
                tg.Field("nameAsteroid").SetValue(name);
                var made1 = mCreate.Invoke(mgr, new object[] { g, st, null, given, -1 }) as ObjectInfo;
                if (made1 == null) { Plugin.Log.LogWarning("Captured Moons: could not create a replacement in " + g.ObjectName); return; }
                names.Add(name); made++;
                Plugin.Log.LogInfo("Captured Moons: new asteroid " + made1.ObjectName + " (" + st.name + ") in " + g.ObjectName + " replaces " + src.ObjectName + " (now orbits " + src.parentObjectInfo.ObjectName + ")");
            }
            if (made == 0) Plugin.Log.LogInfo("Captured Moons: all " + freed.Count + " captured belt asteroids already have their replacement");
        }

        static float R(float a, float b) { return UnityEngine.Random.Range(a, b); }

        // ---- TypeMinimum: what the game's SpawnAsteroidIfNeed does, for the sub-types captured asteroids were holding back ----
        static void TypeMinimum(object mgr, Traverse tm, List<ObjectInfo> all, List<ObjectInfo> freed, List<ObjectSubType> types)
        {
            int min = tm.Field("minCountAsteroidAfterThatSpawn").GetValue<int>();
            foreach (var st in types)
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
                    var made = mCreate.Invoke(mgr, new object[] { g, st, null, null, -1 }) as ObjectInfo;
                    if (made == null) { Plugin.Log.LogWarning("Captured Moons: could not create an asteroid in " + g.ObjectName); return; }
                    Plugin.Log.LogInfo("Captured Moons: new asteroid " + made.ObjectName + " in " + g.ObjectName + " (slot freed by " + src.ObjectName + ")");
                }
            }
        }
    }
}
