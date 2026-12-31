// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Camera & Interface 1.2.0 (Camera Changes until 1.1.0) - BepInEx 5 plugin for Solar Expanse.
// This file: the camera on moons. Clicks.cs: clicks on the map and planning. PageLists.cs: lists on a planet's page. Notices.cs: notices.
// The ideas for those three come from UXTweaks by Kahitar (github.com/Kahitar/SolarExpanse_UXTweaks); the code is our own.
// With UXTweaks installed they stay off, so nothing is done twice.
//
// Problem: zoomed in on a moon while paused, the camera jumps out to the planet as soon as time runs.
// Cause: above a time speed of 1000 (the slowest play speed is 5000) the game swaps the camera target from a moon to the body
// it circles, because at high speed the planet would whirl through the view.
// What this mod does:
// - The camera stays on the moon, with your zoom, up to a speed you choose (StayUpToSpeed, default 1 = the normal play button).
//   At faster speeds it moves out to the planet, as in the base game. The same for any natural or captured body that circles another.
//   Space stations and parked ships keep the game's behaviour: they circle several times a second and can't be followed smoothly.
// - When the planet would sweep past more than 1.5 times a second, it and its other moons are not drawn while you are close to
//   your moon. They are back as soon as you slow down, pause, zoom out or pick something else. Drawing only.
// - Zooming far out while time runs glides the view over to the planet; zooming in again brings you back to the moon.
// - You can zoom in closer to every planet, moon and asteroid: the game stops at 3 times its radius, this mod at 1.3 by default.
//   It never goes below the clouds or the highest ground. Other camera targets (ships, buildings) keep their own limits.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using CameraControl;
using Data;
using Game.Info;
using HarmonyLib;
using Manager;
using UnityEngine;

