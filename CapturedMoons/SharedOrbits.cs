// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Captured Moons 1.7.0: everything captured around one body circles it in one plane, one way round, each on an orbit of its own.
// The game steers a captured rock with the low orbit of the body it circles (FakeObjectRotateAsRealObject::ChangePosition), at a random
// distance and with its orbit turned by a random angle about the map's axis (SpaceraftCustom3dview::AsteroidOnOrbitSetRotation). The low orbit
// is tilted, so two rocks end up in crossing planes, seemingly running against each other. Rocks around a moon all shared one distance.
// This only decides where the model is drawn. The rock's NBody is gone after a capture and it uses its host's low orbit for every flight
// (ObjectInfo::CustomInitialization2), so travel times, fuel and routes do not change.
//   Plane and direction: those of the host's largest natural moon. No moons: the host's equator, going round the way the host itself goes
//     round its star (so at Venus, which turns backwards, captured moons still go the same way as everything else).
//     Around a moon: the plane and direction in which that moon goes round its planet.
//   Distance: in the order of capture (the game's own saved list), the first innermost, a new one always outside the earlier ones.
//     Clear of mirrors, shades, cannons, stations and natural moons; the gap grows with the drawn sizes.
//     1.9.0: and with their pull on each other. Two moons tug each other out of their orbits when they pass within a few of their (mutual) Hill
//     radii, a x ((m1 + m2) / 3M)^(1/3), so heavy neighbours, or a light host, mean wider gaps. Real masses, from size at DensityKgM3: the game
//     freezes a captured body's mass at a placeholder. Where the orbits would reach too far out, all gaps shrink alike, at most to the old ones.
//   Speed: farther out is slower (Kepler). Never faster than FastestOrbit, so high game speeds do not turn it into flicker.
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Data;
using Game;
using Game.Info;
using Game.VisualizationScripts;

namespace CapturedMoons
{
    static class SharedOrbits
    {
        class Lane
        {
            public ObjectInfo rock, host; public FakeObjectRotateAsRealObject fake;
            public float r, target, angle, size; public int seen; public Track track;
        }
        class Track { public Vector3 axis, u, v; public double period; public float r0; public string log; }

        static readonly Dictionary<FakeObjectRotateAsRealObject, Lane> lanes = new Dictionary<FakeObjectRotateAsRealObject, Lane>();
        static readonly Dictionary<ObjectInfo, Track> tracks = new Dictionary<ObjectInfo, Track>();
        // gap between neighbours: at least this many mutual Hill radii, this share of the inner orbit, and this many times the two drawn radii
        const float HillGap = 3.5f, ShareGap = 0.22f, SizeGap = 2.25f, FarthestRadii = 8f;   // 3.5: just enough for two moons to stay apart for good (2 x root 3)
        const double DensityKgM3 = 1900;
        static bool on; static float firstRadii, fastest, spacing, nextPlan; static int errs, round;
        static DateTime last;

