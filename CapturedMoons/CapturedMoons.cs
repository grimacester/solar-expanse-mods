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
// 1.6.0: an asteroid circling a moon is sized against that moon. The game draws nearly every moon at one size (1.12 units,
//        Mimas as big as Ganymede) but Ceres at 2.5, so 2002 MS4 (800 km) showed almost twice as wide as Ganymede.
// 1.6.2: the asteroid at the end of a space elevator keeps the size the game gives it. It is the only thing the game draws there
// (the elevator's own model is just the cable and a small climber), and 1.6.0 shrank it like any captured rock: at Mars, whose
// largest moon is tiny, to 0.045 wide, so the elevator seemed to end in nothing.
// 1.6.1: sizes in between (player: exaggerated some, but never larger than the body it orbits). Drawn size = real size ratio to
//        the power SizeCurve (0.5: a body a quarter as wide is drawn half as wide). The game's equally drawn moons follow the
//        same curve, and so does a body captured around a planet that has a bigger moon. Models only ever shrink. cfg [Look].
// 1.7.0: all bodies captured around one planet or moon share one plane and one direction, each on its own orbit (SharedOrbits.cs).
// 1.8.0: the trash button also deletes mined-out small moons, contract asteroids and comets (Discard.cs).
// 1.8.1: captured moons keep outside a planet's mirrors, shades and cannons (1.7.0 only did so around moons), so mirrors behind the planet have room.
// 1.9.0: more room between captured moons, by how strongly they pull on each other (SharedOrbits.cs).
// 1.10.0: order of the bottom bar's popup: stations right after their body's orbit, bodies captured around a moon right after that moon.
// 1.10.5: trash button: what you have on a captured asteroid or comet goes to the orbit of what it circles, as for moons, and the question
//        says what is lost on one that circles the star (Discard.cs). "Luna" in MoonOrbits works in every language. An asteroid at the end
//        of a moon's space elevator stays on its cable. ResizeMoons = false no longer leaves captured bodies around planets unsized.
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
    [BepInPlugin("com.grimacester.solarexpanse.capturedmoons", "Captured Moons", "1.10.5")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        static readonly HashSet<string> orbitMoons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool allMoonOrbits;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            Logger.LogInfo(ModCredit.Line);
            Log = Logger;
            var cfg = Config.Bind("General", "MoonOrbits", "Luna",
                "Moons whose orbit is listed in their planet's bottom-bar popup, right after the moon. Comma-separated names (English or as the game shows them), * for every moon, empty for none.").Value ?? "";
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
            sizeOn = Config.Bind("Look", "SizeByRadius", true, "Captured bodies and the moons the game draws all at one size get a drawn size that follows their real size. Off = the game's sizes.").Value;
            sizeCurve = Mathf.Clamp(Config.Bind("Look", "SizeCurve", 0.5f, "How strongly drawn size follows real size: 1 = true to scale, 0 = all the same. 0.5: a body a quarter as wide is drawn half as wide.").Value, 0f, 1f);
            sizeMoons = Config.Bind("Look", "ResizeMoons", true, "Also resize the game's own moons (off = only captured bodies).").Value;
            moonMin = Mathf.Clamp(Config.Bind("Look", "SmallestMoon", 0.25f, "Smallest drawn size of a moon, as a share of the largest such moon.").Value, 0.01f, 1f);
            rockMin = Mathf.Clamp(Config.Bind("Look", "SmallestCaptured", 0.12f, "Smallest drawn size of a captured body, as a share of the moon it is sized against.").Value, 0.005f, MaxShare);
            placeFix = Config.Bind("General", "MoonOrbitPlacement", true,
                "Draw an asteroid captured around a moon next to that moon (the base game draws it circling the planet).").Value;
            var c = typeof(MajorObjectsDynamic).GetNestedType("<>c", BindingFlags.NonPublic);
            var filter = c != null ? AccessTools.Method(c, "<RenderMajorObjectsView>b__15_3") : null;
            if (filter != null && filter.ReturnType == typeof(bool))
            { h.Patch(filter, postfix: new HarmonyMethod(typeof(Plugin), nameof(FilterPost))); n++; }
            var perBody = AccessTools.Method(typeof(MajorObjectsDynamic), "<RenderMajorObjectsView>b__15_2");
            if (perBody != null)
                h.Patch(perBody, prefix: new HarmonyMethod(typeof(Plugin), nameof(BodyPre)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(BodyFin)));
            else Log.LogWarning("Captured Moons: per-body hook not found; objects orbiting moons and moon orbits won't be listed");
            var change = AccessTools.Method(typeof(Manager.ObjectInfoManager), "ChangeParent");
            if (change != null) { h.Patch(change, postfix: new HarmonyMethod(typeof(Plugin), nameof(ChangePost))); n++; }
            try
            {
                var built = AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "SpaceElevatorPrefab3dViewAfterBuild");
                if (built != null) h.Patch(built, postfix: new HarmonyMethod(typeof(Plugin), nameof(ElevatorPost)));
                else Log.LogWarning("Captured Moons: space elevator hook not found; a counterweight asteroid stays in the popup until reload");
                var scrap = AccessTools.Method(typeof(Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.FacilityBonus), "Scrap", new[] { typeof(long), typeof(bool) });
                if (scrap != null) h.Patch(scrap, postfix: new HarmonyMethod(typeof(Plugin), nameof(ScrapPost)) { priority = Priority.Last });
                else Log.LogWarning("Captured Moons: space elevator scrap hook not found; its asteroid is back in the popup only after a reload");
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
            SharedOrbits.Setup(h, Config);
            Discard.Setup(h, Config);
            if (n == 2) Log.LogInfo("Captured Moons active; moon orbits listed for: "
                + (allMoonOrbits ? "every moon" : (orbitMoons.Count > 0 ? string.Join(", ", orbitMoons.ToArray()) : "none")));
            else Log.LogWarning("Captured Moons: only " + n + "/2 hooks found (game updated?)");
        }

        internal static bool Captured(ObjectInfo o)
        {
            if (o == null) return false;
            switch (o.objectTypes)
            {
                case EObjectTypes.Asteroid: case EObjectTypes.Comet: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: return true;
                default: return false;
            }
        }

        // 1.2.2: gone from play: used as a space elevator counterweight, or destroyed (impact, scrap).
        internal static bool Gone(ObjectInfo o)
        {
            if (o == null) return true;
            try { return AtElevator(o) || o.IsInGameDestroy; }
            catch { return false; }
        }

        // The end of a finished elevator. The game never takes its own mark back when the elevator is scrapped, only the connection.
        internal static bool AtElevator(ObjectInfo o) { return o.IsUseInSpaceElevator && o.SpaceElevatorConnection != null; }

        // Hangs on an elevator's cable, finished or being built: the game places it there and switches off its circling.
        static bool OnCable(ObjectInfo o)
        {
            if (o.SpaceElevatorConnection == null) return false;
            var fake = tFake == null ? null : o.gameObject.GetComponent(tFake) as Behaviour;
            return o.IsUseInSpaceElevator || (fake != null && !fake.enabled);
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
            try
            {
                if (orbitMoons.Contains(m.ObjectName) || orbitMoons.Contains(m.TrueObjectName)) return true;
                // the name in the game's own key, e.g. CelestialBodiesNames.Phobos, is the English one; only Luna's is "Moon"
                var key = m.idTranslation ?? "";
                key = key.Substring(key.LastIndexOf('.') + 1);
                return orbitMoons.Contains(key) || (key == "Moon" && orbitMoons.Contains("Luna"));
            }
            catch { return false; }
        }

        // The body's own orbit object (type Orbit), not a space station or interstellar yard, which are Orbit-type too.
        internal static bool IsPlainOrbit(ObjectInfo o)
        {
            return o != null && o.objectTypes == EObjectTypes.Orbit && !o.InterstellarConstructionFacilityOrSpaceStationConstructionFacility;
        }

        // 1.1.0: something captured around a moon is listed under the planet too.
        // 1.2.0: so is the orbit of a moon named in MoonOrbits, right after that moon.
        // 1.10.0: the popup's order: a body's stations right after its orbit, whatever circles a moon right after that moon.
        // The game draws the list as it is (first entry at the bottom), and a station or captured body joins at its end.
        // The planet's moon list holds this order only while its bar icon is drawn, then gets its own back.
        static void BodyPre(ObjectInfo __0, out List<ObjectInfo> __state)
        {
            __state = null;
            try
            {
                var moons = __0 != null ? __0.mounsObjectInfo : null;
                if (moons == null || moons.Count == 0) return;
                var order = BarOrder(moons);
                if (order.SequenceEqual(moons)) return;
                __state = new List<ObjectInfo>(moons);
                moons.Clear();
                moons.AddRange(order);
            }
            catch (Exception e) { Log.LogWarning("Bar order skipped: " + e.Message); }
        }

        static List<ObjectInfo> BarOrder(List<ObjectInfo> moons)
        {
            // Stations move only when the body has an orbit entry to stand next to.
            int orbit = moons.FindIndex(IsPlainOrbit);
            var stations = orbit < 0 ? new List<ObjectInfo>() : moons.Where(IsStation).ToList();
            var order = new List<ObjectInfo>();
            for (int i = 0; i < moons.Count; i++)
            {
                var m = moons[i];
                if (!stations.Contains(m)) order.Add(m);
                if (i == orbit) order.AddRange(stations);
                if (m == null || m.mounsObjectInfo == null) continue;
                if (WantsOrbit(m)) order.AddRange(m.mounsObjectInfo.Where(g => IsPlainOrbit(g) && !moons.Contains(g)));
                order.AddRange(m.mounsObjectInfo.Where(g => Captured(g) && !Gone(g) && !moons.Contains(g)));
            }
            return order;
        }

        static bool IsStation(ObjectInfo o) { return o != null && o.objectTypes == EObjectTypes.Orbit && !IsPlainOrbit(o); }

        // A finalizer, so the list is put back even when drawing fails.
        static void BodyFin(ObjectInfo __0, List<ObjectInfo> __state)
        {
            if (__state == null || __0 == null || __0.mounsObjectInfo == null) return;
            __0.mounsObjectInfo.Clear();
            __0.mounsObjectInfo.AddRange(__state);
        }

        static readonly MethodInfo mRedraw = AccessTools.Method(typeof(MajorObjectsDynamic), "InstanceOnCreateDynamicObjectInfo");
        static int logged;

        static void ChangePost(ObjectInfo __0, ObjectInfo __1)
        {
            if (logged++ < 20) Log.LogInfo((__0 != null ? __0.ObjectName : "?") + " now orbits " + (__1 != null ? __1.ObjectName : "?") + "; redrawing the bottom bar");
            Redraw(__0);
            BeltSlots.Captured(__0);
            if (Captured(__0)) { captives.Add(__0); SharedOrbits.Soon(); }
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
            if (sizeOn && Time.realtimeSinceStartup >= nextSize) { nextSize = Time.realtimeSinceStartup + 1f; SizeTick(); }
            SizeSome();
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
            if (a == null || a.gameObject == null || OnCable(a)) return;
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
        internal static float orbitSpeed, orbitRadii;
        internal static float DrawnRadius(ObjectInfo moon, ObjectInfo skip)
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
                    if (SharedOrbits.Handles(a) || OnCable(a)) { circling[a] = Vector3.zero; continue; }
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
        // ---- 1.6.0 / 1.6.1 drawn sizes ----
        const float MaxShare = 0.9f;   // a captured body is always drawn smaller than the moon it circles
        static bool sizeOn, sizeMoons; static float sizeCurve, moonMin, rockMin, nextSize; static int sizeErr;
        class Sized { public Transform t; public Vector3 before, after; public LODGroup lod; public float lodBefore; public ObjectInfo beside; public float firstR; }
        static readonly Dictionary<ObjectInfo, Sized> sized = new Dictionary<ObjectInfo, Sized>();
        static readonly HashSet<ObjectInfo> captives = new HashSet<ObjectInfo>();
        static ObjectInfo MoonOf(ObjectInfo a)
        {
            var m = a.parentObjectInfo;
            while (m != null && m.objectTypes != EObjectTypes.Moons) m = m.parentObjectInfo;
            return m;
        }
        // Drawn radius of a body's own model, whatever way it is turned.
        internal static float ModelRadius(Renderer r)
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
        static void Restore(ObjectInfo o)
        {
            Sized s;
            if (!sized.TryGetValue(o, out s)) return;
            sized.Remove(o);
            if (s.t == null || s.t.localScale != s.after) return;   // someone else has resized it since
            s.t.localScale = s.before;
            if (s.lod != null) s.lod.size = s.lodBefore;
        }
        // Shrinks a body's model to the drawn radius asked for; false when there is nothing to do.
        static bool Shrink(ObjectInfo o, float want, ObjectInfo beside)
        {
            float now = ModelRadius(o.viewRener);
            if (now <= 0f || want <= 0f || want / now > 0.99f) return false;
            float f = want / now;
            var s = new Sized { t = o.viewRener.transform, before = o.viewRener.transform.localScale, beside = beside, firstR = now };
            s.after = s.before * f;
            s.t.localScale = s.after;   // the simpler models, aurora and magnetic field are its children
            // 1.10.4: so is everything in orbit of a moon (stations, ships, mirrors). The game evens out the model's scale for those once,
            // when the first one arrives, so a resize after that would pull them all in.
            var inOrbit = s.t.Find("PointsOnOrbits");
            if (inOrbit != null) inOrbit.localScale /= f;
            s.lod = s.t.GetComponent<LODGroup>();
            if (s.lod != null) { s.lodBefore = s.lod.size; s.lod.size = s.lodBefore / f; }   // stays visible from as far as before
            foreach (var r in new[] { o.viewLOD1, o.viewLOD2 })
                if (r != null && !r.transform.IsChildOf(s.t) && sizeErr++ < 3) Log.LogWarning("Drawn size: " + o.ObjectName + " has a model outside its main one, left alone");
            sized[o] = s;
            return true;
        }
        static float Share(float km, float refKm) { return Mathf.Pow(km / refKm, sizeCurve); }

        // Once a second: Outer Belts sets its bodies' size some time after a load, so one pass would be undone.
        static void SizeTick()
        {
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
            try
            {
                foreach (var o in sized.Keys.Where(x => x == null).ToList()) sized.Remove(o);
                captives.RemoveWhere(x => x == null);
                SizeMoons();
                if (toSize.Count == 0) foreach (var a in captives) toSize.Enqueue(a);
                LogEnds();
            }
            catch (Exception e) { if (sizeErr++ < 3) Log.LogWarning("Drawn sizes skipped: " + e.Message); }
        }
        // 1.10.2: the captured bodies take turns, a few in every frame. All of them at once took about 10 ms, a small stutter every second.
        static readonly Queue<ObjectInfo> toSize = new Queue<ObjectInfo>();
        static void SizeSome()
        {
            if (toSize.Count == 0) return;
            if (Manager.LoadSaveManager.OnExtractAllFromSaveData) { toSize.Clear(); return; }
            for (int n = 1 + captives.Count / 40; n > 0 && toSize.Count > 0; n--)
            {
                var a = toSize.Dequeue();
                if (a == null || !captives.Contains(a)) continue;
                try { SizeCaptive(a); }
                catch (Exception e) { if (sizeErr++ < 3) Log.LogWarning("Drawn sizes skipped: " + e.Message); }
            }
        }

        static readonly List<ObjectInfo> plainMoons = new List<ObjectInfo>();   // moons the game draws at its one common size (or smaller)
        static float FirstRadius(ObjectInfo o) { Sized s; return sized.TryGetValue(o, out s) && s.t != null && s.t.localScale == s.after ? s.firstR : ModelRadius(o.viewRener); }
        static float nextMoons;
        static void SizeMoons()
        {
            if (Time.realtimeSinceStartup < nextMoons && plainMoons.Count > 0 && plainMoons.All(m => m != null)) return;
            nextMoons = Time.realtimeSinceStartup + 10f;
            plainMoons.Clear();
            var mgr = MonoBehaviourSingleton<Manager.ObjectInfoManager>.Instance;   // 1.10.3: asked for directly. Searching every loaded object for it took about 16 ms, a small stutter every 10 s.
            if (mgr == null || mgr.allObjectInfos == null) return;
            var moons = mgr.allObjectInfos.Where(o => o != null && o.objectTypes == EObjectTypes.Moons && !Gone(o) && FirstRadius(o) > 0f && o.RadiusKM > 0f).ToList();
            if (moons.Count < 3) return;
            // The size most moons share. Luna and Charon have a size of their own, larger, and keep it.
            float common = moons.GroupBy(o => Mathf.Round(FirstRadius(o) * 50f)).OrderByDescending(g => g.Count()).First().Average(o => FirstRadius(o));
            plainMoons.AddRange(moons.Where(o => FirstRadius(o) <= common * 1.05f));
            float refKm = plainMoons.Max(o => o.RadiusKM);
            if (!sizeMoons) return;   // the list is still needed: bodies captured around a planet are sized against its moons
            int n = 0;
            foreach (var m in plainMoons) if (Shrink(m, common * Mathf.Max(Share(m.RadiusKM, refKm), moonMin), null)) n++;
            if (n > 0) Log.LogInfo("Drawn sizes of moons set (" + n + "): " + string.Join(", ", plainMoons.OrderByDescending(o => o.RadiusKM)
                .Select(o => string.Format("{0} {1:0} km {2:0.00}", o.ObjectName, 2 * o.RadiusKM, 2 * ModelRadius(o.viewRener))).ToArray()));
        }

        // Space elevator ends. The game hangs the asteroid on the cable, which changes its local scale, so undo our shrink by its ratio.
        static readonly Dictionary<ObjectInfo, float> ends = new Dictionary<ObjectInfo, float>();
        static void Unshrink(ObjectInfo a)
        {
            Sized s;
            if (!sized.TryGetValue(a, out s)) return;
            sized.Remove(a);
            if (s.t == null || s.after.x <= 0f) return;
            s.t.localScale *= s.before.x / s.after.x;
            if (s.lod != null) s.lod.size = s.lodBefore;
        }
        static void LogEnds()
        {
            foreach (var kv in ends.ToList())
            {
                if (kv.Key != null && Time.realtimeSinceStartup < kv.Value) continue;
                ends.Remove(kv.Key);
                var a = kv.Key; var body = a == null ? null : a.parentObjectInfo;
                while (body != null && body.objectTypes == EObjectTypes.Orbit) body = body.parentObjectInfo;
                if (body == null || a.viewRener == null) continue;
                Log.LogInfo(string.Format("Space elevator end {0} at {1}: drawn {2:0.###} wide, {1} {3:0.##} wide, {4:0.##} from its centre, model {5}", a.ObjectName, body.ObjectName,
                    2 * ModelRadius(a.viewRener), 2 * (ModelRadius(body.viewRener) > 0f ? ModelRadius(body.viewRener) : DrawnRadius(body, a)), Vector3.Distance(a.transform.position, body.transform.position),
                    a.viewRener.enabled && a.viewRener.gameObject.activeInHierarchy ? "on" : "OFF"));
            }
        }

        static void SizeCaptive(ObjectInfo a)
        {
            if (AtElevator(a)) { Unshrink(a); return; }
            var moon = MoonOf(a);
            var beside = moon;
            float rockKm = RealRadius(a);
            if (rockKm <= 0f) return;
            if (beside == null)
            {
                // around a planet: against its largest moon, if that one really is larger
                var planet = a.parentObjectInfo;
                while (planet != null && planet.objectTypes == EObjectTypes.Orbit) planet = planet.parentObjectInfo;
                beside = planet == null ? null : plainMoons.Where(m => m != null && m.parentObjectInfo == planet && m.RadiusKM > rockKm).OrderByDescending(m => m.RadiusKM).FirstOrDefault();
            }
            Sized s;
            if (sized.TryGetValue(a, out s) && s.beside != beside) Restore(a);   // it moved on
            if (beside == null) return;
            float besideR = ModelRadius(beside.viewRener), besideKm = beside.RadiusKM;
            if (besideR <= 0f) besideR = DrawnRadius(beside, a);
            if (besideR <= 0f || besideKm <= 0f) return;
            float was = ModelRadius(a.viewRener);
            if (Shrink(a, besideR * Mathf.Clamp(Share(rockKm, besideKm), rockMin, MaxShare), beside))
                Log.LogInfo(string.Format("Drawn size {0}: {1:0} km beside {2} {3:0} km, drawn {4:0.###} -> {5:0.###} wide next to {6:0.###} (game radius {7:0.#}, own diameter {8})",
                    a.ObjectName, 2 * rockKm, beside.ObjectName, 2 * besideKm, 2 * was, 2 * ModelRadius(a.viewRener), 2 * besideR, a.RadiusKM, a.diameter.HasValue ? a.diameter.Value.ToString("0.#") : "none"));
        }

        static readonly Dictionary<ObjectInfo, float> pendingAfter = new Dictionary<ObjectInfo, float>();
        void LateUpdate()
        {
            Circle();
            SharedOrbits.Tick(captives);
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
                ends[a] = Time.realtimeSinceStartup + 15f;
                int removed = 0;
                for (var p = a.parentObjectInfo; p != null; p = p.parentObjectInfo)
                    if (p.mounsObjectInfo != null) while (p.mounsObjectInfo.Remove(a)) removed++;
                Log.LogInfo(a.ObjectName + " is a space elevator counterweight; left out of the bottom-bar popup"
                    + (removed > 0 ? " (" + removed + " stale moon-list entries removed)" : ""));
                Redraw(a);
            }
            catch (Exception e) { Log.LogWarning("Space elevator counterweight cleanup skipped: " + e.Message); }
        }

        // 1.10.5: the elevator is gone, its asteroid circles the body again and is back in the game's moon list.
        static void ScrapPost(object __instance)
        {
            try
            {
                var a = fAsteroid != null ? fAsteroid.GetValue(__instance) as ObjectInfo : null;
                if (a == null || a.SpaceElevatorConnection != null || a.IsInGameDestroy || Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
                captives.Add(a);
                if (placeFix && MoonOf(a) != null) pending[a] = Time.realtimeSinceStartup + 1f;
                SharedOrbits.Soon();
                Log.LogInfo(a.ObjectName + " is free of its space elevator; redrawing the bottom bar");
                Redraw(a);
            }
            catch (Exception e) { Log.LogWarning("Space elevator scrap cleanup skipped: " + e.Message); }
        }

        // 1.2.2: an asteroid destroyed in play (impact, scrap) leaves the popup without waiting for a reload.
        static void DestroyPost(ObjectInfo __instance)
        {
            try
            {
                if ((!Captured(__instance) && __instance.objectTypes != EObjectTypes.Moons) || Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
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
