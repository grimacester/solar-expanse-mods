// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Translations. build.ps1 compiles this file into every mod that has a lang folder, and puts that folder's files
// (<Mod>\lang\<language id of the game>.po) into the DLL. How to correct or add a translation: lang\README.md.
//   Lang.T("text")         the text in the player's language; English when there is no translation
//   Lang.F("{0} of {1}")   the same with values filled in
//   Lang.N("text")         only marks a text in a table for lang-tool.js; whoever shows it calls Lang.T with it
// An entry with msgctxt is not one of our texts but one of the game's (or Teddit's): msgctxt holds its key, or several keys
// with a space between them, and the text goes into the game's own table for the current language.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using HarmonyLib;
using Language;
using TMPro;

static class Lang
{
    static ManualLogSource log;
    static string mod;
    static string current; // the game's id of the language the two tables below are for
    static Dictionary<string, string> texts = new Dictionary<string, string>();
    static Dictionary<string, string> gameTexts = new Dictionary<string, string>();
    static readonly FieldInfo fCurrent = AccessTools.Field(typeof(LEManager), "_currentLaungage");
    static bool warnedFormat;
    static Dictionary<string, string> names = new Dictionary<string, string>(); // the English names and texts our mod gives the game's table

    // Call once in Awake(), before anything asks for a text.
    internal static void Init(ManualLogSource logger, string harmonyId)
    {
        log = logger;
        mod = typeof(Lang).Assembly.GetName().Name;
        try
        {
            // The game calls this after it read a language file, and Teddit after it added its (English) names: before the
            // windows hear of it, our texts go in.
            new Harmony(harmonyId + ".lang").Patch(AccessTools.Method(typeof(LEManager), "InvokeTranslationChanged"),
                prefix: new HarmonyMethod(typeof(Lang), nameof(FillGameTable)));
        }
        catch (Exception e) { log.LogWarning("Translated names of buildings and techs are off: " + e.Message); }
    }

    internal static string T(string english)
    {
        Check();
        string s;
        return english != null && texts.TryGetValue(english, out s) ? s : english;
    }

    internal static string F(string english, params object[] values)
    {
        string s = T(english);
        try { return string.Format(s, values); }
        catch (FormatException)
        {
            // a mistake in a translation must never cost the player the text
            if (!warnedFormat) { warnedFormat = true; log.LogWarning("Wrong {0} marks in the " + current + " translation of: " + english); }
            return string.Format(english, values);
        }
    }

    // A label that is written once and then stays: it changes by itself when the player picks another language.
    internal static void Keep(TMP_Text label, string english)
    {
        if (label != null) Keep(label, () => label.text = T(english));
    }

    // The same for anything else that holds a text: write runs now and after every language change, as long as owner exists.
    internal static void Keep(UnityEngine.Object owner, Action write)
    {
        if (owner == null) return;
        write();
        kept.RemoveAll(k => k.Key == null);
        kept.Add(new KeyValuePair<UnityEngine.Object, Action>(owner, write));
    }

    // For a text in a box of fixed size: English keeps its size, a longer translation is drawn smaller, down to the given size.
    internal static void Fit(TMP_Text label, float smallest)
    {
        if (label == null || label.enableAutoSizing) return;
        label.fontSizeMax = label.fontSize;
        label.fontSizeMin = Math.Min(smallest, label.fontSize);
        label.enableAutoSizing = true;
    }

    static readonly List<KeyValuePair<UnityEngine.Object, Action>> kept = new List<KeyValuePair<UnityEngine.Object, Action>>();

    internal static string N(string english) { return english; }

    static void Check()
    {
        if (MonoBehaviourSingleton<LEManager>.InstanceIsNull) return;
        string id = MonoBehaviourSingleton<LEManager>.Instance.CurrentLocSet;
        if (id != null && id != current) Load(id);
    }