        internal static void Setup(Harmony h, ConfigFile cfg)
        {
            bool want = cfg.Bind("Orbits", "SharedPlane", true, "Everything captured around one planet or moon circles it in one plane and one direction, each on its own orbit, newest outermost. Only changes how it is drawn. Off = the game's random orbits.").Value;
            firstRadii = Mathf.Clamp(cfg.Bind("Orbits", "FirstOrbitRadii", 3f, "Distance of the innermost captured body from a planet, in the planet's drawn radii. Moves out by itself when mirrors, shades or cannons reach that far.").Value, 1.7f, 20f);
            fastest = Mathf.Max(1f, cfg.Bind("Orbits", "FastestOrbit", 8f, "Shortest time in real seconds the innermost captured body takes for one orbit, however fast the game runs.").Value);
            spacing = Mathf.Clamp(cfg.Bind("Orbits", "Spacing", 1f, "How far apart captured bodies circle. 1 = far enough that they would not pull each other out of their orbits, 0 = close together as before 1.9.0, 2 = twice the extra room.").Value, 0f, 3f);
            if (!want) return;
            try
            {
                h.Patch(AccessTools.Method(typeof(FakeObjectRotateAsRealObject), "ChangePosition"), prefix: new HarmonyMethod(typeof(SharedOrbits), nameof(Pre)));
                on = true;
                Plugin.Log.LogInfo("Captured Moons: captured bodies share one plane and direction per host");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Captured Moons: shared orbits hook failed (game updated?): " + e.Message); }
        }

        internal static bool Handles(ObjectInfo a) { return on && lanes.Values.Any(l => l.rock == a); }
        internal static void Soon() { nextPlan = 0f; }

        static bool Pre(FakeObjectRotateAsRealObject __instance)
        {
            Lane l;
            if (lanes.Count == 0 || !lanes.TryGetValue(__instance, out l)) return true;
            if (l.rock == null || l.host == null || l.rock.parentObjectInfo != l.host) return true;
            Place(l);
            return false;
        }

        static void Place(Lane l)
        {
            float a = l.angle;
            l.fake.transform.position = l.host.transform.position + (l.track.u * Mathf.Cos(a) + l.track.v * Mathf.Sin(a)) * l.r;
        }

        // Every frame, after the game has moved its planets and moons.
        internal static void Tick(IEnumerable<ObjectInfo> captives)
        {
            if (!on) return;
            try
            {
                if (Manager.LoadSaveManager.OnExtractAllFromSaveData) return;
                if (Time.realtimeSinceStartup >= nextPlan) { nextPlan = Time.realtimeSinceStartup + 2f; Plan(captives); }
                if (lanes.Count == 0) return;
                var tc = MonoBehaviourSingleton<Manager.TimeController>.Instance;
                if (tc == null) return;
                var now = tc.CurrentTime;
                double dt = (now - last).TotalSeconds; last = now;
                if (dt < 0 || dt > 3e6) dt = 0;   // another save
                float real = Time.unscaledDeltaTime;
                foreach (var l in lanes.Values)
                {
                    if (l.rock == null || l.host == null || l.fake == null || !l.fake.isActiveAndEnabled || l.rock.parentObjectInfo != l.host) continue;
                    var t = l.track;
                    if (t.period > 0)
                    {
                        double step = Math.Min(dt, real * t.period / fastest) / t.period;   // turns of the innermost orbit
                        l.angle = Mathf.Repeat(l.angle + (float)(step * 2 * Math.PI * Math.Pow(t.r0 / l.target, 1.5)), 2f * Mathf.PI);
                    }
                    l.r = Mathf.Abs(l.target - l.r) < 1e-4f * l.target ? l.target : Mathf.Lerp(l.r, l.target, 1f - Mathf.Exp(-real));
                    Place(l);
                }
            }
            catch (Exception e) { if (errs++ < 5) Plugin.Log.LogWarning("Captured Moons: shared orbits skipped: " + e); }
        }

        static bool CanHost(ObjectInfo h)
        {
            if (h == null || h.gameObject == null) return false;
            switch (h.objectTypes)
            {
                case EObjectTypes.Planet: case EObjectTypes.Moons: case EObjectTypes.DwarfPlanet: case EObjectTypes.Protoplanet: case EObjectTypes.Asteroid: case EObjectTypes.Comet: return true;
                default: return false;
            }
        }

        static void Plan(IEnumerable<ObjectInfo> captives)
        {
            round++;
            var order = BeltSlots.CaptureOrder();
            var groups = captives.Where(a => a != null && !Plugin.Gone(a) && CanHost(a.parentObjectInfo) && a.GetComponent<FakeObjectRotateAsRealObject>() != null)
                .GroupBy(a => a.parentObjectInfo).OrderBy(g => g.Key.objectTypes == EObjectTypes.Moons ? 0 : 1).ToList();   // moons first: a planet's orbits keep clear of what circles its moons
            foreach (var g in groups)
            {
                try { PlanHost(g.Key, g.OrderBy(a => { int i; return order.TryGetValue(a.id, out i) ? i : -1; }).ThenBy(a => a.id).ToList()); }
                catch (Exception e) { if (errs++ < 5) Plugin.Log.LogWarning("Captured Moons: orbits around " + g.Key.ObjectName + " skipped: " + e); }
            }
            foreach (var k in lanes.Where(kv => kv.Value.seen != round).Select(kv => kv.Key).ToList()) lanes.Remove(k);
            foreach (var k in tracks.Keys.Where(k => k == null).ToList()) tracks.Remove(k);
        }

        static void PlanHost(ObjectInfo host, List<ObjectInfo> rocks)
        {
            float hostR = Plugin.ModelRadius(host.viewRener);
            if (hostR <= 0f) hostR = Plugin.DrawnRadius(host, null);
            if (hostR <= 0f) return;   // not drawn yet
            bool moon = host.objectTypes == EObjectTypes.Moons && host.parentObjectInfo != null;
            Track t;
            if (!tracks.TryGetValue(host, out t)) tracks[host] = t = new Track();
            string how;
            var axis = Axis(host, moon, out how);
            if (t.u == Vector3.zero || Vector3.Angle(axis, t.axis) > 0.01f)
            {
                t.axis = axis;
                t.u = Vector3.ProjectOnPlane(Mathf.Abs(axis.x) < 0.9f ? Vector3.right : Vector3.up, axis).normalized;
                t.v = Vector3.Cross(axis, t.u);
            }

            float first;
            if (moon) first = Mathf.Min(hostR * Plugin.orbitRadii, Vector3.Distance(host.transform.position, host.parentObjectInfo.transform.position) * 0.08f);
            else first = hostR * firstRadii;
            // Luna is drawn so large that 8% of its distance is inside it: never closer than two radii
            float clear = Mathf.Max(hostR * 2f, Built(host, hostR) * 1.1f);
            bool pushed = clear > first;
            if (pushed) first = Mathf.Ceil(clear / (hostR * 0.25f) - 0.01f) * hostR * 0.25f;   // in steps, so it does not creep

            // distance and half width of everything else that circles this body
            var taken = new List<Vector2>();
            foreach (var c in host.mounsObjectInfo)
            {
                if (c == null || Plugin.Gone(c) || rocks.Contains(c) || Plugin.IsPlainOrbit(c) || Plugin.Captured(c)) continue;
                float half = Plugin.ModelRadius(c.viewRener);
                foreach (var l in lanes.Values) if (l.host == c && l.seen == round) half = Mathf.Max(half, l.target + l.size);
                taken.Add(new Vector2(Vector3.Distance(c.transform.position, host.transform.position), half));
            }

            var sizes = rocks.Select(a => { float x = Plugin.ModelRadius(a.viewRener); return x > 0f ? x : hostR * 0.05f; }).ToArray();
            float start = moon && !pushed ? first : first + sizes[0], limit = Limit(host, moon, hostR), wide = spacing;
            var orbits = Orbits(host, rocks, sizes, taken, start, first, wide);
            while (wide > 0f && orbits[orbits.Length - 1] > limit)
            {
                wide = Mathf.Max(0f, wide - 0.1f);
                orbits = Orbits(host, rocks, sizes, taken, start, first, wide);
            }

            var text = new List<string>();
            for (int n = 0; n < rocks.Count; n++)
            {
                var a = rocks[n]; float r = orbits[n];
                var fake = a.GetComponent<FakeObjectRotateAsRealObject>();
                Lane l;
                if (!lanes.TryGetValue(fake, out l) || l.host != host)
                    lanes[fake] = l = new Lane { rock = a, host = host, fake = fake, r = r, angle = Mathf.Repeat(n * 2.39996f, 2f * Mathf.PI) };   // golden angle: spread out
                l.track = t; l.target = r; l.size = sizes[n]; l.seen = round;
                if (n == 0) { t.r0 = r; t.period = Period(host, moon, r / hostR); }
                text.Add(string.Format("{0} {1:0.00}", a.ObjectName, r / hostR));
            }
            string log = string.Format("Shared orbits at {0}: {1}; plane from {2}; innermost {3:0.0} h per orbit{4}", host.ObjectName, string.Join(", ", text.ToArray()) + " radii", how, t.period / 3600.0, wide < spacing ? "; closer together to fit" : "");
            if (log != t.log) { t.log = log; Plugin.Log.LogInfo(log); }
        }

        // Drawn distance of every captured body, innermost first. wide = 0: only what keeps the models apart, 1: room for their pull on each other.
        static float[] Orbits(ObjectInfo host, List<ObjectInfo> rocks, float[] sizes, List<Vector2> taken, float start, float first, float wide)
        {
            var at = new float[rocks.Count];
            for (int n = 0; n < at.Length; n++)
            {
                float r = start, size = sizes[n];
                if (n > 0)
                {
                    float inner = at[n - 1], both = sizes[n - 1] + size, tight = Mathf.Max(first * 0.15f, 1.5f * both);
                    float roomy = Mathf.Max(Mathf.Max(inner * ShareGap, SizeGap * both), PullGap(host, rocks[n - 1], rocks[n], inner));
                    r = inner + tight + Mathf.Max(0f, roomy - tight) * wide;
                }
                for (int guard = 0; guard < 200; guard++)
                {
                    float to = 0f;
                    foreach (var o in taken) { float need = o.y + size + first * (0.08f + 0.06f * wide); if (Mathf.Abs(r - o.x) < need) to = Mathf.Max(to, o.x + need * 1.001f); }
                    if (to <= r) break;
                    r = to;
                }
                at[n] = r;
            }
            return at;
        }

        // Gap at which two neighbours are HillGap mutual Hill radii apart, for the inner one at distance inner.
        static float PullGap(ObjectInfo host, ObjectInfo a, ObjectInfo b, float inner)
        {
            double M = host.Mass, x = HillGap / 2 * Math.Pow((RealMass(a) + RealMass(b)) / (3 * M), 1 / 3.0);
            if (!(M > 0) || !(x > 0)) return 0f;
            x = Math.Min(x, 0.5);   // bodies nearly as heavy as their host
            return (float)(inner * 2 * x / (1 - x));
        }

        static double RealMass(ObjectInfo o) { double r = o.RadiusKM * 1000.0; return r > 0 ? 4.18879 * r * r * r * DensityKgM3 : 0; }

        // How far out the last one may circle: FarthestRadii, and around a moon not near its planet or the planet's other moons.
        static float Limit(ObjectInfo host, bool moon, float hostR)
        {
            float far = hostR * FarthestRadii;
            if (!moon) return far;
            var planet = host.parentObjectInfo; Vector3 c = planet.transform.position;
            float d = Vector3.Distance(host.transform.position, c);
            far = Mathf.Min(far, d * 0.25f);
            foreach (var m in planet.mounsObjectInfo)
                if (m != null && m != host && m.objectTypes == EObjectTypes.Moons && !Plugin.Gone(m)) far = Mathf.Min(far, Mathf.Abs(Vector3.Distance(m.transform.position, c) - d) * 0.45f);
            return far;
        }

        static readonly AccessTools.FieldRef<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>> fDrawn =
            AccessTools.FieldRefAccess<ObjectInfo, Dictionary<Company, List<ObjectOnOrbit>>>("dictionaryObjectOnOrbit");

        // Farthest mirror, shade or cannon around this body (drawn units).
        static float Built(ObjectInfo host, float hostR)
        {
            float far = 0f;
            // 1.8.1: the game's own list of what is drawn in this body's orbit. At a planet those models do not hang under its ObjectInfo,
            // so the search below found them at moons only, and captured moons did not make room for a planet's mirrors.
            Dictionary<Company, List<ObjectOnOrbit>> drawn = fDrawn(host);
            if (drawn != null)
                foreach (var list in drawn.Values)
                    if (list != null)
                        foreach (var m in list)
                        {
                            if (m == null || !m.gameObject.activeInHierarchy) continue;
                            float d = Vector3.Distance(m.transform.position, host.transform.position);
                            if (d < hostR * 10f) far = Mathf.Max(far, d);
                        }
            var roots = new List<ObjectInfo> { host };
            roots.AddRange(host.mounsObjectInfo.Where(Plugin.IsPlainOrbit));
            foreach (var o in roots)
                foreach (var s in o.GetComponentsInChildren<SpawnPoinObjectOnOrbit>())
                {
                    if (s.Spawn == null || s.GetComponentInParent<ObjectInfo>() != o) continue;
                    float d = Vector3.Distance(s.Spawn.position, host.transform.position);
                    if (d < hostR * 10f) far = Mathf.Max(far, d);
                }
            return far;
        }

        // Which way a body goes round what it circles: r x v of its orbit.
        static bool OrbitAxis(ObjectInfo o, out Vector3 axis)
        {
            axis = Vector3.zero;
            var nb = o == null ? null : o.NBody;
            var ou = nb == null ? null : nb.GetComponent<OrbitUniversal>();
            if (ou == null) return false;
            var d = ou.GetAxis();
            axis = new Vector3((float)d.x, (float)d.y, (float)d.z);
            return axis.sqrMagnitude > 0.5f && axis.sqrMagnitude < 2f;   // also false for NaN
        }

        static Vector3 Axis(ObjectInfo host, bool moon, out string how)
        {
            Vector3 own, a;
            bool hasOwn = OrbitAxis(host, out own);
            if (moon && hasOwn) { how = "its own orbit"; return own.normalized; }
            foreach (var m in host.mounsObjectInfo.Where(m => m != null && m.objectTypes == EObjectTypes.Moons).OrderByDescending(m => m.RadiusKM).ThenBy(m => m.id))
                if (OrbitAxis(m, out a)) { how = m.ObjectName; return a.normalized; }
            foreach (var s in host.GetComponentsInChildren<PlanetsScripts.RotateObject>())
            {
                if (s.GetComponentInParent<ObjectInfo>() != host || s.directionRotation == Vector3.zero) continue;
                a = s.transform.TransformDirection(s.directionRotation).normalized * (s.planetSpeedRotation < 0f ? -1f : 1f);
                bool flip = hasOwn && Vector3.Dot(a, own) < 0f;
                how = "its equator" + (flip ? ", against its backward spin" : "");
                return flip ? -a : a;
            }
            how = hasOwn ? "its path round the star" : "the map";
            return hasOwn ? own.normalized : Vector3.forward;
        }

        // Seconds of game time for the innermost orbit.
        static double Period(ObjectInfo host, bool moon, double radii)
        {
            double p = 0;
            if (moon)
            {
                if (Plugin.orbitSpeed <= 0f) return 0;
                var ou = host.NBody == null ? null : host.NBody.GetComponent<OrbitUniversal>();
                if (ou != null) p = ou.GetPeriod() * GravityScaler.game_sec_per_phys_sec / Plugin.orbitSpeed;
            }
            if (!(p > 0) || double.IsInfinity(p))
            {
                double gm = 6.674e-11 * host.Mass, r = radii * host.RadiusKM * 1000.0;
                p = gm > 0 ? 2 * Math.PI * Math.Sqrt(r * r * r / gm) : 0;
            }
            return p > 0 && !double.IsInfinity(p) ? Math.Max(3600.0, Math.Min(p, 100 * 86400.0)) : 8 * 3600.0;
        }
    }
}
