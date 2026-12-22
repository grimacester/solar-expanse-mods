// Move watch (part of Realistic Mirrors and Shades since 1.6.4)
// The shade, mirror and cannon models sometimes jump or blink, and it is not known what sets it off. This compares each model's
// place with where it was the frame before, in a frame that turns with the Sun line and the ring, so the normal orbit does not
// count. When models jump, change size or switch off it writes one line: how many and how far, which input changed (number of
// models, the body's measured size), the clock time and game date, the game speed, the open window, map layers, camera target
// and zoom, what the mouse was over, and what changed on screen in the 5 seconds before. Display and layout are not touched.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;

namespace MirrorStationKeeping
{
    static class MoveWatch
    {
        internal class Array
        {
            internal string name;
            internal readonly Dictionary<int, Model> models = new Dictionary<int, Model>();
            internal int count; internal string measured = "";
            // collected until the next line
            internal int moved, resized, off, on, hiddenParts, shownParts, turned; internal float far, scaleBy, turnedBy; internal string why = ""; internal float writeAt, quietUntil; internal float lastPhase = float.NaN; internal int phaseFrame;
            internal string context;
        }
        internal class Model { internal GameObject go; internal Vector3 at; internal float scale; internal bool active = true, drawn = true; internal Renderer[] parts; }

        static readonly List<Array> arrays = new List<Array>();
        internal static Array New(string name) { var a = new Array { name = name }; arrays.Add(a); return a; }
        static int lines; const int MaxLines = 1500;
        static bool failed;

        const float JumpRadii = 0.06f;      // moved more than this many body radii in one frame beyond the normal orbit
        const float TurnDegrees = 12f;      // the whole ring turned more than this in one frame (a long frame)

        // Called for every model right after it was placed. radial = model minus body centre, world units.
        internal static void Seen(Array a, int id, GameObject go, Vector3 radial, Vector3 toSun, Vector3 inPlane, float phase, float bodyR, float scale, int count, string measured)
        {
            if (failed) return;
            try
            {
                if (bodyR <= 0f) return;
                if (a.count != count) { if (a.count > 0) Why(a, "models " + a.count + " -> " + count); a.count = count; }
                if (a.measured != measured) { if (a.measured.Length > 0) Why(a, "body size " + a.measured + " -> " + measured); a.measured = measured; }
                if (a.phaseFrame != Time.frameCount)
                {
                    if (a.phaseFrame == Time.frameCount - 1 && !float.IsNaN(a.lastPhase))
                    {
                        float d = Mathf.Abs(Mathf.DeltaAngle(a.lastPhase * Mathf.Rad2Deg, phase * Mathf.Rad2Deg));
                        if (d > TurnDegrees) { a.turned++; a.turnedBy = Mathf.Max(a.turnedBy, d); Mark(a); }
                    }
                    a.lastPhase = phase; a.phaseFrame = Time.frameCount;
                }
                // Coordinates that stand still while the ring orbits and the body moves round the Sun.
                Vector3 r2 = Vector3.Cross(toSun, inPlane).normalized;
                float x = Vector3.Dot(radial, inPlane), y = Vector3.Dot(radial, r2), z = Vector3.Dot(radial, toSun);
                float c = Mathf.Cos(phase), s = Mathf.Sin(phase);
                var at = new Vector3(x * c + y * s, y * c - x * s, z) / bodyR;
                Model m;
                if (!a.models.TryGetValue(id, out m)) { a.models[id] = new Model { go = go, at = at, scale = scale }; return; }   // new model: its place is no jump
                float moved = (at - m.at).magnitude;
                if (moved > JumpRadii) { a.moved++; a.far = Mathf.Max(a.far, moved); Mark(a); }
                if (m.scale > 0f && Mathf.Abs(scale / m.scale - 1f) > 0.03f) { a.resized++; a.scaleBy = scale / m.scale; Mark(a); }
                m.at = at; m.scale = scale;
            }
            catch (Exception e) { Fail(e); }
        }

        static void Why(Array a, string what) { if (a.why.Length < 300 && a.why.IndexOf(what, StringComparison.Ordinal) < 0) a.why += (a.why.Length > 0 ? "; " : "") + what; }

        // The first event of a line fixes the moment; the line is written half a second later with everything in between.
        static void Mark(Array a)
        {
            if (a.context != null) return;
            a.context = Context();
            a.writeAt = Mathf.Max(Time.unscaledTime + 0.5f, a.quietUntil);
        }

        static float screenAt, partsAt;
        // Every frame: models switched off or on, mesh parts hidden or shown (checked 5 times a second), and the lines that are due.
        internal static void Tick()
        {
            if (failed || Plugin.LogMoves == null || !Plugin.LogMoves.Value) return;
            try
            {
                if (Time.unscaledTime >= screenAt) { screenAt = Time.unscaledTime + 0.2f; WatchScreen(); }
                bool checkParts = Time.unscaledTime >= partsAt;
                if (checkParts) partsAt = Time.unscaledTime + 0.2f;
                foreach (var a in arrays)
                {
                    List<int> gone = null;
                    foreach (var kv in a.models)
                    {
                        var m = kv.Value;
                        if (m.go == null) { (gone = gone ?? new List<int>()).Add(kv.Key); continue; }
                        bool active = m.go.activeInHierarchy;
                        if (active != m.active) { m.active = active; if (active) a.on++; else a.off++; Mark(a); }
                        if (!checkParts || !active) continue;
                        if (m.parts == null) m.parts = m.go.GetComponentsInChildren<Renderer>(true);
                        bool drawn = false;
                        foreach (var r in m.parts) if (r != null && r.enabled && r.gameObject.activeInHierarchy) { drawn = true; break; }
                        if (drawn != m.drawn) { m.drawn = drawn; if (drawn) a.shownParts++; else a.hiddenParts++; Mark(a); }
                    }
                    if (gone != null) { foreach (var id in gone) a.models.Remove(id); Why(a, gone.Count + " models deleted"); }
                    if (a.context != null && Time.unscaledTime >= a.writeAt) Write(a);
                }
            }
            catch (Exception e) { Fail(e); }
        }