    static void Load(string id)
    {
        current = id;
        var t = new Dictionary<string, string>();
        var g = new Dictionary<string, string>();
        string name = id.EndsWith("BuildIn", StringComparison.Ordinal) ? id.Substring(0, id.Length - 7) : id;
        int own = 0;
        var fill = new Dictionary<string, string>();
        try
        {
            string shipped = null;
            using (var s = typeof(Lang).Assembly.GetManifestResourceStream("lang." + name + ".po"))
                if (s != null) using (var r = new StreamReader(s, Encoding.UTF8)) shipped = r.ReadToEnd();
            if (shipped != null) Read(shipped, t, g);
            if (name == "en-US") English(fill);
            // A player's own corrections: BepInEx\config\translations\<Mod>.<language>.po. Its entries win.
            string dir = Path.Combine(BepInEx.Paths.ConfigPath, "translations");
            if (Directory.Exists(dir))
            {
                string file = Path.Combine(dir, mod + "." + name + ".po");
                if (File.Exists(file)) own = Read(File.ReadAllText(file, Encoding.UTF8), t, g, true);
                // for reference, always the version that came with the mod
                if (shipped != null) File.WriteAllText(Path.Combine(dir, mod + "." + name + ".original.po"), shipped, new UTF8Encoding(false));
            }
        }
        catch (Exception e) { log.LogWarning("Translation " + name + ": " + e.Message); }
        texts = t;
        gameTexts = g;
        names = fill;
        foreach (var k in kept) if (k.Key != null) try { k.Value(); } catch (Exception e) { log.LogWarning("Label: " + e.Message); }
        if (t.Count + g.Count > 0) log.LogInfo("Language " + name + ": " + (t.Count + g.Count) + " texts" + (own > 0 ? ", " + own + " from your own file" : ""));
    }

    // Teddit writes its names once. When the player switches to English during play the game reads its own file again and those
    // names are gone, so the English texts of our game entries are kept ready.
    static void English(Dictionary<string, string> g)
    {
        foreach (var file in typeof(Lang).Assembly.GetManifestResourceNames())
        {
            if (!file.StartsWith("lang.", StringComparison.Ordinal) || !file.EndsWith(".po", StringComparison.Ordinal)) continue;
            string po;
            using (var r = new StreamReader(typeof(Lang).Assembly.GetManifestResourceStream(file), Encoding.UTF8)) po = r.ReadToEnd();
            Read(po, new Dictionary<string, string>(), g, false, true);
            return;
        }
    }

    static void FillGameTable(LEManager __instance)
    {
        try
        {
            Check();
            if (gameTexts.Count + names.Count == 0) return;
            var lang = fCurrent.GetValue(__instance) as LanguageSystem.Laungage;
            if (lang == null || lang.translations == null) return;
            foreach (var e in names) lang.translations[e.Key] = e.Value;
            foreach (var e in gameTexts) lang.translations[e.Key] = e.Value;
        }
        catch (Exception e) { log.LogWarning("Translated names: " + e.Message); }
    }

    // The part of the gettext format we use: msgctxt, msgid, msgstr, text over several lines, # comments. Returns the number of entries.
    static int Read(string po, Dictionary<string, string> t, Dictionary<string, string> g, bool players = false, bool english = false)
    {
        int n = 0;
        string ctx = null, id = null, str = null;
        var part = 0; // what a line with only a "text" continues: 1 msgctxt, 2 msgid, 3 msgstr
        Action done = () =>
        {
            if (players && !string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(str) && Marks(id) != Marks(str))
                log.LogWarning("Your translation file: the {0} marks differ, entry left out: " + id);
            else if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(str))
            {
                n++;
                if (english) str = id;
                if (ctx == null) t[id] = str;
                else foreach (var key in ctx.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) g[key] = str;
            }
            ctx = id = str = null;
            part = 0;
        };
        foreach (var raw in po.Split('\n'))
        {
            string l = raw.Trim().TrimStart('\ufeff');
            if (l.Length == 0 || l[0] == '#') { if (part == 3) done(); continue; }
            if (l.StartsWith("msgctxt ", StringComparison.Ordinal)) { if (part == 3) done(); part = 1; ctx = Text(l); }
            else if (l.StartsWith("msgid ", StringComparison.Ordinal)) { if (part == 3) done(); part = 2; id = Text(l); }
            else if (l.StartsWith("msgstr ", StringComparison.Ordinal)) { part = 3; str = Text(l); }
            else if (l[0] == '"')
            {
                if (part == 1) ctx += Text(l); else if (part == 2) id += Text(l); else if (part == 3) str += Text(l);
            }
        }
        done();
        return n;
    }

    static string Marks(string s)
    {
        var l = new List<string>();
        foreach (Match m in Regex.Matches(s, "[{][^}]*[}]?|[}]")) if (!l.Contains(m.Value)) l.Add(m.Value);
        l.Sort(StringComparer.Ordinal);
        return string.Join(" ", l.ToArray());
    }

    static string Text(string line)
    {
        int a = line.IndexOf('"'), b = line.LastIndexOf('"');
        if (a < 0 || b <= a) return "";
        var sb = new StringBuilder();
        for (int i = a + 1; i < b; i++)
        {
            char c = line[i];
            if (c != '\\' || i + 1 >= b) { sb.Append(c); continue; }
            c = line[++i];
            sb.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c);
        }
        return sb.ToString();
    }
}
