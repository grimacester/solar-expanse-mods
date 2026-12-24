// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Moons
// An asteroid or comet moved into orbit around a body becomes that body's child (the game adds it to the
// body's moon list), but the bottom bar's moon popup only shows moons and orbits, so it never appears there.
// This lets asteroids, comets, dwarf planets and protoplanets in a body's moon list show in that popup too,
// and redraws the bar as soon as something changes parent, instead of only on load.
// 1.1.0: an asteroid captured around a moon is listed under that moon's planet as well.
// 1.2.0: a chosen moon's orbit (cfg MoonOrbits, default Luna) is listed under its planet, right after the moon.
// 1.3.0: whole-asteroid pushes into a moon's orbit. The game hides the "whole asteroid" box when the
//        target is an orbit whose parent is a moon (ResourcesList::SetSpacecraft); cfg MoonOrbitCapture shows it.
// 1.4.0: an asteroid pushed into a moon's orbit was drawn circling the planet (Chariklo at Callisto showed in
//        Jupiter's orbit, though the game counted it as Callisto's). The game hangs the rock's 3D object on the target's
//        NBody and places it at a planet-sized fake distance. A second after it changes parent (push or load) the rock is
//        re-hung on the moon and pulled in to a moon-sized distance (cfg MoonOrbitPlacement).
// 1.4.1: 1.4.0 drew it inside Jupiter: the rock's holder was already under Callisto but offset back to Jupiter's centre
//        (log: 80 from Callisto, 12.6 from Jupiter). The holder now sits on the moon and the fake distance is set in world units.
// 1.4.2: 1.4.1 still drew it in Jupiter: the moon's NBody object sits at Jupiter's centre (holder local 0,0,0 but 80 from the
//        drawn moon). The holder now hangs on the moon's own drawn object, the rock sits on the far side of the moon from
//        the planet at a fifth of the moon-planet distance, and the game's orbit steering for it is switched off.
// 1.4.3: 1.4.2 kept the rock fixed beside the moon (it led Callisto round Jupiter). Now it circles the moon in the moon's orbit
//        plane, MoonOrbitSpeed times as fast as the moon goes round its planet (inner orbits are faster).
// 1.4.4: a fifth of the moon-planet distance looked far too wide (player: nearer Ganymede than Callisto on the inner side).
//        Distance is now MoonOrbitRadii (default 4) times the moon's drawn radius, capped at 8% of the moon-planet distance.
// 1.5.0: a captured asteroid frees its belt slot so the belt can grow a new one (BeltSlots.cs).
// 1.5.1: cfg [Belts] CapturedReplacement OneForOne (default): each asteroid captured out of a game belt gets one replacement there; TypeMinimum = 1.5.0.
// 1.6.0: an asteroid circling a moon is drawn at its true size next to that moon. The game draws nearly every moon at one size
//        (1.12 units, Mimas as big as Ganymede) but Ceres at 2.5, so 2002 MS4 (800 km) showed almost twice as wide as Ganymede.
//        cfg [Look] MoonOrbitTrueSize, MoonOrbitMinimumSize. Drawing only; it gets its old size back when it leaves the moon.
// 1.2.2: a body used up as a space elevator counterweight, or destroyed, leaves the popup at once (and stays out on load).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Data;
using Game.Info;