        static void Write(Array a)
        {
            var sb = new StringBuilder("Model move, " + a.name + " (" + a.count + " models):");
            if (a.moved > 0) sb.AppendFormat(CultureInfo.InvariantCulture, " {0} jumps, farthest {1:0.00} body radii;", a.moved, a.far);
            if (a.resized > 0) sb.AppendFormat(CultureInfo.InvariantCulture, " {0} size changes, last x{1:0.00};", a.resized, a.scaleBy);
            if (a.turned > 0) sb.AppendFormat(CultureInfo.InvariantCulture, " ring turned {0:0} degrees in one frame;", a.turnedBy);
            if (a.off > 0) sb.Append(" " + a.off + " switched off;");
            if (a.on > 0) sb.Append(" " + a.on + " switched on;");
            if (a.hiddenParts > 0) sb.Append(" " + a.hiddenParts + " stopped drawing;");
            if (a.shownParts > 0) sb.Append(" " + a.shownParts + " drawing again;");
            sb.Append(" changed: " + (a.why.Length > 0 ? a.why : "no layout input") + " | " + a.context);
            a.moved = a.resized = a.off = a.on = a.hiddenParts = a.shownParts = a.turned = 0; a.far = a.turnedBy = 0f; a.why = ""; a.context = null;
            a.quietUntil = Time.unscaledTime + 1.5f;   // at most one line per array every ~2 s
            if (lines++ < MaxLines) Plugin.Log.LogInfo(sb.ToString());
            else if (lines == MaxLines + 1) Plugin.Log.LogInfo("Model move: " + MaxLines + " lines written, no more this session");
        }

        // ---------- what was going on ----------
        static readonly Queue<KeyValuePair<float, string>> recent = new Queue<KeyValuePair<float, string>>();
        static readonly Dictionary<string, string> screen = new Dictionary<string, string>();

        static void Track(string what, string now)
        {
            string old;
            if (screen.TryGetValue(what, out old) && old == now) return;
            screen[what] = now;
            if (old != null) recent.Enqueue(new KeyValuePair<float, string>(Time.unscaledTime, what + " " + old + " -> " + now));
            while (recent.Count > 12) recent.Dequeue();
        }

        static void WatchScreen()
        {
            Track("window", Window()); Track("layers", Layers()); Track("speed", Speed()); Track("camera", Target()); Track("mouse", Mouse());
        }

        static string Window()
        {
            try { var ui = SerializedMonoBehaviourSingleton<Game.UI.UIManager>.Instance; if (ui == null) return "?"; var a = ui.Current; var b = ui.Current2; return (a != null ? a.GetType().Name : "none") + (b != null ? "+" + b.GetType().Name : ""); }
            catch { return "?"; }
        }
        static string Layers()
        {
            try { var l = SerializedMonoBehaviourSingleton<Manager.LabelsManager>.Instance; return l != null ? ((long)l.LayerLabel).ToString() : "?"; } catch { return "?"; }
        }
        static string Speed()
        {
            try { var t = MonoBehaviourSingleton<Manager.TimeController>.Instance; return t != null ? t.CurrentTimeScale.ToString("0", CultureInfo.InvariantCulture) : "?"; } catch { return "?"; }
        }
        static string Target()
        {
            try { var c = MonoBehaviourSingleton<CameraControl.MyCameraController>.Instance; if (c == null) return "?"; var o = c.TargetObjectInfo; return o != null ? o.ObjectName : c.Target != null ? c.Target.name : "none"; } catch { return "?"; }
        }
        static readonly List<RaycastResult> hits = new List<RaycastResult>();
        static string Mouse()
        {
            try
            {
                var es = EventSystem.current;
                if (es == null) return "?";
                hits.Clear();
                es.RaycastAll(new PointerEventData(es) { position = Input.mousePosition }, hits);
                if (hits.Count == 0 || hits[0].gameObject == null) return "map";
                var t = hits[0].gameObject.transform;
                return (t.parent != null ? t.parent.name + "/" : "") + t.name;
            }
            catch { return "?"; }
        }

        static string Context()
        {
            WatchScreen();
            string date = "?", zoom = "?";
            try { date = MonoBehaviourSingleton<Manager.TimeController>.Instance.CurrentTime.ToString("yyyy-MM-dd HH:mm"); } catch { }
            try { zoom = MonoBehaviourSingleton<CameraControl.MyCameraController>.Instance.CurrentFinalZoom.ToString("0.##", CultureInfo.InvariantCulture); } catch { }
            var sb = new StringBuilder();
            foreach (var r in recent) if (Time.unscaledTime - r.Key < 5f) sb.AppendFormat(CultureInfo.InvariantCulture, "{0}{1} ({2:0.0} s ago)", sb.Length > 0 ? ", " : "", r.Value, Time.unscaledTime - r.Key);
            return string.Format(CultureInfo.InvariantCulture, "{0:HH:mm:ss}, game {1}, speed {2}, frame {3:0} ms, window {4}, layers {5}, camera {6} zoom {7}, mouse on {8} | last 5 s: {9}",
                DateTime.Now, date, screen["speed"], Time.unscaledDeltaTime * 1000f, screen["window"], screen["layers"], screen["camera"], zoom, screen["mouse"], sb.Length > 0 ? sb.ToString() : "nothing");
        }

        static void Fail(Exception e) { failed = true; Plugin.Log.LogWarning("Move watch stopped: " + e); }
    }
}
