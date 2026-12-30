// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The mirrors' own model (part of Realistic Mirrors and Shades since 1.16.0): a tall, slightly bowed frame, 1480 x 800 km, that holds 288 flat
// mirror sheets, 950,000 km2 together, each turned a little differently. Red lights on the dark back, a control station on the edge nearest the
// planet. The solar cannon has its own (SolarCannonModel.cs).
// Model: embedded\space_mirror.bundle, from the author's 3D Modeling project (1 unit = 100 km, +Z = mirror side, -Y = station end).
// Film: embedded\mirrorsheet.bundle (shader\MirrorSheet.shader). The sheets flash one by one when they throw the Sun at the camera.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using UnityEngine;

namespace MirrorStationKeeping
{
    static class MirrorModel
    {
        internal const float HeightKm = 1480f, HeightUnits = 14.8f, SlotKm = 1103f, RingStep = 1.3f, FirstRingKm = 1200f;
        static ConfigEntry<bool> on;
        static ConfigEntry<float> flash;
        internal enum Sheets { Woven, Stripes, Wave }
        static ConfigEntry<Sheets> pattern;
        static int want = 0, shown = -1;
        static GameObject model;
        static Material film, back, lamp, dot;
        static Mesh dots;
        static bool ready;
        static Action<string> log = delegate { };
        static MaterialPropertyBlock block;
        static readonly int PPlanet = Shader.PropertyToID("_Planet"), PColor = Shader.PropertyToID("_PlanetColor"),
            PTex = Shader.PropertyToID("_PlanetTex"), PRight = Shader.PropertyToID("_PlanetRight"), PUp = Shader.PropertyToID("_PlanetUp");

        internal static bool On { get { return ready; } }

        internal static void Init(ConfigFile c, Action<string> info, Action<string> error)
        {
            log = info;
            on = c.Bind("Model", "NewMirrorModel", true, "Orbital mirrors get their own model: a tall frame with 288 mirror sheets that flash in the Sun. Off = the game's mirror. Takes effect after a restart. Display only.");
            flash = c.Bind("Model", "SheetFlash", 1.6f, new ConfigDescription("How bright a mirror sheet gets when it throws the Sun at you. Above 1 it starts to glow.", new AcceptableValueRange<float>(0f, 5f)));
            pattern = c.Bind("Model", "SheetPattern", Sheets.Stripes, "How the 288 sheets are set. Woven = three angles in turn, each row starts one further; Stripes = three angles in turn, rows line up; Wave = the angle changes smoothly across the mirror. Display only.");
            if (!on.Value) return;
            try
            {
                var sh = Film();
                model = Load("space_mirror.bundle").OfType<GameObject>().FirstOrDefault();
                if (sh == null || !sh.isSupported || model == null) { error("Mirror model: " + (model == null ? "model" : "film shader") + " did not load, mirrors keep the game's model"); return; }
                film = new Material(sh) { name = "MirrorFilm", hideFlags = HideFlags.HideAndDontSave };
                film.SetFloat("_Flash", flash.Value * 0.85f); flash.SettingChanged += delegate { film.SetFloat("_Flash", flash.Value * 0.85f); };
                Paints();
                dots = Dots();
                block = new MaterialPropertyBlock();
                ready = true;
                log("Mirror model: loaded, " + model.GetComponentsInChildren<MeshFilter>(true).Length + " parts");
            }
            catch (Exception e) { error("Mirror model failed to load, mirrors keep the game's model: " + e); }
        }

        static Shader filmShader;
        static Shader Film() { if (filmShader == null) filmShader = Load("mirrorsheet.bundle").OfType<Shader>().FirstOrDefault(); return filmShader; }

