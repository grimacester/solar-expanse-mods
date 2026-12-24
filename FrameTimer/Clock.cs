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

        // 1.0.1: a rewritten method loses a jump that stands right at the end of a try or catch block (foreach and using have one
        // too): Harmony goes to just behind the block instead. In "if (x) { foreach ... } else { foreach ... }" that is the else
        // part, so both parts ran, and LabelsManager.LateUpdate switched every map layer on and straight off again.
        // Methods with such a jump are left alone. True when m has one, or when its code can not be read.
        public static bool LosesJump(MethodBase m)
        {
            try
            {
                var body = m.GetMethodBody();
                if (body == null) return true;
                if (body.ExceptionHandlingClauses.Count == 0) return false;
                var il = body.GetILAsByteArray();
                var leaveEndingAt = new Dictionary<int, int>();   // end of the leave -> where it goes
                var jump = new Dictionary<int, int>();            // plain jumps, to follow chains
                for (int i = 0; i < il.Length;)
                {
                    int at = i; short v = il[i++];
                    if (v == 0xFE) v = (short)(0xFE00 | il[i++]);
                    OpCode op; if (!Codes.TryGetValue(v, out op)) return true;
                    int size = 4, to = -1;
                    switch (op.OperandType)
                    {
                        case OperandType.InlineNone: size = 0; break;
                        case OperandType.ShortInlineBrTarget: size = 1; to = i + 1 + (sbyte)il[i]; break;
                        case OperandType.InlineBrTarget: to = i + 4 + BitConverter.ToInt32(il, i); break;
                        case OperandType.ShortInlineI: case OperandType.ShortInlineVar: size = 1; break;
                        case OperandType.InlineVar: size = 2; break;
                        case OperandType.InlineI8: case OperandType.InlineR: size = 8; break;
                        case OperandType.InlineSwitch: size = 4 + 4 * BitConverter.ToInt32(il, i); break;
                    }
                    i += size;
                    if (op == OpCodes.Leave || op == OpCodes.Leave_S) leaveEndingAt[i] = to;
                    else if (op == OpCodes.Br || op == OpCodes.Br_S) jump[at] = to;
                }
                Func<int, int> follow = p => { for (int n = 0; n < 20 && jump.ContainsKey(p); n++) p = jump[p]; return p; };
                foreach (var c in body.ExceptionHandlingClauses)
                {
                    int behind = c.HandlerOffset + c.HandlerLength;
                    foreach (var o in body.ExceptionHandlingClauses)
                        if (o.TryOffset == c.TryOffset && o.TryLength == c.TryLength) behind = Math.Max(behind, o.HandlerOffset + o.HandlerLength);
                    int to;
                    if (leaveEndingAt.TryGetValue(c.TryOffset + c.TryLength, out to) && follow(to) != follow(behind)) return true;
                    if (leaveEndingAt.TryGetValue(c.HandlerOffset + c.HandlerLength, out to) && follow(to) != follow(behind)) return true;
                }
                return false;
            }
            catch { return true; }
        }
        static readonly Dictionary<short, OpCode> Codes = AllCodes();
        static Dictionary<short, OpCode> AllCodes()
        {
            var d = new Dictionary<short, OpCode>();
            foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)) if (f.FieldType == typeof(OpCode)) { var o = (OpCode)f.GetValue(null); d[o.Value] = o; }
            return d;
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
