// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 2.8.0: floating cities are drawn. The game has no models for buildings, so each world with floating cities gets a group of up
// to MaxDrawn of them, riding in its clouds:
//   * Size: a share of the world's drawn width, far bigger than life, or nobody would ever see them.
//   * Place: at the cloud tops, most of the bubble below them. The group turns with the world and drifts slowly along its equator.
//     Linked cities share a landing pad (a honeycomb ring; every second one is turned around).
//   * Drawn outside the game's solar system tree, close to the map's middle: a position far from the Sun has no digits left for
//     something this small (on Titan every part of a city jumped by 3% of its width). The tree only keeps invisible anchors.
//   * Glass, windows and trail follow the light on the spot; lamps blink in real time at any game speed, also while paused.
//   * Double-click a city to fly to it; click anything else, pan or zoom far out to leave.
// Display only: nothing here touches the game's numbers or the save. Works for any world, none is named.
// Model: embedded\floating_city.bundle, from the author's 3D Modeling project. Shaders: embedded\floatingcity_shaders.bundle (shader\BuildFloatingCity.cs.txt).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using CameraControl;
using Game.Info;
using HarmonyLib;
using Manager;
using UnityEngine;
using UnityEngine.EventSystems;

namespace HabitabilityRework
{
    static class CityView
    {
        // The model: 10 units = one bubble width, Y up, origin on the axis at the widest point.
        const float ModelWidth = 10f, CloudLine = -0.6f, PadReach = 9.62f;
        const int Most = 6;

        static ConfigEntry<bool> On, Fly;
        static ConfigEntry<float> Size, Trail, Drift;
        static ConfigEntry<int> MaxDrawn;

        static GameObject model;
        static Shader solid, glass, trail, lamp;
        static Texture2D night;                                   // lit windows, streets and park paths
        static bool ready, wasOn;
        static float front;                         // where the model's first arm points, degrees from its own front
        static int next, warned;
        static float scanned = -99f;
        static Light sun;

        static readonly int PPlanet = Shader.PropertyToID("_FCPlanet"), PLight = Shader.PropertyToID("_FCLight"), PClock = Shader.PropertyToID("_FCClock"), PRoot = Shader.PropertyToID("_FCRoot"), PAhead = Shader.PropertyToID("_FCAhead"),
            PCities = Shader.PropertyToID("_Cities"), PCount = Shader.PropertyToID("_CityCount"), PSun = Shader.PropertyToID("SystemCenterPosition");

        class City { public Transform t, anchor; public GameObject[] near, far; public bool isFar; }

        class Group
        {
            public ObjectInfo o;
            public GameObject root, hold;             // the cities; and their anchors in the game's own tree, for the camera to hold on to
            public Vector3 mid, ahead;
            public PlanetsScripts.RotateObject spin;
            public Vector3 axis, e1, e2;              // spin axis and two directions on the equator, all in the world's own frame
            public float lat, lon, radius, width, flow, air;
            public int count;
            public readonly List<City> cities = new List<City>();
            public readonly List<Material> mats = new List<Material>();
            public readonly List<Mesh> meshes = new List<Mesh>();
        }

        static readonly Dictionary<int, Group> groups = new Dictionary<int, Group>();