        // The lamps, the same on mirrors and solar cannons (SolarCannonModel.cs).
        internal static Material Lamp { get { return lamp; } }
        internal static Material Dot { get { return dot; } }
        internal static bool Paints()
        {
            if (back != null && lamp != null && dot != null) return true;
            var sh = Film();
            if (sh == null || !sh.isSupported) return false;
            // the dark back: a black film with a faint sheen, so the sheets can be told apart
            back = new Material(sh) { name = "MirrorBack", hideFlags = HideFlags.HideAndDontSave };
            back.SetColor("_Silver", new Color(0.04f, 0.043f, 0.052f)); back.SetFloat("_Flash", 0f); back.SetFloat("_Glare", 0.10f);
            // the red lights, which would vanish in the distance, where they are smaller than a pixel
            lamp = new Material(sh) { name = "MirrorLamp", hideFlags = HideFlags.HideAndDontSave };
            lamp.SetColor("_Silver", new Color(2.4f, 0.18f, 0.10f) * LampLight); lamp.SetFloat("_Lamp", 1f);
            dot = new Material(lamp) { name = "MirrorLampDot", hideFlags = HideFlags.HideAndDontSave };
            dot.SetColor("_Silver", new Color(1.3f, 0.10f, 0.06f) * LampLight); dot.SetFloat("_Lamp", 2f); dot.SetFloat("_Cull", 0f);
            return true;
        }

