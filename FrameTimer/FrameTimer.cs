// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Frame Timer 1.0.3 - BepInEx 5 plugin for Solar Expanse.
// Finds out what is using the time in each frame. It changes nothing in the game. While it is on it measures:
//  1. every per-frame method (Update, LateUpdate, FixedUpdate, OnGUI) of the game and of every BepInEx mod, plus the game's
//     daily, monthly and yearly jobs and its time step;
//  2. every Harmony patch a mod added to the game, so a mod's cost inside game code is counted for that mod;
//  3. Unity's own steps in the frame (UI rebuild, rendering, waiting for the screen ...), through markers in the player loop;
//  4. memory clean-ups (garbage collection) and slow frames, with what ran longest in that frame.
// Paused and running time are kept apart. A report goes to BepInEx\FrameTimer.log every ReportSeconds (the last session's
// file is kept as FrameTimer.prev.log). Set Enabled = false in the config when the hunt is over; then nothing is measured.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.LowLevel;

namespace FrameTimer
{
    [BepInPlugin("com.grimacester.solarexpanse.frametimer", "Frame Timer", "1.0.3")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.frametimer";
        static bool started;
        static ManualLogSource Log;
        static ConfigEntry<bool> Enabled, TimePatches, TimeEngine;
        static ConfigEntry<float> ReportSeconds, SlowFrameMs;
        static ConfigEntry<int> TopRows;
        static Harmony harmony;
        static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        void Awake()
        {
            gameObject.hideFlags |= UnityEngine.HideFlags.DontSave;   // without this the object BepInEx puts all mods on stops at the game's start, and Update() never runs
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true; Log = Logger; self = this;
            Enabled = Config.Bind("General", "Enabled", true, "Measure what uses the time in each frame and write it to BepInEx\\FrameTimer.log. Turn off when you are done looking; it then does nothing.");
            TimePatches = Config.Bind("General", "TimeModPatches", true, "Also time the code mods add inside the game's own methods.");
            TimeEngine = Config.Bind("General", "TimeEngineSteps", true, "Also time Unity's own steps (UI rebuild, rendering, waiting for the screen).");
            ReportSeconds = Config.Bind("Report", "ReportSeconds", 60f, "Seconds between reports.");
            SlowFrameMs = Config.Bind("Report", "SlowFrameMs", 60f, "A frame longer than this is listed with what ran longest in it.");
            TopRows = Config.Bind("Report", "TopRows", 25, "Rows per list in a report.");
            if (!Enabled.Value) { Log.LogInfo("Frame Timer 1.0.3 is off (config General.Enabled)"); enabled = false; return; }
            harmony = new Harmony(HarmonyId);
            Clock.UseThisThread();
            try
            {
                string path = System.IO.Path.Combine(Paths.BepInExRootPath, "FrameTimer.log"), prev = System.IO.Path.Combine(Paths.BepInExRootPath, "FrameTimer.prev.log");
                if (File.Exists(path)) File.Copy(path, prev, true);
                file = path;
                File.WriteAllText(file, "Frame Timer 1.0.3, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ". Times are milliseconds per frame unless a line says otherwise.\r\n");
            }
            catch (Exception e) { Log.LogWarning("Report file not writable: " + e.Message); file = null; }
        }

        // ---------- hooking, spread over frames at the main menu ----------
        static Queue<KeyValuePair<MethodBase, string>> todo;   // method, owner
        static int hooked, failed, skipped;
        static string file;

        static IEnumerable<Type> TypesOf(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
            catch { return new Type[0]; }
        }

        static void Collect()
        {
            todo = new Queue<KeyValuePair<MethodBase, string>>();
            var seen = new HashSet<MethodBase>();
            Action<MethodBase, string> add = (m, owner) =>
            {
                try
                {
                    if (m == null || m.DeclaringType == null || m.IsAbstract || m.ContainsGenericParameters || m.DeclaringType.IsGenericType || m.GetMethodBody() == null) return;
                    if (Clock.LosesJump(m)) { if (seen.Add(m)) skipped++; return; }   // timing it would change what it does
                    if (m.DeclaringType.Assembly == typeof(Plugin).Assembly || !seen.Add(m)) return;
                    todo.Enqueue(new KeyValuePair<MethodBase, string>(m, owner));
                }
                catch { }
            };
            var game = typeof(Manager.TimeController).Assembly;
            var asms = new List<Assembly> { game };
            foreach (var p in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                if (p.Instance != null && !asms.Contains(p.Instance.GetType().Assembly)) asms.Add(p.Instance.GetType().Assembly);
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var a in asms)
            {
                string owner = a == game ? "Game" : a.GetName().Name;
                foreach (var t in TypesOf(a))
                {
                    if (t.IsGenericTypeDefinition) continue;
                    if (typeof(MonoBehaviour).IsAssignableFrom(t))
                        foreach (var n in new[] { "Update", "LateUpdate", "FixedUpdate", "OnGUI" })
                            try { add(t.GetMethod(n, bf, null, Type.EmptyTypes, null), owner); } catch { }
                    if (a != game || t.Name.StartsWith("<")) continue;
                    MethodInfo[] ms; try { ms = t.GetMethods(bf); } catch { continue; }
                    foreach (var m in ms)
                        if (m.Name.StartsWith("OnEachDay") || m.Name.StartsWith("ONEachDay") || m.Name.StartsWith("OnEachMonth") || m.Name.StartsWith("OnEachYear")) add(m, owner);
                }
            }
            foreach (var n in new[] { "TimeStep", "DoThePeriodicEvents", "DoTheCustomUpdates" }) add(AccessTools.Method(typeof(Manager.TimeController), n), "Game");
            if (TimePatches.Value)
                foreach (var target in Harmony.GetAllPatchedMethods().ToList())
                {
                    var info = Harmony.GetPatchInfo(target);
                    if (info == null) continue;
                    foreach (var p in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                        if (p.PatchMethod != null && p.PatchMethod.DeclaringType != null) add(p.PatchMethod, p.PatchMethod.DeclaringType.Assembly.GetName().Name);
                }
        }

        static void HookSome(double budgetMs)
        {
            var sw = Stopwatch.StartNew();
            var weave = new HarmonyMethod(typeof(Clock), "Weave") { priority = Priority.Last };
            while (todo.Count > 0 && sw.Elapsed.TotalMilliseconds < budgetMs)
            {
                var kv = todo.Dequeue(); var m = kv.Key;
                if (Clock.Register(m, kv.Value, m.DeclaringType.Name + "." + m.Name) < 0) { todo.Clear(); break; }
                try { harmony.Patch(m, transpiler: weave); hooked++; }
                catch (Exception e) { if (failed++ < 5) Log.LogInfo("Not timed: " + m.DeclaringType.Name + "." + m.Name + " (" + (e.InnerException ?? e).Message.Split('\n')[0].Trim() + ")"); }
            }
            if (todo.Count == 0)
                Log.LogInfo("Frame Timer 1.0.3 active: " + hooked + " methods timed" + (failed > 0 ? ", " + failed + " left out" : "") + (skipped > 0 ? ", " + skipped + " left alone (timing would change them)" : "") + (TimeEngine.Value ? ", " + Loop.Insert() + " engine steps" : "") +
                    ". Report every " + ReportSeconds.Value.ToString("0") + " s in " + file);
        }

        // ---------- per frame ----------
        class Bucket
        {
            public string name; public double seconds; public int frames, slow, gcs; public float worst;
            public readonly List<float> ms = new List<float>();
            public readonly Dictionary<int, double[]> methods = new Dictionary<int, double[]>();   // id -> { self ms, calls, worst ms in one frame }
            public readonly double[] engine = new double[Loop.MaxSteps];
        }
        static readonly Dictionary<string, Bucket> buckets = new Dictionary<string, Bucket>();
        static Bucket cur;
        static float reportAt; static int lastGc = -1, slowLines;
        static readonly List<KeyValuePair<int, double>> frameTop = new List<KeyValuePair<int, double>>();
        static readonly StringBuilder slowText = new StringBuilder();

        static string State()
        {
            var tc = MonoBehaviourSingleton<Manager.TimeController>.Instance;
            if (tc == null) return "menu / loading";
            float s = tc.CurrentTimeScale;
            return s <= 0f ? "paused" : "running at speed " + s.ToString("0", CultureInfo.InvariantCulture);
        }

        // 1.0.3: read right where Unity takes the time of a new frame. The length of a frame runs from that point to the same point
        // of the next frame, so it now belongs to the work listed with it. Read from Update, everything that ran earlier in
        // the frame (FixedUpdate with the daily jobs, other mods' Update) was listed with the wrong frame.
        void Update() { if (!Loop.Drives) Frame(); }
        internal static void FrameStart() { if (self != null && self.enabled) self.Frame(); }
        static Plugin self;
        void Frame()
        {
            try
            {
                if (todo == null) { Collect(); reportAt = Time.unscaledTime + ReportSeconds.Value; return; }
                if (todo.Count > 0) { HookSome(80); Clock.EndFrame(null); Loop.Take(null, null); return; }
                float ms = Time.unscaledDeltaTime * 1000f;
                string st = State();
                if (cur == null || cur.name != st) { if (!buckets.TryGetValue(st, out cur)) buckets[st] = cur = new Bucket { name = st }; }
                bool slow = ms > SlowFrameMs.Value;
                frameTop.Clear();
                var b = cur;
                Clock.EndFrame((id, self, calls) =>
                {
                    double t = self * MsPerTick; double[] r;
                    if (!b.methods.TryGetValue(id, out r)) b.methods[id] = r = new double[3];
                    r[0] += t; r[1] += calls; if (t > r[2]) r[2] = t;
                    if (slow && t > 1) frameTop.Add(new KeyValuePair<int, double>(id, t));
                });
                double[] steps = Loop.Take(b.engine, slow ? Loop.Last : null);
                int gc = GC.CollectionCount(0), newGc = lastGc < 0 ? 0 : gc - lastGc; lastGc = gc;
                b.frames++; b.seconds += ms / 1000.0; b.gcs += newGc; if (ms > b.worst) b.worst = ms;
                if (b.ms.Count < 20000) b.ms.Add(ms);
                if (slow) { b.slow++; if (st != "menu / loading" && slowLines++ < 40) SlowFrame(ms, st, newGc, steps); }
                if (Time.unscaledTime >= reportAt) { reportAt = Time.unscaledTime + Math.Max(10f, ReportSeconds.Value); Report(); slowLines = 0; }
            }
            catch (Exception e) { Log.LogWarning("Frame Timer stopped: " + e); enabled = false; }
        }

        void OnApplicationQuit() { try { if (enabled && todo != null && todo.Count == 0) Report(); } catch { } }

        static string F(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }

        static void SlowFrame(float ms, string st, int gcs, double[] steps)
        {
            frameTop.Sort((x, y) => y.Value.CompareTo(x.Value));
            slowText.AppendFormat(CultureInfo.InvariantCulture, "  {0:HH:mm:ss} slow frame {1:0} ms ({2}){3}:", DateTime.Now, ms, st, gcs > 0 ? ", memory clean-up" : "");
            for (int i = 0; i < frameTop.Count && i < 6; i++) slowText.Append(" " + Clock.Owners[frameTop[i].Key] + ":" + Clock.Names[frameTop[i].Key] + " " + F(frameTop[i].Value) + ";");
            if (steps != null)
                foreach (var s in Enumerable.Range(0, Loop.Count).Where(i => steps[i] > 3).OrderByDescending(i => steps[i]).Take(4)) slowText.Append(" [" + Loop.Names[s] + " " + F(steps[s]) + "]");
            slowText.Append("\r\n");
        }

        static void Report()
        {
            if (file == null) { buckets.Clear(); cur = null; return; }
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "\r\n==== {0:HH:mm:ss}  game date {1}  managed memory {2:0} MB ====\r\n", DateTime.Now, GameDate(), GC.GetTotalMemory(false) / 1048576.0);
            foreach (var b in buckets.Values.OrderByDescending(x => x.seconds))
            {
                if (b.frames < 30) continue;
                b.ms.Sort();
                sb.AppendFormat(CultureInfo.InvariantCulture, "-- {0}: {1:0} s, {2:0.0} fps, frame {3:0.0} ms (median {4:0.0}, 1 in 100 over {5:0.0}, worst {6:0}), {7} slow, {8} memory clean-ups\r\n",
                    b.name, b.seconds, b.frames / Math.Max(0.001, b.seconds), b.seconds * 1000 / b.frames, b.ms[b.ms.Count / 2], b.ms[b.ms.Count * 99 / 100], b.worst, b.slow, b.gcs);
                double all = b.methods.Values.Sum(r => r[0]);
                sb.Append("   timed code " + F(all / b.frames) + " ms/frame. By owner: " + string.Join(", ", b.methods.GroupBy(kv => Clock.Owners[kv.Key])
                    .Select(g => new { g.Key, t = g.Sum(kv => kv.Value[0]) / b.frames }).OrderByDescending(x => x.t).Where(x => x.t >= 0.005).Select(x => x.Key + " " + F(x.t)).ToArray()) + "\r\n");
                sb.Append("   ms/frame  calls/frame  worst-frame  method (own time)\r\n");
                foreach (var kv in b.methods.OrderByDescending(x => x.Value[0]).Take(TopRows.Value))
                    sb.AppendFormat(CultureInfo.InvariantCulture, "   {0,8:0.000}  {1,11:0.0}  {2,11:0.0}  {3}: {4}\r\n", kv.Value[0] / b.frames, kv.Value[1] / b.frames, kv.Value[2], Clock.Owners[kv.Key], Clock.Names[kv.Key]);
                if (Loop.Count > 0)
                {
                    sb.Append("   ms/frame  engine step (includes the game code it runs)\r\n");
                    foreach (var i in Enumerable.Range(0, Loop.Count).OrderByDescending(i => b.engine[i]).Take(12).Where(i => b.engine[i] / b.frames >= 0.02))
                        sb.AppendFormat(CultureInfo.InvariantCulture, "   {0,8:0.000}  {1}\r\n", b.engine[i] / b.frames, Loop.Names[i]);
                }
            }
            if (slowText.Length > 0) { sb.Append("   slow frames:\r\n").Append(slowText); slowText.Length = 0; }
            buckets.Clear(); cur = null;
            try { File.AppendAllText(file, sb.ToString()); }
            catch (Exception e) { Log.LogWarning("Report not written: " + e.Message); file = null; }
        }

        static string GameDate()
        {
            try { var tc = MonoBehaviourSingleton<Manager.TimeController>.Instance; return tc != null ? tc.CurrentTime.ToString("yyyy-MM-dd") : "-"; } catch { return "-"; }
        }
    }

    // Markers between Unity's own steps of the frame. The time from one marker to the next belongs to the step between them.
    static class Loop
    {
        internal const int MaxSteps = 400;
        internal static readonly string[] Names = new string[MaxSteps];
        internal static int Count;
        internal static readonly double[] Last = new double[MaxSteps];
        static readonly long[] ticks = new long[MaxSteps];
        static long begin;
        internal static bool Drives;   // the frame is read from the marker behind Unity's own clock, not from Update

        struct MarkBegin { }
        struct MarkEnd { }

        internal static int Insert()
        {
            try
            {
                var root = PlayerLoop.GetCurrentPlayerLoop();
                if (root.subSystemList == null) return 0;
                bool found = false;
                for (int p = 0; p < root.subSystemList.Length; p++)
                {
                    var phase = root.subSystemList[p];
                    if (phase.subSystemList == null || phase.subSystemList.Length == 0) continue;
                    var list = new List<PlayerLoopSystem>();
                    list.Add(new PlayerLoopSystem { type = typeof(MarkBegin), updateDelegate = Begin });
                    foreach (var s in phase.subSystemList)
                    {
                        list.Add(s);
                        if (Count >= MaxSteps) continue;
                        int id = Count++;
                        Names[id] = (phase.type != null ? phase.type.Name : "?") + "." + (s.type != null ? s.type.Name : "?");
                        bool clock = s.type != null && s.type.Name == "WaitForLastPresentationAndUpdateTime";
                        if (clock) found = true;
                        list.Add(new PlayerLoopSystem { type = typeof(MarkEnd), updateDelegate = () => { long now = Stopwatch.GetTimestamp(); ticks[id] += now - begin; if (clock) { Plugin.FrameStart(); now = Stopwatch.GetTimestamp(); } begin = now; } });
                    }
                    phase.subSystemList = list.ToArray();
                    root.subSystemList[p] = phase;
                }
                PlayerLoop.SetPlayerLoop(root);
                Drives = found;
                return Count;
            }
            catch { return 0; }
        }
        static void Begin() { begin = Stopwatch.GetTimestamp(); }

        // Adds the time since the last call to the totals (and to "last" when given), then starts over.
        internal static double[] Take(double[] totals, double[] last)
        {
            double k = 1000.0 / Stopwatch.Frequency;
            for (int i = 0; i < Count; i++)
            {
                double t = ticks[i] * k; ticks[i] = 0;
                if (totals != null) totals[i] += t;
                if (last != null) last[i] = t;
            }
            return last;
        }
    }
}
