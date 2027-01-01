// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.8.0: planets show how much light they get.
// The game lights every body with one point light at the Sun (intensity 0.8, range 500,000 units, 1 AU = 1,000), which hardly
// fades: Neptune gets ~92% of Mercury's light. Its planet shader has no setting for sunlight or the day/night line. So every
// body gets a second material (shader\PlanetLight.shader, in embedded\planetlight.bundle) drawn with the same mesh, which
// multiplies the picture by (light wanted / light the game gave):
//   day side  EarthBrightness (1.8.2) x (sunlight by distance)^Contrast  x (1 - ShadeDimming x shades)  x (1 + cannons)^CannonBrightness
//             (same power as distance by default: a world lit by cannons looks like one getting that much sunlight; 1.8.1)
//   mirrors   light the whole night side but a dark sliver from pole to pole, MirrorNightHours wide (1.14.0). With MirrorsBehind off: the
//             part next to the day/night line, fading out MirrorReachDegrees past it (long dusk, short night);
//             (1.8.1: city lights fade out where mirrors light the ground);
//             as bright, next to the day side, as the light they give is next to the day side's light (1.15.1);
//             what they add beyond evening out day and night brightens both sides.
// Amounts come from the game's own numbers (mirrorsStrength, shadesStrength, DistanceToSunInAU). Display only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using Game.Info;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Manager;
using UnityEngine;

namespace MirrorReadout
{
    static class PlanetLight
    {
        static ConfigEntry<bool> On;
        static ConfigEntry<float> Earth, Contrast, ShadeDimming, Cannon, Boost, MaxDay, MirrorReach, NightHours;
        static ManualLogSource Log;
        static Shader shader;
        static int next, warned, added;
        static bool ready, wasOn;
        const int PerFrame = 25;

        class Layer { public Material mat; public Material planet; public Renderer rend; public bool skipped; }
        class Body { public ObjectInfo o; public Vector4 lights; public Layer a = new Layer(), b = new Layer(); public string logged; }
        static readonly Dictionary<int, Body> bodies = new Dictionary<int, Body>();
        static Light sun;

        static readonly int Amb = Shader.PropertyToID("_Amb"), SunLight = Shader.PropertyToID("_SunLight"), Day = Shader.PropertyToID("_Day"),
            Mirror = Shader.PropertyToID("_Mirror"), ReachCos = Shader.PropertyToID("_ReachCos"), NightAxis = Shader.PropertyToID("_NightAxis"), NightWidth = Shader.PropertyToID("_NightWidth"), CityMode = Shader.PropertyToID("_CityMode"),
            Fac = Shader.PropertyToID("_FacilitiesLights"), RimP = Shader.PropertyToID("_RimPower"), RimC = Shader.PropertyToID("_RimColor"),
            Pre = Shader.PropertyToID("_PredefinedLights"), Col = Shader.PropertyToID("_ColonizeLights"), Dis = Shader.PropertyToID("_DissolveTexture"),
            DisT = Shader.PropertyToID("_DissolveTiling"), LCol = Shader.PropertyToID("_LightsColor"),
            Cl = Shader.PropertyToID("_Clouds"), ClI = Shader.PropertyToID("_CloudsIntensity"), ClR = Shader.PropertyToID("_CloudsRotation"), ClC = Shader.PropertyToID("_CloudsColor");