        internal static UnityEngine.Object[] Load(string file)
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(file))
            {
                if (s == null) return new UnityEngine.Object[0];
                var data = new byte[s.Length]; int got = 0, n;
                while (got < data.Length && (n = s.Read(data, got, data.Length - got)) > 0) got += n;
                var b = AssetBundle.LoadFromMemory(data);
                if (b == null) return new UnityEngine.Object[0];
                var all = b.LoadAllAssets();
                b.Unload(false);
                return all;
            }
        }

        const float LampLight = 0.3f;   // 1.17.0: half the lamps, at 30% of their light
        static readonly List<Vector3> lampsAll = new List<Vector3>(), lampsOn = new List<Vector3>();
        static readonly Dictionary<Mesh, Mesh> fewer = new Dictionary<Mesh, Mesh>();

        // Every other lamp, spread evenly and the same left and right: always the one farthest from those that are lit, with its partner.
        static void PickLamps(List<Vector3> all)
        {
            lampsAll.Clear(); lampsOn.Clear(); lampsAll.AddRange(all);
            if (all.Count == 0) return;
            Action<Vector3> add = p => { if (!lampsOn.Contains(p)) lampsOn.Add(p); };
            add(all.OrderByDescending(p => p.y).First());
            while (lampsOn.Count < all.Count / 2)
            {
                var far = all.OrderByDescending(p => lampsOn.Min(q => (q - p).sqrMagnitude)).First();
                var twin = new Vector3(-far.x, far.y, far.z);
                add(far); add(all.OrderBy(p => (p - twin).sqrMagnitude).First());
            }
        }

        // The model's lamp mesh without the lamps that stay dark. Anything that is not one of the row lamps (the dock's) stays.
        static Mesh Fewer(Mesh m, int sub)
        {
            Mesh r;
            if (m == null || !m.isReadable || lampsAll.Count == 0) return m;
            if (fewer.TryGetValue(m, out r) && r != null) return r;
            r = UnityEngine.Object.Instantiate(m); r.name = m.name; r.hideFlags = HideFlags.HideAndDontSave;
            var v = m.vertices; var t = m.GetTriangles(sub); var keep = new List<int>();
            for (int i = 0; i < t.Length; i += 3)
            {
                var c = (v[t[i]] + v[t[i + 1]] + v[t[i + 2]]) / 3;
                var near = lampsAll.OrderBy(p => (p - c).sqrMagnitude).First();
                if ((near - c).sqrMagnitude > 0.09f || lampsOn.Contains(near)) { keep.Add(t[i]); keep.Add(t[i + 1]); keep.Add(t[i + 2]); }
            }
            r.SetTriangles(keep, sub);
            fewer[m] = r;
            return r;
        }

        // One small square per lamp, at the lamp's middle; the shader keeps its size on screen. The lamps of the far model are separate bits of one mesh.
        static Mesh Dots()
        {
            var mf = model.GetComponentsInChildren<MeshFilter>(true).FirstOrDefault(m => m.name == "Mirror_Lights_LOD1");
            if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) { log("Mirror model: lamps can't be read, no dots in the distance"); return null; }
            var at = new List<Vector3>();
            var vs = mf.sharedMesh.vertices; var sum = new List<Vector4>();
            foreach (var v in vs)
            {
                int k = sum.FindIndex(s => ((Vector3)s / s.w - v).sqrMagnitude < 0.09f);
                if (k < 0) sum.Add(new Vector4(v.x, v.y, v.z, 1)); else sum[k] += new Vector4(v.x, v.y, v.z, 1);
            }
            foreach (var s in sum) at.Add((Vector3)s / s.w);
            PickLamps(at);
            log("Mirror model: " + lampsOn.Count + " of " + at.Count + " lamps lit");
            return DotMesh(lampsOn);
        }

        internal static Mesh DotMesh(List<Vector3> at)
        {
            var pos = new List<Vector3>(); var turn = new List<Vector4>(); var tri = new List<int>();
            foreach (var p in at)
            {
                int n = pos.Count;
                for (int i = 0; i < 4; i++) { pos.Add(p); turn.Add(new Vector4(i == 0 || i == 3 ? -1 : 1, i < 2 ? -1 : 1, 0, 0)); }
                tri.AddRange(new[] { n, n + 1, n + 2, n, n + 2, n + 3 });
            }
            var mesh = new Mesh { name = "MirrorLampDots", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(pos); mesh.SetNormals(pos.Select(x => Vector3.back).ToList()); mesh.SetUVs(3, turn); mesh.SetTriangles(tri, 0); mesh.RecalculateBounds();
            return mesh;
        }

        class Dressed { public GameObject host, go; public MeshRenderer[] sheets; public int[] film; }
        static readonly Dictionary<int, Dressed> dressed = new Dictionary<int, Dressed>();

        // Puts the new model on one of the game's mirrors (once) and hides the old one.
        internal static Transform Dress(GameObject host)
        {
            Dressed d; int id = host.GetInstanceID();
            if (dressed.TryGetValue(id, out d) && d.go != null) return d.go.transform;
            if (dressed.Count > 200) foreach (var k in dressed.Where(x => x.Value.host == null).Select(x => x.Key).ToArray()) dressed.Remove(k);   // from earlier saves
            int layer = host.layer;
            foreach (var g in host.GetComponentsInChildren<LODGroup>(true)) g.enabled = false;
            foreach (var r in host.GetComponentsInChildren<MeshRenderer>(true)) { layer = r.gameObject.layer; r.enabled = false; }
            var go = UnityEngine.Object.Instantiate(model, host.transform, false);
            go.name = "SpaceMirror";
            go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
            var sheets = new List<MeshRenderer>(); var near = new List<Renderer>(); var far = new List<Renderer>();
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                r.gameObject.layer = layer;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                var ms = r.sharedMaterials; bool sheet = false;
                for (int i = 0; i < ms.Length; i++) if (ms[i] != null && ms[i].name.StartsWith("SM_Sheet", StringComparison.Ordinal) && !ms[i].name.StartsWith("SM_SheetBack", StringComparison.Ordinal)) { ms[i] = film; sheet = true; }
                    else if (ms[i] != null && ms[i].name.StartsWith("SM_SheetBack", StringComparison.Ordinal)) ms[i] = back;
                    else if (ms[i] != null && ms[i].name.StartsWith("SM_Light", StringComparison.Ordinal)) { ms[i] = lamp; var mf = r.GetComponent<MeshFilter>(); if (mf != null) mf.sharedMesh = Fewer(mf.sharedMesh, i); }
                r.sharedMaterials = ms;
                if (sheet) sheets.Add(r);
                (r.name.EndsWith("_LOD1", StringComparison.Ordinal) ? far : near).Add(r);
            }
            if (dots != null)
            {
                var o = new GameObject("Mirror_LampDots"); o.transform.SetParent(go.transform, false); o.layer = layer;
                o.AddComponent<MeshFilter>().sharedMesh = dots;
                var r = o.AddComponent<MeshRenderer>(); r.sharedMaterial = dot; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
                near.Add(r); far.Add(r);
            }
            foreach (var g in go.GetComponentsInChildren<LODGroup>(true)) UnityEngine.Object.DestroyImmediate(g);
            if (far.Count > 0)
            {
                var lg = go.AddComponent<LODGroup>();
                lg.SetLODs(new[] { new LOD(0.12f, near.ToArray()), new LOD(0.0005f, far.ToArray()) });
                lg.RecalculateBounds();
            }
            dressed[id] = new Dressed { host = host, go = go, sheets = sheets.ToArray(), film = sheets.Select(r => Array.IndexOf(r.sharedMaterials, film)).ToArray() };
            return go.transform;
        }

        // Turns the mirror: film toward n (halfway between the Sun and the planet), long side away from the planet, station nearest to it.
        // The film also learns where the planet is, to show it.
        internal static void Place(GameObject host, Vector3 n, Vector3 outward, Vector3 planet, float radius, Color color, int body)
        {
            Dressed d;
            if (!dressed.TryGetValue(host.GetInstanceID(), out d) || d.go == null || n.sqrMagnitude < 1e-6f) return;
            if (Vector3.ProjectOnPlane(outward, n).sqrMagnitude > 1e-10f) host.transform.rotation = Quaternion.LookRotation(n, outward);
            int pat = pattern != null ? (int)pattern.Value : want;
            if (pat != shown) { shown = pat; film.SetFloat("_Pattern", pat); if (back != null) back.SetFloat("_Pattern", pat); }
            Vector3 p = planet - d.go.transform.position;
            block.Clear();
            block.SetVector(PPlanet, new Vector4(p.x, p.y, p.z, radius)); block.SetColor(PColor, color);
            bool seen = false; foreach (var r in d.sheets) if (r != null && r.isVisible) { seen = true; break; }
            var pic = PictureOf(body, planet, radius, color, seen);
            if (pic != null) { block.SetTexture(PTex, pic.rt); block.SetVector(PRight, new Vector4(pic.right.x, pic.right.y, pic.right.z, 1)); block.SetVector(PUp, pic.up); }
            for (int i = 0; i < d.sheets.Length; i++) if (d.sheets[i] != null) d.sheets[i].SetPropertyBlock(block, d.film[i]);
        }

        // 1.17.0: what the film shows of the planet is a small picture of it, taken from the Sun's side, so land, water, plants and clouds keep their
        // own colours. One picture at a time, each world about once a second and only while its mirrors are on screen.
        class Picture { public RenderTexture rt; public Vector3 right, up; public float at = -1000; }
        static readonly Dictionary<int, Picture> pictures = new Dictionary<int, Picture>();
        static Camera eye; static float lastPicture = -1000; static bool noPictures;
        const int PictureSize = 128; const float PictureEvery = 1f, PictureGap = 0.25f;

        static Picture PictureOf(int body, Vector3 planet, float radius, Color color, bool seen)
        {
            Picture pic; pictures.TryGetValue(body, out pic);
            if (noPictures || radius <= 0) return pic;
            float now = Time.realtimeSinceStartup;
            if (pic != null && pic.rt != null && pic.rt.IsCreated() && (!seen || now - pic.at < PictureEvery || now - lastPicture < PictureGap)) return pic;
            if (pic == null && !seen && now > 5 && now - lastPicture < PictureGap) return null;
            try
            {
                Vector3 sun = ((Vector3)Shader.GetGlobalVector("SystemCenterPosition") - planet).normalized;
                if (sun.sqrMagnitude < 0.5f) return pic;
                if (pic == null)
                {
                    if (pictures.Count > 60) { foreach (var o in pictures.Values) if (o.rt != null) { o.rt.Release(); UnityEngine.Object.Destroy(o.rt); } pictures.Clear(); }
                    pictures[body] = pic = new Picture();
                }
                if (pic.rt == null) pic.rt = new RenderTexture(PictureSize, PictureSize, 16, RenderTextureFormat.ARGB32) { name = "MirrorPlanet", useMipMap = true, autoGenerateMips = true, filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                if (eye == null)
                {
                    var go = new GameObject("MirrorPlanetEye") { hideFlags = HideFlags.HideAndDontSave };
                    eye = go.AddComponent<Camera>(); eye.enabled = false; eye.orthographic = true; eye.clearFlags = CameraClearFlags.SolidColor;
                    eye.allowHDR = false; eye.allowMSAA = false; eye.useOcclusionCulling = false; eye.aspect = 1; eye.renderingPath = RenderingPath.Forward;
                }
                var main = Camera.main;
                eye.cullingMask = (main != null ? main.cullingMask : ~0) & ~(1 << 5);
                eye.transform.position = planet + sun * radius * 3;
                eye.transform.rotation = Quaternion.LookRotation(-sun, Mathf.Abs(sun.z) < 0.9f ? Vector3.forward : Vector3.up);
                eye.orthographicSize = radius; eye.nearClipPlane = radius * 1.7f; eye.farClipPlane = radius * 3.1f;   // the near half of the globe with its clouds, nothing in orbit
                eye.backgroundColor = color;
                eye.targetTexture = pic.rt; eye.Render(); eye.targetTexture = null;
                pic.right = eye.transform.right; pic.up = eye.transform.up; pic.at = lastPicture = now;
            }
            catch (Exception e) { noPictures = true; log("Mirror model: no pictures of the planets, their average colour instead: " + e.Message); }
            return pic;
        }

        // Average colour of a planet's surface picture, for its image in the film.
        static readonly Dictionary<int, Color> colors = new Dictionary<int, Color>();
        internal static Color ColorOf(int key, Renderer view)
        {
            Color c;
            if (colors.TryGetValue(key, out c)) return c;
            c = new Color(0.45f, 0.42f, 0.40f);
            try
            {
                var m = view != null ? view.sharedMaterial : null;
                var tex = m == null ? null : m.HasProperty("_Texture") ? m.GetTexture("_Texture") : m.mainTexture;
                if (tex != null)
                {
                    var rt = RenderTexture.GetTemporary(8, 4, 0, RenderTextureFormat.ARGB32); var old = RenderTexture.active;
                    Graphics.Blit(tex, rt); RenderTexture.active = rt;
                    var t = new Texture2D(8, 4, TextureFormat.RGB24, false); t.ReadPixels(new Rect(0, 0, 8, 4), 0, 0); t.Apply();
                    RenderTexture.active = old; RenderTexture.ReleaseTemporary(rt);
                    var px = t.GetPixels(); UnityEngine.Object.Destroy(t);
                    float r = 0, g = 0, b = 0; foreach (var p in px) { r += p.r; g += p.g; b += p.b; }
                    c = new Color(r / px.Length, g / px.Length, b / px.Length);
                    if (m.HasProperty("_TexColor")) c *= m.GetColor("_TexColor");
                    c = Color.Lerp(c, new Color(0.55f, 0.62f, 0.72f), 0.35f);   // clouds and haze
                    c.a = 1;
                }
            }
            catch (Exception e) { log("Mirror model: planet colour not read: " + e.Message); }
            colors[key] = c;
            return c;
        }
    }
}
