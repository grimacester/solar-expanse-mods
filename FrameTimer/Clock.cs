// Frame Timer: the stopwatch itself. No Unity types here, so it can be tested outside the game.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;

namespace FrameTimer
{
    // Every timed method gets a number. Enter/Leave are written into the method itself (see Weave) and keep a stack, so each
    // method's own time ("self") does not include the timed methods it calls. Main thread only.
    public static class Clock
    {
        const int Max = 4096, Depth = 512;
        public static readonly List<string> Names = new List<string>();
        public static readonly List<string> Owners = new List<string>();
        static readonly Dictionary<MethodBase, int> ids = new Dictionary<MethodBase, int>();
        static readonly int[] stackId = new int[Depth];
        static readonly long[] stackAt = new long[Depth], stackChild = new long[Depth];
        static int depth, mainThread;
        // this frame
        public static readonly long[] FrameSelf = new long[Max];
        public static readonly int[] FrameCalls = new int[Max];
        static readonly int[] touched = new int[Max];
        static int touchedCount;

        public static void UseThisThread() { mainThread = Thread.CurrentThread.ManagedThreadId; }

        public static int Register(MethodBase m, string owner, string name)
        {
            int id;
            if (ids.TryGetValue(m, out id)) return id;
            if (Names.Count >= Max) return -1;
            id = Names.Count; Names.Add(name); Owners.Add(owner); ids[m] = id;
            return id;
        }
        public static bool Known(MethodBase m) { return ids.ContainsKey(m); }

        public static void Enter(int id)
        {
            if (Thread.CurrentThread.ManagedThreadId != mainThread || depth >= Depth) return;
            stackId[depth] = id; stackChild[depth] = 0; stackAt[depth] = Stopwatch.GetTimestamp(); depth++;
        }

        public static void Leave(int id)
        {
            if (Thread.CurrentThread.ManagedThreadId != mainThread) return;
            // A method that threw never called Leave: its entry is still on top. Only drop entries when ours is below them.
            int at = depth - 1;
            while (at >= 0 && stackId[at] != id) at--;
            if (at < 0) return;
            long total = Stopwatch.GetTimestamp() - stackAt[at], self = total - stackChild[at];
            depth = at;
            if (depth > 0) stackChild[depth - 1] += total;
            if (FrameCalls[id] == 0) touched[touchedCount++] = id;
            FrameCalls[id]++; FrameSelf[id] += self > 0 ? self : 0;
        }

        // Hands over this frame's numbers and starts the next frame.
        public static void EndFrame(Action<int, long, int> each)
        {
            for (int i = 0; i < touchedCount; i++)
            {
                int id = touched[i];
                if (each != null) each(id, FrameSelf[id], FrameCalls[id]);
                FrameSelf[id] = 0; FrameCalls[id] = 0;
            }
            touchedCount = 0; depth = 0;
        }

        static readonly MethodInfo mEnter = typeof(Clock).GetMethod("Enter"), mLeave = typeof(Clock).GetMethod("Leave");
        // Harmony transpiler: Enter(id) first, Leave(id) before every return.
        public static IEnumerable<CodeInstruction> Weave(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            int id;
            if (!ids.TryGetValue(original, out id)) { foreach (var c in code) yield return c; yield break; }
            yield return new CodeInstruction(OpCodes.Ldc_I4, id);
            yield return new CodeInstruction(OpCodes.Call, mEnter);
            foreach (var c in code)
            {
                if (c.opcode == OpCodes.Ret)
                {
                    var first = new CodeInstruction(OpCodes.Ldc_I4, id);
                    first.labels.AddRange(c.labels); c.labels.Clear();        // jumps to the return go through Leave
                    first.blocks.AddRange(c.blocks); c.blocks.Clear();
                    yield return first;
                    yield return new CodeInstruction(OpCodes.Call, mLeave);
                }
                yield return c;
            }
        }
    }
}