        // ---------- start ----------
        internal static void Init(ConfigFile cfg, Harmony h, ref int hooks)
        {
            On = cfg.Bind("Floating city view", "Enabled", true, "Draw floating cities in the clouds of the worlds that have them. Display only. Can be switched while the game runs.");
            Size = cfg.Bind("Floating city view", "Size", 0.03f, new ConfigDescription(
                "Width of a city's bubble as a share of the width of its world on the map. 0.03 = 3%, more than 80 times life size on Venus.", new AcceptableValueRange<float>(0.005f, 0.1f)));
            MaxDrawn = cfg.Bind("Floating city view", "MostDrawn", Most, new ConfigDescription("Most cities drawn on one world. More can be built; they are not all drawn.", new AcceptableValueRange<int>(1, Most)));
            Trail = cfg.Bind("Floating city view", "TrailStrength", 0.7f, new ConfigDescription("How strongly the cities churn the clouds behind them. It fades in thin air. 0 = no trail.", new AcceptableValueRange<float>(0f, 1.5f)));
            Drift = cfg.Bind("Floating city view", "DriftDegreesPerSecond", 0.35f, new ConfigDescription(
                "How fast a group travels around its world at the slowest game speed, in degrees per real second. Rises a little with game speed; stops while the game is paused.", new AcceptableValueRange<float>(0f, 5f)));
            Fly = cfg.Bind("Floating city view", "DoubleClickToFlyThere", true, "Double-click a floating city to fly to it and look around. Click something else, pan or zoom far out to leave.");
            try
            {
                var shaders = Bundle("floatingcity_shaders.bundle");
                foreach (var x in shaders.OfType<Shader>())
                {
                    if (x.name == "Grimacester/FloatingCitySolid") solid = x;
                    else if (x.name == "Grimacester/FloatingCityGlass") glass = x;
                    else if (x.name == "Grimacester/FloatingCityTrail") trail = x;
                    else if (x.name == "Grimacester/FloatingCityLamp") lamp = x;
                }
                night = shaders.OfType<Texture2D>().FirstOrDefault(t => t.name == "FloatingCityNight");
                model = Bundle("floating_city.bundle").OfType<GameObject>().FirstOrDefault(g => g.name == "FloatingCity");
                var pad = model != null ? model.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.name == "City_Pad_0") : null;
                if (pad != null) { var c = model.transform.InverseTransformPoint(Middle(pad)); front = Mathf.Atan2(c.x, c.z) * Mathf.Rad2Deg; }
                Camera.onPreCull += BeforeDraw;
                ready = model != null && new[] { solid, glass, trail, lamp }.All(x => x != null && x.isSupported);
                if (!ready)
                {
                    Plugin.Log.LogError("Floating city view: " + (model == null ? "the model did not load" : "a shader did not load or this graphics card does not support it") + ", cities are not drawn");
                    return;
                }
                var runner = new GameObject("FloatingCityView") { hideFlags = HideFlags.HideAndDontSave };
                UnityEngine.Object.DontDestroyOnLoad(runner);
                runner.AddComponent<Runner>();
                Plugin.Log.LogInfo("Floating city view: model loaded (" + model.GetComponentsInChildren<MeshFilter>(true).Length + " parts)");
            }
            catch (Exception e) { Plugin.Log.LogError("Floating city view failed to start: " + e); ready = false; return; }
            try
            {
                h.Patch(AccessTools.Method(typeof(MyCameraController), "UpdateCameraPosition"), postfix: new HarmonyMethod(typeof(CityView), nameof(AfterCamera)));
                hooks++;
            }
            catch (Exception e) { Plugin.Log.LogError("Floating city view: camera hook failed, no flying to a city: " + e); Fly.Value = false; }
        }

