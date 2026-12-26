// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Mirrors behind the body (part of Realistic Mirrors and Shades since 1.14.0). Display only: heating and the day/night swing do not
// look at where a mirror is drawn.
// A real mirror that lights the night side floats behind the planet, where the planet's pull and the push of the sunlight cancel out
// (a statite, as in Zubrin and McKay's idea for Mars). Straight behind is the planet's shadow, so the mirrors form a ring round the
// Sun-planet line. For a flat mirror of FoilKgM2: distance = sqrt(G M x foil / (2 x light pressure)).
// That is 16 radii at Mercury and 62 at Mars, too far to see together with the planet. The game draws its own moons closer than they
// are too, each by a hand-picked amount; a curve through 11 of them is drawn = 2.51 x real^0.145 (in radii).
// 1.15.0: half of that (Closer), which looks better, and the rings form a dome round the planet: outer rings sit nearer to it.
// A moon has no such point: its planet pulls harder that far out. There, and where the point lies outside the body's own reach
// (Hill sphere), the distance is NoBalanceRadii.
// If one of the game's own moons would pass through the ring, the ring takes the nearest distance that is clear of all of them.
// Captured moons make room themselves (Captured Moons keeps them outside the mirrors).
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using Data;
using Game.Info;

namespace MirrorStationKeeping
{
    static class MirrorBehind
    {
        static ConfigEntry<bool> behind;
        static ConfigEntry<float> fixedRadii, dome;
        const double FoilKgM2 = 0.004, PressureAt1Au = 4.54e-6, G = 6.674e-11, AuM = 1.495978707e11;
        const double Closer = 0.5, NoBalanceRadii = 1.5, Farthest = 9, Margin = 0.1, DomeRadius = 1.4, LastRing = 0.5;

        internal static bool On { get { return behind != null && behind.Value && Plugin.MirrorRing.Value && Plugin.Mirrors.Value; } }

        internal static void Bind(ConfigFile c)
        {
            behind = c.Bind("Orbit", "MirrorsBehind", true,
                "Mirrors float in a ring behind their planet or moon, on the side away from the Sun, and light its night side. Off = a ring on the day/night line, as before 1.14.0. Display only.");
            fixedRadii = c.Bind("Orbit", "MirrorsBehindRadii", 0f, new ConfigDescription(
                "How far behind, in body radii. 0 = automatic: the point where gravity and sunlight balance, drawn much closer "
                + "(Mercury 1.8, Venus 2.2, Earth and Mars 2.3; moons 1.5). Moves a little where one of the game's own moons would pass through the mirrors.", new AcceptableValueRange<float>(0f, 9f)));
            dome = c.Bind("Orbit", "MirrorDome", 1f, new ConfigDescription(
                "Mirror rings behind a body form a dome: each ring farther out sits closer to the body. 0 = all rings side by side, 1 = a gentle dome, 2 = twice as deep.", new AcceptableValueRange<float>(0f, 2f)));
        }

        // How much closer to the body a ring of radius r sits than the innermost ring (all in body radii): a cap of a sphere somewhat wider than the
        // outermost ring.
        internal static double Rise(double r, double inner, double outer)
        {
            double s = DomeRadius * outer * DomeRadius * outer;
            return dome.Value * (Math.Sqrt(Math.Max(0, s - inner * inner)) - Math.Sqrt(Math.Max(0, s - r * r)));
        }

        // Nearest the innermost ring may come, so that the outermost one stays behind the body.
        static double Nearest(double inner, double outer) { return LastRing + Rise(outer, inner, outer); }

        class Place { public double radii, inner, outer, width; public float at = -99f; public string log; }
        static readonly Dictionary<ObjectInfo, Place> places = new Dictionary<ObjectInfo, Place>();

        // How far behind the body's centre the ring floats, in body radii. inner, outer = radius of the first and last ring, width = one mirror.
        internal static double Radii(ObjectInfo o, float visR, double inner, double outer, double width)
        {
            if (o == null) return NoBalanceRadii;
            Place p;
            if (!places.TryGetValue(o, out p)) places[o] = p = new Place();
            if (Time.unscaledTime - p.at < 2f && p.inner == inner && p.outer == outer && p.width == width) return p.radii;
            p.at = Time.unscaledTime; p.inner = inner; p.outer = outer; p.width = width;
            double real; string moved = "";
            double want = Wanted(o, out real);
            want = Math.Max(want, Math.Max(outer * 0.6, Nearest(inner, outer)));   // tiny bodies, whose rings are wider than they are
            p.radii = ClearOfMoons(o, visR, want, inner, outer, width * 0.5 + Margin, ref moved);
            string log = string.Format("Mirrors behind {0}: {1:0.0} radii back, outermost ring {6:0.0}, rings {2:0.00} to {3:0.00} radii wide ({4}){5}", o.ObjectName, p.radii, inner, outer,
                fixedRadii.Value > 0f ? "set by hand" : real > 0 ? "gravity and sunlight balance at " + real.ToString("0") + " radii" : "no balance point", moved, p.radii - Rise(outer, inner, outer));
            if (log != p.log) { p.log = log; Plugin.Log.LogInfo(log); }
            return p.radii;
        }

