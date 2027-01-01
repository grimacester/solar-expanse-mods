// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// A few words of a mod that belong to one save. The save file has no room for them, so they go into a small text file in BepInEx\config:
// one line for every save, playthrough|game time=key>value;key>value. Loading a save brings back what was noted when it was written.
// The same file is used by Keep Discovering and Airless Launcher Fix.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HarmonyLib;
using Manager;

namespace SaveNotes
{
    internal static class Notes
    {
        const int Max = 500;
        static string path;
        static Func<Dictionary<string, string>> collect;
        static Action<Dictionary<string, string>> loaded;
        static Action<string> warn;

        // what: gives the notes for a save that was just written; back: gets the notes of a save that was just loaded (empty when there are none)
        internal static bool Init(Harmony h, string file, Func<Dictionary<string, string>> what, Action<Dictionary<string, string>> back, Action<string> log)
        {
            path = file; collect = what; loaded = back; warn = log;
            var save = AccessTools.Method(typeof(LoadSaveManager), "SaveToFile", new[] { typeof(string) });
            var load = AccessTools.Method(typeof(LoadSaveManager), "ExtractAllFromSaveData");
            if (save == null || load == null) { warn("Saving or loading was not found in this game version; nothing is kept with a save"); return false; }
            h.Patch(save, postfix: new HarmonyMethod(typeof(Notes), nameof(Saved)));
            h.Patch(load, postfix: new HarmonyMethod(typeof(Notes), nameof(Loaded)));
            return true;
        }

        static string Game()
        {
            var c = MonoBehaviourSingleton<GameManager>.InstanceIsNull ? null : MonoBehaviourSingleton<GameManager>.Instance.StartGameConfig;
            return c == null || string.IsNullOrEmpty(c.gameplayID) ? null : c.gameplayID;
        }

        static List<string> Read() { return File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Trim().Length > 0).ToList() : new List<string>(); }

        // the line is about this playthrough at this moment (the game keeps its time as seconds, so allow for rounding)
        static bool IsFor(string line, string game, DateTime now)
        {
            int e = line.IndexOf('='), b = e < 0 ? -1 : line.LastIndexOf('|', e);
            long t;
            return b > 0 && line.Substring(0, b) == game && long.TryParse(line.Substring(b + 1, e - b - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out t)
                && Math.Abs(t - now.Ticks) < TimeSpan.TicksPerMinute;
        }

        static void Saved(bool __result)
        {
            if (!__result) return;
            try
            {
                string game = Game(); if (game == null) return;
                var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                var d = collect();
                var lines = Read();
                int gone = lines.RemoveAll(l => IsFor(l, game, now));
                if (d.Count == 0 && gone == 0) return;
                if (d.Count > 0) lines.Add(game + "|" + now.Ticks.ToString(CultureInfo.InvariantCulture) + "=" + string.Join(";", d.Select(k => k.Key + ">" + k.Value).ToArray()));
                if (lines.Count > Max) lines.RemoveRange(0, lines.Count - Max);
                File.WriteAllLines(path, lines.ToArray());
            }
            catch (Exception e) { warn("Notes for this save not written: " + e.Message); }
        }

        static void Loaded()
        {
            var d = new Dictionary<string, string>();
            try
            {
                string game = Game();
                if (game != null)
                {
                    var now = MonoBehaviourSingleton<TimeController>.Instance.CurrentTime;
                    var line = Read().LastOrDefault(l => IsFor(l, game, now));
                    if (line != null)
                        foreach (var p in line.Substring(line.IndexOf('=') + 1).Split(';')) { int i = p.IndexOf('>'); if (i > 0) d[p.Substring(0, i)] = p.Substring(i + 1); }
                }
            }
            catch (Exception e) { warn("Notes for this save not read: " + e.Message); }
            try { loaded(d); } catch (Exception e) { warn("Notes for this save not used: " + e.Message); }
        }
    }
}