        static UnityEngine.Object[] Bundle(string file)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
            {
                if (s == null) { Plugin.Log.LogError("Floating city view: " + file + " is missing from the mod"); return new UnityEngine.Object[0]; }
                var data = new byte[s.Length]; int got = 0, n;
                while (got < data.Length && (n = s.Read(data, got, data.Length - got)) > 0) got += n;
                var b = AssetBundle.LoadFromMemory(data);
                if (b == null) { Plugin.Log.LogError("Floating city view: " + file + " did not load"); return new UnityEngine.Object[0]; }
                var all = b.LoadAllAssets();
                b.Unload(false);
                return all;
            }
        }

        class Runner : MonoBehaviour
        {
            void Update() { try { Clicks(); } catch (Exception e) { Warn("click", e); } }
            void LateUpdate() { Tick(); }
        }

        static void Warn(string what, Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Floating city view, " + what + " skipped: " + e); }

        // ---------- every frame ----------
        static void Tick()
        {
            if (!ready) return;
            try
            {
                if (!On.Value) { if (wasOn) Clear(); wasOn = false; return; }
                wasOn = true;
                if (MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull || MonoBehaviourSingleton<MyCameraController>.InstanceIsNull || MonoBehaviourSingleton<TimeController>.InstanceIsNull)
                { if (groups.Count > 0) Clear(); return; }
                Scan(MonoBehaviourSingleton<ObjectInfoManager>.Instance);
                if (groups.Count == 0) return;
                List<int> gone = null;
                foreach (var kv in groups)
                {
                    if (kv.Value.o == null || kv.Value.root == null || kv.Value.hold == null) { (gone ?? (gone = new List<int>())).Add(kv.Key); continue; }
                    try { Move(kv.Value); }
                    catch (Exception e) { Warn("moving a group", e); }
                }
                if (gone != null) foreach (var k in gone) { Drop(groups[k]); groups.Remove(k); }
                if (visit != null) MonoBehaviourSingleton<MyCameraController>.Instance.UpdateCameraPosition();
            }
            catch (Exception e) { Warn("frame", e); }
        }

        static void Clear()
        {
            foreach (var g in groups.Values) Drop(g);
            groups.Clear(); next = 0; scanned = -99f; sun = null; visit = null;
        }

        static void Drop(Group g)
        {
            if (visit != null && g.cities.Any(c => c.t == visit)) Leave(g.o);
            if (g.root != null) UnityEngine.Object.Destroy(g.root);
            if (g.hold != null) UnityEngine.Object.Destroy(g.hold);
            foreach (var m in g.mats) UnityEngine.Object.Destroy(m);
            foreach (var m in g.meshes) UnityEngine.Object.Destroy(m);
            g.mats.Clear(); g.meshes.Clear(); g.cities.Clear(); g.root = null;
        }

        // Looks at 20 bodies a frame, then rests two seconds.
        static void Scan(ObjectInfoManager m)
        {
            var all = m.allObjectInfos;
            if (all == null || all.Count == 0) return;
            if (next == 0 && Time.unscaledTime - scanned < 2f) return;
            for (int i = 0; i < 20; i++)
            {
                if (next >= all.Count) { next = 0; scanned = Time.unscaledTime; return; }
                var o = all[next++];
                if (o == null) continue;
                try { Refresh(o); }
                catch (Exception e) { Warn("a body", e); }
            }
        }

        static void Refresh(ObjectInfo o)
        {
            int key = o.GetInstanceID();
            Group g; groups.TryGetValue(key, out g);
            long built = Hab.FloatingCities(o);
            float pressure;
            int want = built > 0 && Hab.CitiesAfloat(o, out pressure) ? (int)Math.Min(built, Mathf.Clamp(MaxDrawn.Value, 1, Most)) : (int)(pressure = 0);
            float r = want > 0 ? Radius(o) : 0;
            if (want == 0 || r <= 0) { if (g != null) { Drop(g); groups.Remove(key); } return; }
            float width = 2 * r * Size.Value;
            if (g == null || g.root == null || g.hold == null || g.count != want || Mathf.Abs(g.radius - r) > r * 0.01f || Mathf.Abs(g.width - width) > width * 0.01f)
            {
                float lon = g != null ? g.lon : float.NaN, flow = g != null ? g.flow : 0;
                if (g != null) Drop(g);
                groups[key] = g = Build(o, r, width, want, lon);
                g.flow = flow;
                Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture, "Floating city view: {0} of {1} cities drawn on {2}, bubble {3:0.00} map units wide (world {4:0.0}), air {5:0.00} atm",
                    want, built, Hab.SafeName(o), width, 2 * r, pressure));
            }
            // full trail from about 10 atm, a third of it at the thinnest air that carries a city
            g.air = Mathf.Clamp01(0.35f + 0.65f * Mathf.Log10(Mathf.Max(pressure, 0.5f) / 0.5f) / 1.3f);
        }

        static float Radius(ObjectInfo o)
        {
            var r = o.viewRener != null ? o.viewRener : o.viewLOD1;
            var f = r != null ? r.GetComponent<MeshFilter>() : null;
            if (f == null || f.sharedMesh == null) return 0;
            return f.sharedMesh.bounds.extents.x * Mathf.Abs(r.transform.lossyScale.x);
        }

        static Vector3 SunAt() { Vector4 s = Shader.GetGlobalVector(PSun); return s; }

        static Vector3 Up(Group g, float lon)
        {
            float la = g.lat * Mathf.Deg2Rad, lo = lon * Mathf.Deg2Rad;
            return Mathf.Cos(la) * (Mathf.Cos(lo) * g.e1 + Mathf.Sin(lo) * g.e2) + Mathf.Sin(la) * g.axis;
        }

        static Quaternion Frame(Group g) { return g.spin != null ? g.spin.transform.rotation : Quaternion.identity; }

        static void Move(Group g)
        {
            var view = g.o.viewRener != null ? g.o.viewRener : g.o.viewLOD1;
            bool drawn = Drawn(g.o.viewRener) || Drawn(g.o.viewLOD1);
            var cam = MonoBehaviourSingleton<MyCameraController>.Instance.MyCamera;
            if (view == null || cam == null) return;

            // travel: a real-time drift that grows gently with game speed, so it is never a blur
            float speed = MonoBehaviourSingleton<TimeController>.Instance.CurrentTimeScale;
            if (speed > 0)
            {
                float step = Drift.Value * Mathf.Clamp(Mathf.Pow(speed / 5000f, 0.35f), 0.5f, 4f) * Time.unscaledDeltaTime;
                step = Mathf.Min(step, 5f);
                g.lon = Mathf.Repeat(g.lon + step, 360f);
                g.flow = Mathf.Repeat(g.flow + step * Mathf.Deg2Rad * Mathf.Cos(g.lat * Mathf.Deg2Rad) * g.radius / g.width, 4000f);
            }

            Place(g, view.transform.position);
            var root = g.root.transform;

            float dist = Vector3.Distance(cam.transform.position, root.position);
            float pix = g.width * cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * Mathf.Max(dist, 0.001f));
            bool show = drawn && pix > 1.5f;
            if (g.root.activeSelf != show) g.root.SetActive(show);
            if (!show) return;
            foreach (var c in g.cities)
            {
                if (c.far.Length == 0) break;
                bool far = pix < (c.isFar ? 90f : 75f);
                if (far == c.isFar) continue;
                c.isFar = far;
                foreach (var x in c.near) if (x != null) x.SetActive(!far);
                foreach (var x in c.far) if (x != null) x.SetActive(far);
            }

            if (sun == null) FindSun();
            float lampLight = sun != null ? sun.intensity : 0.8f;
            var light = new Vector4(lampLight, RenderSettings.ambientLight.grayscale, g.width, g.air);
            var clock = new Vector4(Mathf.Repeat(Time.unscaledTime, 3600f), g.flow, g.flow * 0.25f, 0);
            foreach (var m in g.mats) { m.SetVector(PLight, light); m.SetVector(PClock, clock); }
        }

        // Everything is measured from where the world itself is drawn, so world, clouds and city can't move against each other.
        static void Place(Group g, Vector3 mid)
        {
            var q = Frame(g);
            Vector3 up = (q * Up(g, g.lon)).normalized;
            // Up() turns from e1 to e2, and e2 = axis x e1, so axis x up is the way it goes
            g.mid = mid; g.ahead = Vector3.Cross(q * g.axis, up).normalized;
            Vector3 at = mid + up * g.radius; var turn = Quaternion.LookRotation(g.ahead, up);
            g.root.transform.SetPositionAndRotation(at, turn);
            g.hold.transform.SetPositionAndRotation(at, turn);
            float ps = g.hold.transform.parent != null ? g.hold.transform.parent.lossyScale.x : 1f;
            if (ps > 0) g.hold.transform.localScale = Vector3.one / ps;
            var planet = new Vector4(mid.x, mid.y, mid.z, g.radius);
            foreach (var m in g.mats) { m.SetVector(PRoot, at); m.SetVector(PAhead, g.ahead); m.SetVector(PPlanet, planet); }
        }

        // The game moves its whole solar system to keep the camera's target in the middle; if it did so after our turn, follow.
        static void BeforeDraw(Camera cam)
        {
            if (groups.Count == 0 || MonoBehaviourSingleton<MyCameraController>.InstanceIsNull) return;
            var cc = MonoBehaviourSingleton<MyCameraController>.Instance;
            if (cam != cc.MyCamera) return;
            try
            {
                bool moved = false;
                foreach (var g in groups.Values)
                {
                    if (g.o == null || g.root == null || g.hold == null || !g.root.activeSelf) continue;
                    var view = g.o.viewRener != null ? g.o.viewRener : g.o.viewLOD1;
                    if (view == null || view.transform.position.Equals(g.mid)) continue;
                    Place(g, view.transform.position); moved = true;
                }
                if (moved && visit != null) AfterCamera(cc);
            }
            catch (Exception e) { Warn("before drawing", e); }
        }

        static bool Drawn(Renderer r) { return r != null && r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy; }

        static void FindSun()
        {
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                if (l.type == LightType.Point && l.range > 10000f && (sun == null || l.intensity > sun.intensity)) sun = l;
        }

        // ---------- building a group ----------
        static Group Build(ObjectInfo o, float radius, float width, int count, float lon)
        {
            var g = new Group { o = o, radius = radius, width = width, count = count, lat = 14f };
            var view = o.viewRener != null ? o.viewRener : o.viewLOD1;
            g.spin = view.GetComponentInParent<PlanetsScripts.RotateObject>();
            var q = Frame(g);
            // the way the world turns, so the clouds and the cities run the same way
            g.axis = g.spin != null && g.spin.directionRotation.sqrMagnitude > 1e-6f ? g.spin.directionRotation.normalized : Vector3.forward;
            if ((q * g.axis).z < 0) g.lat = -g.lat;    // the half the map is seen from (map up = +Z)
            g.e1 = Vector3.Cross(g.axis, Mathf.Abs(g.axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            g.e2 = Vector3.Cross(g.axis, g.e1).normalized;
            if (float.IsNaN(lon))
            {
                // start in the morning sun
                Vector3 s = Quaternion.Inverse(q) * (SunAt() - view.transform.position);
                lon = Mathf.Atan2(Vector3.Dot(s, g.e2), Vector3.Dot(s, g.e1)) * Mathf.Rad2Deg - 25f;
            }
            g.lon = lon;

            g.root = new GameObject("FloatingCities");
            var parent = g.spin != null && g.spin.transform.parent != null ? g.spin.transform.parent : o.transform;
            g.hold = new GameObject("FloatingCityAnchors");
            g.hold.transform.SetParent(parent, false);
            int layer = view.gameObject.layer;

            var shared = new Dictionary<string, Material>();
            var spots = Spots(count, 2 * PadReach / ModelWidth);     // city widths
            float scale = width / ModelWidth;
            for (int i = 0; i < count; i++)
            {
                var go = UnityEngine.Object.Instantiate(model, g.root.transform, false);
                go.name = "FloatingCity " + (i + 1);
                go.SetActive(true);
                Vector2 p = spots[i].pos * width;
                Vector3 dir = p.magnitude > 1e-5f ? new Vector3(p.x, 0, p.y).normalized : Vector3.forward;
                float arc = p.magnitude / radius;
                Vector3 cu = Mathf.Cos(arc) * Vector3.up + Mathf.Sin(arc) * dir;
                go.transform.localPosition = cu * (radius - CloudLine * scale) - Vector3.up * radius;
                go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, cu) * Quaternion.AngleAxis(spots[i].yaw - front, Vector3.up);
                go.transform.localScale = Vector3.one * scale;
                var anchor = new GameObject("FloatingCityAnchor " + (i + 1)).transform;
                anchor.SetParent(g.hold.transform, false);
                anchor.localPosition = go.transform.localPosition; anchor.localRotation = go.transform.localRotation;
                var limit = anchor.gameObject.AddComponent<MaxZoomLimit>();
                limit.MaxCamDistance = -1.25f * width / 1000f;      // how close the camera may come, in the camera's thousands
                Dress(g, go, spots[i], i, shared, layer);
                g.cities[i].anchor = anchor;
            }

            // the trail
            var tm = new Material(trail) { name = "FloatingCityTrail" };
            tm.SetFloat("_Amount", Trail.Value);
            var at = new Vector4[Most];
            for (int i = 0; i < count; i++) at[i] = spots[i].pos;
            tm.SetVectorArray(PCities, at); tm.SetInt(PCount, count);
            g.mats.Add(tm);
            if (Trail.Value > 0) AddMesh(g, g.root.transform, "Trail", TrailMesh(g), tm, layer);
            return g;
        }

        struct Spot { public Vector2 pos; public float yaw; public float[] shared; }

        // Honeycomb ring: city k stands on corner k of a hexagon, one arm pointing outward, the other two at its neighbours, whose arms end at the
        // same pads. x = right, y = ahead. "shared": arms (degrees from the first arm) whose pad the neighbour already shows.
        static Spot[] Spots(int n, float step)
        {
            var s = new Spot[n];
            Vector2 mid = Vector2.zero;
            for (int k = 0; k < n; k++)
            {
                float a = 60f * k;
                s[k].yaw = a;
                s[k].pos = n == 1 ? Vector2.zero : new Vector2(Mathf.Sin(a * Mathf.Deg2Rad), Mathf.Cos(a * Mathf.Deg2Rad)) * step;
                mid += s[k].pos / n;
                s[k].shared = k == 0 ? new float[0] : k == 5 ? new[] { -120f, 120f } : new[] { -120f };
            }
            for (int k = 0; k < n; k++) s[k].pos -= mid;
            return s;
        }

        static void Dress(Group g, GameObject go, Spot spot, int index, Dictionary<string, Material> shared, int layer)
        {
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.Destroy(c);
            foreach (var c in go.GetComponentsInChildren<LODGroup>(true)) UnityEngine.Object.Destroy(c);      // near and far are switched below, by size on screen
            var near = new List<GameObject>(); var far = new List<GameObject>();
            var parts = go.GetComponentsInChildren<MeshRenderer>(true);
            bool hasFar = parts.Any(r => r.name.EndsWith("_LOD1", StringComparison.Ordinal));
            // arms this city shares: find each pad by where it stands
            var hide = new HashSet<string>();
            foreach (var r in parts)
            {
                string n = Part(r.name);
                if (!n.StartsWith("City_Pad_", StringComparison.Ordinal)) continue;
                var c = go.transform.InverseTransformPoint(Middle(r));
                float a = Mathf.Atan2(c.x, c.z) * Mathf.Rad2Deg - front;
                if (spot.shared.Any(x => Mathf.Abs(Mathf.DeltaAngle(x, a)) < 30f)) { hide.Add(n); hide.Add(n.Replace("City_Pad_", "City_PadLights_")); }
            }
            var lamps = new List<LampSpot>();
            foreach (var r in parts)
            {
                string n = Part(r.name); bool isFar = r.name.EndsWith("_LOD1", StringComparison.Ordinal);
                r.gameObject.layer = layer;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                if (hide.Contains(n)) { r.gameObject.SetActive(false); continue; }
                if (n.StartsWith("City_PadLights_", StringComparison.Ordinal) || n == "City_MastLight")
                {
                    if (!isFar) FindLamps(go.transform, r, n == "City_MastLight", index, lamps);
                    r.enabled = false;           // drawn as soft dots instead
                    continue;
                }
                r.sharedMaterials = r.sharedMaterials.Select(m => Material(g, shared, m, n == "City_Glass")).ToArray();
                if (isFar) far.Add(r.gameObject);
                else if (hasFar) near.Add(r.gameObject);
            }
            foreach (var x in far) x.SetActive(false);
            if (lamps.Count > 0)
            {
                Material lm;
                if (!shared.TryGetValue("lamp", out lm)) { shared["lamp"] = lm = new Material(lamp) { name = "FloatingCityLamp" }; g.mats.Add(lm); }
                AddMesh(g, go.transform, "Lamps", LampMesh(g, lamps), lm, layer);
            }
            g.cities.Add(new City { t = go.transform, near = near.ToArray(), far = far.ToArray() });
        }

        static string Part(string n)
        {
            return n.EndsWith("_LOD1", StringComparison.Ordinal) ? n.Substring(0, n.Length - 5) : n;
        }

        static Vector3 Middle(MeshRenderer r)
        {
            var f = r.GetComponent<MeshFilter>();
            return f != null && f.sharedMesh != null ? r.transform.TransformPoint(f.sharedMesh.bounds.center) : r.transform.position;
        }

        // Our shader with the model's own textures and settings.
        static Material Material(Group g, Dictionary<string, Material> shared, Material src, bool isGlass)
        {
            string key = (isGlass ? "glass " : "solid ") + (src != null ? src.GetInstanceID() : 0);
            Material m;
            if (shared.TryGetValue(key, out m)) return m;
            m = new Material(isGlass ? glass : solid) { name = src != null ? src.name : "FloatingCity" };
            if (src != null)
            {
                foreach (var t in new[] { "_MainTex", "_BumpMap", "_MetallicGlossMap", "_OcclusionMap", "_EmissionMap" })
                    if (src.HasProperty(t) && m.HasProperty(t) && src.GetTexture(t) != null) m.SetTexture(t, src.GetTexture(t));
                if (!isGlass && src.HasProperty("_Color")) m.SetColor("_Color", src.GetColor("_Color"));
                if (isGlass) m.SetFloat("_UseTex", src.HasProperty("_MainTex") && src.GetTexture("_MainTex") != null ? 1 : 0);
                if (night != null && src.name.StartsWith("FC_Interior", StringComparison.Ordinal)) { m.SetTexture("_EmissionMap", night); m.SetFloat("_CityFill", 1); }   // city lights, painted for this model's texture layout
                if (src.name.StartsWith("Rough_Interior", StringComparison.Ordinal)) m.SetFloat("_ProcWindows", 1);
            }
            shared[key] = m; g.mats.Add(m);
            return m;
        }

        // ---------- lamps ----------
        struct LampSpot { public Vector3 at; public bool mast; public float offset; }

        // One dot for every separate lamp in the mesh.
        static void FindLamps(Transform city, MeshRenderer r, bool mast, int index, List<LampSpot> into)
        {
            var f = r.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) return;
            var spots = new List<Vector3>();
            var toCity = city.worldToLocalMatrix * r.transform.localToWorldMatrix;
            if (!f.sharedMesh.isReadable) spots.Add(toCity.MultiplyPoint3x4(f.sharedMesh.bounds.center));
            else
            {
                var sums = new List<Vector4>();
                foreach (var v in f.sharedMesh.vertices)
                {
                    var p = toCity.MultiplyPoint3x4(v); int k = 0;
                    for (; k < sums.Count; k++) if (((Vector3)sums[k] / sums[k].w - p).sqrMagnitude < 0.09f) break;
                    if (k == sums.Count) { if (k >= 24) break; sums.Add(Vector4.zero); }
                    sums[k] += new Vector4(p.x, p.y, p.z, 1);
                }
                foreach (var s in sums) spots.Add((Vector3)s / s.w);
            }
            // the lamps of a pad blink together, each pad a little after the last
            int pad = r.name.Length > 0 && char.IsDigit(r.name[r.name.Length - 1]) ? r.name[r.name.Length - 1] - '0' : 0;
            foreach (var s in spots) into.Add(new LampSpot { at = s, mast = mast, offset = mast ? 0.37f * index : 0.17f * index + 0.11f * pad });
        }

        static Mesh LampMesh(Group g, List<LampSpot> lamps)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var uv2 = new List<Vector2>(); var col = new List<Color>(); var tri = new List<int>();
            foreach (var l in lamps)
            {
                int n = v.Count;
                for (int i = 0; i < 4; i++)
                {
                    v.Add(l.at); uv.Add(new Vector2(i % 2 * 2 - 1, i / 2 * 2 - 1));
                    uv2.Add(new Vector2(l.mast ? 3f : 2f, l.offset));
                    col.Add(l.mast ? new Color(0.060f, 0.16f, 0, 1) : new Color(0.026f, 0.07f, 0, 1));   // size in city widths, smallest in pixels / 20
                }
                tri.AddRange(new[] { n, n + 2, n + 1, n + 1, n + 2, n + 3 });
            }
            var m = new Mesh { name = "FloatingCityLamps" };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetUVs(1, uv2); m.SetColors(col); m.SetTriangles(tri, 0);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 40);
            g.meshes.Add(m);
            return m;
        }

        // ---------- trail ----------
        // A patch of the cloud tops around the group and behind it; x across, z ahead, in city widths, bent to the globe.
        static Mesh TrailMesh(Group g)
        {
            const float side = 5.4f, front = 3.2f, back = 19f;
            float most = 1.9f * g.radius / g.width;     // never more than about 110 degrees behind
            float tail = Mathf.Min(back, most), half = Mathf.Min(side, most * 0.6f);
            const int nx = 33, nz = 81;
            var v = new Vector3[nx * nz]; var nrm = new Vector3[v.Length]; var uv = new Vector2[v.Length]; var col = new Color[v.Length];
            var tri = new int[(nx - 1) * (nz - 1) * 6];
            for (int j = 0, k = 0; j < nz; j++)
                for (int i = 0; i < nx; i++, k++)
                {
                    float x = Mathf.Lerp(-half, half, i / (nx - 1f)), z = Mathf.Lerp(-tail, front, j / (nz - 1f));
                    // along the group's great circle first, then to the side, so the pattern is not stretched far behind
                    float az = z * g.width / g.radius, ax = x * g.width / g.radius;
                    Vector3 d = Mathf.Cos(ax) * (Mathf.Cos(az) * Vector3.up + Mathf.Sin(az) * Vector3.forward) + Mathf.Sin(ax) * Vector3.right;
                    v[k] = d * (g.radius * 1.0008f) - Vector3.up * g.radius; nrm[k] = d; uv[k] = new Vector2(x, -z);
                    float e = Mathf.Min(Mathf.InverseLerp(half, half * 0.85f, Mathf.Abs(x)), Mathf.Min(Mathf.InverseLerp(-tail, -tail * 0.7f, z), Mathf.InverseLerp(front, front - 0.6f, z)));
                    col[k] = new Color(Mathf.SmoothStep(0, 1, e), 0, 0, 1);
                }
            for (int j = 0, t = 0; j < nz - 1; j++)
                for (int i = 0; i < nx - 1; i++)
                {
                    int a = j * nx + i;
                    tri[t++] = a; tri[t++] = a + nx; tri[t++] = a + 1; tri[t++] = a + 1; tri[t++] = a + nx; tri[t++] = a + nx + 1;
                }
            var m = new Mesh { name = "FloatingCityTrail", vertices = v, normals = nrm, uv = uv, colors = col, triangles = tri };
            m.RecalculateBounds();
            g.meshes.Add(m);
            return m;
        }

        static void AddMesh(Group g, Transform parent, string name, Mesh mesh, Material mat, int layer)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off; r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        // ---------- flying to a city ----------
        static Transform visit, wanted;
        static int wait;
        static float lastDown = -9f;
        static Vector3 lastAt;
        static readonly AccessTools.FieldRef<MyCameraController, Vector2> cameraAngles = AccessTools.FieldRefAccess<MyCameraController, Vector2>("cameraCurrentEulerRotation");
        static readonly AccessTools.FieldRef<MyCameraController, Vector2> wantedAngles = AccessTools.FieldRefAccess<MyCameraController, Vector2>("cameraTargetEulerRotation");
        static readonly AccessTools.FieldRef<MyCameraController, float> cameraZoom = AccessTools.FieldRefAccess<MyCameraController, float>("currentZoom");

        static void Clicks()
        {
            if (!ready || groups.Count == 0 || MonoBehaviourSingleton<MyCameraController>.InstanceIsNull) { wanted = null; return; }
            var cc = MonoBehaviourSingleton<MyCameraController>.Instance;
            if (visit != null)
            {
                var g = GroupOf(visit);
                if (g == null || cc.Target != Anchor(visit)) visit = null;        // the game moved on to something else
                else if (Mathf.Abs(cc.FinalZoom) > g.radius * 2.5f) Leave(g.o);
            }
            if (wanted != null && !Input.GetMouseButton(0) && --wait <= 0)   // after the game has handled the same click
            {
                Visit(cc, wanted);
                wanted = null;
            }
            if (!Fly.Value || !Input.GetMouseButtonDown(0)) return;
            bool twice = Time.unscaledTime - lastDown < 0.4f && (Input.mousePosition - lastAt).sqrMagnitude < 100f;
            lastDown = Time.unscaledTime; lastAt = Input.mousePosition;
            if (!twice || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())) return;
            wanted = At(cc.MyCamera, Input.mousePosition); wait = 3; lastDown = -9f;
        }

        // The game's camera hangs upside down in its rig, so there "above" is a negative angle.
        static float Way(MyCameraController cc) { return Vector3.Dot(cc.MyCamera.transform.up, cc.transform.up) < 0 ? -1f : 1f; }

        static Group GroupOf(Transform city) { return groups.Values.FirstOrDefault(g => g.cities.Any(c => c.t == city)); }

        static Transform Anchor(Transform city)
        {
            foreach (var g in groups.Values) foreach (var c in g.cities) if (c.t == city) return c.anchor;
            return null;
        }

        static Transform At(Camera cam, Vector3 mouse)
        {
            Transform best = null; float bestD = float.MaxValue;
            foreach (var g in groups.Values)
            {
                if (g.root == null || !g.root.activeInHierarchy) continue;
                Vector3 mid = g.root.transform.position - g.root.transform.up * g.radius;
                foreach (var c in g.cities)
                {
                    Vector3 p = c.t.position + c.t.up * (g.width * 0.25f), toCam = cam.transform.position - p;
                    if (Vector3.Dot((p - mid).normalized, toCam.normalized) < -0.05f) continue;    // behind the world
                    var s = cam.WorldToScreenPoint(p);
                    if (s.z <= 0) continue;
                    float half = 0.5f * g.width * cam.pixelHeight / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * s.z);
                    float d = Vector2.Distance(s, mouse);
                    if (d < Mathf.Max(half * 1.1f, 14f) && d < bestD) { best = c.t; bestD = d; }
                }
            }
            return best;
        }

        // Also used by the test driver to take pictures.
        internal static bool Visit(MyCameraController cc, Transform city)
        {
            var g = city != null ? GroupOf(city) : null;
            if (g == null) return false;
            cc.ChangeTarget(Anchor(city), false);
            visit = city;
            cc.FinalZoom = -4.5f * g.width;
            float way = Way(cc);
            wantedAngles(cc).y = way * Mathf.Clamp(wantedAngles(cc).y * way, 14f, 45f);   // never arrive below the clouds or straight above
            return true;
        }

        static void Leave(ObjectInfo o)
        {
            visit = null;
            if (o == null || MonoBehaviourSingleton<MyCameraController>.InstanceIsNull) return;
            MonoBehaviourSingleton<MyCameraController>.Instance.ChangeTarget(o);
        }

        // While visiting, "up" is up from the clouds, not up from the map, and the camera travels along with the city.
        static void AfterCamera(MyCameraController __instance)
        {
            if (visit == null) return;
            try
            {
                if (__instance.Target != Anchor(visit)) return;
                var a = cameraAngles(__instance);
                Vector3 up = visit.parent != null ? visit.parent.up : visit.up, ahead = visit.parent != null ? visit.parent.forward : visit.forward;
                float way = Way(__instance);
                var frame = Quaternion.LookRotation(up * way, ahead);     // the camera's own frame has Z up (or down) and Y ahead
                __instance.transform.rotation = frame * Quaternion.Euler(0f, 0f, a.x) * Quaternion.Euler(90f + way * Mathf.Max(a.y * way, 3f), 0f, 0f);
                var g = GroupOf(visit);
                float lift = g != null ? g.width * 0.15f : 0;             // look at the middle of the dome
                __instance.transform.position += visit.position + up * lift + __instance.MyCamera.transform.forward * cameraZoom(__instance) - __instance.MyCamera.transform.position;
            }
            catch (Exception e) { visit = null; Warn("camera", e); }
        }
    }
}