namespace CameraChanges
{
    [BepInPlugin("com.grimacester.solarexpanse.camerachanges", "Camera & Interface", "1.2.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.camerachanges";
        static ManualLogSource Log;
        static ConfigEntry<bool> Enabled, ZoomOutToPlanet;
        static ConfigEntry<float> HideAbove, Closest, StayUpTo;
        static bool started;
        static int warned, said, zoomSaid;

        static AccessTools.FieldRef<MyCameraController, Transform> target;
        static AccessTools.FieldRef<MyCameraController, ObjectInfo> targetInfo, proxyInfo;
        static AccessTools.FieldRef<MyCameraController, bool> proxyBool;
        static AccessTools.FieldRef<ObjectInfo, bool> conditional;
        static AccessTools.FieldRef<MyCameraController, float> limit, zoom, t;
        static AccessTools.FieldRef<MyCameraController, Vector2> zoomRange, bodyRange, scrollRange;
        static System.Reflection.MethodInfo normalize;
        static Transform closeBody;            // the body whose zoom limit was moved closer, and the radius of its outermost shell
        static float closeShell, gameNear = -1f, setNear;
        static AccessTools.FieldRef<MyCameraController, Vector3> startPos, currentPos, targetPos;

        static float gameLimit = -1f;          // the game's own switch speed
        static ObjectInfo moon, planet;        // what the camera is locked on, and what that circles; null when not locked
        static float glide;                    // 0 = zooming out keeps the moon in the middle (paused), 1 = it hands over to the planet
        static float weight;                   // how far the view has been handed over to the planet now

        sealed class Ancestor { public ObjectInfo Body; public Vector3 Last; public float Angle, Rate; public bool Hide; }
        static readonly List<Ancestor> ancestors = new List<Ancestor>();
        static readonly HashSet<Renderer> hidden = new HashSet<Renderer>();
        static float windowStart, nextScan;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            Enabled = Config.Bind("General", "Enabled", true, "The camera stays on the moon you are looking at when time runs.");
            StayUpTo = Config.Bind("General", "StayUpToSpeed", 1f, new ConfigDescription("Fastest speed at which the camera stays on the moon, counted in the game's normal speed: 0.2, 1, 2, 4 or 8. At faster speeds it moves out to the planet, as in the base game. 8 = always stay.", new AcceptableValueRange<float>(0.2f, 8f)));
            Closest = Config.Bind("Zoom", "ClosestZoom", 1.3f, new ConfigDescription("How close you can zoom in on a planet, moon or asteroid, in its radii from the center (1 = the surface). The game itself allows 3. Applies the next time you pick a body.", new AcceptableValueRange<float>(1.05f, 3f)));
            HideAbove = Config.Bind("Comfort", "HidePlanetAboveLapsPerSecond", 1.5f, "Close to a moon, the planet it circles is not drawn while it would sweep past more often than this per second (it would flicker). 0 = always draw it.");
            ZoomOutToPlanet = Config.Bind("Comfort", "ZoomOutToPlanet", true, "While time runs, zooming far out from a moon centers the view on its planet. Zooming in again returns to the moon.");
            try
            {
                target = AccessTools.FieldRefAccess<MyCameraController, Transform>("target");
                targetInfo = AccessTools.FieldRefAccess<MyCameraController, ObjectInfo>("targetObjectInfo");
                proxyInfo = AccessTools.FieldRefAccess<MyCameraController, ObjectInfo>("proxyObjectInfo");
                proxyBool = AccessTools.FieldRefAccess<MyCameraController, bool>("proxyObjectInfoBool");
                limit = AccessTools.FieldRefAccess<MyCameraController, float>("timeScaleLimitToSwitchToProxyObject");
                zoom = AccessTools.FieldRefAccess<MyCameraController, float>("currentZoom");
                t = AccessTools.FieldRefAccess<MyCameraController, float>("t");
                startPos = AccessTools.FieldRefAccess<MyCameraController, Vector3>("startPlanePosition");
                currentPos = AccessTools.FieldRefAccess<MyCameraController, Vector3>("currentPlanePosition");
                targetPos = AccessTools.FieldRefAccess<MyCameraController, Vector3>("targetPlanePosition");
            }
            catch (Exception e) { Log.LogError("Camera fields not found (game updated?), mod stays off: " + e.Message); return; }
            try { conditional = AccessTools.FieldRefAccess<ObjectInfo, bool>("conditionalOrbitVisibility"); } catch (Exception e) { Warn("Small bodies", e); }
            Clicks.Settings(Config); PageLists.Settings(Config); Notices.Settings(Config);
            var h = new Harmony(HarmonyId);
            int z = 0;
            try
            {
                zoomRange = AccessTools.FieldRefAccess<MyCameraController, Vector2>("minMaxZoom");
                bodyRange = AccessTools.FieldRefAccess<MyCameraController, Vector2>("minMaxZoomForObject");
                scrollRange = AccessTools.FieldRefAccess<MyCameraController, Vector2>("minMaxNormalized");
                normalize = AccessTools.Method(typeof(MyCameraController), "NormalizeZoom");
                if (normalize == null) throw new MissingMethodException("NormalizeZoom");
                z = Hook(h, typeof(MyCameraController), "SetMaxZoom", null, nameof(AfterLimits));
            }
            catch (Exception e) { Log.LogWarning("Closer zoom stays off (game updated?): " + e.Message); }
            int n = Hook(h, typeof(MyCameraController), "SetTargetAndZoomBasedOnTimeScaleAndObjectType", nameof(BeforeSwitch), null)
                  + Hook(h, typeof(MyCameraController), "UpdateCameraPosition", null, nameof(AfterPosition))
                  + Hook(h, typeof(ObjectInfo), "UpdateOrbitVisibility", null, nameof(AfterVisibility))
                  + Hook(h, typeof(TimeController), "TimeStep", null, nameof(AfterStep))
                  + Hook(h, typeof(ObjectLabel2), "LateUpdate", nameof(Settle), null);
            Camera.onPreCull += BeforeDraw;
            Log.LogInfo("Camera active, " + n + "/5 hooks, closer zoom " + z + "/1");
            var go = new GameObject("CameraChanges") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            go.AddComponent<Runner>();
        }

        static int Hook(Harmony h, Type type, string method, string pre, string post)
        {
            try
            {
                h.Patch(AccessTools.Method(type, method), pre == null ? null : new HarmonyMethod(typeof(Plugin), pre), post == null ? null : new HarmonyMethod(typeof(Plugin), post));
                return 1;
            }
            catch (Exception e) { Log.LogWarning("Hook " + method + " failed (game updated?): " + e.Message); return 0; }
        }

        internal static int Hook(Harmony h, Type from, System.Reflection.MethodInfo method, string pre, string post)
        {
            try
            {
                h.Patch(method, pre == null ? null : new HarmonyMethod(from, pre), post == null ? null : new HarmonyMethod(from, post));
                return 1;
            }
            catch (Exception e) { Log.LogWarning("Hook for " + (pre ?? post) + " failed (game updated?): " + e.Message); return 0; }
        }

        // In the first frame, when every other mod is loaded.
        internal static void Interface()
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetType("SolarExpanseUXTweaks.Patches.ObjectInfoListExpansionPatch", false) != null)
                {
                    Log.LogInfo("UXTweaks is installed: clicks, planet page lists and notices are left to it");
                    return;
                }
            var h = new Harmony(HarmonyId);
            var done = new List<string>();
            foreach (var part in new Func<Harmony, string>[] { Clicks.Patch, PageLists.Patch, Notices.Patch })
                try { done.Add(part(h)); } catch (Exception e) { Log.LogWarning("Part stays off (game updated?): " + e.Message); }
            Log.LogInfo("Interface active: " + string.Join(", ", done));
        }

        internal static void Warn(string where, Exception e) { if (warned++ < 3) Log.LogWarning(where + " skipped: " + e.Message); }

        // The game switches at or above its limit. Halfway between speeds would do; a little above the chosen speed is enough.
        static float StayLimit()
        {
            if (StayUpTo.Value >= 8f) return float.PositiveInfinity;
            var e = MonoBehaviourSingleton<GameManager>.Instance.Economic;
            return e.baseTimeScale * e.multiTime3 * StayUpTo.Value * 1.01f;      // multiTime3 belongs to the normal play button
        }

        // The game compares the time speed with this limit to choose between the moon and its planet.
        static void BeforeSwitch(MyCameraController __instance)
        {
            try
            {
                if (gameLimit < 0f) gameLimit = limit(__instance);
                var o = targetInfo(__instance);
                bool stay = Enabled.Value && !proxyBool(__instance) && o != null && o.objectTypes != EObjectTypes.Orbit;
                limit(__instance) = stay ? Mathf.Max(gameLimit, StayLimit()) : gameLimit;
            }
            catch (Exception e) { Warn("Lock", e); }
        }

        static void FindLock()
        {
            ObjectInfo m = null, p = null;
            if (Enabled.Value && !MonoBehaviourSingleton<MyCameraController>.InstanceIsNull)
            {
                var c = MonoBehaviourSingleton<MyCameraController>.Instance;
                m = targetInfo(c); p = proxyInfo(c);
                if (m == null || p == null || m == p || proxyBool(c) || m.objectTypes == EObjectTypes.Orbit || target(c) != m.transform) m = p = null;
            }
            if (m == moon && p == planet) return;
            ShowAll();
            moon = m; planet = p; glide = weight = 0f;
            ancestors.Clear();
            windowStart = Time.unscaledTime;
            // the planet, and what the planet itself circles, up to but not including the star
            for (var a = p; a != null && a.parentObjectInfo != null && a.parentObjectInfo != a && ancestors.Count < 4; a = a.parentObjectInfo)
                ancestors.Add(new Ancestor { Body = a });
        }

        static void BeforeDraw(Camera cam)
        {
            if (MonoBehaviourSingleton<MyCameraController>.InstanceIsNull) return;
            var c = MonoBehaviourSingleton<MyCameraController>.Instance;
            if (cam != c.MyCamera) return;
            if (moon != null) Settle();
            NearPlane(c, cam);
        }

        // The game sets the zoom limits here each time another target is picked. Only bodies get the closer limit.
        static void AfterLimits(MyCameraController __instance, Transform newTarget)
        {
            try
            {
                closeBody = null;
                if (newTarget == null || Closest.Value >= 3f) return;
                var o = newTarget.GetComponent<ObjectInfo>();
                if (o == null || o.objectTypes == EObjectTypes.Orbit || o.objectTypes == EObjectTypes.Spacecraft || o.objectTypes == EObjectTypes.SolarOrbit || o.objectTypes == EObjectTypes.SolarSystem) return;
                float ground, shell;
                if (!Size(o, out ground, out shell)) return;
                closeBody = newTarget; closeShell = shell;
                float y = -Mathf.Max(ground * Closest.Value, shell * 1.04f) / 1000f;   // the game counts limits in thousands
                var range = bodyRange(__instance);
                if (y <= range.y) return;                                               // already that close
                range.y = y;
                bodyRange(__instance) = range;
                var all = zoomRange(__instance);
                scrollRange(__instance) = new Vector2((float)normalize.Invoke(__instance, new object[] { Mathf.Min(all.y, y) }), scrollRange(__instance).y);
                if (zoomSaid++ < 5) Log.LogInfo(o.ObjectName + ": zoom in to " + (-y * 1000f).ToString("0.###") + ", drawn radius " + ground.ToString("0.###") + ", with clouds " + shell.ToString("0.###"));
            }
            catch (Exception e) { Warn("Closer zoom", e); }
        }

        // Radius of the body as drawn, and of the largest ball around it (clouds, air). Rings and things in orbit are not balls around its center.
        static bool Size(ObjectInfo o, out float ground, out float shell)
        {
            ground = shell = 0f;
            foreach (var r in new[] { o.viewRener, o.viewLOD1, o.viewLOD2 }) ground = Mathf.Max(ground, Extent(r));
            if (ground <= 0f) return false;
            shell = ground;
            var center = o.transform.position;
            foreach (var r in o.GetComponentsInChildren<MeshRenderer>(true))
            {
                float e = Extent(r);
                if (e <= shell || e > ground * 1.6f) continue;
                var s = Vector3.Scale(r.GetComponent<MeshFilter>().sharedMesh.bounds.extents, r.transform.lossyScale);
                float least = Mathf.Min(Mathf.Abs(s.x), Mathf.Min(Mathf.Abs(s.y), Mathf.Abs(s.z)));
                var middle = r.transform.TransformPoint(r.GetComponent<MeshFilter>().sharedMesh.bounds.center);
                if (least > e * 0.8f && Vector3.Distance(middle, center) < ground * 0.1f) shell = e;
            }
            return true;
        }

        static float Extent(Renderer r)
        {
            var f = r == null ? null : r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) return 0f;
            var s = Vector3.Scale(f.sharedMesh.bounds.extents, r.transform.lossyScale);
            return Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
        }

        // The camera does not draw what is nearer than its near plane. Close to the ground that would cut a hole in the body.
        static void NearPlane(MyCameraController c, Camera cam)
        {
            try
            {
                if (gameNear < 0f || cam.nearClipPlane != setNear) gameNear = cam.nearClipPlane;   // the game, or another mod, chose this
                float near = gameNear;
                if (closeBody != null && target(c) == closeBody)
                {
                    float gap = Vector3.Distance(cam.transform.position, closeBody.position) - closeShell;
                    near = Mathf.Clamp(gap * 0.4f, 0.0005f, gameNear);
                }
                if (cam.nearClipPlane != near) cam.nearClipPlane = near;
                setNear = cam.nearClipPlane;
            }
            catch (Exception e) { Warn("Near plane", e); }
        }

        static Vector3 Place(ObjectInfo o) { var n = o.NBody; return n != null ? n.transform.position : o.transform.position; }

        // Laps are counted per physics step: at top speed a moon turns more than half a lap between two pictures.
        static void AfterStep()
        {
            if (moon == null) return;
            try
            {
                foreach (var a in ancestors)
                {
                    if (a.Body == null) continue;
                    var d = Place(moon) - Place(a.Body);
                    if (a.Last != Vector3.zero) a.Angle += Vector3.Angle(a.Last, d);
                    a.Last = d;
                }
            }
            catch (Exception e) { Warn("Lap count", e); }
        }

        internal static void Tick()
        {
            try
            {
                FindLock();
                if (moon == null) return;
                float speed = MonoBehaviourSingleton<TimeController>.Instance.CurrentTimeScale;
                if (speed >= gameLimit && gameLimit >= 0f) glide = Mathf.MoveTowards(glide, 1f, Time.unscaledDeltaTime);

                float span = Time.unscaledTime - windowStart;
                if (span >= 0.25f || speed == 0f)
                {
                    foreach (var a in ancestors)
                    {
                        a.Rate = speed == 0f || span <= 0f ? 0f : a.Angle / 360f / span;
                        a.Angle = 0f;
                    }
                    windowStart = Time.unscaledTime;
                }
                bool change = false, any = false;
                foreach (var a in ancestors)
                {
                    float max = HideAbove.Value;
                    bool hide = max > 0f && weight < 0.5f && a.Rate > (a.Hide ? max * 0.7f : max);
                    if (hide != a.Hide)
                    {
                        a.Hide = hide; change = true;
                        if (hide && said++ < 10) Log.LogInfo("On " + moon.ObjectName + " at speed " + speed + ": " + a.Body.ObjectName + " would pass " + a.Rate.ToString("0.0") + " times a second, not drawn while close in");
                    }
                    any |= hide;
                }
                if (change) ShowAll();
                if (any && (change || Time.unscaledTime >= nextScan)) { nextScan = Time.unscaledTime + 1f; HideNow(); }
            }
            catch (Exception e) { Warn("Update", e); }
        }

        static void HideNow()
        {
            foreach (var a in ancestors)
            {
                if (!a.Hide || a.Body == null) continue;
                var nb = a.Body.NBody;
                var root = nb != null ? nb.transform : a.Body.transform;
                // everything belonging to the moon (its own ships, stations, captured rocks) stays
                Transform keep = moon.transform;
                while (keep != null && keep.parent != root) keep = keep.parent;
                if (keep == null) keep = moon.transform;
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    if (!r.forceRenderingOff && !r.transform.IsChildOf(keep) && !r.transform.IsChildOf(moon.transform)) { r.forceRenderingOff = true; hidden.Add(r); }
            }
        }

        static void ShowAll()
        {
            foreach (var r in hidden) if (r != null) r.forceRenderingOff = false;
            hidden.Clear();
        }

        // Captured bodies can be moved after the camera was placed (another script, or Captured Moons), which would leave them off
        // center and shaking at high speed. So place the camera once more before the labels and right before drawing.
        static void Settle()
        {
            if (moon == null || MonoBehaviourSingleton<MyCameraController>.InstanceIsNull) return;
            try
            {
                var c = MonoBehaviourSingleton<MyCameraController>.Instance;
                if (target(c) != moon.transform) return;
                var sun = c.SolarSystemTransform;
                targetPos(c) = sun.InverseTransformPoint(moon.transform.position);
                currentPos(c) = Vector3.Lerp(startPos(c), targetPos(c), t(c));
                c.transform.position = sun.TransformPoint(currentPos(c)) + c.MyCamera.transform.forward * zoom(c);
                AfterPosition(c);
            }
            catch (Exception e) { Warn("Settle", e); }
        }

        // Runs after the game placed the camera. Far out, the view centers on the planet instead of a moon that swings it around.
        static void AfterPosition(MyCameraController __instance)
        {
            if (moon == null || planet == null) return;
            try
            {
                weight = 0f;
                if (!ZoomOutToPlanet.Value || glide <= 0f || target(__instance) != moon.transform) return;
                float z = Mathf.Abs(zoom(__instance));
                float from = Mathf.Max(1.5f * Vector3.Distance(moon.transform.position, planet.transform.position), 3f * Mathf.Abs(moon.ZoomToSet));
                weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(from, from * 1.8f, z)) * Mathf.SmoothStep(0f, 1f, glide);
                if (weight <= 0f) return;
                var sun = __instance.SolarSystemTransform;
                var goal = Vector3.Lerp(targetPos(__instance), sun.InverseTransformPoint(planet.transform.position), weight);
                targetPos(__instance) = goal;
                currentPos(__instance) = Vector3.Lerp(startPos(__instance), goal, t(__instance));
                __instance.transform.position = sun.TransformPoint(currentPos(__instance)) + __instance.MyCamera.transform.forward * zoom(__instance);
            }
            catch (Exception e) { Warn("Zoom out", e); }
        }

        // Above speed 5000 the game stops drawing some small close-in bodies and draws their orbit instead.
        static void AfterVisibility(ObjectInfo __instance)
        {
            if ((object)__instance != (object)moon || weight >= 0.5f) return;
            try
            {
                if (conditional == null || !conditional(__instance) || MonoBehaviourSingleton<TimeController>.Instance.CurrentTimeScale <= 5000f) return;
                if (__instance.viewRener != null) __instance.viewRener.enabled = true;
                if (__instance.viewLOD1 != null) __instance.viewLOD1.enabled = true;
                if (__instance.viewLOD2 != null) __instance.viewLOD2.enabled = true;
            }
            catch (Exception e) { Warn("Model", e); }
        }
    }

    public class Runner : MonoBehaviour
    {
        void Start() { Plugin.Interface(); }
        void Update() { Plugin.Tick(); }
    }
}
