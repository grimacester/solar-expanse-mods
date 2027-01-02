// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Elevation Maps
// Most worlds in the game have no height map (their seas spread as a random pattern) and some of the eight that exist are
// pictures of brightness, so Venus floods its mountains first.
// This mod gives every rocky world a height map, measured by spacecraft where that exists, so seas fill the real basins. It only changes the
// _HeightMap of the planet materials, in which 0 is the lowest place, so other mods that read it get the same terrain.
// A map belongs to a picture (the file is named after the planet's texture), not to a planet: new worlds that reuse a picture get its map,
// and a world whose picture we don't know keeps the game's look.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Game.Info;
using Manager;
using UnityEngine;

namespace ElevationMaps
{
    [BepInPlugin("com.grimacester.solarexpanse.elevationmaps", "Elevation Maps", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        static ManualLogSource Log;
        ConfigEntry<bool> on;
        static readonly int HeightMap = Shader.PropertyToID("_HeightMap"), Invert = Shader.PropertyToID("_InvertHeightMap"), Push = Shader.PropertyToID("_HeightMapDisplacement"), Water = Shader.PropertyToID("_WaterIntensity"), MaxWater = Shader.PropertyToID("_WaterMaxIntensity"), Picture = Shader.PropertyToID("_Texture");
        const string Dissolve = "_WATERTYPE_DISSOLVE", Height = "_WATERTYPE_HEIGHTMAP";

        class Map
        {
            public string file; public int w, h; public float measured; public float[] metres = new float[256];
            public volatile byte[] data; public volatile bool asked; public volatile string error; public Texture2D tex; public Was was, wasDry; public bool told;
        }
        readonly Dictionary<string, Map> maps = new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        class Was { public Texture tex; public float invert, push, most; public bool dissolve, seas; }
        readonly Dictionary<Material, Was> done = new Dictionary<Material, Was>();
        readonly Dictionary<Texture, Map> byPicture = new Dictionary<Texture, Map>();
        readonly Dictionary<Shader, bool> shaders = new Dictionary<Shader, bool>();
        readonly List<Material> mats = new List<Material>(), gone = new List<Material>();
        readonly Queue<Map> wanted = new Queue<Map>();
        readonly AutoResetEvent more = new AutoResetEvent(false);
        readonly HashSet<string> told = new HashSet<string>();
        Thread reader; volatile bool stop;
        int next, warned; bool wasOn; float nextCheck; DateTime saved;

        /// For other mods: the height map for a planet picture (the name of the material's _Texture), 0 = lowest, grey, can't be read by the CPU.
        /// Brightness is the share of the surface that lies lower, so a place is under water where brightness is below the material's _WaterIntensity
        /// (before _WaterMaxIntensity). metres[i] is the height at brightness i/255, measured the share taken from spacecraft data. False while it is loading, unknown or switched off.
        public static bool TryGet(string picture, out Texture2D map, out float[] metres, out float measured)
        {
            Map m; map = null; metres = null; measured = 0;
            if (self == null || !self.on.Value || picture == null || !self.maps.TryGetValue(picture, out m) || m.tex == null) return false;
            map = m.tex; metres = (float[])m.metres.Clone(); measured = m.measured; return true;
        }
        static Plugin self;

        void Awake()
        {
            gameObject.hideFlags |= HideFlags.DontSave;
            Logger.LogInfo(ModCredit.Line);
            Log = Logger; self = this;
            on = Config.Bind("General", "Enabled", true, "Worlds use the mod's height maps, so seas fill the low places first. Can be switched while the game runs.");
            string dir = Path.Combine(Path.GetDirectoryName(Info.Location), "maps");
            if (Directory.Exists(dir)) foreach (var f in Directory.GetFiles(dir, "*.seh")) maps[Path.GetFileNameWithoutExtension(f)] = new Map { file = f };
            if (maps.Count == 0) { Log.LogError("No height maps found in " + dir + ", worlds keep the game's look"); return; }
            Log.LogInfo(maps.Count + " height maps found");
            reader = new Thread(Read) { IsBackground = true, Name = "ElevationMaps", Priority = System.Threading.ThreadPriority.BelowNormal };
            reader.Start();
        }

        void OnDestroy() { stop = true; more.Set(); }

        void Read()
        {
            while (!stop)
            {
                Map m = null;
                lock (wanted) if (wanted.Count > 0) m = wanted.Dequeue();
                if (m == null) { more.WaitOne(); continue; }
                try
                {
                    using (var f = File.OpenRead(m.file)) m.data = HeightFile.Read(f, out m.w, out m.h, out m.measured, m.metres);
                }
                catch (Exception e) { m.error = e.Message; }
            }
        }

        void Update()
        {
            if (reader == null) return;
            try
            {
                // the setting also works when it is changed in the file while the game runs
                if (Time.unscaledTime > nextCheck)
                {
                    nextCheck = Time.unscaledTime + 3; var at = File.GetLastWriteTimeUtc(Config.ConfigFilePath);
                    if (saved == default(DateTime)) saved = at; else if (at != saved) { saved = at; Config.Reload(); }
                }
                if (!on.Value) { if (wasOn) Restore(); wasOn = false; return; }
                wasOn = true;
                Upload();
                Levels();
                var m = MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull ? null : MonoBehaviourSingleton<ObjectInfoManager>.Instance;
                if (m == null || m.allObjectInfos == null || m.allObjectInfos.Count == 0) return;
                int n = Math.Min(10, m.allObjectInfos.Count);
                for (int i = 0; i < n; i++)
                {
                    if (next >= m.allObjectInfos.Count) { next = 0; Forget(); }
                    var o = m.allObjectInfos[next++];
                    if (o == null) continue;
                    Look(o.viewRener); Look(o.viewLOD1); Look(o.viewLOD2);
                }
            }
            catch (Exception e) { if (warned++ < 5) Log.LogWarning("Skipped: " + e); }
        }

        // one picture a frame, so loading never makes the game stutter for long
        void Upload()
        {
            foreach (var kv in maps)
            {
                var m = kv.Value;
                if (m.error != null) { if (told.Add(kv.Key)) Log.LogWarning("Height map " + kv.Key + " can't be read: " + m.error); continue; }
                if (m.data == null || m.tex != null) continue;
                var t = new Texture2D(m.w, m.h, TextureFormat.BC7, true, true) { name = kv.Key + "_elevation", wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.DontSave };
                t.LoadRawTextureData(m.data); t.Apply(false, true);
                m.tex = t; m.data = null;
                return;
            }
        }

        void Look(Renderer r)
        {
            if (r == null) return;
            r.GetSharedMaterials(mats);
            for (int i = 0; i < mats.Count; i++)
            {
                var mat = mats[i]; Was w; Map m;
                if (mat == null || !IsPlanet(mat.shader)) continue;
                var pic = mat.GetTexture(Picture);
                if (pic == null) continue;
                // names make garbage, so each picture is looked up by name only once
                if (!byPicture.TryGetValue(pic, out m))
                {
                    if (!maps.TryGetValue(pic.name, out m)) Log.LogInfo("No height map for the picture " + pic.name + ", it keeps the game's look");
                    byPicture[pic] = m;
                }
                if (m == null) continue;
                if (m.tex == null)
                {
                    if (!m.asked) { m.asked = true; lock (wanted) wanted.Enqueue(m); more.Set(); }
                    continue;
                }
                bool ours = mat.GetTexture(HeightMap) == m.tex;
                if (ours && done.ContainsKey(mat)) continue;
                bool seas = mat.IsKeywordEnabled("_LIGHTSMODE_COLONIZE") && mat.IsKeywordEnabled("_VEGETATIONTYPE_TERRAFORM"), random = seas && mat.IsKeywordEnabled(Dissolve);
                if (!done.TryGetValue(mat, out w))
                {
                    // the game copies materials; a copy of one we changed never had the old values, so those of its picture count
                    w = ours ? (seas ? m.was : m.wasDry) : null;
                    if (w == null) w = new Was { tex = ours ? null : mat.GetTexture(HeightMap), invert = mat.GetFloat(Invert), push = mat.GetFloat(Push), most = mat.GetFloat(MaxWater), dissolve = random, seas = seas && (random || mat.IsKeywordEnabled(Height)) };
                    done[mat] = w;
                    if (seas) { if (m.was == null) m.was = w; } else if (m.wasDry == null) m.wasDry = w;
                }
                mat.SetTexture(HeightMap, m.tex); mat.SetTextureScale(HeightMap, Vector2.one); mat.SetTextureOffset(HeightMap, Vector2.zero); mat.SetFloat(Invert, 0);
                // a few worlds (Mimas) also move their surface by the map; ours has more contrast than the game's, so the same relief needs less push
                mat.SetFloat(Push, w.push * 0.5f);
                // only this pair of shader versions is in the game for worlds with seas
                if (random) { mat.DisableKeyword(Dissolve); mat.EnableKeyword(Height); }
                if (!m.told) { m.told = true; Log.LogInfo("Height map on " + r.name + " (" + pic.name + ", " + Math.Round(m.measured * 100) + "% measured, " + (w.tex == null ? "had none" : "had " + w.tex.name) + (random ? ", seas now follow it)" : ")")); }
            }
            mats.Clear();
        }

        bool IsPlanet(Shader s)
        {
            bool yes;
            if (s == null) return false;
            if (!shaders.TryGetValue(s, out yes)) shaders[s] = yes = s.name == "PlanetShader";
            return yes;
        }

        // The game's shader draws much less sea than the water level says, for example 3% of the surface at level 0.2. In our maps the brightness is the
        // share of the surface that lies lower, so the sea should reach brightness = water level. This is what the shader needs to hear for that, in
        // steps of 0.02. It goes into _WaterMaxIntensity, which the shader multiplies with the level; _WaterIntensity stays as the game sets it.
        static readonly float[] Heard = { 0.0000f, 0.1100f, 0.1506f, 0.1858f, 0.2216f, 0.2608f, 0.3039f, 0.3516f, 0.4047f, 0.4644f, 0.5330f, 0.6152f, 0.7028f, 0.7151f, 0.7261f, 0.7363f, 0.7457f, 0.7545f, 0.7629f, 0.7709f, 0.7786f, 0.7861f, 0.7934f, 0.8006f, 0.8078f, 0.8148f, 0.8219f, 0.8289f, 0.8361f, 0.8432f, 0.8505f, 0.8580f, 0.8656f, 0.8734f, 0.8814f, 0.8897f, 0.8983f, 0.9033f, 0.9075f, 0.9119f, 0.9166f, 0.9216f, 0.9269f, 0.9327f, 0.9388f, 0.9456f, 0.9531f, 0.9616f, 0.9716f, 0.9837f, 1.0000f };
        void Levels()
        {
            foreach (var kv in done)
            {
                var mat = kv.Key; var w = kv.Value;
                if (!w.seas || mat == null) continue;
                float l = mat.GetFloat(Water), t = Mathf.Clamp01(l * Mathf.Clamp01(w.most)) * (Heard.Length - 1), want = w.most; int i = Math.Min(Heard.Length - 2, (int)t);
                if (l > 0.0001f) want = Mathf.Lerp(Heard[i], Heard[i + 1], t - i) / l;
                if (Math.Abs(mat.GetFloat(MaxWater) - want) > 0.0005f) mat.SetFloat(MaxWater, want);
            }
        }

        void Forget()
        {
            foreach (var k in done.Keys) if (k == null) gone.Add(k);
            foreach (var k in gone) done.Remove(k);
            gone.Clear();
        }

        void Restore()
        {
            foreach (var kv in done)
            {
                var mat = kv.Key; var w = kv.Value;
                if (mat == null) continue;
                mat.SetTexture(HeightMap, w.tex); mat.SetFloat(Invert, w.invert); mat.SetFloat(Push, w.push); mat.SetFloat(MaxWater, w.most);
                if (w.dissolve) { mat.DisableKeyword(Height); mat.EnableKeyword(Dissolve); }
            }
            done.Clear(); next = 0;
            Log.LogInfo("Switched off, worlds have the game's height maps again");
        }
    }

    // A .seh file is deflated: "SEH2", width, height, measured share (float), metres for each of the 256 levels (floats), then one byte per
    // place from the south up, stored as the difference from a guess out of three neighbours. It becomes a grey BC7 texture with mipmaps here,
    // off the main thread: a quarter of the download and of the memory it would take otherwise.
    public static class HeightFile
    {
        static readonly byte[] Near = Nearest();
        static byte[] Nearest()
        {
            var w = new[] { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 }; var n = new byte[1025];
            for (int i = 0; i <= 1024; i++) { int b = 0; for (int k = 1; k < 16; k++) if (Math.Abs(w[k] * 16 - i) < Math.Abs(w[b] * 16 - i)) b = k; n[i] = (byte)b; }
            return n;
        }

        public static byte[] Read(Stream file, out int w, out int h, out float measured, float[] metres)
        {
            byte[] a;
            using (var z = new DeflateStream(file, CompressionMode.Decompress))
            using (var r = new BinaryReader(z))
            {
                if (r.ReadUInt32() != 0x32484553) throw new InvalidDataException("not a height map");
                w = r.ReadInt32(); h = r.ReadInt32(); measured = r.ReadSingle();
                if (w < 4 || h < 4 || w > 8192 || h > 8192 || (w & (w - 1)) != 0 || (h & (h - 1)) != 0) throw new InvalidDataException("odd size " + w + "x" + h);
                for (int i = 0; i < 256; i++) metres[i] = r.ReadSingle();
                a = r.ReadBytes(w * h);
            }
            if (a.Length != w * h) throw new EndOfStreamException("file too short");
            for (int x = 1; x < w; x++) a[x] += a[x - 1];
            for (int y = 1, i = w; y < h; y++)
            {
                a[i] += a[i - w]; i++;
                for (int x = 1; x < w; x++, i++) a[i] += (byte)(a[i - 1] + a[i - w] - a[i - w - 1]);
            }
            int size = 0; for (int x = w, y = h; ; x = Math.Max(1, x / 2), y = Math.Max(1, y / 2)) { size += (x + 3) / 4 * ((y + 3) / 4) * 16; if (x == 1 && y == 1) break; }
            var o = new byte[size]; int at = 0;
            for (int x = w, y = h; ; )
            {
                Encode(a, x, y, o, ref at);
                if (x == 1 && y == 1) return o;
                int nx = Math.Max(1, x / 2), ny = Math.Max(1, y / 2), sx = x > 1 ? 1 : 0, sy = y > 1 ? x : 0; var b = new byte[nx * ny];
                for (int v = 0, k = 0; v < ny; v++) for (int u = 0; u < nx; u++) { int p = (y > 1 ? v * 2 : v) * x + (x > 1 ? u * 2 : u); b[k++] = (byte)((a[p] + a[p + sx] + a[p + sy] + a[p + sx + sy] + 2) >> 2); }
                a = b; x = nx; y = ny;
            }
        }

        // BC7 mode 6 with equal red, green and blue and full alpha
        static void Encode(byte[] a, int w, int h, byte[] o, ref int at)
        {
            var v = new int[16];
            for (int y = 0; y < h; y += 4) for (int x = 0; x < w; x += 4)
            {
                int lo = 255, hi = 0;
                for (int k = 0; k < 16; k++) { int q = v[k] = a[Math.Min(h - 1, y + (k >> 2)) * w + Math.Min(w - 1, x + (k & 3))]; if (q < lo) lo = q; if (q > hi) hi = q; }
                int p = lo < 1 ? 0 : (lo - 1) / 2, r = hi / 2, e0 = 2 * p + 1, d = Math.Max(1, 2 * r + 1 - e0);
                for (int k = 0; k < 16; k++) v[k] = Near[Math.Max(0, Math.Min(1024, (v[k] - e0) * 1024 / d))];
                if (v[0] > 7) { int t = p; p = r; r = t; for (int k = 0; k < 16; k++) v[k] = 15 - v[k]; }
                ulong A = (ulong)p, B = (ulong)r, l = 64, m = 1 | (ulong)v[0] << 1;
                for (int k = 7; k < 49; k += 14) l |= A << k | B << (k + 7);
                l |= 127ul << 49 | 127ul << 56 | 1ul << 63;
                for (int k = 1; k < 16; k++) m |= (ulong)v[k] << (4 * k);
                for (int k = 0; k < 8; k++) { o[at + k] = (byte)(l >> (8 * k)); o[at + 8 + k] = (byte)(m >> (8 * k)); }
                at += 16;
            }
        }
    }
}
