// Station keeping (part of Realistic Mirrors and Shades since 1.4.0; was the separate mod Mirror Station Keeping 1.0-1.3.9)
// Space shades and mirrors are drawn as models that circle the body they were built at, like any other orbital
// facility. A shade belongs between the body and the sun and a mirror off to the side, so this holds them there:
//  - shades sit on the sunward side of the body, as a hexagonal array facing the sun;
//  - mirrors float in a ring behind the body (1.14.0), or on the day/night line (setting MirrorsBehind off).
// The models keep their distance from the body and their orientation relative to it; only where they are on the
// circle changes. Display only: the game's terraforming effect of shades and mirrors is untouched.
//
// 1.1.0: one model per shade or mirror. The game draws one model per body, company and facility type
// (ObjectInfo.CreateObjectOnOrbit returns early when GetObjectOnOrbit already finds a model of that descriptor),
// so a stack of 40 shades at Venus showed as one. After the game makes its model, this adds more until the count
// matches the facility's built quantity (1.4.1: every shade; mirrors up to MirrorRings rings), and lays them out without overlapping.
// 1.2.0: true size. Each model is scaled so its largest dimension is ShadeSizeKm / MirrorSizeKm at the scale the
// body is drawn (body collider radius in world units / body radius in km), rechecked every 2 s.
// 1.3.0: mirrors in one ring on the terminator, each tilted so its face bisects the Sun and body directions.
// 1.4.1 (Realistic Mirrors and Shades): mirrors fill up to MirrorRings rings (default 3), the first at MirrorOrbitRadii,
// each next one a mirror width (x MirrorRingStep) farther out; outer rings turn slower, as real orbits do. Every shade is
// drawn (MaxShadeModels 0). MaxModelsPerBody is no longer used.
// 1.5.0: first ring at 7.5 radii (Mars: 25,400 km, just outside Deimos at 6.9 radii; circular orbits at other radii never cross).
// MirrorRings 0 = no limit: a body gets only the rings its mirrors fill (Mars 137 per ring, Titan 104). The stagger
// centres on the rings in use, so a single ring sits on the terminator and only multi-ring bodies step along the Sun line.
// 1.5.1: first ring at 1.75 radii. One ring until it is half full, then the mirrors alternate lower, upper, lower ... at one
// equal spacing, both rings turning at the same angular rate (the upper ring faster in km/s) so they stay interleaved.
// Visual orbit 40 s (50% faster). Shades at 2.5 radii (1.5 hit the Venus space elevator).
// 1.5.4: models no longer jump. Each array's slots go by a fixed order (Unity instance id), and a model that is only
// switched off for a moment (map layers, the radiation/magnetic-field view) keeps its slot, so the count and spacing hold;
// only models this mod hides (units removed) or destroyed leave the array. 1.5.3 dropped every inactive model and re-added
// it at the end of the list in whatever order Unity woke them, so the ring reshuffled each time. Ring and shade spacing now
// come from the configured true size (MirrorSizeKm, ShadeSizeKm / FixedShadeUnits) instead of the meshes drawn that frame,
// so a level-of-detail swap or a hidden mesh no longer flips the ring count.
// 1.14.0: the mirror ring floats behind the body, on the side away from the Sun, instead of on the day/night line, so its light
// falls on the night side (MirrorBehind.cs works out how far). Ring size, spacing and turning are as before; the tilt follows.
// 1.15.0: half as far behind, and the rings form a dome: outer rings sit nearer the body.
// 1.6.6: where the body has the game's planet sphere, only that is measured. Tilted Worlds draws magnetic field lines as meshes under
// the body ('GPU field line', 32x Mercury's radius); measured as the body, they blew the models up and flung them out of view.
// LogModelMoves is off unless switched on.
// 1.6.5: while a ship is dragged the game draws a drop ring ('ObjectOrbit(Clone)') round each body, 1.27x its radius. It was
// measured as if it were the body, so at Venus, Mars and Mercury every model grew and moved until the drag ended.
// 1.6.4: the same layout with far less work: an array is checked once per frame instead of once per model, the body is measured
// once per 2 s instead of once per model, and each model's parts are looked up once. Sudden moves go to the log (MoveWatch.cs).
// 1.3.9: shades and mirrors twice the area (Realistic Mirrors and Shades 1.3.0 doubles their strength): shade 978 km
// square, mirror 1103 km. A mirror ring too small for its mirrors moves out until they fit side by side; a shade block
// whose shades would sit more than 12 deg apart moves out from the body until they fit.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Data.ScriptableObject;
using Game;
using Game.Info;
using Game.VisualizationScripts;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;

namespace MirrorStationKeeping
{
    // Settings and hooks, started by Realistic Mirrors and Shades (MirrorReadout.Plugin.Awake).
    static class Plugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Shades, Mirrors, OnePerUnit, TrueSize, MirrorRing, MirrorFaceSun, ShadeFaceSun, FlipShades, FlipMirrors, MirrorOrbit;
        internal static ConfigEntry<float> FixedShadeUnits, MirrorAngle, Spacing, ShadeSizeKm, MirrorSizeKm, MirrorOrbitRadii, ShadeDistanceRadii, VisualOrbitSeconds;
        internal static ConfigEntry<string> OrbitClock, BodyRadiusPick;
        internal static ConfigEntry<int> MaxShadeModels, MirrorRings;
        internal static ConfigEntry<float> MirrorRingStep, MirrorRingStagger;
        internal static ConfigEntry<bool> LogMoves;

        internal static void Init(ConfigFile Config, ManualLogSource Logger)
        {
            Log = Logger;
            Shades = Config.Bind("Station keeping", "HoldShades", true, "Keep space shades on the sunward side of their body.");
            Mirrors = Config.Bind("Station keeping", "HoldMirrors", true, "Keep space mirrors off to the side of their body.");
            MirrorAngle = Config.Bind("Station keeping", "MirrorAngle", 70f,
                "Where mirrors sit, in degrees from the body-to-sun line (0 = sunward like a shade, 90 = straight to the side, 180 = night side).");
            OnePerUnit = Config.Bind("Formation", "OneModelPerUnit", true,
                "Draw one model for every shade or mirror built (the game draws one per body, company and type).");
            MaxShadeModels = Config.Bind("Formation", "MaxShadeModels", 0,
                "Most shade models drawn per body, company and type. 0 = one for every shade built.");
            MirrorRings = Config.Bind("Formation", "MirrorRings", 0,
                "Most rings of mirrors per body (0 = no limit: only as many rings as the mirrors fill). The first ring is at MirrorOrbitRadii; each further ring is one mirror width (x MirrorRingStep) " +
                "farther out and holds the mirrors that fit around it side by side. Mirrors past the last ring are not drawn (they still work).");
            MirrorRingStep = Config.Bind("Formation", "MirrorRingStep", 1.0f,
                "Gap between mirror rings, in mirror widths (x Spacing). 1 = rings just clear each other.");
            MirrorRingStagger = Config.Bind("Formation", "MirrorRingStagger", 1.0f,
                "How far the rings step along the Sun line so each ring's beam clears the rings inside it, in mirror widths (x Spacing). " +
                "Only where a body needs more than one ring. The middle ring in use sits on the day/night line, inner rings sit back toward the night side, outer rings sit forward toward the Sun " +
                "(outer steps grow with the ring's radius so the slanted beam still clears). 0 = all rings flat on the day/night line.");
            Spacing = Config.Bind("Formation", "Spacing", 1.05f,
                "Gap between models in the array, as a multiple of one model's size (1 = touching).");
            MirrorRing = Config.Bind("Station keeping", "MirrorRing", true,
                "Mirrors sit evenly spaced in one ring on the terminator (the circle between the lit and dark halves of the body). Off = two hexagonal arrays at MirrorAngle.");
            MirrorFaceSun = Config.Bind("Station keeping", "MirrorFaceSun", true,
                "Tilt each mirror so its face is halfway between the Sun and the body, the angle that bounces sunlight onto it.");
            ShadeFaceSun = Config.Bind("Station keeping", "ShadeFaceSun", true,
                "Turn every shade square to the Sun and line them up the same way (off = the game's random tilt and spin).");
            FlipShades = Config.Bind("Station keeping", "FlipShades", true,
                "Which side of the shades faces the Sun (all shades always show the same side). 1.3.1 showed the back: true fixes that.");
            FlipMirrors = Config.Bind("Station keeping", "FlipMirrors", false,
                "Which side of the mirrors faces the Sun and the body (all mirrors always show the same side).");
            MirrorOrbitRadii = Config.Bind("Orbit", "MirrorOrbitRadii", 1.75f,
                "First mirror ring's distance from the body's centre, in body radii (0 = the game's own distance, about 1.2). "
                + "1.75 = Mars 5,930 km, well inside Phobos (2.77 radii). 1.4.x used 1.5, 1.5.0 used 7.5.");
            ShadeDistanceRadii = Config.Bind("Orbit", "ShadeDistanceRadii", 2.5f,
                "Shade array distance sunward of the body, in body radii (0 = the game's own distance). A real shade sits at the Sun-body L1 point: "
                + "Venus ~1,011,000 km = 167 radii, Mercury ~220,000 km = 90 radii. That far they are too small to see, so the default is a display distance.");
            MirrorBehind.Bind(Config);
            MirrorModel.Init(Config, m => Log.LogInfo(m), m => Log.LogError(m));
            SolarCannonModel.Init(Config, m => Log.LogInfo(m), m => Log.LogError(m));
            MirrorOrbit = Config.Bind("Orbit", "MirrorOrbit", true,
                "Mirrors fly a dawn-dusk polar orbit: the ring turns along the day/night line, so they never pass into the body's shadow.");
            OrbitClock = Config.Bind("Orbit", "OrbitClock", "Visual",
                "Visual = one orbit every VisualOrbitSeconds of real time while the game runs (calm at any time warp). "
                + "Scaled = VisualOrbitSeconds at the slowest game speed, and faster in step with the speed buttons (10x the game speed = 10x the spin). "
                + "Game = true orbital period from the body's mass and the ring distance (Titan at 1.5 radii: 4.4 h; 2 radii: 6.8 h; 4 radii: 19.3 h), which spins fast under time warp.");
            VisualOrbitSeconds = Config.Bind("Orbit", "VisualOrbitSeconds", 40f, "Real seconds per orbit when OrbitClock = Visual (1.5.1: 40, was 60).");
            BodyRadiusPick = Config.Bind("Size", "BodyRadiusPick", "Largest",
                "Which of the planet's drawn meshes sets its on-screen size: Largest (default; aurora meshes skipped) or Smallest planet-sized one. Radius comes from the mesh itself, not its turned bounding box.");
            FixedShadeUnits = Config.Bind("Size", "FixedShadeUnits", 1.457f,
                "Drawn width of every shade in game units, the same at every body (1.457 = 978 km at Venus's drawing scale). 0 = scale to each body's true size (ShadeSizeKm).");
            TrueSize = Config.Bind("Size", "TrueSize", true,
                "Draw each shade and mirror at its real size next to its body (the game draws them at a fixed share of the body, so they look huge at small moons).");
            ShadeSizeKm = Config.Bind("Size", "ShadeSizeKm", 978f, "Side of one shade, km. The shade model is a square: 978 km gives 956,000 km2, the same area as "
                + "a realistic shade (Physics.ShadeAreaKm2), so what you see blocks what the physics blocks (1.3.0-1.3.5 measured the corner-to-corner box, so shades were drawn at half this area).");
            MirrorSizeKm = Config.Bind("Size", "MirrorSizeKm", 1103f, "Width of one mirror, km (Realistic Mirrors and Shades: 956,000 km2, ~1103 km across).");
            LogMoves = Config.Bind("Debug", "LogModelMoves", false,
                "Write a log line when shade, mirror or cannon models jump, change size or switch off, with what the game and the screen were doing at that moment.");
            var h = new Harmony("com.grimacester.solarexpanse.mirrorstationkeeping");
            int ok = 0;
            ok += Try(h, "hold", () => h.CreateClassProcessor(typeof(HoldPatch)).Patch());
            ok += Try(h, "extra models", () => h.CreateClassProcessor(typeof(ExtraModelsPatch)).Patch());
            ok += Try(h, "model lookup", () => h.CreateClassProcessor(typeof(LookupPatch)).Patch());
            Log.LogInfo("Station keeping: " + ok + "/3 hooks; shades " + Shades.Value + ", mirrors " + Mirrors.Value
                + " at " + MirrorAngle.Value + " deg, one model per unit " + OnePerUnit.Value + " (shades " + (MaxShadeModels.Value > 0 ? "max " + MaxShadeModels.Value : "all") + ", mirrors " + (MirrorRings.Value > 0 ? "up to " + MirrorRings.Value + " rings" : "in as many rings as needed") + ")"
                + (MirrorBehind.On ? ", mirrors in a ring behind the body" : MirrorRing.Value ? ", mirrors in a terminator ring" : "") + (MirrorFaceSun.Value ? ", tilted to the Sun" : "") + (ShadeFaceSun.Value ? ", shades square to the Sun" : "") + ", mirrors at " + MirrorOrbitRadii.Value + " radii" + (MirrorOrbit.Value ? " orbiting (" + OrbitClock.Value + " clock)" : "") + ", shades at " + ShadeDistanceRadii.Value + " radii" + (TrueSize.Value ? ", true size: shades " + ShadeSizeKm.Value + " km, mirrors " + MirrorSizeKm.Value + " km" : ""));
        }

