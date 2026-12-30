// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The solar cannons' own model (part of Realistic Mirrors and Shades since 1.18.0; [Model] NewCannonModel): a wedge of 246 equal panels, 1218 km wide
// away from the planet and 960 km toward it, 1048 km tall, so that a ring fills its orbit. In the middle a gun with a barrel to each side turns in
// three rings. Display only.
//  - Cannons with a target aim: every target has its own spot in the sky, at random, in front or behind, within 8 degrees of the plane the planets
//    move in, where there is something to shoot at, and never more than 57 degrees from straight ahead, and all its cannons point there. From their ring no beam can meet the planet they circle at 60 degrees or less. The spot drifts slowly.
//    It is not where the target really is: that direction would often be blocked by the planet or the Sun.
//  - A gold beam leaves one end only and fades after two barrel lengths. The fins on that barrel glow, and so does the radiator ring on the
//    back, half as strongly; both light up the back of the panels. Without a target: barrel straight, all dark.
//  - Red lights on the black back like the mirrors' (off while the ring glows), and thrusters that flash blue now and then to hold the cannon in place.
// Model: embedded\solar_cannon.bundle, from the author's 3D Modeling project (1 unit = 100 km, +Z = panels, toward the Sun, +Y = wide end).
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace MirrorStationKeeping
{
    static class SolarCannonModel
    {
        internal const float HeightKm = 1048f, HeightUnits = 10.48f, WideKm = 1218f, NarrowKm = 960f, GapKm = 20f;
        const float MaxAim = 54f, MinAim = 14f, OffPlane = 8f, TurnSpeed = 14f;   // degrees, degrees a second
        const float BeamUnits = 6f, BeamHalf = 0.24f, FlameUnits = 0.62f, FlameHalf = 0.085f;
        // the thrusters' nozzles in model units (their opening is at z = -0.17)
        static readonly float[] Nozzles = { -4.525f, -5.200f, -1.145f, -5.200f, 3.035f, -5.200f, -3.189f, -3.120f, 1.196f, -3.120f, 4.781f, -3.120f, -5.037f, -1.040f, 3.338f, -1.040f, -3.467f, 1.040f, 5.293f, 1.040f, -5.549f, 3.120f, -1.350f, 3.120f, 3.649f, 3.120f, -3.803f, 5.200f, 1.401f, 5.200f, 5.805f, 5.200f, -0.840f, -3.960f, 5.149f, -1.880f, -5.661f, 1.880f, 0.840f, 3.960f };

        static ConfigEntry<bool> on;
        static ConfigEntry<float> beamLight, finGlow, ringGlow, heatLight, burst, gunLight;
        static GameObject model;
        static Material panel, dark, fin, muzzle, window, beam, flame, spot, lampGlow, warm, ringHot, lampOff, lampOn, dotOn;
        const float LampLight = 0.6f, DotLight = 0.65f, PanelSheen = 1.5f;   // the red lamps next to the mirrors' ones; the panels' reflection next to 1.18.0
        static Mesh beamMesh, flameMesh, dots, lampMesh;
        static bool ready;
        static Action<string> log = delegate { };
        static MaterialPropertyBlock block;
        static readonly int PHeat = Shader.PropertyToID("_Heat"), PPower = Shader.PropertyToID("_Power"), PSeed = Shader.PropertyToID("_Seed"), PClock = Shader.PropertyToID("_SeCannonClock"), PEvery = Shader.PropertyToID("_Every"), PTurn = Shader.PropertyToID("_Turn"), PAim = Shader.PropertyToID("_Aim"), PHot = Shader.PropertyToID("_Hot");
        internal static float SpotLight = 1f, RingGlow = 0.5f, HeatLight = 1f;   // the test scene in Unity changes them

        internal static bool On { get { return ready; } }

        internal static void Init(ConfigFile c, Action<string> info, Action<string> error)
        {
            log = info;
            on = c.Bind("Model", "NewCannonModel", true, "Solar cannons get their own model: a wedge of panels with a gun that turns, a gold beam, glowing fins and thrusters. Off = the game's mirror. Takes effect after a restart. Display only.");
            beamLight = c.Bind("Model", "CannonBeam", 1f, new ConfigDescription("Brightness of the solar cannons' beam (new model). 0 = no beam.", new AcceptableValueRange<float>(0f, 4f)));
            finGlow = c.Bind("Model", "CannonFinGlow", 1f, new ConfigDescription("How strongly the fins on the solar cannons' barrels glow (new model).", new AcceptableValueRange<float>(0f, 3f)));
            ringGlow = c.Bind("Model", "CannonRingGlow", RingGlow, new ConfigDescription("How strongly the radiator ring on the solar cannons' back glows while they fire (new model). 0 = never; the red lamps then stay on.", new AcceptableValueRange<float>(0f, 3f)));
            heatLight = c.Bind("Model", "CannonHeatLight", HeatLight, new ConfigDescription("How strongly the glowing fins and radiator ring light up the back of the solar cannons' panels (new model). 0 = not at all.", new AcceptableValueRange<float>(0f, 4f)));
            gunLight = c.Bind("Model", "CannonSpotlights", SpotLight, new ConfigDescription("Brightness of the spotlights on the back that light the solar cannons' gun for the crew (new model). 0 = off.", new AcceptableValueRange<float>(0f, 3f)));
            burst = c.Bind("Model", "CannonThrusterPause", 3f, new ConfigDescription("Seconds between two bursts of a solar cannon's thrusters; about four of its twenty flash each time (new model). 0 = never.", new AcceptableValueRange<float>(0f, 120f)));
            if (!on.Value) return;
            try
            {
                var sh = MirrorModel.Load("cannon_shaders.bundle").OfType<Shader>().ToArray();
                Setup(MirrorModel.Load("solar_cannon.bundle").OfType<GameObject>().FirstOrDefault(), sh);
            }
            catch (Exception e) { ready = false; error("Solar cannon model failed to load, cannons keep the game's model: " + e); }
        }

        // Also called by the test scene in Unity, which has no settings.
        internal static void Setup(GameObject prefab, Shader[] shaders)
        {
            var solid = shaders.FirstOrDefault(s => s.name.EndsWith("/SolarCannon", StringComparison.Ordinal)); var light = shaders.FirstOrDefault(s => s.name.EndsWith("/CannonLight", StringComparison.Ordinal));
            if (prefab == null || solid == null || light == null || !solid.isSupported || !light.isSupported) throw new Exception(prefab == null ? "no model" : "no shader");
            if (!MirrorModel.Paints()) throw new Exception("no film shader");
            model = prefab;
            panel = New(solid, "CannonPanel", 0, new Color(0.075f, 0.125f, 0.30f)); panel.SetFloat("_Sheen", PanelSheen); fin = New(solid, "CannonFin", 1, new Color(0.17f, 0.17f, 0.18f));
            dark = New(solid, "CannonBack", 4, new Color(0.036f, 0.039f, 0.047f));
            muzzle = New(solid, "CannonMuzzle", 2, Color.black); window = New(solid, "CannonWindow", 3, new Color(1.25f, 0.85f, 0.45f));
            foreach (var r in model.GetComponentsInChildren<MeshRenderer>(true))
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.mainTexture == null) continue;
                    var mine = Is(m, "SC_Sheet") ? panel : Is(m, "SC_Fin") ? fin : null;
                    if (mine == null) continue;
                    mine.mainTexture = m.mainTexture; mine.SetFloat("_HasTex", 1); mine.SetColor("_Color", m.color);
                }
            var over = shaders.FirstOrDefault(x => x.name.EndsWith("/CannonSpot", StringComparison.Ordinal));
            spot = null; lampGlow = null; warm = null; ringHot = null; lampOff = New(solid, "CannonLampOff", 3, new Color(0.07f, 0.012f, 0.010f));
            if (over != null && over.isSupported)
            {
                spot = New(over, "CannonSpot", 0, Color.white); spot.SetVector("_Back", BackLamp);
                var gun = model.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials).FirstOrDefault(m => Is(m, "SC_Gun"));   // gun, fins and rings share one texture
                if (gun != null) { if (gun.mainTexture != null) spot.mainTexture = gun.mainTexture; spot.SetColor("_Color", gun.color); }
                warm = New(over, "CannonHeatLight", 0, new Color(0.9f, 0.9f, 0.9f)); warm.SetFloat("_Kind", 1);
                ringHot = New(over, "CannonRingGlow", 0, Color.white); ringHot.SetFloat("_Kind", 2); ringHot.mainTexture = spot.mainTexture;
                lampGlow = New(light, "CannonLampGlow", 0, Color.white); lampGlow.SetFloat("_Kind", 2); lampGlow.SetFloat("_Width", 0.04f);
                lampMesh = LampMesh();
            }
            beam = New(light, "CannonBeam", 0, Color.white); beam.SetFloat("_Kind", 0); beam.SetFloat("_Length", BeamUnits); beam.SetFloat("_Width", BeamHalf);
            flame = New(light, "CannonThrusters", 0, Color.white); flame.SetFloat("_Kind", 1); flame.SetFloat("_Length", FlameUnits); flame.SetFloat("_Width", FlameHalf);
            beamMesh = BeamMesh(); flameMesh = FlameMesh();
            var lights = model.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(m => m.name == "Cannon_Lights");
            var at = lights != null && lights.sharedMesh != null && lights.sharedMesh.isReadable ? Pieces(lights.sharedMesh).Where(p => !Crowded(p)).ToList() : new List<Vector3>();
            lampOn = Dimmer(MirrorModel.Lamp, LampLight); dotOn = Dimmer(MirrorModel.Dot, DotLight);
            fewer.Clear();
            dots = at.Count > 0 ? MirrorModel.DotMesh(at) : null;
            block = new MaterialPropertyBlock();
            ready = true;
            log("Solar cannon model: loaded, " + model.GetComponentsInChildren<MeshFilter>(true).Length + " parts, " + at.Count + " lamps, " + Nozzles.Length / 2 + " thrusters");
        }

        static Material Dimmer(Material m, float light) { var d = new Material(m) { name = m.name + "Cannon", hideFlags = HideFlags.HideAndDontSave }; d.SetColor("_Silver", m.GetColor("_Silver") * light); return d; }

        // 1.19.1: the frame's eight lamps right outside the radiator ring, which has lamps of its own, are left out.
        static bool Crowded(Vector3 lamp) { float r = new Vector2(lamp.x, lamp.y).magnitude; return r > 3.1f && r < 3.7f; }
        static readonly Dictionary<Mesh, Mesh> fewer = new Dictionary<Mesh, Mesh>();
        static Mesh Fewer(Mesh all)
        {
            Mesh m;
            if (all == null || !all.isReadable) return all;
            if (fewer.TryGetValue(all, out m) && m != null) return m;
            m = UnityEngine.Object.Instantiate(all); m.name = all.name + "Fewer"; m.hideFlags = HideFlags.HideAndDontSave;
            var middle = Middles(all); var t = all.triangles; var keep = new List<int>();
            for (int i = 0; i < t.Length; i += 3) if (!Crowded(middle[t[i]])) { keep.Add(t[i]); keep.Add(t[i + 1]); keep.Add(t[i + 2]); }
            m.SetTriangles(keep, 0, false);
            return fewer[all] = m;
        }

        static bool Is(Material m, string name) { return m != null && (m.name == name || m.name.StartsWith(name + " ", StringComparison.Ordinal)); }
        static Material New(Shader s, string name, int mode, Color c)
        {
            var m = new Material(s) { name = name, hideFlags = HideFlags.HideAndDontSave };
            if (m.HasProperty("_Mode")) { m.SetFloat("_Mode", mode); m.SetColor("_Color", c); }
            return m;
        }

        // ---- meshes ----

        static Mesh BeamMesh()
        {
            const int n = 8; var p = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i <= n; i++) for (int s = -1; s <= 1; s += 2) { p.Add(Vector3.zero); uv.Add(new Vector2(s, i / (float)n)); }
            for (int i = 0; i < n; i++) { int a = i * 2; t.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 }); }
            var m = new Mesh { name = "CannonBeam", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(p); m.SetUVs(0, uv); m.SetUVs(1, uv.Select(x => Vector2.zero).ToList()); m.SetTriangles(t, 0);
            m.bounds = new Bounds(new Vector3(0, 0, BeamUnits / 2), new Vector3(1, 1, BeamUnits + 1));   // the shader spreads it out
            return m;
        }

        // The spotlights: four on the outer ring of the radiators, none at the front. Mirrored left/right and up/down.
        static readonly Vector4 BackLamp = new Vector4(2.0683f, 2.0683f, -0.130f, 0);
        static Mesh LampMesh()
        {
            var p = new List<Vector3>(); var uv = new List<Vector2>(); var what = new List<Vector2>(); var t = new List<int>();
            var l = BackLamp;
                for (int i = 0; i < 4; i++)
                {
                    int a = p.Count;
                    for (int k = 0; k < 4; k++) { p.Add(new Vector3(i < 2 ? l.x : -l.x, (i & 1) == 1 ? l.y : -l.y, l.z)); uv.Add(new Vector2((k & 1) * 2 - 1, k >> 1)); what.Add(new Vector2(i, 1)); }
                    t.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
                }
            var m = new Mesh { name = "CannonSpotlights", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(p); m.SetUVs(0, uv); m.SetUVs(1, what); m.SetTriangles(t, 0);
            m.bounds = new Bounds(Vector3.zero, new Vector3(5, 7, 0.5f));
            return m;
        }

        static Mesh FlameMesh()
        {
            var p = new List<Vector3>(); var uv = new List<Vector2>(); var what = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i < Nozzles.Length / 2; i++)
                for (int round = 0; round < 2; round++)
                {
                    int a = p.Count;
                    for (int k = 0; k < 4; k++) { p.Add(new Vector3(Nozzles[2 * i], Nozzles[2 * i + 1], -0.172f - 0.02f * round)); uv.Add(new Vector2((k & 1) * 2 - 1, k >> 1)); what.Add(new Vector2(i, round)); }
                    t.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
                }
            var m = new Mesh { name = "CannonThrusters", hideFlags = HideFlags.HideAndDontSave };
            m.SetVertices(p); m.SetUVs(0, uv); m.SetUVs(1, what); m.SetTriangles(t, 0);
            m.bounds = new Bounds(new Vector3(0, 0, -0.4f), new Vector3(12.6f, 11f, 1f));
            return m;
        }

        // The middle of every separate piece of a mesh (one piece = one lamp).
        static List<Vector3> Pieces(Mesh mesh) { return Middles(mesh).Distinct().ToList(); }
        // The same for every corner of the mesh.
        static Vector3[] Middles(Mesh mesh)
        {
            var v = mesh.vertices; var t = mesh.triangles; var first = new Dictionary<Vector3Int, int>(); var up = new int[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                var k = Vector3Int.RoundToInt(v[i] * 2000f); int j;
                if (!first.TryGetValue(k, out j)) first[k] = j = i;
                up[i] = j;
            }
            Func<int, int> top = i => { while (up[i] != i) { up[i] = up[up[i]]; i = up[i]; } return i; };
            for (int i = 0; i < t.Length; i += 3) { int a = top(t[i]); up[top(t[i + 1])] = a; up[top(t[i + 2])] = a; }
            var lo = new Dictionary<int, Bounds>();
            for (int i = 0; i < v.Length; i++) { int k = top(i); Bounds b; if (lo.TryGetValue(k, out b)) b.Encapsulate(v[i]); else b = new Bounds(v[i], Vector3.zero); lo[k] = b; }
            return Enumerable.Range(0, v.Length).Select(i => lo[top(i)].center).ToArray();
        }

        // ---- the ring ----

        // How many cannons fit side by side on a ring: the narrow ends must not touch on the inside, nor the wide ends on the outside.
        internal static int Places(double ringKm)
        {
            double wide = Math.Atan((WideKm + GapKm) / 2 / (ringKm + HeightKm / 2)), inner = ringKm - HeightKm / 2;
            double narrow = inner <= 1 ? Math.PI / 2 : Math.Atan((NarrowKm + GapKm) / 2 / inner);
            return Math.Max(1, (int)Math.Floor(Math.PI / Math.Max(wide, narrow) + 1e-6));
        }
        // Small worlds: the planet ends keep clear of the ground, and of each other.
        internal static double FirstRingKm(double bodyKm, int count) { return Math.Max(bodyKm + HeightKm / 2 + 130, count > 1 ? 1400 : 0); }

        // ---- one cannon ----

        class Dressed
        {
            public GameObject host, go; public Transform[] yaw, pitch; public readonly List<MeshRenderer> litGun = new List<MeshRenderer>(), litRings = new List<MeshRenderer>(), warmed = new List<MeshRenderer>(), ring = new List<MeshRenderer>(), lamps = new List<MeshRenderer>(); public readonly List<int> warmedAt = new List<int>(), ringAt = new List<int>(); public MeshRenderer dots; public bool lampsOff, wasHot; public Vector4 turn = new Vector4(9, 9, 9, 9); public MeshRenderer[] fins, muzzles; public MeshRenderer front, back, thrusters;
            public Vector3 axis = Vector3.forward;   // where the barrel points: x, y along the ring's plane, z toward the Sun. Not turning with the ring.
            public float heat, heatBack, heatRing, light; public bool behind; public int target; public float shownHeat = -1, shownHeatBack = -1, shownFront = -1, shownBack = -1;
        }
        static readonly Dictionary<int, Dressed> dressed = new Dictionary<int, Dressed>();

        // Puts the new model on one of the game's cannons (once) and hides the old one.
        internal static Transform Dress(GameObject host)
        {
            Dressed d; int id = host.GetInstanceID();
            if (dressed.TryGetValue(id, out d) && d.go != null) return d.go.transform;
            if (dressed.Count > 200) foreach (var k in dressed.Where(x => x.Value.host == null).Select(x => x.Key).ToArray()) dressed.Remove(k);   // from earlier saves
            int layer = host.layer;
            foreach (var g in host.GetComponentsInChildren<LODGroup>(true)) g.enabled = false;
            foreach (var r in host.GetComponentsInChildren<MeshRenderer>(true)) { layer = r.gameObject.layer; r.enabled = false; }
            var go = UnityEngine.Object.Instantiate(model, host.transform, false);
            go.name = "SolarCannon";
            go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
            foreach (var g in go.GetComponentsInChildren<LODGroup>(true)) UnityEngine.Object.DestroyImmediate(g);
            d = new Dressed { host = host, go = go };
            var near = new List<Renderer>(); var far = new List<Renderer>(); var fins = new List<MeshRenderer>(); var muzzles = new List<MeshRenderer>();
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                Quiet(r, layer);
                var ms = r.sharedMaterials;
                for (int i = 0; i < ms.Length; i++)
                    if (Is(ms[i], "SC_Sheet")) ms[i] = panel;
                    else if (Is(ms[i], "SC_SheetBack")) ms[i] = dark;
                    else if (Is(ms[i], "SC_Light")) { ms[i] = lampOn; d.lamps.Add(r); var mf = r.GetComponent<MeshFilter>(); mf.sharedMesh = Fewer(mf.sharedMesh); }
                    else if (Is(ms[i], "SC_Window")) ms[i] = window;
                    else if (Is(ms[i], "SC_Fin")) { ms[i] = fin; fins.Add(r); }
                    else if (Is(ms[i], "SC_Muzzle")) { ms[i] = muzzle; muzzles.Add(r); }
                bool ring = r.name.StartsWith("Cannon_Yaw", StringComparison.Ordinal);
                if (spot != null && (ring || r.name.StartsWith("Cannon_Gun", StringComparison.Ordinal) || r.name.StartsWith("Cannon_Fins", StringComparison.Ordinal)))
                {
                    Array.Resize(ref ms, ms.Length + 1); ms[ms.Length - 1] = spot;   // one material more than the mesh has parts: drawn once more on top
                    (ring ? d.litRings : d.litGun).Add(r);
                }
                if (warm != null && (r.name.StartsWith("Cannon_Sheets", StringComparison.Ordinal) || r.name.StartsWith("Cannon_Frame", StringComparison.Ordinal)))
                {
                    Array.Resize(ref ms, ms.Length + 1); ms[ms.Length - 1] = warm; d.warmed.Add(r); d.warmedAt.Add(ms.Length - 1);   // of the sheets only their back, the mesh's last part
                }
                if (ringHot != null && r.name.StartsWith("Cannon_BackRad", StringComparison.Ordinal))
                {
                    Array.Resize(ref ms, ms.Length + 1); ms[ms.Length - 1] = ringHot; d.ring.Add(r); d.ringAt.Add(ms.Length - 1);
                }
                r.sharedMaterials = ms;
                (r.name.EndsWith("_LOD1", StringComparison.Ordinal) ? far : near).Add(r);
            }
            d.fins = fins.ToArray(); d.muzzles = muzzles.ToArray();
            var all = go.GetComponentsInChildren<Transform>(true);
            d.yaw = all.Where(t => t.name == "Cannon_Yaw" || t.name == "Cannon_Yaw_LOD1").ToArray();
            d.pitch = all.Where(t => t.name == "Cannon_Gun" || t.name == "Cannon_Gun_LOD1").ToArray();
            var both = new List<Renderer>();
            if (dots != null) both.Add(d.dots = Extra(go.transform, "Cannon_LampDots", dots, dotOn, layer));
            // a value of its own keeps Unity from merging the dots of several cannons into one mesh, in which their shader makes them vanish
            if (d.dots != null) { block.Clear(); block.SetFloat("_Dot", 1 + (id & 1023) * 1e-5f); d.dots.SetPropertyBlock(block); }
            if (lampGlow != null) both.Add(Extra(go.transform, "Cannon_SpotlightGlow", lampMesh, lampGlow, layer));
            both.Add(d.thrusters = Extra(go.transform, "Cannon_ThrusterFlash", flameMesh, flame, layer));
            block.Clear(); block.SetFloat(PSeed, Mathf.Repeat((id & 0xffff) * 0.6180339f, 1f)); d.thrusters.SetPropertyBlock(block);
            foreach (var t in all.Where(t => t.name == "Muzzle_Front" || t.name == "Muzzle_Back"))
            {
                var r = Extra(t, "Cannon_Beam", beamMesh, beam, layer); r.enabled = false; both.Add(r);
                if (t.name == "Muzzle_Front") d.front = r; else d.back = r;
            }
            bool two = far.Count > 0; near.AddRange(both); far.AddRange(both);
            var lg = go.AddComponent<LODGroup>();
            lg.SetLODs(!two ? new[] { new LOD(0.0005f, near.ToArray()) } : new[] { new LOD(0.12f, near.ToArray()), new LOD(0.0005f, far.ToArray()) });
            lg.RecalculateBounds();
            dressed[id] = d;
            return go.transform;
        }

        static MeshRenderer Extra(Transform parent, string name, Mesh mesh, Material m, int layer)
        {
            var o = new GameObject(name); o.transform.SetParent(parent, false);
            o.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = o.AddComponent<MeshRenderer>(); r.sharedMaterial = m; Quiet(r, layer);
            return r;
        }
        static void Quiet(MeshRenderer r, int layer)
        {
            r.gameObject.layer = layer; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        }

        // ---- aiming ----

        static float clock, step; static int frame = -1;
        // Once a frame. Stands still while the game is paused.
        internal static void Tick(int now, float dt)
        {
            if (frame == now) return;
            frame = now; step = Mathf.Clamp(dt, 0, 0.1f); clock += step;
            Shader.SetGlobalFloat(PClock, clock);
            float shine = gunLight != null ? gunLight.Value : SpotLight;
            if (spot != null) { spot.SetFloat(PPower, shine); lampGlow.SetFloat(PPower, Mathf.Min(shine, 1.5f)); }
            float every = burst != null ? burst.Value : 3f;
            flame.SetFloat(PEvery, Mathf.Max(1.2f, every)); flame.SetFloat(PPower, every > 0 ? 3f : 0);
            if (warm != null) warm.SetFloat(PPower, heatLight != null ? heatLight.Value : HeatLight);
        }

        // The spot in the sky of one target: x, y in the ring's plane, z toward the Sun. The drift takes a few minutes there and back.
        // side = degrees to the left or right of the Sun line, along the plane of the planets; off = degrees above or below that plane, whose upright is north.
        struct Sky { public float side, off, a, b; public bool left, behind; }
        static Vector3 At(Sky s, float time, Vector3 north)
        {
            float side = Mathf.Clamp(s.side + 6 * Mathf.Sin(time * 0.031f + s.a), MinAim, MaxAim) * Mathf.Deg2Rad * (s.left ? -1 : 1);
            float off = Mathf.Clamp(s.off + 2 * Mathf.Sin(time * 0.023f + s.b), -OffPlane, OffPlane) * Mathf.Deg2Rad;
            var ahead = Vector3.ProjectOnPlane(Vector3.forward, north).normalized; var across = Vector3.Cross(north, ahead);
            return (ahead * ((s.behind ? -1 : 1) * Mathf.Cos(side)) + across * Mathf.Sin(side)) * Mathf.Cos(off) + north * Mathf.Sin(off);
        }
        static readonly System.Random dice = new System.Random();
        // Out of twelve random spots the one farthest from the other targets' spots, so that groups can be told apart.
        static Sky Pick(IEnumerable<Sky> others)
        {
            var best = new Sky(); float most = -1; var o = others.ToArray();
            for (int i = 0; i < 12; i++)
            {
                var s = new Sky { side = Mathf.Lerp(MinAim + 5, MaxAim - 5, (float)dice.NextDouble()), off = Mathf.Lerp(2 - OffPlane, OffPlane - 2, (float)dice.NextDouble()), left = dice.Next(2) == 0, a = 6.28f * (float)dice.NextDouble(), b = 6.28f * (float)dice.NextDouble(), behind = dice.Next(2) == 0 };
                float near = 180; foreach (var x in o) near = Mathf.Min(near, Vector3.Angle(At(s, clock, Vector3.up), At(x, clock, Vector3.up)));
                if (near > most) { most = near; best = s; }
            }
            return best;
        }
        // north = upright of the plane the planets move in, in the same directions as the spot.
        internal static Vector3 Spot(int key, int target, Vector3 north)
        {
            Crew c; Sky s;
            if (key == ViewKey) return ViewAim;
            return crews.TryGetValue(key, out c) && c.spots.TryGetValue(target, out s) ? At(s, clock, north) : Vector3.forward;
        }

        // Who aims where. Cannons keep their target when the numbers change; only as many as needed turn to another one.
        class Crew { public float at = -99; public readonly Dictionary<int, int> aims = new Dictionary<int, int>(); public readonly Dictionary<int, long> want = new Dictionary<int, long>(); public readonly Dictionary<int, Sky> spots = new Dictionary<int, Sky>(); }
        static readonly Dictionary<int, Crew> crews = new Dictionary<int, Crew>();

        // key = the planet's array. Once a second this hands out an empty table to fill with target -> number of cannons; then call Share.
        internal static Dictionary<int, long> Ask(int key, float now)
        {
            Crew c;
            if (!crews.TryGetValue(key, out c)) { if (crews.Count > 60) crews.Clear(); crews[key] = c = new Crew(); }
            if (now - c.at <= 1f && now >= c.at) return null;
            c.at = now; c.want.Clear();
            return c.want;
        }
        // ids = the array's models in ring order.
        internal static void Share(int key, IEnumerable<int> models)
        {
            Crew c; int t; var ids = models.ToArray();
            if (!crews.TryGetValue(key, out c)) return;
            {
                long all = c.want.Values.Sum();
                if (all > ids.Length)   // more cannons than models: every target gets its share of them
                {
                    long given = 0;
                    var part = c.want.OrderBy(x => x.Key).Select(x => new { x.Key, x.Value, n = x.Value * ids.Length / all }).ToArray();
                    foreach (var x in part) { c.want[x.Key] = x.n; given += x.n; }
                    foreach (var x in part.OrderByDescending(x => x.Value * ids.Length % all).Take((int)(ids.Length - given))) c.want[x.Key] = x.n + 1;
                }
                foreach (int gone in c.spots.Keys.Where(k => !c.want.ContainsKey(k)).ToArray()) c.spots.Remove(gone);
                foreach (int k in c.want.Keys.OrderBy(k => k)) if (!c.spots.ContainsKey(k)) c.spots[k] = Pick(c.spots.Values);
                var free = new List<int>(); var kept = new Dictionary<int, int>();
                foreach (int m in ids)
                {
                    long left;
                    if (c.aims.TryGetValue(m, out t) && c.want.TryGetValue(t, out left) && left > 0) { c.want[t] = left - 1; kept[m] = t; } else free.Add(m);
                }
                int i = 0;
                foreach (var w in c.want.OrderBy(x => x.Key)) for (long n = w.Value; n > 0 && i < free.Count; n--) kept[free[i++]] = w.Key;   // neighbours get the same target
                c.aims.Clear(); foreach (var k in kept) c.aims[k.Key] = k.Value;
            }
        }
        internal static int TargetOf(int key, int id)
        {
            Crew c; int t;
            return crews.TryGetValue(key, out c) && c.aims.TryGetValue(id, out t) ? t : 0;
        }

        // The cannon in the building's info window: stands still, firing from its back.
        const int ViewKey = int.MinValue; static readonly Vector3 ViewAim = new Vector3(0.42f, 0.30f, -0.86f).normalized;
        internal static void Pose(GameObject host, Vector3 toSun, Vector3 up)
        {
            Dressed d;
            if (!dressed.TryGetValue(host.GetInstanceID(), out d) || d.go == null) return;
            d.axis = -ViewAim; d.behind = true; d.target = 1; d.light = d.heatBack = d.heatRing = 1; d.heat = 0;
            Place(host, toSun, up, Vector3.Cross(up, toSun).normalized, up, up, ViewKey, 1);
        }

        // Places one cannon: panels toward the Sun, wide end away from the planet, gun toward its target's spot (0 = none).
        // right, up = two fixed directions in the ring's plane.
        internal static void Place(GameObject host, Vector3 toSun, Vector3 outward, Vector3 right, Vector3 up, Vector3 north, int key, int target)
        {
            Dressed d;
            if (!dressed.TryGetValue(host.GetInstanceID(), out d) || d.go == null) return;
            if (Vector3.ProjectOnPlane(outward, toSun).sqrMagnitude > 1e-10f) host.transform.rotation = Quaternion.LookRotation(toSun, outward);
            Vector3 spot = target != 0 ? Spot(key, target, new Vector3(Vector3.Dot(north, right), Vector3.Dot(north, up), Vector3.Dot(north, toSun)).normalized) : Vector3.forward;
            bool behind = spot.z < 0;
            if (behind) spot = -spot;   // the barrel's other end points there
            // First the light goes out, then the gun turns, then it fires again.
            bool other = target != d.target || behind != d.behind;
            float off = Vector3.Angle(d.axis, spot);
            if (d.light <= 0.02f || (!other && off < 3f)) { d.axis = Vector3.RotateTowards(d.axis, spot, TurnSpeed * Mathf.Deg2Rad * step, 0).normalized; if (other && d.light <= 0.02f) { d.target = target; d.behind = behind; other = false; } }
            bool fire = target != 0 && !other && off < 1.5f;
            d.light = Mathf.MoveTowards(d.light, fire ? 1 : 0, step * (fire ? 1.2f : 2.5f));
            // metal heats and cools slowly; only the fins of the barrel in use get hot, the ring cools the gun whichever end fires
            d.heat = Mathf.MoveTowards(d.heat, target != 0 && !d.behind ? 1 : 0, step * 0.35f);
            d.heatBack = Mathf.MoveTowards(d.heatBack, target != 0 && d.behind ? 1 : 0, step * 0.35f);
            d.heatRing = Mathf.MoveTowards(d.heatRing, target != 0 ? 1 : 0, step * 0.35f);

            Vector3 w = right * d.axis.x + up * d.axis.y + toSun * d.axis.z, v = d.go.transform.InverseTransformDirection(w).normalized;
            var ry = Quaternion.Euler(0, Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg, 0); var rx = Quaternion.Euler(-Mathf.Asin(Mathf.Clamp(v.y, -1, 1)) * Mathf.Rad2Deg, 0, 0);
            foreach (var t in d.yaw) t.localRotation = ry;
            foreach (var t in d.pitch) t.localRotation = rx;
            if (spot != null)
            {
                float flat = Mathf.Max(1e-5f, Mathf.Sqrt(v.x * v.x + v.z * v.z)); var turn = new Vector4(v.x / flat, v.z / flat, -v.y, flat);
                if ((turn - d.turn).sqrMagnitude > 1e-6f)
                {
                    d.turn = turn;
                    block.Clear(); block.SetVector(PTurn, turn); block.SetVector(PAim, turn);
                    foreach (var r in d.litGun) if (r != null) r.SetPropertyBlock(block, 1);
                    block.SetVector(PTurn, new Vector4(turn.x, turn.y, 0, 1));
                    foreach (var r in d.litRings) if (r != null) r.SetPropertyBlock(block, 1);
                }
            }

            float fins = finGlow != null ? finGlow.Value : 1, ring = d.heatRing * (ringGlow != null ? ringGlow.Value : RingGlow);
            float heat = d.heat * fins, heatBack = d.heatBack * fins, power = beamLight != null ? beamLight.Value : 1, front = d.behind ? 0 : d.light * power, back = d.behind ? d.light * power : 0;
            if (Mathf.Abs(heat - d.shownHeat) > 0.004f || Mathf.Abs(heatBack - d.shownHeatBack) > 0.004f || Mathf.Abs(front - d.shownFront) > 0.004f || Mathf.Abs(back - d.shownBack) > 0.004f)
            {
                d.shownHeat = heat; d.shownHeatBack = heatBack; d.shownFront = front; d.shownBack = back;
                block.Clear(); block.SetVector(PHeat, new Vector4(heat, Mathf.Min(front, 1.2f), Mathf.Min(back, 1.2f), heatBack));
                foreach (var r in d.fins) if (r != null) r.SetPropertyBlock(block);
                foreach (var r in d.muzzles) if (r != null) r.SetPropertyBlock(block);
                Beam(d.front, front); Beam(d.back, back);
            }
            if (warm != null) Warm(d, new Vector4(heat, heatBack, ring, 0));
        }
        // The glow of the radiator ring and the light of all that heat on the back of the panels, which follows the barrel.
        static void Warm(Dressed d, Vector4 hot)
        {
            bool now = hot.x + hot.y + hot.z > 0.004f;
            if (!now && !d.wasHot) return;
            d.wasHot = now;
            block.Clear(); block.SetVector(PHot, hot); block.SetVector(PAim, d.turn);
            for (int i = 0; i < d.warmed.Count; i++) if (d.warmed[i] != null) d.warmed[i].SetPropertyBlock(block, d.warmedAt[i]);
            for (int i = 0; i < d.ring.Count; i++) if (d.ring[i] != null) d.ring[i].SetPropertyBlock(block, d.ringAt[i]);
            bool off = hot.z > 0.08f;   // the red lamps make way for the glowing ring
            if (off == d.lampsOff) return;
            d.lampsOff = off;
            foreach (var r in d.lamps) if (r != null) r.sharedMaterial = off ? lampOff : lampOn;
            if (d.dots != null) d.dots.enabled = !off;
        }
        static void Beam(MeshRenderer r, float power)
        {
            if (r == null) return;
            r.enabled = power > 0.005f;
            if (!r.enabled) return;
            block.Clear(); block.SetFloat(PPower, power); r.SetPropertyBlock(block);
        }
    }
}