namespace CapturedMoons
{
    [BepInPlugin("com.grimacester.solarexpanse.capturedmoons", "Captured Moons", "1.6.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        static readonly HashSet<string> orbitMoons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool allMoonOrbits;

        void Awake()
        {
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            var cfg = Config.Bind("General", "MoonOrbits", "Luna",
                "Moons whose orbit is listed in their planet's bottom-bar popup, right after the moon. Comma-separated names, * for every moon, empty for none.").Value ?? "";
            foreach (var part in cfg.Split(','))
            {
                var name = part.Trim();
                if (name == "*") allMoonOrbits = true;
                else if (name.Length > 0) orbitMoons.Add(name);
            }

            var h = new Harmony("com.grimacester.solarexpanse.capturedmoons");
            int n = 0;
            if (Config.Bind("General", "MoonOrbitCapture", true,
                "Allow pushing a whole asteroid into the orbit of a moon (the base game only allows planet orbits). Physically fine: Callisto holds satellites out to ~50,000 km, Europa ~13,600 km.").Value)
            {
                try
                {
                    var set = AccessTools.Method(typeof(UIPlanMissionElements.ResourcesList), "SetSpacecraft");
                    h.Patch(set, prefix: new HarmonyMethod(typeof(MoonOrbit), "Pre"), finalizer: new HarmonyMethod(typeof(MoonOrbit), "Fin"));
                    Log.LogInfo("Captured Moons: whole-asteroid pushes into moon orbits allowed");
                }
                catch (Exception e) { Log.LogWarning("Captured Moons: moon-orbit capture hook failed: " + e.Message); }
            }
            orbitSpeed = Config.Bind("General", "MoonOrbitSpeed", 6f, "How many times faster a rock captured around a moon circles it than the moon circles its planet (0 = stays put).").Value;
            orbitRadii = Config.Bind("General", "MoonOrbitRadii", 4f, "How far a rock captured around a moon is drawn from it, in the moon's drawn radii (capped at 8% of the moon-planet distance).").Value;
            trueSize = Config.Bind("Look", "MoonOrbitTrueSize", true, "An asteroid or dwarf planet circling a moon is drawn at its true size next to that moon.").Value;
            minShare = Mathf.Clamp(Config.Bind("Look", "MoonOrbitMinimumSize", 0.06f, "Smallest drawn size with MoonOrbitTrueSize, as a share of the moon's size, so small rocks stay visible.").Value, 0.005f, 1f);
            placeFix = Config.Bind("General", "MoonOrbitPlacement", true,
                "Draw an asteroid captured around a moon next to that moon (the base game draws it circling the planet).").Value;
            var c = typeof(MajorObjectsDynamic).GetNestedType("<>c", BindingFlags.NonPublic);
            var filter = c != null ? AccessTools.Method(c, "<RenderMajorObjectsView>b__15_3") : null;
            if (filter != null && filter.ReturnType == typeof(bool))
            { h.Patch(filter, postfix: new HarmonyMethod(typeof(Plugin), nameof(FilterPost))); n++; }
            var perBody = AccessTools.Method(typeof(MajorObjectsDynamic), "<RenderMajorObjectsView>b__15_2");
            if (perBody != null)
                h.Patch(perBody, prefix: new HarmonyMethod(typeof(Plugin), nameof(BodyPre)), postfix: new HarmonyMethod(typeof(Plugin), nameof(BodyPost)));
            else Log.LogWarning("Captured Moons: per-body hook not found; objects orbiting moons and moon orbits won't be listed");
            var change = AccessTools.Method(typeof(Manager.ObjectInfoManager), "ChangeParent");
            if (change != null) { h.Patch(change, postfix: new HarmonyMethod(typeof(Plugin), nameof(ChangePost))); n++; }
            try
            {
                var built = AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "SpaceElevatorPrefab3dViewAfterBuild");
                if (built != null) h.Patch(built, postfix: new HarmonyMethod(typeof(Plugin), nameof(ElevatorPost)));
                else Log.LogWarning("Captured Moons: space elevator hook not found; a counterweight asteroid stays in the popup until reload");
            }
            catch (Exception e) { Log.LogWarning("Captured Moons: space elevator hook failed: " + e.Message); }
            try
            {
                var gone = AccessTools.Method(typeof(ObjectInfo), "VirtualDestroy", new[] { typeof(ObjectInfo) });
                if (gone != null) h.Patch(gone, postfix: new HarmonyMethod(typeof(Plugin), nameof(DestroyPost)));
                else Log.LogWarning("Captured Moons: destroy hook not found; a destroyed asteroid stays in the popup until reload");
            }
            catch (Exception e) { Log.LogWarning("Captured Moons: destroy hook failed: " + e.Message); }
            BeltSlots.Setup(h, Config);
            if (n == 2) Log.LogInfo("Captured Moons active; moon orbits listed for: "
                + (allMoonOrbits ? "every moon" : (orbitMoons.Count > 0 ? string.Join(", ", orbitMoons.ToArray()) : "none")));
            else Log.LogWarning("Captured Moons: only " + n + "/2 hooks found (game updated?)");
        }

        static bool Captured(ObjectInfo o)
        {
            if (o == null) return false;
            switch (o.objectTypes)
            {
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: return true;
                default: return false;
            }
        }

        // 1.2.2: gone from play: used as a space elevator counterweight, or destroyed (impact, scrap).
        static bool Gone(ObjectInfo o)
        {
            if (o == null) return true;
            try { return o.IsUseInSpaceElevator || o.IsInGameDestroy; }
            catch { return false; }
        }

        static void FilterPost(ObjectInfo __0, ref bool __result)
        {
            if (!Captured(__0)) return;
            __result = !Gone(__0);
        }

        // 1.2.0: is this moon one whose orbit goes in the planet's popup?
        static bool WantsOrbit(ObjectInfo m)
        {
            if (m == null || m.objectTypes != EObjectTypes.Moons) return false;
            if (allMoonOrbits) return true;
            if (orbitMoons.Count == 0) return false;
            try { return orbitMoons.Contains(m.ObjectName) || orbitMoons.Contains(m.TrueObjectName); }
            catch { return false; }
        }

        // The body's own orbit object (type Orbit), not a space station or interstellar yard, which are Orbit-type too.
        static bool IsPlainOrbit(ObjectInfo o)
        {
            return o != null && o.objectTypes == EObjectTypes.Orbit && !o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility;
        }

        // 1.1.0: something captured around a moon is listed under the planet too (at the end).
        // 1.2.0: so is the orbit of a moon named in MoonOrbits, right after that moon.
        // Added to the planet's moon list only while its bar icon is drawn, then taken out again.
        static void BodyPre(ObjectInfo __0, out List<ObjectInfo> __state)
        {
            __state = null;
            try
            {
                var moons = __0 != null ? __0.mounsObjectInfo : null;
                if (moons == null || moons.Count == 0) return;
                var tail = new List<ObjectInfo>();
                foreach (var m in moons.ToArray())
                {
                    if (m == null || m.mounsObjectInfo == null) continue;
                    bool wantOrbit = WantsOrbit(m);
                    var orbitsHere = new List<ObjectInfo>();
                    foreach (var g in m.mounsObjectInfo)
                    {
                        if (g == null || moons.Contains(g) || tail.Contains(g)) continue;
                        if (Captured(g)) { if (!Gone(g)) tail.Add(g); }
                        else if (wantOrbit && IsPlainOrbit(g)) orbitsHere.Add(g);
                    }
                    if (orbitsHere.Count > 0)
                    {
                        moons.InsertRange(moons.IndexOf(m) + 1, orbitsHere);
                        (__state = __state ?? new List<ObjectInfo>()).AddRange(orbitsHere);
                    }
                }
                if (tail.Count > 0)
                {
                    moons.AddRange(tail);
                    (__state = __state ?? new List<ObjectInfo>()).AddRange(tail);
                }
            }
            catch (Exception e)
            {
                Log.LogWarning("Nested listing skipped: " + e.Message);
                if (__state != null && __0 != null && __0.mounsObjectInfo != null)
                    foreach (var g in __state) __0.mounsObjectInfo.Remove(g);
                __state = null;
            }
        }

        static void BodyPost(ObjectInfo __0, List<ObjectInfo> __state)
        {
            if (__state == null || __0 == null || __0.mounsObjectInfo == null) return;
            foreach (var g in __state) __0.mounsObjectInfo.Remove(g);
        }

        static readonly MethodInfo mRedraw = AccessTools.Method(typeof(MajorObjectsDynamic), "InstanceOnCreateDynamicObjectInfo");
        static int logged;

        static void ChangePost(ObjectInfo __0, ObjectInfo __1)
        {
            if (logged++ < 20) Log.LogInfo((__0 != null ? __0.ObjectName : "?") + " now orbits " + (__1 != null ? __1.ObjectName : "?") + "; redrawing the bottom bar");
            Redraw(__0);
            BeltSlots.Captured(__0);
            if (placeFix && Captured(__0) && __1 != null && (__1.objectTypes == EObjectTypes.Moons || (__1.parentObjectInfo != null && __1.parentObjectInfo.objectTypes == EObjectTypes.Moons)))
                pending[__0] = Time.realtimeSinceStartup + 1f;
        }

        // ---- 1.4.0 moon placement ----
        static bool placeFix;
        static readonly Dictionary<ObjectInfo, float> pending = new Dictionary<ObjectInfo, float>();
        static readonly Type tFake = AccessTools.TypeByName("FakeObjectRotateAsRealObject");
        static readonly Type tOU = AccessTools.TypeByName("OrbitUniversal");
        static float nextCheck;
        void Update()
        {
            BeltSlots.Tick();
            if (trueSize && Time.realtimeSinceStartup >= nextSize) { nextSize = Time.realtimeSinceStartup + 1f; SizeTick(); }
            if (pending.Count == 0 || Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 0.5f;
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
            foreach (var kv in pending.ToList())
            {
                if (Time.realtimeSinceStartup < kv.Value) continue;
                pending.Remove(kv.Key);
                try { PlaceAtMoon(kv.Key); } catch (Exception e) { Log.LogWarning("Moon placement for " + kv.Key.ObjectName + " skipped: " + e.Message); }
            }
        }
        static string Chain(Transform t) { var parts = new List<string>(); for (int i = 0; t != null && i < 4; i++, t = t.parent) parts.Add(t.name); return string.Join(" < ", parts.ToArray()); }
        static void PlaceAtMoon(ObjectInfo a)
        {
            if (a == null || a.gameObject == null) return;
            var moon = a.parentObjectInfo;
            while (moon != null && moon.objectTypes != EObjectTypes.Moons) moon = moon.parentObjectInfo;
            if (moon == null || moon.parentObjectInfo == null) return;
            var planet = moon.parentObjectInfo;
            var fake = tFake == null ? null : a.gameObject.GetComponent(tFake);
            var holder = a.OldNBodyGameObject;
            var moonNb = moon.NBody; var planetNb = planet.NBody;
            float dMoonPlanet = Vector3.Distance(moon.transform.position, planet.transform.position);
            Log.LogInfo(string.Format("Moon placement {0}: before at {1:0.##} from {2}, {3:0.##} from {4} ({2}-{4} {5:0.##}); object {6}; holder {7}; moon NBody {8}; fake {9}",
                a.ObjectName, Vector3.Distance(a.transform.position, moon.transform.position), moon.ObjectName,
                Vector3.Distance(a.transform.position, planet.transform.position), planet.ObjectName, dMoonPlanet,
                Chain(a.transform), holder == null ? "none" : Chain(holder.transform),
                moonNb == null ? "none" : moonNb.name + (planetNb != null && moonNb == planetNb ? " (= planet's)" : ""),
                fake == null ? "none" : Traverse.Create(fake).Field("distanceFake").GetValue<float>().ToString("0.##")));
            Transform anchor = moon.transform;
            if (holder != null && holder.transform != anchor && !anchor.IsChildOf(holder.transform))
            {
                if (holder.transform.parent != anchor) holder.transform.SetParent(anchor, false);
                Log.LogInfo(string.Format("Moon placement {0}: holder was at local {1}, world {2:0.##} from {3}", a.ObjectName, holder.transform.localPosition, Vector3.Distance(holder.transform.position, moon.transform.position), moon.ObjectName));
                holder.transform.localPosition = Vector3.zero;
            }
            if (fake != null)
            {
                // the game steers the rock from an orbit object whose position is not the drawn moon's; place it ourselves instead
                Traverse.Create(fake).Field("orbitUniversal").SetValue(null);
                float rad = DrawnRadius(moon, a);
                float want = rad > 0f ? Mathf.Min(rad * orbitRadii, dMoonPlanet * 0.08f) : dMoonPlanet * 0.05f;
                Log.LogInfo(string.Format("Moon placement {0}: {1} drawn radius {2:0.###}, rock at {3:0.###}", a.ObjectName, moon.ObjectName, rad, want));
                float scale = holder != null ? Mathf.Abs(holder.transform.lossyScale.x) : Mathf.Abs(a.transform.parent != null ? a.transform.parent.lossyScale.x : 1f);
                if (scale < 1e-6f) scale = 1f;
                var tr = Traverse.Create(fake).Field("distanceFake");
                float df = want / scale;
                {
                    tr.SetValue(df);
                    var away = a.transform.parent != null ? a.transform.parent.InverseTransformDirection(moon.transform.position - planet.transform.position) : Vector3.right;
                    a.transform.localPosition = (away.sqrMagnitude > 0f ? away.normalized : Vector3.right) * df;
                    var info = a.changeParentDataAdditionalInfo;
                    if (info != null) Traverse.Create(info).Field("randomFakeDistance").SetValue(df);
                }
            }
            pendingAfter[a] = Time.realtimeSinceStartup + 2f;
            circling[a] = Vector3.zero;
        }
        static float orbitSpeed, orbitRadii;
        static float DrawnRadius(ObjectInfo moon, ObjectInfo skip)
        {
            float best = 0f;
            foreach (var rd in moon.GetComponentsInChildren<Renderer>())
            {
                if (rd == null || !rd.enabled || (skip != null && rd.transform.IsChildOf(skip.transform)) || rd is LineRenderer || rd is TrailRenderer || rd.GetType().Name == "ParticleSystemRenderer") continue;
                best = Mathf.Max(best, rd.bounds.extents.magnitude / 1.732f);
            }
            return best;
        }
        static readonly Dictionary<ObjectInfo, Vector3> circling = new Dictionary<ObjectInfo, Vector3>();
        static int circleErr;
        static void Circle()
        {
            if (circling.Count == 0 || orbitSpeed <= 0f) return;
            foreach (var a in circling.Keys.ToList())
            {
                try
                {
                    if (a == null || a.gameObject == null) { circling.Remove(a); continue; }
                    var moon = a.parentObjectInfo;
                    while (moon != null && moon.objectTypes != EObjectTypes.Moons) moon = moon.parentObjectInfo;
                    if (moon == null || moon.parentObjectInfo == null) { circling.Remove(a); continue; }
                    Vector3 dir = moon.transform.position - moon.parentObjectInfo.transform.position, last = circling[a];
                    circling[a] = dir;
                    if (last == Vector3.zero || dir == last) continue;
                    var q = Quaternion.FromToRotation(last, dir); float ang; Vector3 axis;
                    q.ToAngleAxis(out ang, out axis);
                    if (ang > 180f) ang -= 360f;
                    if (Mathf.Abs(ang) < 1e-6f || Mathf.Abs(ang) > 30f) continue;   // skip a jump (camera/scene change)
                    var off = a.transform.position - moon.transform.position;
                    a.transform.position = moon.transform.position + Quaternion.AngleAxis(ang * orbitSpeed, axis) * off;
                }
                catch (Exception e) { circling.Remove(a); if (circleErr++ < 3) Log.LogWarning("Moon orbit motion stopped: " + e.Message); }
            }
        }
        // ---- 1.6.0 true size beside a moon ----
        static bool trueSize; static float minShare, nextSize; static int sizeErr;
        class Sized { public Transform t; public Vector3 before, after; }
        static readonly Dictionary<ObjectInfo, List<Sized>> sized = new Dictionary<ObjectInfo, List<Sized>>();
        static ObjectInfo MoonOf(ObjectInfo a)
        {
            var m = a.parentObjectInfo;
            while (m != null && m.objectTypes != EObjectTypes.Moons) m = m.parentObjectInfo;
            return m;
        }
        // Drawn radius of a body's own model, whatever way it is turned.
        static float ModelRadius(Renderer r)
        {
            var mf = r == null ? null : r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return 0f;
            return Vector3.Scale(mf.sharedMesh.bounds.extents, r.transform.lossyScale).magnitude / 1.732f;
        }
        // The game starts every generated asteroid at radius 455 km. When that is still there, use the diameter on the body
        // (Outer Belts puts the real one there) instead.
        const float DefaultKm = 455f;
        static float RealRadius(ObjectInfo a)
        {
            float km = a.RadiusKM;
            if (Mathf.Abs(km - DefaultKm) > 0.5f) return km;
            if (a.SolarBody != null && a.SolarBody.radiusKm > 0f && Mathf.Abs((float)a.SolarBody.radiusKm - DefaultKm) > 0.5f) return (float)a.SolarBody.radiusKm;
            return a.diameter.HasValue && a.diameter.Value > 0f ? a.diameter.Value / 2f : km;
        }
        // Once a second: Outer Belts sets its bodies' size some time after a load, so one pass would be undone.
        static void SizeTick()
        {
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
            foreach (var a in sized.Keys.ToList())
            {
                if (a == null || a.gameObject == null) { sized.Remove(a); continue; }
                if (MoonOf(a) != null) continue;
                foreach (var s in sized[a]) if (s.t != null && s.t.localScale == s.after) s.t.localScale = s.before;
                sized.Remove(a);
            }
            foreach (var a in circling.Keys.ToList())
            {
                try
                {
                    if (a == null || a.gameObject == null) continue;
                    var moon = MoonOf(a);
                    if (moon == null) continue;
                    float moonR = ModelRadius(moon.viewRener), rockR = ModelRadius(a.viewRener);
                    if (moonR <= 0f) moonR = DrawnRadius(moon, a);
                    float moonKm = moon.RadiusKM, rockKm = RealRadius(a);
                    if (moonR <= 0f || rockR <= 0f || moonKm <= 0f || rockKm <= 0f) continue;
                    float share = Mathf.Max(rockKm / moonKm, minShare), f = share * moonR / rockR;
                    if (f > 0.99f) continue;   // only ever smaller than the size it already has
                    var list = new List<Sized>();
                    foreach (var r in new Renderer[] { a.viewRener, a.viewLOD1, a.viewLOD2 })
                    {
                        if (r == null || list.Any(s => r.transform.IsChildOf(s.t))) continue;   // a child shrinks along
                        var s1 = new Sized { t = r.transform, before = r.transform.localScale };
                        s1.after = s1.before * f;
                        list.Add(s1);
                    }
                    foreach (var s in list) s.t.localScale = s.after;
                    sized[a] = list;
                    Log.LogInfo(string.Format("True size {0}: {1:0} km beside {2} {3:0} km, drawn {4:0.###} -> {5:0.###} wide next to {6:0.###} ({7} models; game radius {8:0.#}, own diameter {9})",
                        a.ObjectName, 2 * rockKm, moon.ObjectName, 2 * moonKm, 2 * rockR, 2 * ModelRadius(a.viewRener), 2 * moonR, list.Count, a.RadiusKM, a.diameter.HasValue ? a.diameter.Value.ToString("0.#") : "none"));
                }
                catch (Exception e) { if (sizeErr++ < 3) Log.LogWarning("True size skipped: " + e.Message); }
            }
        }

        static readonly Dictionary<ObjectInfo, float> pendingAfter = new Dictionary<ObjectInfo, float>();
        void LateUpdate()
        {
            Circle();
            if (pendingAfter.Count == 0) return;
            foreach (var kv in pendingAfter.ToList())
            {
                if (Time.realtimeSinceStartup < kv.Value) continue;
                pendingAfter.Remove(kv.Key);
                var a = kv.Key; var moon = a == null ? null : a.parentObjectInfo;
                while (moon != null && moon.objectTypes != EObjectTypes.Moons) moon = moon.parentObjectInfo;
                if (a == null || moon == null || moon.parentObjectInfo == null) continue;
                Log.LogInfo(string.Format("Moon placement {0}: now {1:0.##} from {2}, {3:0.##} from {4}; object {5}",
                    a.ObjectName, Vector3.Distance(a.transform.position, moon.transform.position), moon.ObjectName,
                    Vector3.Distance(a.transform.position, moon.parentObjectInfo.transform.position), moon.parentObjectInfo.ObjectName, Chain(a.transform)));
            }
        }

        static void Redraw(ObjectInfo o)
        {
            try
            {
                var bar = UnityEngine.Object.FindObjectOfType<MajorObjectsDynamic>();
                if (bar != null && mRedraw != null) mRedraw.Invoke(bar, new object[] { o });
            }
            catch (Exception e) { Log.LogWarning("Bottom bar redraw skipped: " + e.Message); }
        }

        // 1.2.2: the game takes the counterweight asteroid out of the planet's moon list but never redraws the
        // popup (vanilla never shows asteroids there). Take it out of any moon list it is still in, then redraw.
        // Runs on build and again on load (FacilityBonus.OnLoadState calls it too).
        static readonly FieldInfo fAsteroid = AccessTools.Field(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "asteroid");
        static void ElevatorPost(object __instance)
        {
            try
            {
                var a = fAsteroid != null ? fAsteroid.GetValue(__instance) as ObjectInfo : null;
                if (a == null) return;
                int removed = 0;
                for (var p = a.parentObjectInfo; p != null; p = p.parentObjectInfo)
                    if (p.mounsObjectInfo != null) while (p.mounsObjectInfo.Remove(a)) removed++;
                Log.LogInfo(a.ObjectName + " is a space elevator counterweight; left out of the bottom-bar popup"
                    + (removed > 0 ? " (" + removed + " stale moon-list entries removed)" : ""));
                Redraw(a);
            }
            catch (Exception e) { Log.LogWarning("Space elevator counterweight cleanup skipped: " + e.Message); }
        }

        // 1.2.2: an asteroid destroyed in play (impact, scrap) leaves the popup without waiting for a reload.
        static void DestroyPost(ObjectInfo __instance)
        {
            try
            {
                if (!Captured(__instance) || Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
                Log.LogInfo(__instance.ObjectName + " destroyed; redrawing the bottom bar");
                Redraw(__instance);
            }
            catch (Exception e) { Log.LogWarning("Destroy redraw skipped: " + e.Message); }
        }
    }

    // While the plan-mission cargo list decides whether to show "whole asteroid", a moon whose orbit is the target counts as a planet.
    static class MoonOrbit
    {
        static ObjectInfo moon; static int logs;
        static readonly Dictionary<string, MemberInfo> members = new Dictionary<string, MemberInfo>();
        static object Get(object o, string name)
        {
            if (o == null) return null;
            var t = o.GetType(); var key = t.FullName + "." + name; MemberInfo mi;
            if (!members.TryGetValue(key, out mi))   // 1.4.5: look up once (AccessTools.Property logged a warning on every call)
            {
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                mi = (MemberInfo)AccessTools.GetDeclaredFields(t).FirstOrDefault(x => x.Name == name);
                for (var bt = t; mi == null && bt != null; bt = bt.BaseType) mi = (MemberInfo)bt.GetField(name, all | BindingFlags.DeclaredOnly) ?? bt.GetProperty(name, all | BindingFlags.DeclaredOnly);
                members[key] = mi;
            }
            var p = mi as PropertyInfo; if (p != null) return p.GetValue(o, null);
            var f = mi as FieldInfo; return f != null ? f.GetValue(o) : null;
        }
        static void Pre(object __instance)
        {
            moon = null;
            try
            {
                var target = Get(Get(Get(__instance, "tabCargo"), "PlanMissionWindow"), "PMMissionParameter");
                var oi = Get(target, "Target") as ObjectInfo;
                if (oi == null || oi.objectTypes != EObjectTypes.Orbit || oi.parentObjectInfo == null || oi.parentObjectInfo.objectTypes != EObjectTypes.Moons) return;
                moon = oi.parentObjectInfo;
                moon.objectTypes = EObjectTypes.Planet;
                if (logs++ < 5) Plugin.Log.LogInfo("Captured Moons: whole asteroid offered for " + oi.ObjectName);
            }
            catch (Exception e) { moon = null; if (logs++ < 5) Plugin.Log.LogWarning("Captured Moons: moon-orbit check skipped: " + e.Message); }
        }
        static Exception Fin(Exception __exception)
        {
            if (moon != null) { moon.objectTypes = EObjectTypes.Moons; moon = null; }
            return __exception;
        }
    }
}