        static double Wanted(ObjectInfo o, out double real)
        {
            real = Balance(o);
            if (fixedRadii.Value > 0f) return fixedRadii.Value;
            return real > 0 ? Closer * 2.51 * Math.Pow(real, 0.145) : NoBalanceRadii;
        }

        // Where gravity and sunlight balance, in body radii; 0 = nowhere.
        static double Balance(ObjectInfo o)
        {
            var sun = MonoBehaviourSingleton<Manager.ObjectInfoManager>.Instance.mainObjectInfoSun;
            if (sun == null || (o.parentObjectInfo != null && o.parentObjectInfo != sun)) return 0;
            double au = o.DistanceToSunInAU, r = o.Radius, mass = o.Mass, light = sun.StarType != null && sun.StarType.luminosity > 0 ? sun.StarType.luminosity : 1;
            if (!(au > 0 && r > 0 && mass > 0)) return 0;
            double d = au * Math.Sqrt(G * mass * FoilKgM2 / (2 * PressureAt1Au * light));
            double hill = sun.Mass > 0 ? au * AuM * Math.Pow(mass / (3 * sun.Mass), 1 / 3.0) : double.MaxValue;
            return d < hill && d > r ? d / r : 0;
        }

        // Moons are drawn at a fixed distance from the body, so each blocks a shell; the ring needs a gap between them.
        static double ClearOfMoons(ObjectInfo o, float visR, double want, double inner, double outer, double half, ref string moved)
        {
            var shells = new List<Vector2>(); var names = new List<string>();
            if (o.mounsObjectInfo != null)
                foreach (var m in o.mounsObjectInfo)
                {
                    if (m == null || m.objectTypes != EObjectTypes.Moons || m.IsInGameDestroy) continue;
                    float reach = MoonRadius(m);
                    if (m.mounsObjectInfo != null)   // what was captured around the moon
                        foreach (var c in m.mounsObjectInfo)
                            if (c != null && c.objectTypes != EObjectTypes.Orbit && c.viewRener != null)
                                reach = Mathf.Max(reach, Vector3.Distance(c.transform.position, m.transform.position) + MoonRadius(c));
                    float d = Vector3.Distance(m.transform.position, o.transform.position);
                    shells.Add(new Vector2((d - reach) / visR, (d + reach) / visR)); names.Add(m.ObjectName);
                }
            int hit = Hit(shells, want, inner, outer, half);
            if (hit < 0) return want;
            for (double step = 0.05; step < Farthest; step += 0.05)
                foreach (double z in new[] { want + step, want - step })
                    if (z >= Nearest(inner, outer) && z <= Farthest && Hit(shells, z, inner, outer, half) < 0)
                    {
                        moved = string.Format("; moved from {0:0.0} radii to stay clear of {1}", want, names[hit]);
                        return z;
                    }
            moved = "; no gap between the moons, " + names[hit] + " passes through";
            return want;
        }

        static int Hit(List<Vector2> shells, double z, double inner, double outer, double half)
        {
            double last = z - Rise(outer, inner, outer), di = Math.Sqrt(z * z + inner * inner), dl = Math.Sqrt(last * last + outer * outer);
            double a = Math.Min(di, dl) - half, b = Math.Max(di, dl) + half;   // rings between the two are drawn between these distances
            for (int i = 0; i < shells.Count; i++) if (shells[i].y > a && shells[i].x < b) return i;
            return -1;
        }

        static float MoonRadius(ObjectInfo m)
        {
            var mf = m.viewRener != null ? m.viewRener.GetComponent<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null) return 0f;
            var e = mf.sharedMesh.bounds.extents; var s = m.viewRener.transform.lossyScale;
            return Mathf.Max(Mathf.Abs(e.x * s.x), Mathf.Max(Mathf.Abs(e.y * s.y), Mathf.Abs(e.z * s.z)));
        }
    }
}