        internal static void Init(ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            On = cfg.Bind("Planet light", "Enabled", true, "Planets and moons show how much light they get: darker far from the Sun, brighter with solar cannons, dimmer with shades, and mirrors stretch the light into the night side. Display only. Can be switched while the game runs.");
            Earth = cfg.Bind("Planet light", "EarthBrightness", 1.1f, new ConfigDescription(
                "How bright a world with Earth's sunlight looks, compared with the game's look (1). Every other world keeps its place relative to it.", new AcceptableValueRange<float>(0.3f, 2f)));
            Contrast = cfg.Bind("Planet light", "DistanceContrast", 0.10f, new ConfigDescription(
                "How much darker far worlds look. Brightness = (sunlight compared with Earth) ^ this. 0 = the game's look, 0.10 = Mercury 1.2x, Neptune 0.5x as bright as Earth, 0.15 = Neptune 0.36x, 1 = real (Neptune almost black).", new AcceptableValueRange<float>(0f, 1f)));
            ShadeDimming = cfg.Bind("Planet light", "ShadeDimming", 0.7f, new ConfigDescription(
                "How dark shades make the day side. 1 = as much as they really block, 0.7 = shades that block 60% of the sunlight dim the day side by 42% (the shades look partly see-through).", new AcceptableValueRange<float>(0f, 1f)));
            Cannon = cfg.Bind("Planet light", "CannonBrightness", 0.10f, new ConfigDescription(
                "How much solar cannons brighten the day side: (1 + cannon light) ^ this. 0.10 = same rule as DistanceContrast, so a world with Earth's sunlight from cannons looks as bright as Earth. 0 = not at all, 0.05 = half the effect.", new AcceptableValueRange<float>(0f, 0.5f)));
            Boost = cfg.Bind("Planet light", "ExtraLightBoost", 0.35f, new ConfigDescription(
                "How much brighter extra light makes a world: +this for every doubling of its sunlight by mirrors, beyond what evens out day and night. Solar cannons have CannonBrightness.", new AcceptableValueRange<float>(0f, 2f)));
            MaxDay = cfg.Bind("Planet light", "MaxDayBrightness", 1.9f, new ConfigDescription("Brightest a day side gets, compared with the game's look. Very bright areas start to glow.", new AcceptableValueRange<float>(1f, 5f)));
            NightHours = cfg.Bind("Planet light", "MirrorNightHours", 1f, new ConfigDescription(
                "Mirrors behind the planet light its night side, except a dark sliver from pole to pole around midnight, so every place still gets a short night. This is how long it stays fully dark, in hours of a 24-hour day; dusk and dawn come on top. 0 = no dark sliver.", new AcceptableValueRange<float>(0f, 10f)));
            MirrorReach = cfg.Bind("Planet light", "MirrorReachDegrees", 55f, new ConfigDescription(
                "Only with mirrors drawn on the day/night line (MirrorsBehind off): how far past that line they light the surface. 55 = a long dusk and dawn and about 5 hours of real night on Mars; 90 = no dark night at all.", new AcceptableValueRange<float>(5f, 90f)));
            try
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("planetlight.bundle"))
                {
                    if (s == null) { Log.LogError("Planet light: shader file missing from the mod, planets keep the game's look"); return; }
                    var data = new byte[s.Length]; int got = 0, n;
                    while (got < data.Length && (n = s.Read(data, got, data.Length - got)) > 0) got += n;
                    var bundle = AssetBundle.LoadFromMemory(data);
                    if (bundle != null) { shader = bundle.LoadAllAssets<Shader>().FirstOrDefault(); bundle.Unload(false); }
                }
                ready = shader != null && shader.isSupported;
                if (ready) Log.LogInfo("Planet light: shader loaded; distance contrast " + F(Contrast.Value) + ", shade dimming " + F(ShadeDimming.Value));
                else Log.LogError("Planet light: shader " + (shader == null ? "did not load" : "not supported by this graphics card") + ", planets keep the game's look");
            }
            catch (Exception e) { Log.LogError("Planet light failed to start: " + e); }
        }

        static string F(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }

        // A few bodies per frame; amounts change once a month at most.
        internal static void Tick()
        {
            if (!ready) return;
            try
            {
                if (!On.Value) { if (wasOn) RemoveAll(); wasOn = false; return; }
                wasOn = true;
                var m = MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull ? null : MonoBehaviourSingleton<ObjectInfoManager>.Instance; // asking for a missing one searches the whole scene, every frame of the loading screen
                if (m == null || m.allObjectInfos == null || m.allObjectInfos.Count == 0) { if (bodies.Count > 0) RemoveAll(); return; }
                int n = Math.Min(PerFrame, m.allObjectInfos.Count);
                for (int i = 0; i < n; i++)
                {
                    if (next >= m.allObjectInfos.Count) { next = 0; Prune(); FindSun(m); }
                    var o = m.allObjectInfos[next++];
                    if (o == null) continue;
                    try { Refresh(m, o); }
                    catch (Exception e) { if (warned++ < 5) Log.LogWarning("Planet light skipped for a body: " + e); }
                }
            }
            catch (Exception e) { if (warned++ < 5) Log.LogWarning("Planet light: " + e); }
        }

        static void FindSun(ObjectInfoManager m)
        {
            if (sun != null || m.mainObjectInfoSun == null) return;
            // the brightest point light that reaches across the system; the UI's preview lamps have a range of 500
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                if (l.type == LightType.Point && l.range > 10000f && (sun == null || l.intensity > sun.intensity)) sun = l;
        }

        static void Prune()
        {
            List<int> gone = null;
            foreach (var kv in bodies) if (kv.Value.o == null) (gone ?? (gone = new List<int>())).Add(kv.Key);
            if (gone != null) foreach (var k in gone) { Drop(bodies[k].a); Drop(bodies[k].b); bodies.Remove(k); }
        }

        static void RemoveAll()
        {
            foreach (var b in bodies.Values) { Drop(b.a); Drop(b.b); }
            bodies.Clear(); sun = null; next = 0;
        }

        // Planet materials whose own city lights are off because our layer draws them, with their colour. The game never sets that colour.
        static readonly Dictionary<Material, Vector4> dimmed = new Dictionary<Material, Vector4>();

        static void Undim(Material p)
        {
            Vector4 c;
            if ((object)p == null || !dimmed.TryGetValue(p, out c)) return;
            if (p != null) p.SetVector(LCol, c);
            dimmed.Remove(p);
        }

        static void Drop(Layer l)
        {
            Undim(l.planet);
            if (l.mat == null) return;
            if (l.rend != null) l.rend.sharedMaterials = l.rend.sharedMaterials.Where(x => x != l.mat).ToArray();
            UnityEngine.Object.Destroy(l.mat);
            l.mat = null;
        }

        static void Refresh(ObjectInfoManager m, ObjectInfo o)
        {
            int type = (int)o.objectTypes;
            if (type == 4 || type == 12 || type == 13 || o == m.mainObjectInfoSun) return; // orbits, the Sun: as in the game's own planet visuals
            if (o.viewRener == null && o.viewLOD1 == null) return;
            Body b;
            if (!bodies.TryGetValue(o.GetInstanceID(), out b)) bodies[o.GetInstanceID()] = b = new Body { o = o };
            bool la = Attach(b.a, o.viewRener), lb = Attach(b.b, o.viewLOD1);
            if (!la && !lb) return;

            var hp = o.HabitabilityParameters;
            double lum = 1;
            if (m.mainObjectInfoSun != null && m.mainObjectInfoSun.StarType != null && m.mainObjectInfoSun.StarType.luminosity > 0) lum = m.mainObjectInfoSun.StarType.luminosity;
            double d = Math.Max(o.DistanceToSunInAU, 0.02), s = lum / (d * d);
            double all = hp != null ? Good(hp.mirrorsStrength) : 0, shades = hp != null ? Math.Min(1, Good(hp.shadesStrength)) : 0;
            double cannons = all > 0 ? Math.Min(all, DayShare(o)) : 0, mirrors = all - cannons;

            double dist = Earth.Value * Math.Max(0.02, Math.Min(2, Math.Pow(s, Contrast.Value)));
            // mirrors work against a day side that cannons already light, as in Realistic Climate's swing
            double share = mirrors / (1 + cannons), extra = Boost.Value * Math.Log(1 + Math.Max(0, share - EvenShare), 2);
            double day = dist * (1 - ShadeDimming.Value * shades) * Math.Pow(1 + cannons, Cannon.Value) * (1 + extra);
            day = Math.Min(day, MaxDay.Value);
            float lamp = sun != null ? sun.intensity : 0.8f, amb = RenderSettings.ambientLight.grayscale;
            if (sun != null) { float x = Vector3.Distance(sun.transform.position, o.transform.position) / sun.range; lamp /= 1 + 25 * x * x; }
            // 1.15.1: what the mirrors really give, no taste added. mirrors = their area / the body's disc x how much more sunlight they catch (Physics.Strength,
            // the number the climate uses). night = the night side's light / the day side's (after shades, with cannons), both spread over half a globe.
            double night = mirrors / ((1 + cannons) * Math.Max(0.05, 1 - shades));
            // Spread evenly, it is night / 2 of the light at noon, where the Sun stands overhead. The game draws in screen (gamma) values, in which half
            // the light is not half the number, so the sum is done in light and turned back. amb = the glow the game gives every night side.
            double glow = Math.Pow(amb, Gamma), noon = Math.Pow(amb + lamp * day, Gamma) - glow;
            double mir = Math.Pow(glow + noon * night / 2, 1 / Gamma) - amb;
            mir = Math.Min(mir, lamp * 0.8 * MaxDay.Value);

            Set(b, b.a, amb, lamp, (float)day, (float)mir);
            Set(b, b.b, amb, lamp, (float)day, (float)mir);
            if (all > 0 || shades > 0)
            {
                string line = "sunlight " + F(s) + " of Earth's, cannons and far mirrors +" + F(cannons * 100) + "%, mirrors +" + F(mirrors * 100) + "%, shades -" + F(shades * 100) + "%: day side x" + F(Math.Round(day, 2)) + ", night side gets " + F(Math.Round(night * 100, 1)) + "% of the day side's light, drawn " + F(Math.Round(mir, 3));
                if (line != b.logged) { b.logged = line; Log.LogInfo("Planet light " + o.ObjectName + ": " + line); }
            }
        }

        // Mirrors (share of the body's sunlight) that bring the night side to 75% of the day side: same number as Realistic Climate's swing.
        const double EvenShare = 0.75;
        const double Gamma = 2.2;   // screen value ^ this = light

        static double Good(double v) { return double.IsNaN(v) || double.IsInfinity(v) || v < 0 ? 0 : v; }

        // Light that lands on the day side: solar cannons, and mirrors in another planet's system, which shine from about the Sun's side. Same rule as
        // Realistic Climate's swing.
        static double DayShare(ObjectInfo o)
        {
            double sum = 0;
            foreach (var id in o.SpaceMirrorsAndShadesTargetingThisObject.ToArray()) // a copy: the game drops a target that no longer counts while we ask
            {
                var f = (object)id != null ? id.Object as SpaceMirrorOrShadeFacility : null;
                if (f == null || f.facilityDescriptor == null) continue;
                if (!Plugin.IsCannon(f.facilityDescriptor))
                {
                    var at = f.ObjectInfoData != null ? f.ObjectInfoData.ObjectInfo : null;
                    if (f.facilityDescriptor.specialAbilityParameter < 0 || at == null || Physics.Root(at) == Physics.Root(o)) continue; // shade, or a mirror at home
                }
                sum += Good(f.GetFinalStrengthForObject(o) ?? 0);
            }
            return sum;
        }

        // Adds the layer behind the planet's own material; other mods and the game swap materials, so this is checked every time.
        static bool Attach(Layer l, Renderer r)
        {
            if (r == null) { l.rend = null; return false; }
            var mats = r.sharedMaterials;
            if (l.mat != null && l.rend == r && mats.Length == 2 && mats[1] == l.mat && mats[0] == l.planet) return true;
            if (l.skipped && l.rend == r && mats.Length > 0 && mats[0] == l.planet) return false;
            // copies of our layer (a model copied from another body) are not ours to keep
            var own = mats.Where(x => x != null && x.shader != shader).ToArray();
            if (own.Length != 1) { l.rend = r; l.skipped = true; l.planet = mats.Length > 0 ? mats[0] : null; return false; }
            var p = own[0];
            if (p.shader == null || p.shader.name != "PlanetShader" || p.IsKeywordEnabled("_DISPLACEMENTTYPE_HEIGHTMAP"))
            {
                // Mimas moves its surface in the shader, so a layer on the plain sphere would not sit on it
                l.rend = r; l.skipped = true; l.planet = p; return false;
            }
            if (l.mat == null)
            {
                l.mat = new Material(shader) { name = "PlanetLight" };
                if (added++ == 0) Log.LogInfo("Planet light: first layer added to " + r.name);
            }
            if (l.planet != p) Undim(l.planet);
            l.rend = r; l.planet = p; l.skipped = false;
            l.mat.SetFloat(CityMode, p.IsKeywordEnabled("_LIGHTSMODE_COLONIZE") ? 1 : p.IsKeywordEnabled("_LIGHTSMODE_PREDEFINED") ? 2 : 0);
            l.mat.SetTexture(Pre, p.GetTexture(Pre)); l.mat.SetTextureScale(Pre, p.GetTextureScale(Pre)); l.mat.SetTextureOffset(Pre, p.GetTextureOffset(Pre));
            l.mat.SetTexture(Col, p.GetTexture(Col)); l.mat.SetTexture(Dis, p.GetTexture(Dis));
            l.mat.SetVector(DisT, p.GetVector(DisT)); l.mat.SetTexture(Cl, p.GetTexture(Cl));
            r.sharedMaterials = new[] { p, l.mat };
            return true;
        }

        // The axis this body's model turns around, as the game's RotateObject does it (Tilted Worlds tips that object, so its tilt counts).
        // A body that does not turn: straight up from the map.
        static Vector3 SpinAxis(Renderer r)
        {
            var spin = r != null ? r.GetComponentInParent<PlanetsScripts.RotateObject>() : null;
            Vector3 a = spin != null ? spin.transform.rotation * spin.directionRotation : Vector3.forward;
            return a.sqrMagnitude > 1e-6f ? a.normalized : Vector3.forward;
        }

        static void Set(Body b, Layer l, float amb, float lamp, float day, float mirror)
        {
            if (l.mat == null || l.planet == null || l.skipped) return;
            l.mat.SetFloat(Amb, amb); l.mat.SetFloat(SunLight, lamp); l.mat.SetFloat(Day, day); l.mat.SetFloat(Mirror, mirror);
            l.mat.SetFloat(ReachCos, Mathf.Sin(MirrorReach.Value * Mathf.Deg2Rad));
            bool behind = MirrorStationKeeping.MirrorBehind.On;
            Vector3 axis = behind ? SpinAxis(l.rend) : Vector3.forward;
            // half the night's width, then a dusk of 72 minutes (18 degrees) on each side; -1, -0.5 = no sliver at all
            float half = NightHours.Value * 7.5f * Mathf.Deg2Rad;
            l.mat.SetVector(NightAxis, new Vector4(axis.x, axis.y, axis.z, behind ? 1 : 0));
            l.mat.SetVector(NightWidth, NightHours.Value > 0 ? new Vector4(half, half + 18f * Mathf.Deg2Rad) : new Vector4(-1f, -0.5f));
            l.mat.SetFloat(Fac, l.planet.GetFloat(Fac)); l.mat.SetFloat(RimP, l.planet.GetFloat(RimP)); l.mat.SetColor(RimC, l.planet.GetColor(RimC));
            l.mat.SetFloat(ClI, l.planet.GetFloat(ClI)); l.mat.SetFloat(ClR, l.planet.GetFloat(ClR)); l.mat.SetVector(ClC, l.planet.GetVector(ClC));

            // city lights: ours where mirrors shine, so they can fade in their light; the game's everywhere else
            Vector4 c = l.planet.GetVector(LCol);
            if (c.x + c.y + c.z > 0) b.lights = c;
            bool own = mirror > 0 && b.lights.x + b.lights.y + b.lights.z > 0 && l.mat.GetFloat(CityMode) > 0;
            if (own) { if (!dimmed.ContainsKey(l.planet)) dimmed[l.planet] = b.lights; l.planet.SetVector(LCol, Vector4.zero); }
            else Undim(l.planet);
            l.mat.SetVector(LCol, own ? new Vector4(b.lights.x, b.lights.y, b.lights.z, 1) : Vector4.zero);
        }
    }
}