        static int Try(Harmony h, string what, Action a)
        {
            try { a(); return 1; }
            catch (Exception e) { Log.LogWarning("Hook '" + what + "' failed: " + e.Message); return 0; }
        }

        internal static bool IsShadeOrMirror(FacilityBaseDescriptor d)
        {
            return d != null && d.FacilityItemClass == typeof(SpaceMirrorOrShadeFacility);
        }
    }

    // While ExtraModelsPatch asks the game for another model, the game must not find the one it already made.
    [HarmonyPatch(typeof(ObjectInfo), "GetObjectOnOrbit")]
    static class LookupPatch
    {
        internal static bool ForceNew;
        static bool Prefix(ref ObjectOnOrbit __result)
        {
            if (!ForceNew) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch]
    static class ExtraModelsPatch
    {
        static readonly AccessTools.FieldRef<ObjectInfoData, ObjectInfo> fObjectInfo = AccessTools.FieldRefAccess<ObjectInfoData, ObjectInfo>("objectInfo");
        static readonly AccessTools.FieldRef<ObjectInfoData, Company> fCompany = AccessTools.FieldRefAccess<ObjectInfoData, Company>("company");
        static readonly AccessTools.FieldRef<ObjectInfo, ObjectInfo> fParent = AccessTools.FieldRefAccess<ObjectInfo, ObjectInfo>("parentObjectInfo");
        static readonly AccessTools.FieldRef<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>> fModels =
            AccessTools.FieldRefAccess<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>>("dictionaryObjectOnOrbit");
        static readonly AccessTools.FieldRef<Facility, FacilityBaseDescriptor> fFacDesc = AccessTools.FieldRefAccess<Facility, FacilityBaseDescriptor>("facilityDescriptor");
        static readonly MethodInfo mCreate = AccessTools.Method(typeof(ObjectInfo), "CreateObjectOnOrbit");
        static bool busy, warned;
        static readonly Dictionary<ObjectOnOrbit, GameObject> hidden = new Dictionary<ObjectOnOrbit, GameObject>();
        // 1.5.4: a rig this mod switched off (units removed). Anything else that is inactive keeps its place in the array.
        internal static bool IsHidden(GameObject go)
        {
            if (hidden.Count == 0) return false;
            foreach (var kv in hidden) if (ReferenceEquals(kv.Value, go)) return true;
            return false;
        }

        static MethodBase TargetMethod()
        {
            foreach (var m in typeof(ObjectInfoData).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (m.Name == "Create3dModelIfNeed" && m.GetParameters().Length == 4) return m;
            throw new Exception("ObjectInfoData.Create3dModelIfNeed(4 args) not found");
        }

        // 1.3.4: every (orbit data, shade/mirror type) the game has drawn, re-checked every 5 s. A unit finished mid-game
        // only raises Facility.Quantity; the game does not call Create3dModelIfNeed again when a model already exists,
        // so 1.3.3 missed Mercury's 3rd shade until a reload.
        static readonly List<KeyValuePair<ObjectInfoData, FacilityBaseDescriptor>> known = new List<KeyValuePair<ObjectInfoData, FacilityBaseDescriptor>>();
        static float resyncAt;
        // 1.6.2: Solar Cannon (Teddit facility). The game never drew a model for it (1.6.0/1.6.1: none at Mercury), so the
        // orbit data that holds cannons is tracked here and the first model is made directly, the way the game makes a mirror's.
        static readonly HashSet<ObjectInfoData> cannonHomes = new HashSet<ObjectInfoData>();
        static readonly HashSet<ObjectInfoData> cannonTried = new HashSet<ObjectInfoData>();
        internal static void Track(ObjectInfoData __instance)
        {
            try
            {
                var facs = __instance != null ? __instance.ListFacility : null;
                if (facs == null) return;
                foreach (var f in facs) if (f != null && MirrorReadout.Plugin.IsCannon(fFacDesc(f))) { cannonHomes.Add(__instance); return; }
            }
            catch { }
        }
        // 1.18.0: how many cannons at this body aim at which target (target id + 1), all companies together. Only those switched on.
        internal static void CannonAims(ObjectInfo body, Dictionary<int, long> into)
        {
            foreach (var d in cannonHomes)
            {
                if (d == null || d.ListFacility == null) continue;
                var oi = fObjectInfo(d);
                if (oi == null || fParent(oi) != body) continue;
                foreach (var x in d.ListFacility)
                {
                    var f = x as Game.ObjectInfoDataScripts.CustomFacilitiesAndModules.SpaceMirrorOrShadeFacility;
                    if (f == null || f.Targets == null || !MirrorReadout.Plugin.IsCannon(fFacDesc(f))) continue;
                    foreach (var t in f.Targets)
                    {
                        var o = t != null && t.allocatedCount > 0 ? (ObjectInfo)t.target : null;
                        if (o == null) continue;
                        long n; into.TryGetValue(o.id + 1, out n); into[o.id + 1] = n + t.allocatedCount;
                    }
                }
            }
        }
        static void DrawCannons()
        {
            foreach (var d in new List<ObjectInfoData>(cannonHomes))
            {
                if (d == null || cannonTried.Contains(d)) continue;
                try
                {
                    FacilityBaseDescriptor desc = null; long built = 0;
                    foreach (var f in d.ListFacility) if (f != null && MirrorReadout.Plugin.IsCannon(fFacDesc(f))) { desc = fFacDesc(f); built += f.Quantity; }
                    if (desc == null || built <= 0) continue;
                    var oi = fObjectInfo(d); var company = fCompany(d);
                    if (oi == null || company == null) continue;
                    var body = fParent(oi);
                    if (body == null) continue;
                    cannonTried.Add(d);
                    MirrorReadout.CannonModel.Ensure(desc);
                    var dict = fModels(body); List<ObjectOnOrbit> list; int have = 0;
                    if (dict != null && dict.TryGetValue(company, out list) && list != null) foreach (var m in list) if (m != null && ReferenceEquals(m.IObjectOnOrbit, desc)) have++;
                    if (have == 0)
                    {
                        // 1.6.3: the model the game makes from the mirror prefab does not name the cannon (1.6.2 log: "made 0",
                        // and it was laid out as a mirror, tilted). Name it: every new model in the list is this cannon's.
                        var before = new HashSet<ObjectOnOrbit>();
                        if (dict != null && dict.TryGetValue(company, out list) && list != null) foreach (var m in list) if (m != null) before.Add(m);
                        busy = true; LookupPatch.ForceNew = true;
                        try { mCreate.Invoke(body, new object[] { desc, company }); }
                        finally { LookupPatch.ForceNew = false; busy = false; }
                        dict = fModels(body); have = 0; int claimed = 0;
                        if (dict != null && dict.TryGetValue(company, out list) && list != null)
                            foreach (var m in list)
                            {
                                if (m == null) continue;
                                if (!before.Contains(m)) { Claim(m, desc); claimed++; }
                                if (ReferenceEquals(m.IObjectOnOrbit, desc)) have++;
                            }
                        Plugin.Log.LogInfo(string.Format("Solar cannon x{0} at {1}: game had no model, made {2} (new models named as cannons: {4}; prefab {3})", built, body.name, have, desc.PrefabOnOrbit3dView != null ? "ok" : "MISSING", claimed));
                    }
                    bool seen = false;
                    foreach (var kv in known) if (ReferenceEquals(kv.Key, d) && ReferenceEquals(kv.Value, desc)) { seen = true; break; }
                    if (!seen) known.Add(new KeyValuePair<ObjectInfoData, FacilityBaseDescriptor>(d, desc));
                    Sync(d, desc);
                }
                catch (Exception e) { busy = false; LookupPatch.ForceNew = false; Plugin.Log.LogWarning("Solar cannon model failed: " + (e.InnerException ?? e).Message); }
            }
        }
        // 1.7.0: after the cannon revert the mirrors have no model (the game drew models before the revert). Make the first
        // one the way the game makes a mirror model, then Sync draws the rest.
        internal static void DrawMirrors(ObjectInfoData d, FacilityBaseDescriptor desc)
        {
            try
            {
                var oi = fObjectInfo(d); var company = fCompany(d);
                var body = oi != null ? fParent(oi) : null;
                if (body == null || company == null) return;
                var dict = fModels(body); List<ObjectOnOrbit> list; int have = 0;
                if (dict != null && dict.TryGetValue(company, out list) && list != null) foreach (var m in list) if (m != null && ReferenceEquals(m.IObjectOnOrbit, desc)) have++;
                if (have == 0)
                {
                    busy = true; LookupPatch.ForceNew = true;
                    try { mCreate.Invoke(body, new object[] { desc, company }); }
                    finally { LookupPatch.ForceNew = false; busy = false; }
                }
                bool seen = false;
                foreach (var kv in known) if (ReferenceEquals(kv.Key, d) && ReferenceEquals(kv.Value, desc)) { seen = true; break; }
                if (!seen) known.Add(new KeyValuePair<ObjectInfoData, FacilityBaseDescriptor>(d, desc));
                Sync(d, desc);
                resyncAt = 0f;   // hide the cannon models on the next pass
            }
            catch (Exception e) { busy = false; LookupPatch.ForceNew = false; Plugin.Log.LogWarning("Mirror models after revert failed: " + (e.InnerException ?? e).Message); }
        }
        static readonly AccessTools.FieldRef<ObjectOnOrbit, FacilityBaseDescriptor> fOooDesc =
            AccessTools.FieldRefAccess<ObjectOnOrbit, FacilityBaseDescriptor>("facilityBaseDescriptor");
        internal static void Claim(ObjectOnOrbit m, FacilityBaseDescriptor desc)
        {
            try { m.IObjectOnOrbit = desc; } catch { }
            try { fOooDesc(m) = desc; } catch { }
        }
        // 1.19.3: a stack changed its kind (mirrors turned into cannons): draw it anew
        internal static void Recheck(ObjectInfoData d) { Track(d); cannonTried.Remove(d); resyncAt = 0f; }

        // 1.19.3: also without any mirror, shade or cannon model in sight; before, a game with cannons only never got its first model
        internal static void Tick()
        {
            if (cannonHomes.Count == 0 || Time.unscaledTime < resyncAt || !Plugin.Mirrors.Value || Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
            if (MonoBehaviourSingleton<Manager.GameManager>.InstanceIsNull || MonoBehaviourSingleton<Manager.ObjectInfoManager>.InstanceIsNull) return;
            try { Resync(); }
            catch (Exception e) { if (tickWarned++ < 3) Plugin.Log.LogWarning("Models: " + e); }
        }
        static int tickWarned;

        internal static void Resync()
        {
            if (Time.unscaledTime < resyncAt) return;
            resyncAt = Time.unscaledTime + 5f;
            cannonHomes.RemoveWhere(d => d == null || fObjectInfo(d) == null);   // left over from an earlier load
            known.RemoveAll(kv => kv.Key != null && fObjectInfo(kv.Key) == null);
            DrawCannons();
            known.RemoveAll(kv => kv.Key == null);
            foreach (var kv in known.ToArray()) Sync(kv.Key, kv.Value);
        }

        static void Postfix(ObjectInfoData __instance, object __0)
        {
            if (busy || !Plugin.OnePerUnit.Value) return;
            var desc = __0 as FacilityBaseDescriptor;
            if (!Plugin.IsShadeOrMirror(desc)) return;
            bool seen = false;
            foreach (var kv in known) if (ReferenceEquals(kv.Key, __instance) && ReferenceEquals(kv.Value, desc)) { seen = true; break; }
            if (!seen) known.Add(new KeyValuePair<ObjectInfoData, FacilityBaseDescriptor>(__instance, desc));
            Sync(__instance, desc);
        }

        static void Sync(ObjectInfoData __instance, FacilityBaseDescriptor desc)
        {
            if (busy || !Plugin.OnePerUnit.Value) return;
            try
            {
                var oi = fObjectInfo(__instance); var company = fCompany(__instance);
                if (oi == null || company == null) return;
                var body = fParent(oi);
                if (body == null) return;
                var dict = fModels(body);
                List<ObjectOnOrbit> list;
                if (dict == null || !dict.TryGetValue(company, out list) || list == null) return;
                var mine = new List<ObjectOnOrbit>();
                foreach (var m in list) if (m != null && ReferenceEquals(m.IObjectOnOrbit, desc)) mine.Add(m);
                if (mine.Count == 0) return;   // the game made no model this time (deferred on load, hidden type): leave it
                int have = 0;
                foreach (var m in mine) if (!hidden.ContainsKey(m)) have++; else if (hidden[m] != null && hidden[m].activeSelf) hidden[m].SetActive(false);

                long built = 0;
                var facs = __instance.ListFacility;
                if (facs != null) foreach (var f in facs) if (f != null && ReferenceEquals(fFacDesc(f), desc)) built += f.Quantity;
                long cap = built;
                if (desc.specialAbilityParameter < 0) { if (Plugin.MaxShadeModels.Value > 0) cap = Plugin.MaxShadeModels.Value; }
                else if (Plugin.MirrorRing.Value)
                {
                    double rKm = body.Radius / 1000.0, sKm = Plugin.MirrorSizeKm.Value * Math.Max(1f, Plugin.Spacing.Value);
                    if (rKm > 0 && sKm > 0) cap = HoldPatch.RingCapacity(rKm * (Plugin.MirrorOrbitRadii.Value > 0f ? Plugin.MirrorOrbitRadii.Value : 1.2), sKm);
                }
                // 1.7.0: no units left of this kind (a mirror stack converted to Solar Cannons): hide every model. 1.4.3 kept one.
                int want = built <= 0 ? 0 : (int)Math.Max(1L, Math.Min(Math.Min(built, cap), 5000L));
                if (want == have) return;
                if (want < have)
                {
                    // 1.4.3: units removed (deleted, or moved away): hide the extra models, newest first. The game never
                    // deletes an orbit model of this kind, so they stayed until a reload.
                    int n = have;
                    for (int i = mine.Count - 1; i >= 0 && n > want; i--)
                    {
                        var m = mine[i];
                        if (hidden.ContainsKey(m)) continue;
                        var sp = m.GetComponentInParent<SpawnPoinObjectOnOrbit>();
                        var go = sp != null ? sp.gameObject : m.gameObject;
                        go.SetActive(false); hidden[m] = go; n--;
                    }
                    Plugin.Log.LogInfo(string.Format("{0} x{1} at {2}: drawing {3} models (was {4})", desc.name, built, body.name, want, have));
                    return;
                }
                // shown again first, then new ones
                for (int i = 0; i < mine.Count && have < want; i++)
                {
                    GameObject go;
                    if (!hidden.TryGetValue(mine[i], out go)) continue;
                    hidden.Remove(mine[i]);
                    if (go != null) go.SetActive(true);
                    have++;
                }
                if (want <= have) { Plugin.Log.LogInfo(string.Format("{0} x{1} at {2}: drawing {3} models", desc.name, built, body.name, want)); return; }

                busy = true; LookupPatch.ForceNew = true;
                var known0 = new HashSet<ObjectOnOrbit>(list);
                try { for (int i = have; i < want; i++) mCreate.Invoke(body, new object[] { desc, company }); }
                finally { LookupPatch.ForceNew = false; busy = false; }
                if (MirrorReadout.Plugin.IsCannon(desc)) foreach (var m in list) if (m != null && !known0.Contains(m)) Claim(m, desc);   // 1.6.3
                Plugin.Log.LogInfo(string.Format("{0} x{1} at {2}: drawing {3} models (was {4})",
                    desc.name, built, body.name, want, have));
            }
            catch (Exception e)
            {
                LookupPatch.ForceNew = false; busy = false;
                if (!warned) { warned = true; Plugin.Log.LogWarning("Extra shade/mirror models skipped: " + e); }
            }
        }
    }

    // 1.19.1: the plane the planets of a body's own star move in, from where they are now: the plane through the star that lies closest to all of
    // them, starting from Z, the game's upright, which decides alone when there are too few planets or they stand in a line.
    static class PlanetPlane
    {
        static readonly Dictionary<ObjectInfo, KeyValuePair<float, Vector3>> known = new Dictionary<ObjectInfo, KeyValuePair<float, Vector3>>();
        static Vector3 At(ObjectInfo o) { return o.NBody != null ? o.NBody.transform.position : o.transform.position; }
        static ObjectInfo StarOf(ObjectInfo o) { for (int i = 0; i < 8 && o != null && o.parentObjectInfo != null; i++) o = o.parentObjectInfo; return o; }
        internal static Vector3 North(ObjectInfo body)
        {
            var star = StarOf(body);
            if (star == null) return Vector3.forward;
            KeyValuePair<float, Vector3> k;
            if (known.TryGetValue(star, out k) && Time.unscaledTime - k.Key < 1f) return k.Value;
            double xx = 0.5, yy = 0.5, xy = 0, xz = 0, yz = 0; Vector3 from = At(star);
            foreach (var o in MonoBehaviourSingleton<Manager.ObjectInfoManager>.Instance.allObjectInfos)
            {
                if (o == null || o.parentObjectInfo != star || o.objectTypes != Data.EObjectTypes.Planet) continue;
                var d = (At(o) - from).normalized;
                xx += d.x * d.x; yy += d.y * d.y; xy += d.x * d.y; xz += d.x * d.z; yz += d.y * d.z;
            }
            double det = xx * yy - xy * xy;   // the plane z = -a x - b y with the least squares
            var n = new Vector3((float)((xy * yz - yy * xz) / det), (float)((xy * xz - xx * yz) / det), 1f).normalized;
            if (known.Count > 20) known.Clear();
            known[star] = new KeyValuePair<float, Vector3>(Time.unscaledTime, n);
            return n;
        }
    }

    [HarmonyPatch(typeof(SpawnPoinObjectOnOrbit), "Update")]
    static class HoldPatch
    {
        enum Kind { Unknown, None, Shade, Mirror, Cannon }
        static readonly Dictionary<int, Kind> kinds = new Dictionary<int, Kind>();
        static readonly AccessTools.FieldRef<ObjectOnOrbit, FacilityBaseDescriptor> fDesc =
            AccessTools.FieldRefAccess<ObjectOnOrbit, FacilityBaseDescriptor>("facilityBaseDescriptor");

        // One array per body and kind: every company's and type's shades at Venus share one hexagon.
        class Group { public readonly List<SpawnPoinObjectOnOrbit> members = new List<SpawnPoinObjectOnOrbit>(); public float step; public float stepAt = -99f; public int logged; public float posLogAt;
            public int cleanedAt = -1; public readonly Dictionary<int, int> index = new Dictionary<int, int>(); public MoveWatch.Array watch; }
        static readonly Dictionary<long, Group> groups = new Dictionary<long, Group>();
        static bool warned;

        static Kind KindOf(SpawnPoinObjectOnOrbit sp)
        {
            int id = sp.GetInstanceID();
            Kind k;
            if (kinds.TryGetValue(id, out k)) return k;
            var ooo = sp.GetComponentInChildren<ObjectOnOrbit>(true);
            if (ooo == null) return Kind.Unknown;   // model not spawned yet: look again next frame
            var d = (ooo.IObjectOnOrbit as FacilityBaseDescriptor) ?? fDesc(ooo);   // 1.6.2: the cannon uses the mirror's prefab, whose own field names the mirror
            k = Plugin.IsShadeOrMirror(d) ? (MirrorReadout.Plugin.IsCannon(d) ? Kind.Cannon : d.specialAbilityParameter < 0 ? Kind.Shade : Kind.Mirror) : Kind.None;
            kinds[id] = k;
            return k;
        }

        static Group GroupOf(SpawnPoinObjectOnOrbit sp, Transform parent, Kind k, out int index)
        {
            long key = ((long)parent.GetInstanceID() << 3) | (long)k;
            Group g;
            if (!groups.TryGetValue(key, out g)) groups[key] = g = new Group();
            // Unity null: model destroyed; 1.4.3: or hidden by this mod. 1.5.4: a model the game switches off for a moment
            // (map layers, radiation view) stays, so the others keep their slots and spacing.
            // 1.6.4: once per frame for the whole array, and slots from a table (both were done per model per frame).
            if (g.cleanedAt != Time.frameCount)
            {
                g.cleanedAt = Time.frameCount;
                if (g.members.RemoveAll(m => m == null || ExtraModelsPatch.IsHidden(m.gameObject)) > 0) Reindex(g);
            }
            if (!g.index.TryGetValue(sp.GetInstanceID(), out index))
            {
                // 1.5.4: fixed order by instance id, not by which model's Update ran first after waking up
                g.members.Add(sp);
                g.members.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID()));
                Reindex(g);
                index = g.index[sp.GetInstanceID()];
            }
            return g;
        }
        static int CannonTarget(int key, int id, Group g, ObjectInfo body)
        {
            var want = SolarCannonModel.Ask(key, Time.unscaledTime);   // once a second
            if (want != null) { ExtraModelsPatch.CannonAims(body, want); SolarCannonModel.Share(key, MemberIds(g)); }
            return SolarCannonModel.TargetOf(key, id);
        }
        static IEnumerable<int> MemberIds(Group g) { foreach (var m in g.members) if (m != null) yield return m.GetInstanceID(); }
        static void Reindex(Group g)
        {
            g.index.Clear();
            for (int i = 0; i < g.members.Count; i++) if (!ReferenceEquals(g.members[i], null)) g.index[g.members[i].GetInstanceID()] = i;
        }
        // 1.6.4: the ObjectOnOrbit of each rig, looked up once.
        static readonly Dictionary<int, ObjectOnOrbit> oooOf = new Dictionary<int, ObjectOnOrbit>();
        static ObjectOnOrbit Model(SpawnPoinObjectOnOrbit sp)
        {
            ObjectOnOrbit o; int id = sp.GetInstanceID();
            if (oooOf.TryGetValue(id, out o) && o != null) return o;
            o = sp.GetComponentInChildren<ObjectOnOrbit>(true);
            if (o != null) oooOf[id] = o;
            return o;
        }

        // n-th point of a square grid, nearest the centre first (0 = centre, then 4 edge neighbours, then 4 corners ...).
        static List<Vector2> grid;
        static Vector2 Grid(int n)
        {
            if (grid == null)
            {
                grid = new List<Vector2>();
                for (int x = -20; x <= 20; x++) for (int y = -20; y <= 20; y++) grid.Add(new Vector2(x, y));
                grid.Sort((a, b) => { int c = a.sqrMagnitude.CompareTo(b.sqrMagnitude); return c != 0 ? c : Mathf.Atan2(a.y, a.x).CompareTo(Mathf.Atan2(b.y, b.x)); });
            }
            return n >= 0 && n < grid.Count ? grid[n] : Vector2.zero;
        }

        // n-th point of a hexagonal spiral (0 = centre, 1-6 first ring, 7-18 second ...), unit spacing.
        static Vector2 Hex(int n)
        {
            if (n <= 0) return Vector2.zero;
            int ring = 1, start = 1;
            while (n >= start + 6 * ring) { start += 6 * ring; ring++; }
            int off = n - start, side = off / ring, step = off % ring;
            Vector2[] dirs = { new Vector2(1, 0), new Vector2(0.5f, 0.8660254f), new Vector2(-0.5f, 0.8660254f),
                               new Vector2(-1, 0), new Vector2(-0.5f, -0.8660254f), new Vector2(0.5f, -0.8660254f) };
            Vector2 corner = dirs[side] * ring;
            Vector2 along = dirs[(side + 2) % 6];
            return corner + along * step;
        }

        // Angular size of one model seen from the body's centre, in radians.
        // 1.4.1: mirror rings. r0 = first ring radius, s = one mirror width with its gap (same units).
        // 1.16.0: the new mirror is taller than its slot is wide, so mirror rings (not cannon rings) are at least RingStep slots apart.
        static double Step(bool cannon) { return Math.Max(0.1f, !cannon && MirrorModel.On ? Math.Max(MirrorModel.RingStep, Plugin.MirrorRingStep.Value) : Plugin.MirrorRingStep.Value); }
        static double RingR(double r0, double s, int k, bool cannon = false) { return r0 + k * s * Step(cannon); }
        static int RingCap(double r0, double s, int k) { return Math.Max(1, (int)Math.Floor(2 * Math.PI * RingR(r0, s, k) / s)); }
        // 1.5.0: MirrorRings 0 = no limit (only the rings the mirrors fill; hard stop at 100 rings)
        static int MaxRings { get { int n = Plugin.MirrorRings.Value; return n <= 0 ? 100 : Math.Min(n, 100); } }
        // 1.5.1: every ring holds what fits on the first (inner) ring, since the rings share one angular spacing.
        internal static int RingCapacity(double r0, double s) { return RingCap(r0, s, 0) * MaxRings; }
        // 1.5.1: how many rings are in use. One ring until it is half full; past that the mirrors spread over two rings
        // (more only when the inner ring can't hold its share).
        internal static int RingsUsed(int total, double r0, double s, int most = int.MaxValue)
        {
            int cap0 = Math.Min(most, RingCap(r0, s, 0));   // 1.18.0: most = what fits of the wedge-shaped cannons
            if (MaxRings <= 1 || total <= Math.Max(1, cap0 / 2)) return 1;
            return Math.Min(MaxRings, Math.Max(2, (total + cap0 - 1) / cap0));
        }
        // 1.5.1: the models take turns between the rings (lower, upper, lower ...), interleaved.
        // 1.17.2 gave every ring the same number of places, which left a gap in the outer rings when the total does not divide by the rings.
        // 1.19.0: every ring is filled evenly all the way round, whatever the total; the odd ones go to the outermost rings, which have the most room.
        internal static int RingSlot(int index, int total, int rings, out int slot, out int places)
        {
            total = Math.Max(1, total); rings = Math.Max(1, Math.Min(rings, total));
            int each = total / rings, more = total % rings;
            if (index < each * rings) { slot = index / rings; int ring = index % rings; places = each + (ring >= rings - more ? 1 : 0); return ring; }
            slot = each; places = each + 1;
            return rings - more + (index - each * rings);
        }
        // Angle of a slot: each ring starts one shared step after the one inside it, which makes the zigzag.
        internal static float RingAngle(int ring, int slot, int places, int rings)
        {
            return 2f * Mathf.PI * (slot + (float)ring / Math.Max(1, rings)) / Math.Max(1, places);
        }
        const float MaxShadeStep = 12f * Mathf.Deg2Rad;

        // 1.6.0: Solar Cannon ring: CannonOrbitRadii, or one ring step outside this body's outermost mirror ring.
        static float CannonBase(Transform parent, BodyInfo ob, bool known, float mirrorBase)
        {
            float want = MirrorReadout.Plugin.CannonOrbitRadii.Value > 0f ? MirrorReadout.Plugin.CannonOrbitRadii.Value : 2.25f;
            if (!known || MirrorBehind.On) return want;   // 1.14.0: mirrors behind the body are not in the cannons' way
            Group mg;
            if (!groups.TryGetValue(((long)parent.GetInstanceID() << 3) | (long)Kind.Mirror, out mg) || mg.members.Count == 0) return want;
            double sz = Plugin.MirrorSizeKm.Value * ob.visR / Math.Max(1.0, ob.realKm) * Mathf.Max(1f, Plugin.Spacing.Value);
            if (sz <= 0) return want;
            double r0 = mirrorBase * ob.visR;
            int rings = RingsUsed(mg.members.Count, r0, sz);
            float outer = (float)(RingR(r0, sz, rings) / ob.visR);   // one step past the last mirror ring
            return Mathf.Max(want, outer);
        }

        static float ModelAngle(SpawnPoinObjectOnOrbit sp, float dist)
        {
            float size = DesignSize(sp, KindOf(sp));
            return dist > 1e-6f ? size / dist : 0f;
        }

        // 1.5.4: drawn size of one model (mirror width, shade side) in world units from the configured true size, so the
        // layout does not follow whichever meshes are drawn this frame (LOD swaps, hidden meshes gave 0 and a one-ring layout).
        // Falls back to the meshes when true size is off or the body is not measured yet.
        static float DesignSize(SpawnPoinObjectOnOrbit sp, Kind k)
        {
            var parent = sp.transform.parent;
            BodyInfo b;
            if (Plugin.TrueSize.Value && parent != null && bodyInfo.TryGetValue(parent.GetInstanceID(), out b) && b.visR > 0f && b.realKm > 0)
            {
                if (k == Kind.Shade) return Plugin.FixedShadeUnits.Value > 0f ? Plugin.FixedShadeUnits.Value : (float)(Plugin.ShadeSizeKm.Value * b.visR / b.realKm);
                return (float)(Plugin.MirrorSizeKm.Value * b.visR / b.realKm);
            }
            return LocalSize(sp.Spawn) * (k == Kind.Shade ? ShadeSide : 1f);   // 1.3.6: square side, not the diamond's box
        }

        // 1.3.1: largest dimension of the model from its meshes' own bounds x scale. Rotation does not change it
        // (1.3.0 used world bounding boxes, which grow when a flat model is turned, so tilted shades came out smaller).
        const float ShadeSide = 0.70710678f;
        // 1.3.8: a renderer's radius from its own mesh x scale. The world bounding box of a turned sphere mesh is too big
        // (Mercury: box 7.25, sphere 6.57 = collider 6.59). 1.3.7's "smallest" pick took an aurora (3.17) and put shades inside the planet.
        static float MeshRadius(MeshRenderer r)
        {
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return r.bounds.extents.x;
            var e = mf.sharedMesh.bounds.extents; var s = r.transform.lossyScale;
            return Mathf.Max(Mathf.Abs(e.x * s.x), Mathf.Max(Mathf.Abs(e.y * s.y), Mathf.Abs(e.z * s.z)));
        }
        static float LocalSize(Transform root)
        {
            float size = 0f;
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(false))
            {
                if (mf.sharedMesh == null) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                var e = mf.sharedMesh.bounds.extents; var s = mf.transform.lossyScale;
                size = Mathf.Max(size, 2f * Mathf.Max(Mathf.Abs(e.x * s.x), Mathf.Max(Mathf.Abs(e.y * s.y), Mathf.Abs(e.z * s.z))));
            }
            return size;
        }

        // Scale the model so its largest dimension is the configured km at the body's drawing scale.
        static readonly Dictionary<int, float> lastFactor = new Dictionary<int, float>();
        static Type tCollider; static PropertyInfo pBounds;
        // 1.3.2: per body (keyed by the models' parent): drawn radius, real radius km, GM (m^3/s^2), for orbit distance and period.
        class BodyInfo { public float visR; public double realKm, gm; public string name; public string measured; public float rendR, colR; public string rendName = ""; public float at = -99f; }
        static readonly Dictionary<int, BodyInfo> bodyInfo = new Dictionary<int, BodyInfo>();
        static readonly HashSet<int> orbitLogged = new HashSet<int>();
        static double visualClock; static int visualFrame = -1;
        static readonly DateTime epoch = new DateTime(2000, 1, 1);
        // Orbit phase in radians for a ring of radius rKm around a body with gravitational parameter gm.
        static float OrbitPhase(BodyInfo b, double rKm, out double periodS, double visualScale = 1)
        {
            periodS = b.gm > 0 ? 2 * Math.PI * Math.Sqrt(Math.Pow(rKm * 1000.0, 3) / b.gm) : 0;
            var tc = MonoBehaviourSingleton<Manager.TimeController>.Instance;
            if (string.Equals(Plugin.OrbitClock.Value, "Game", StringComparison.OrdinalIgnoreCase) && periodS > 0 && tc != null)
            {
                double t = (tc.CurrentTime - epoch).TotalSeconds;
                return (float)(2 * Math.PI * ((t % periodS) / periodS));
            }
            if (visualFrame != Time.frameCount)
            {
                visualFrame = Time.frameCount;
                if (tc == null || tc.CurrentTimeScale > 0f) visualClock += Time.unscaledDeltaTime * SpeedFactor(tc);   // stands still while paused
            }
            double p = Math.Max(1f, Plugin.VisualOrbitSeconds.Value) * visualScale;
            return (float)(2 * Math.PI * ((visualClock % p) / p));
        }
        // 1.5.3: OrbitClock Scaled. Game speed relative to the slowest speed button: TimeController::SetTime1 sets
        // Economic::baseTimeScale x Economic::multiTime2 (5000 game seconds per real second in a test game).
        static double refScale; static bool refLogged;
        static double SpeedFactor(Manager.TimeController tc)
        {
            if (tc == null || !string.Equals(Plugin.OrbitClock.Value, "Scaled", StringComparison.OrdinalIgnoreCase)) return 1.0;
            if (refScale <= 0)
            {
                try
                {
                    var eco = Traverse.Create(Manager.GameManager.Instance).Property("Economic");
                    double b = Convert.ToDouble(eco.Field("baseTimeScale").GetValue()), m = Convert.ToDouble(eco.Field("multiTime2").GetValue());
                    refScale = (int)(b * m);
                }
                catch { }
                if (refScale <= 0) refScale = 5000;
                if (!refLogged) { refLogged = true; Plugin.Log.LogInfo("Mirror orbit clock Scaled: slowest game speed = " + refScale + " game s per real s"); }
            }
            return Math.Max(0.0, tc.CurrentTimeScale / refScale);
        }
        static readonly Dictionary<int, float> sizeCheckAt = new Dictionary<int, float>();
        // The body that owns a model: usually an ancestor; otherwise the ObjectInfo whose dictionaryObjectOnOrbit holds it.
        static readonly Dictionary<int, ObjectInfo> bodyOfParent = new Dictionary<int, ObjectInfo>();
        static readonly HashSet<int> diagDone = new HashSet<int>(), diagSizes = new HashSet<int>(), diagRend = new HashSet<int>();
        static readonly Dictionary<int, float> failedAt = new Dictionary<int, float>();
        static readonly AccessTools.FieldRef<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>> fModels2 =
            AccessTools.FieldRefAccess<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>>("dictionaryObjectOnOrbit");
        static ObjectInfo BodyOf(Transform parent, ObjectOnOrbit ooo)
        {
            int key = parent.GetInstanceID();
            ObjectInfo b;
            if (bodyOfParent.TryGetValue(key, out b) && b != null) return b;
            float failed;
            if (failedAt.TryGetValue(key, out failed) && Time.unscaledTime - failed < 30f) return null;   // full scan is slow: retry at most every 30 s
            b = parent.GetComponentInParent<ObjectInfo>();
            if (b == null)
                foreach (var oi in UnityEngine.Object.FindObjectsOfType<ObjectInfo>())
                {
                    var d = fModels2(oi);
                    if (d == null) continue;
                    foreach (var kv in d) if (kv.Value != null && kv.Value.Contains(ooo)) { b = oi; break; }
                    if (b != null) break;
                }
            if (b != null) bodyOfParent[key] = b; else failedAt[key] = Time.unscaledTime;
            return b;
        }
        static void Diag(Transform parent, string why)
        {
            if (!diagDone.Add(parent.GetInstanceID())) return;
            string chain = ""; for (var x = parent; x != null; x = x.parent) chain = x.name + (chain.Length > 0 ? "/" + chain : "");
            Plugin.Log.LogWarning("True size skipped at " + chain + ": " + why);
        }

        // 1.6.4: the body's drawn size, measured at most every 2 s for all its models together (was once per model, which walked
        // every mesh under the body, all the other models included, for each of them).
        static bool IsPlanetSphere(MeshRenderer r)
        {
            var mf = r.GetComponent<MeshFilter>();
            return mf != null && mf.sharedMesh != null && mf.sharedMesh.name.StartsWith("SphereHighPoly", StringComparison.Ordinal);
        }
        // 1.19.0: every drawn mesh of a body except this mod's own models. Their rigs are left out as a whole: with 70 solar cannons that is
        // about 2,000 meshes, which were all looked at every two seconds.
        static readonly List<MeshRenderer> own = new List<MeshRenderer>();
        static List<MeshRenderer> OwnMeshes(ObjectInfo body)
        {
            own.Clear();
            if (body.GetComponentInParent<SpawnPoinObjectOnOrbit>() == null) Walk(body.transform);
            return own;
        }
        static void Walk(Transform t)
        {
            SpawnPoinObjectOnOrbit rig; MeshRenderer r;
            if (!t.gameObject.activeSelf || t.TryGetComponent(out rig)) return;
            if (t.TryGetComponent(out r)) own.Add(r);
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i));
        }
        static BodyInfo Measure(Transform parent, ObjectInfo body)
        {
            BodyInfo have;
            if (bodyInfo.TryGetValue(parent.GetInstanceID(), out have) && Time.unscaledTime - have.at < 1.9f) return have;
            if (tCollider == null) tCollider = Type.GetType("UnityEngine.Collider, UnityEngine.PhysicsModule");
            var col = tCollider != null ? body.GetComponent(tCollider) : null;
            if (col == null && tCollider != null) col = body.GetComponentInChildren(tCollider);
            double realKm = body.Radius / 1000.0;
            if (realKm <= 0) { Diag(parent, body.name + ": radius " + realKm + " km"); return null; }
            // 1.2.0/1.2.1 used only the collider: in game it gave nothing (disabled colliders report empty bounds).
            float colR = 0f;
            if (col != null) { if (pBounds == null) pBounds = tCollider.GetProperty("bounds"); colR = ((Bounds)pBounds.GetValue(col, null)).extents.x; }
            float rendR = 0f; string rendName = "";
            for (var x = parent; x != null && rendR <= 0f; x = x.parent)
            {
                var rr = x.GetComponent<MeshRenderer>();
                if (rr != null && MeshRadius(rr) > 0f) { rendR = MeshRadius(rr); rendName = x.name; }
                if (x == body.transform) break;
            }
            if (rendR <= 0f)
            {
                // 1.3.7: 1.3.6 took the LARGEST renderer under the body. At Mercury that was 'Planet_LOD1' (7.28 units)
                // while screenshots put the visible surface near 4 units, so shades drew ~1.8x too big and too far.
                // Now: list every drawing renderer once per body in the log, and take the smallest planet-sized one
                // (>= 25% of the largest, so markers and lights are skipped). BodyRadiusPick = Largest restores 1.3.6.
                var cands = new List<MeshRenderer>(); float maxR = 0f;
                foreach (var rr in OwnMeshes(body))
                {
                    if (rr.GetComponentInParent<SpawnPoinObjectOnOrbit>() != null) continue;   // our own models
                    if (rr.GetComponentInParent<Game.VisualizationScripts.ObjectOrbitVisualization>() != null) continue;   // 1.6.5: the drag-and-drop ring
                    if (!rr.enabled || !rr.gameObject.activeInHierarchy || MeshRadius(rr) <= 0f || rr.name.IndexOf("Aurora", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (rr.name.IndexOf("field line", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // 1.6.6: Tilted Worlds' magnetic field lines
                    cands.Add(rr);
                }
                // 1.6.6: the planet's own sphere (all its detail levels), when it has one; elevators, field lines and markers don't count then
                if (cands.Exists(IsPlanetSphere)) cands.RemoveAll(r => !IsPlanetSphere(r));
                foreach (var rr in cands) maxR = Mathf.Max(maxR, MeshRadius(rr));
                bool largest = !string.Equals(Plugin.BodyRadiusPick.Value, "Smallest", StringComparison.OrdinalIgnoreCase);
                foreach (var rr in cands)
                {
                    float e = MeshRadius(rr);
                    if (largest ? e > rendR : (e >= 0.25f * maxR && (rendR <= 0f || e < rendR))) { rendR = e; rendName = rr.name; }
                }
                if (diagRend.Add(parent.GetInstanceID()))
                {
                    var sb = new System.Text.StringBuilder();
                    foreach (var rr in cands)
                    {
                        var mf = rr.GetComponent<MeshFilter>();
                        sb.AppendFormat(" ['{0}' world {1:0.###} visible={2} scale {3:0.###} mesh {4}]", rr.name, MeshRadius(rr), rr.isVisible,
                            rr.transform.lossyScale.x, mf != null && mf.sharedMesh != null ? mf.sharedMesh.name + " " + mf.sharedMesh.bounds.extents.x.ToString("0.###") : "-");
                    }
                    Plugin.Log.LogInfo("Body renderers at " + body.name + " (picked '" + rendName + "' " + rendR.ToString("0.###") + "):" + sb);
                }
            }
            float visR = rendR > 0f ? rendR : colR;
            double gm = 0; try { gm = 6.674e-11 * body.Mass; } catch { }
            // Nothing drawn this moment: keep the last good size, as before (1.6.3 left the old entry in place too).
            if (visR <= 0f && have != null && have.visR > 0f) { have.at = Time.unscaledTime; return have; }
            var info = new BodyInfo { visR = visR, realKm = realKm, gm = gm, name = body.name, rendR = rendR, rendName = rendName, colR = colR, at = Time.unscaledTime };
            info.measured = visR.ToString("0.###") + " ('" + (rendR > 0f ? rendName : "collider") + "')";
            if (visR > 0f) bodyInfo[parent.GetInstanceID()] = info;   // unmeasured bodies get no entry: the layout then leaves the game's own distance
            return info;
        }

        static void Resize(SpawnPoinObjectOnOrbit sp, Transform parent, Kind k)
        {
            var ooo = Model(sp);
            if (ooo == null) return;
            var body = BodyOf(parent, ooo);
            if (body == null) { Diag(parent, "no ObjectInfo owns this model"); return; }
            var info = Measure(parent, body);
            if (info == null) return;
            float visR = info.visR, rendR = info.rendR, colR = info.colR; double realKm = info.realKm; string rendName = info.rendName;
            bool own = k == Kind.Mirror && MirrorModel.On, gun = k == Kind.Cannon && SolarCannonModel.On;
            float size = own ? MirrorModel.Dress(ooo.gameObject).lossyScale.x * MirrorModel.HeightUnits : gun ? SolarCannonModel.Dress(ooo.gameObject).lossyScale.x * SolarCannonModel.HeightUnits : LocalSize(sp.Spawn) * (k == Kind.Shade ? ShadeSide : 1f);   // 1.3.6: the shade mesh is a square set corner-up in its own box, so its side = box / sqrt 2
            float wantKm = k == Kind.Shade ? Plugin.ShadeSizeKm.Value : Plugin.MirrorSizeKm.Value;
            if (own) wantKm *= MirrorModel.HeightKm / MirrorModel.SlotKm;   // 1.16.0: MirrorSizeKm stays the slot on the ring, the model is taller
            if (gun) wantKm *= SolarCannonModel.HeightKm / MirrorModel.SlotKm;   // 1.18.0
            float want = visR > 0f ? (float)(wantKm * visR / realKm) : 0f;
            // 1.3.7: every shade the same drawn size at every body, not scaled to the body (the game draws planets at
            // different km per unit: Venus 1.49 units per 1000 km, Mercury ~3). FixedShadeUnits 1.457 = 978 km at Venus's scale.
            if (k == Kind.Shade && Plugin.FixedShadeUnits.Value > 0f) { want = Plugin.FixedShadeUnits.Value; if (visR <= 0f) visR = 1f; }
            if (diagSizes.Add(parent.GetInstanceID()))
                Plugin.Log.LogInfo(string.Format("True size at {0}: body {1} radius {2:0} km, drawn radius {3:0.####} (renderer '{4}' {5:0.####}, collider {6:0.####}), model {7:0.####} -> {8:0.####}",
                    parent.parent != null ? parent.parent.name : parent.name, body.name, realKm, visR, rendName, rendR, colR, size, want));
            if (visR <= 0f || size <= 0f) return;
            float f = want / size;
            if (Mathf.Abs(f - 1f) < 0.01f) return;   // 1.3.1: size no longer jitters with rotation, so hold it to 1%
            ooo.transform.localScale *= f;
            int id = sp.GetInstanceID();
            if (!lastFactor.ContainsKey(id)) Plugin.Log.LogInfo(string.Format("{0} at {1}: model {2:0.###} -> {3:0.###} units ({4} km; body radius {5:0} km = {6:0.###} units)",
                k, body.name, size, want, wantKm, realKm, visR));
            lastFactor[id] = f;
        }

        // The face normal in the model's local space = the thinnest axis of its biggest mesh; the roll axis = its longest
        // other axis (both found once per model).
        static readonly Dictionary<int, Vector3[]> faceAxes = new Dictionary<int, Vector3[]>();
        // 1.3.1 (shades and mirrors): turn the model so its face normal is n and its roll axis lies along rollRef.
        // 1.3.0 only tilted mirrors and kept the game's random spin around the normal; shades kept the game's random
        // rig rotation (0-360 deg yaw, +-10 deg tilt), so no two looked alike.
        static void Orient(SpawnPoinObjectOnOrbit sp, Kind k, Vector3 n, Vector3 rollRef)
        {
            var ooo = Model(sp);
            if (ooo == null) return;
            var t = ooo.transform;
            int id = sp.GetInstanceID();
            Vector3[] ax;
            if (!faceAxes.TryGetValue(id, out ax))
            {
                MeshFilter best = null; float bestSize = 0f;
                foreach (var mf in t.GetComponentsInChildren<MeshFilter>(false))
                {
                    if (mf.sharedMesh == null) continue;
                    var e = mf.sharedMesh.bounds.extents; float s = e.x * e.y + e.y * e.z + e.x * e.z;
                    if (s > bestSize) { bestSize = s; best = mf; }
                }
                if (best == null) return;
                var ex = best.sharedMesh.bounds.extents;
                Vector3 thin, roll;
                if (ex.x <= ex.y && ex.x <= ex.z) { thin = Vector3.right; roll = ex.y >= ex.z ? Vector3.up : Vector3.forward; }
                else if (ex.y <= ex.z) { thin = Vector3.up; roll = ex.x >= ex.z ? Vector3.right : Vector3.forward; }
                else { thin = Vector3.forward; roll = ex.x >= ex.y ? Vector3.right : Vector3.up; }
                ax = new[] { t.InverseTransformDirection(best.transform.TransformDirection(thin)).normalized,
                             t.InverseTransformDirection(best.transform.TransformDirection(roll)).normalized };
                faceAxes[id] = ax;
                Plugin.Log.LogInfo(k + " face axes at " + (sp.transform.parent != null && sp.transform.parent.parent != null ? sp.transform.parent.parent.name : "?") +
                    ": mesh '" + best.name + "' extents " + ex + ", normal (local) " + ax[0] + ", roll (local) " + ax[1]);
            }
            if (n.sqrMagnitude < 1e-6f) return;
            n.Normalize();
            if (k == Kind.Shade ? Plugin.FlipShades.Value : k == Kind.Cannon ? MirrorReadout.Plugin.CannonBarrelAway.Value : Plugin.FlipMirrors.Value) n = -n;   // every model shows the same side; this picks which
            var r1 = Quaternion.FromToRotation(t.TransformDirection(ax[0]), n) * t.rotation;
            Vector3 refP = Vector3.ProjectOnPlane(rollRef, n);
            if (k == Kind.Shade) refP = Quaternion.AngleAxis(45f, n) * refP;   // 1.3.6: the shade square sits corner-up in its mesh; turn it edge-up so the array tiles flat
            if (refP.sqrMagnitude > 1e-8f)
            {
                Vector3 curRoll = Vector3.ProjectOnPlane(r1 * ax[1], n);
                if (curRoll.sqrMagnitude > 1e-8f) r1 = Quaternion.AngleAxis(Vector3.SignedAngle(curRoll, refP, n), n) * r1;
            }
            t.rotation = r1;
        }

        static string BodyLabel(Transform parent, string fallback) { return parent.parent != null && fallback == "View" ? parent.parent.name : fallback; }

        static void Postfix(SpawnPoinObjectOnOrbit __instance)
        {
            try
            {
                var k = KindOf(__instance);
                if (k == Kind.Shade ? !Plugin.Shades.Value : (k == Kind.Mirror || k == Kind.Cannon) ? !Plugin.Mirrors.Value : true) return;
                var spawn = __instance.Spawn; var pivot = __instance.transform; var parent = pivot.parent;
                if (spawn == null || parent == null) return;
                var sun = MonoBehaviourSingleton<Manager.ObjectInfoManager>.Instance.mainObjectInfoSun;
                if (sun == null) return;
                Vector3 sunPos = sun.NBody != null ? sun.NBody.transform.position : sun.transform.position;
                Vector3 center = parent.position;
                Vector3 radial = spawn.position - center, toSun = sunPos - center;
                if (radial.sqrMagnitude < 1e-12f || toSun.sqrMagnitude < 1e-12f) return;
                toSun.Normalize();

                __instance.TurnOnOffRotation(false);   // stop the orbiting spin
                ExtraModelsPatch.Resync();   // 1.3.4: draw units finished since the last check

                int index;
                var g = GroupOf(__instance, parent, k, out index);

                if (Plugin.TrueSize.Value) { float last; int sid = __instance.GetInstanceID(); bool first = !sizeCheckAt.TryGetValue(sid, out last);
                    // 1.6.4: the first re-check comes 0-2 s later depending on the slot, so the models of an array don't all check in one frame
                    if (first || Time.unscaledTime - last > 2f) { sizeCheckAt[sid] = Time.unscaledTime - (first ? (index % 20) * 0.1f : 0f); Resize(__instance, parent, k); } }
                // Spacing from the model's own size, refreshed every 2 s (zoom swaps LODs); 0.5-15 deg.
                if (Time.unscaledTime - g.stepAt > 2f || g.step <= 0f)
                {
                    float a0 = ModelAngle(__instance, radial.magnitude);
                    if (a0 > 0f) { g.step = Mathf.Clamp(a0 * Mathf.Max(0.5f, Plugin.Spacing.Value), 0.5f * Mathf.Deg2Rad, 15f * Mathf.Deg2Rad); g.stepAt = Time.unscaledTime; }
                    else if (g.step <= 0f) g.step = 3f * Mathf.Deg2Rad;
                }

                // Centre of this model's array, then its slot in the hexagon.
                // 1.19.0: measured from Z, which stands upright on the plane the planets move in. Before it was Y, which lies in that plane:
                // twice a year the Sun line swept past it, and every ring and shade array made a quick half turn.
                Vector3 inPlane = Vector3.Cross(toSun, Vector3.forward);
                if (inPlane.sqrMagnitude < 1e-8f) inPlane = Vector3.Cross(toSun, Vector3.up);
                inPlane.Normalize();
                int slot = index; Vector3 c = toSun;
                if (k == Kind.Mirror)
                {
                    int side = (index & 1) == 0 ? 1 : -1; slot = index >> 1;
                    float a = Plugin.MirrorAngle.Value * Mathf.Deg2Rad;
                    c = (toSun * Mathf.Cos(a) + inPlane * side * Mathf.Sin(a)).normalized;
                }
                Vector3 u = Vector3.Cross(c, Vector3.forward);
                if (u.sqrMagnitude < 1e-8f) u = inPlane;
                u.Normalize();
                Vector3 v = Vector3.Cross(u, c).normalized;
                // 1.3.5: square shades tile edge to edge on a square grid lined up with their edges (u, v match the
                // shade roll set in Orient); a hexagon of squares left wide gaps. Mirrors keep the hexagon.
                Vector2 h = (k == Kind.Shade && Plugin.ShadeFaceSun.Value ? Grid(slot) : Hex(slot)) * g.step;
                Vector3 want = (c + u * Mathf.Tan(h.x) + v * Mathf.Tan(h.y)).normalized;
                bool cannon = k == Kind.Cannon;
                bool ring = (k == Kind.Mirror && Plugin.MirrorRing.Value) || cannon;
                float ringRadii = 0f, ringZ = 0f, phase = 0f;
                if (ring)
                {
                    // 1.3.0: mirrors evenly spaced on the terminator (the circle between the lit and dark halves)
                    // 1.4.1: in up to MirrorRings rings, each next one a mirror width farther out
                    Vector3 r2 = Vector3.Cross(toSun, inPlane).normalized;
                    BodyInfo ob;
                    bool known = bodyInfo.TryGetValue(parent.GetInstanceID(), out ob) && ob.visR > 0f;
                    float baseRadii = Plugin.MirrorOrbitRadii.Value > 0f ? Plugin.MirrorOrbitRadii.Value : (known ? radial.magnitude / ob.visR : 1.2f);
                    if (cannon) baseRadii = CannonBase(parent, ob, known, baseRadii);
                    else if (known && MirrorModel.On && g.members.Count > 1) baseRadii = Mathf.Max(baseRadii, (float)(MirrorModel.FirstRingKm / ob.realKm));   // 1.16.0: small moons: the station ends must not meet in the middle
                    int most = int.MaxValue;
                    if (cannon && known && SolarCannonModel.On)
                    {
                        double slotKm = MirrorModel.SlotKm / Math.Max(1f, Plugin.MirrorSizeKm.Value);   // the setting scales the models: count in kilometres of the unscaled one
                        baseRadii = Mathf.Max(baseRadii, (float)(SolarCannonModel.FirstRingKm(ob.realKm * slotKm, g.members.Count) / (ob.realKm * slotKm)));
                        most = SolarCannonModel.Places(ob.realKm * baseRadii * slotKm);
                    }
                    int slot0 = index, onRing = Mathf.Max(1, g.members.Count), ringNo = 0, ringsUsed = 1;
                    if (known)
                    {
                        double sz = DesignSize(__instance, k) * Mathf.Max(1f, Plugin.Spacing.Value);
                        if (sz > 0)
                        {
                            ringsUsed = RingsUsed(g.members.Count, baseRadii * ob.visR, sz, most);
                            ringNo = RingSlot(index, g.members.Count, ringsUsed, out slot0, out onRing); ringRadii = (float)(RingR(baseRadii * ob.visR, sz, ringNo, cannon) / ob.visR);
                        }
                    }
                    if (ringRadii <= 0f) ringRadii = baseRadii;
                    // 1.4.2: stagger the rings along the Sun line: inner back, middle on the terminator, outer forward, so beams aimed
                    // at the body pass beside the rings inside them instead of into them
                    bool behind = k == Kind.Mirror && known && MirrorBehind.On;
                    double backRadii = 0;
                    if (behind)
                    {
                        // 1.15.0: a dome, outer rings nearer the body; an outer mirror's beam passes in front of the rings inside it
                        double w = DesignSize(__instance, k) / ob.visR, gap = w * Mathf.Max(1f, Plugin.Spacing.Value), last = RingR(baseRadii, gap, ringsUsed - 1);
                        backRadii = MirrorBehind.Radii(BodyOf(parent, Model(__instance)), ob.visR, baseRadii, last, MirrorModel.On ? w * MirrorModel.HeightKm / MirrorModel.SlotKm : w);
                        ringZ = (float)((MirrorBehind.Rise(ringRadii, baseRadii, last) - backRadii) * ob.visR);
                    }
                    else if (known && !cannon && Plugin.MirrorRingStagger.Value > 0f)
                    {
                        double sz = DesignSize(__instance, k) * Mathf.Max(1f, Plugin.Spacing.Value);
                        float mid = (ringsUsed - 1) * 0.5f, dk = ringNo - mid;   // 1.5.0: centred on the rings in use (1.4.2: on MirrorRings)
                        if (sz > 0 && Mathf.Abs(dk) > 1e-3f)
                        {
                            double r0 = baseRadii * ob.visR, rk = RingR(r0, sz, ringNo), rm = r0 + mid * sz * Step(false);
                            ringZ = (float)(dk * Plugin.MirrorRingStagger.Value * sz * (dk > 0 ? Math.Max(1.0, rk / rm) : 1.0));
                        }
                    }
                    float ang = RingAngle(ringNo, slot0, onRing, ringsUsed);
                    if (Plugin.MirrorOrbit.Value && known)
                    {
                        // 1.3.2: dawn-dusk polar orbit, the ring turns along the day/night line. 1.5.1: every ring turns at the
                        // same rate as the first, so the interleaved mirrors stay in step (outer rings move faster in km/s)
                        double rKm = ob.realKm * baseRadii;
                        // 1.14.0: a ring held up by sunlight circles 1.41x slower than a free orbit at that distance (period ~ r^1.5)
                        if (behind) rKm = ob.realKm * Math.Sqrt(backRadii * backRadii + baseRadii * baseRadii) * Math.Pow(2, 1 / 3.0);
                        double per;
                        phase = OrbitPhase(ob, rKm, out per);
                        ang += phase;
                        if (ringNo == 0 && orbitLogged.Add(parent.GetInstanceID() * 2 + (cannon ? 1 : 0)))
                            Plugin.Log.LogInfo(string.Format((cannon ? "Solar cannon" : "Mirror") + " orbit at {0}: {1:0} km ({2:0.0} radii), true period {3:0.0} h, clock {4}{5}",
                                ob.name, rKm, rKm / ob.realKm, per / 3600.0, Plugin.OrbitClock.Value,
                                string.Equals(Plugin.OrbitClock.Value, "Game", StringComparison.OrdinalIgnoreCase) ? "" : " (" + Plugin.VisualOrbitSeconds.Value + " s per orbit)"));
                    }
                    want = (inPlane * Mathf.Cos(ang) + r2 * Mathf.Sin(ang)).normalized;
                }

                // Turn the whole spawn rig so the model lands there, keeping its orientation relative to the body.
                var q = Quaternion.FromToRotation(radial.normalized, want);
                pivot.rotation = q * pivot.rotation;

                // 1.3.2: distance from the body, in body radii (0 = the game's own)
                float radii = k == Kind.Mirror ? Plugin.MirrorOrbitRadii.Value : k == Kind.Cannon ? MirrorReadout.Plugin.CannonOrbitRadii.Value : Plugin.ShadeDistanceRadii.Value;
                BodyInfo db;
                if (bodyInfo.TryGetValue(parent.GetInstanceID(), out db) && db.visR > 0f)
                {
                    // 1.3.9: room for the bigger models
                    if (ring) radii = ringRadii;
                    else if (k == Kind.Shade && radii > 0f)
                    {
                        float sz = DesignSize(__instance, k) * Mathf.Max(0.5f, Plugin.Spacing.Value);
                        radii = Mathf.Max(radii, sz / (MaxShadeStep * db.visR));
                    }
                }
                if (radii > 0f && bodyInfo.TryGetValue(parent.GetInstanceID(), out db))
                {
                    Vector3 off = spawn.position - center;
                    float d = db.visR * radii;
                    if (ring && ringZ != 0f) off = Vector3.ProjectOnPlane(off, toSun);   // 1.4.2: radius measured in the ring's plane
                    if (off.sqrMagnitude > 1e-12f && (ringZ != 0f || Mathf.Abs(off.magnitude - d) > 1e-4f * d)) spawn.position = center + off.normalized * d + toSun * ringZ;
                }

                // 1.3.0: tilt each mirror so its face bisects the Sun and the body (it bounces sunlight down onto it)
                // 1.3.1: every model of a kind is turned the same way, around its face normal too.
                //   Mirror: face bisects the Sun and the body (bounces sunlight down onto it); edge along the ring.
                //   Shade: face square to the Sun; edge along the body's north-south line, so the array lines up.
                Vector3 pos = spawn.position;
                if (cannon && SolarCannonModel.On)
                {
                    var mo = Model(__instance);
                    if (mo != null)
                    {
                        SolarCannonModel.Dress(mo.gameObject);
                        var tc = MonoBehaviourSingleton<Manager.TimeController>.Instance;
                        SolarCannonModel.Tick(Time.frameCount, tc == null || tc.CurrentTimeScale > 0f ? Time.unscaledDeltaTime : 0f);
                        var bo = BodyOf(parent, mo);
                        int target = bo == null ? 0 : CannonTarget(parent.GetInstanceID(), __instance.GetInstanceID(), g, bo);
                        SolarCannonModel.Place(mo.gameObject, toSun, pos - center, inPlane, Vector3.Cross(toSun, inPlane).normalized, PlanetPlane.North(bo), parent.GetInstanceID(), target);
                    }
                }
                else if (cannon)
                    Orient(__instance, k, toSun, Vector3.Cross(toSun, pos - center));   // flat: face square to the Sun, no tilt toward the body
                else if (k == Kind.Mirror && MirrorModel.On)
                {
                    var mo = Model(__instance);
                    if (mo != null)
                    {
                        MirrorModel.Dress(mo.gameObject);
                        BodyInfo mb; bool has = bodyInfo.TryGetValue(parent.GetInstanceID(), out mb) && mb.visR > 0f;
                        var bo = BodyOf(parent, mo);
                        MirrorModel.Place(mo.gameObject, toSun + (center - pos).normalized, pos - center, center, has ? mb.visR : 0f, MirrorModel.ColorOf(parent.GetInstanceID(), bo != null ? bo.viewRener : null), parent.GetInstanceID());
                    }
                }
                else if (k == Kind.Mirror && Plugin.MirrorFaceSun.Value)
                    Orient(__instance, k, toSun + (center - pos).normalized, Vector3.Cross(toSun, pos - center));
                else if (k == Kind.Shade && Plugin.ShadeFaceSun.Value)
                    Orient(__instance, k, toSun, Vector3.Cross(toSun, inPlane));

                if (Plugin.LogMoves.Value)
                {
                    BodyInfo wb; bodyInfo.TryGetValue(parent.GetInstanceID(), out wb);
                    if (g.watch == null) g.watch = MoveWatch.New((k == Kind.Shade ? "Shades" : k == Kind.Cannon ? "Solar cannons" : "Mirrors") + " at " + (wb != null ? BodyLabel(parent, wb.name) : BodyLabel(parent, "?")));
                    MoveWatch.Seen(g.watch, __instance.GetInstanceID(), __instance.gameObject, spawn.position - center, toSun, inPlane, phase,
                        wb != null ? wb.visR : 0f, spawn.lossyScale.x * (Model(__instance) != null ? Model(__instance).transform.localScale.x : 1f),
                        g.members.Count, wb != null ? wb.measured : "not measured");
                }

                if (g.members.Count > g.logged)
                {
                    g.logged = g.members.Count;
                    Plugin.Log.LogInfo(string.Format("{0} array at {1}: {2} models, {3:0.0} deg apart",
                        k == Kind.Shade ? "Shade" : k == Kind.Cannon ? "Solar cannon" : "Mirror", parent.parent != null ? parent.parent.name : parent.name, g.members.Count, g.step * Mathf.Rad2Deg));
                    g.posLogAt = Time.unscaledTime + 3f;
                }
                // 1.3.3: 3 s after the array changes, log where every model is and whether it draws (Mercury's 2nd shade check)
                if (g.posLogAt > 0f && Time.unscaledTime > g.posLogAt)
                {
                    g.posLogAt = 0f;
                    var sb = new System.Text.StringBuilder();
                    foreach (var m in g.members)
                    {
                        if (m == null || m.Spawn == null) { sb.Append(" [gone]"); continue; }
                        Vector3 o = m.Spawn.position - center; int on = 0, all = 0;
                        foreach (var r in m.Spawn.GetComponentsInChildren<MeshRenderer>(true)) { all++; if (r.enabled && r.gameObject.activeInHierarchy) on++; }
                        sb.AppendFormat(" [{0:0.00},{1:0.00},{2:0.00} r={3:0.00} active={4} renderers {5}/{6}]", o.x, o.y, o.z, o.magnitude, m.gameObject.activeInHierarchy, on, all);
                    }
                    Plugin.Log.LogInfo((k == Kind.Shade ? "Shade" : k == Kind.Cannon ? "Solar cannon" : "Mirror") + " positions at " + (parent.parent != null ? parent.parent.name : parent.name) + ":" + sb);
                }
            }
            catch (Exception e)
            {
                if (!warned) { warned = true; Plugin.Log.LogWarning("Mirror Station Keeping skipped: " + e); }
            }
        }
    }
}
