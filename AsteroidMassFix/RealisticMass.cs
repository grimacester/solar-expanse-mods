// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Asteroid Mass Fix: realistic mass and size for randomly spawned asteroids.
// The game gives every spawned asteroid a random mass (10^(-16..-8) x 1e24 kg), unrelated to its deposits, and no
// physical size of its own. So how many pushers it needs (Atlas count) is a dice roll: a rock rich in deposits can
// need 1 Atlas and a poor one 20. This gives each spawned asteroid:
//   radius from its deposit total (the game's named bodies hold about 17,900 t of deposits per km of radius),
//   mass = class density x volume, plus a random share of junk rock unrelated to the deposits,
//   physical radius recomputed from that mass, so size and mass agree.
// The game's own push formula then turns the mass into the pusher count. Built-in asteroids (Ceres, Vesta...)
// already carry real masses and are left alone. The deposit total is remembered the first time a body is seen,
// so mining it later does not make it lighter. Cfg PushMass.Model = Game turns all of this off.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Game.Info;
using UnityEngine;

namespace AsteroidMassFix
{
    static class RealisticMass
    {
        internal static ConfigEntry<string> Model;
        internal static ConfigEntry<double> DepositPerKm, JunkMin, JunkMax, LargeDeposit, LargeJunkMax, MinDeposit, FullMiningFactor, PushCurve, PushAnchor;
        internal static ConfigEntry<double> DIcy, DCarbon, DStone, DMetal, DVestoid, DDark, DHelium3, DOther;
        internal static ConfigEntry<bool> LogBodies;

        internal static bool On { get { return Model != null && Model.Value == "Realistic"; } }

        internal static void Bind(ConfigFile c)
        {
            Model = c.Bind("PushMass", "Model", "Realistic", new ConfigDescription(
                "How heavy spawned asteroids are for pushing (Atlas count). Realistic = from the deposit total, the class density and random junk rock. Game = the game's random mass.",
                new AcceptableValueList<string>("Realistic", "Game")));
            DepositPerKm = c.Bind("PushMass", "DepositTonnesPerKmRadius", 17900.0, "Deposit total per km of radius (the ratio of the game's named bodies, e.g. Ceres 8.4 Mt at 470 km).");
            JunkMin = c.Bind("PushMass", "JunkMin", 0.0, "Least extra junk rock, as a share of the deposit-based mass (0 = none).");
            JunkMax = c.Bind("PushMass", "JunkMax", 3.0, "Most extra junk rock, as a share of the deposit-based mass (3 = up to 4x as heavy). Rolled once per asteroid.");
            LargeDeposit = c.Bind("PushMass", "LargeBodyDepositTonnes", 1000000.0, "Bodies with at least this deposit total (about 110 km asteroid size and up) are big enough to be one solid world, not a rubble pile: their junk rock is capped by LargeBodyJunkMax.");
            LargeJunkMax = c.Bind("PushMass", "LargeBodyJunkMax", 0.2, "Most extra junk rock for large bodies (0.2 = up to 1.2x as heavy, asteroid size up to +6%). Keeps the Kuiper giants (Outer Belts) and named bodies near their real asteroid size.");
            MinDeposit = c.Bind("PushMass", "MinDepositTonnes", 1000.0, "Deposit total used for a body that has none left when first seen.");
            DIcy = c.Bind("Density", "CentaursAndKuiper", 1200.0, "kg/m3 for Outer Belts Centaurs and Kuiper Belt bodies (ice and rock).");
            DCarbon = c.Bind("Density", "Carbon", 1400.0, "kg/m3, C-type.");
            DStone = c.Bind("Density", "Stone", 2700.0, "kg/m3, S-type.");
            DMetal = c.Bind("Density", "Metal", 4500.0, "kg/m3, M-type.");
            DVestoid = c.Bind("Density", "Vestoid", 3000.0, "kg/m3, V-type.");
            DDark = c.Bind("Density", "Dark", 1300.0, "kg/m3, D-type.");
            DHelium3 = c.Bind("Density", "Helium3", 1500.0, "kg/m3, helium-3 asteroids (volatile-rich).");
            DOther = c.Bind("Density", "Other", 2000.0, "kg/m3, anything else.");
            PushCurve = c.Bind("PushMass", "PushCurveExponent", 1.52, "Pusher count is taken for anchor x (mass / anchor)^this. 1 = the game's curve; 1.52 keeps Ceres at 33 Atlas and turns 19 into 12 for smaller rocks. Applies to every asteroid.");
            PushAnchor = c.Bind("PushMass", "PushCurveAnchorKg", 9.38e20, "Mass (kg) whose pusher count stays as in the game (Ceres).");
            FullMiningFactor = c.Bind("PushMass", "QualityFullMiningFactor", 0.5, "Mining factor that counts as a 100% deposit grade in the Quality line (best surface deposits are 0.3-0.5).");
            LogBodies = c.Bind("Debug", "LogBodies", true, "Log one line per asteroid when its mass is set.");
            if (On) AppDomain.CurrentDomain.SetData("se.asteroidmassfix.realistic", true);   // Outer Belts then leaves masses alone
        }

        // ---- first-seen deposit totals, kept across sessions ----
        static readonly Dictionary<string, double> seen = new Dictionary<string, double>();
        static string storePath;
        internal static void LoadStore()
        {
            storePath = Path.Combine(Paths.ConfigPath, "AsteroidMassFix.deposits.txt");
            try
            {
                if (File.Exists(storePath))
                    foreach (var line in File.ReadAllLines(storePath))
                    {
                        var p = line.Split('\t'); double v;
                        if (p.Length == 2 && double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) seen[p[0]] = v;
                    }
                Plugin.Log.LogInfo("Push mass: " + seen.Count + " remembered deposit totals");
            }
            catch (Exception e) { Plugin.Log.LogWarning("Push mass store not read: " + e.Message); }
        }
        static void Remember(string key, double d)
        {
            seen[key] = d;
            try { File.AppendAllText(storePath, key + "\t" + d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + Environment.NewLine); }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Push mass store not written: " + e.Message); }
        }

        // ---- state ----
        internal static bool loading;
        static readonly HashSet<ObjectInfo> done = new HashSet<ObjectInfo>();
        static readonly Dictionary<int, object> created = new Dictionary<int, object>();
        static int createdCount = -1, warned, logged;
        static object company; static Data.ScriptableObject.SpacecraftType atlas;

        static readonly AccessTools.FieldRef<ObjectInfo, float?> fDiameter = AccessTools.FieldRefAccess<ObjectInfo, float?>("diameter");
        static readonly AccessTools.FieldRef<ObjectInfo, double?> fCopyRadius = AccessTools.FieldRefAccess<ObjectInfo, double?>("copyRadiusOld");
        static readonly AccessTools.FieldRef<ObjectInfo, double?> fMassFrozen = AccessTools.FieldRefAccess<ObjectInfo, double?>("masBeforeDeleteNBody");
        static readonly System.Reflection.MethodInfo howMuch = AccessTools.Method(typeof(ObjectInfo), "AsteroidCanBePushHowMuch");

        static object Manager()
        {
            var p = AccessTools.Property(typeof(Manager.ObjectInfoManager).BaseType, "Instance");
            return p == null ? null : p.GetValue(null, null);
        }

        // id -> InGameChangeSystemDataCreatedObject for spawned asteroids
        static void RefreshCreated(object mgr)
        {
            var sys = Traverse.Create(mgr).Field("inGameChangeSystemData").GetValue();
            var list = sys == null ? null : Traverse.Create(sys).Field("listCreatedObject").GetValue() as IList;
            if (list == null || list.Count == createdCount) return;
            created.Clear();
            foreach (var e in list)
            {
                if (e == null) continue;
                var t = Traverse.Create(e);
                if (t.Field("createdObjectType").GetValue<int>() != 2) continue;
                created[t.Field("idObjectInfo").GetValue<int>()] = e;
            }
            createdCount = list.Count;
        }

        static double Density(ObjectInfo o, string subType)
        {
            var g = o.parentObjectInfoGropup;
            int gid = g == null ? -1 : Traverse.Create(g).Field("idObjectInfoGroups").GetValue<int>();
            string id = o.idTranslation ?? "";
            if (gid == 101 || gid == 102 || id.StartsWith("CEN-") || id.StartsWith("KBO-")) return DIcy.Value;
            string s = subType ?? "";
            if (s.Contains("Carbon")) return DCarbon.Value;
            if (s.Contains("Stone")) return DStone.Value;
            if (s.Contains("Metal")) return DMetal.Value;
            if (s.Contains("Vestoid")) return DVestoid.Value;
            if (s.Contains("Dark")) return DDark.Value;
            if (s.Contains("Helium3")) return DHelium3.Value;
            return DOther.Value;
        }

        // Stable 0..1 from the body's key, so the junk roll is the same every load.
        static double Roll(string key)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char ch in key) { h ^= ch; h *= 16777619; }
                h ^= h >> 15; h *= 2246822519; h ^= h >> 13;
                return (h & 0xFFFFFF) / (double)0x1000000;
            }
        }

        // Sets mass and size of one asteroid if it is a spawned one and the save is loaded.
        internal static void Ensure(ObjectInfo o)
        {
            if (!On || loading || o == null || done.Contains(o)) return;
            try
            {
                int type = (int)Traverse.Create(o).Field("objectTypes").GetValue<Data.EObjectTypes>();
                if (type != 2) { done.Add(o); return; }
                var mgr = Manager(); if (mgr == null) return;
                RefreshCreated(mgr);
                object entry;
                if (!created.TryGetValue(o.id, out entry)) { done.Add(o); return; }   // built-in asteroid: real mass already
                var rows = o.ListRowResourcesData;
                if (rows == null) return;   // deposits not there yet
                string subType = Traverse.Create(entry).Field("subTypeID").GetValue<string>();
                string key = o.id + "|" + (o.idTranslation ?? "");
                double dep, now = Plugin.Deposits(o);
                bool remembered = seen.TryGetValue(key, out dep);
                if (!remembered)
                {
                    if (now > 0) { dep = now; Remember(key, dep); }
                    else dep = MinDeposit.Value;
                }
                double rho = Density(o, subType);
                double jMax = dep >= LargeDeposit.Value ? Math.Min(JunkMax.Value, LargeJunkMax.Value) : JunkMax.Value;   // big bodies: little junk
                double jMin = Math.Min(JunkMin.Value, jMax);
                double junk = jMin + Roll(key) * Math.Max(0, jMax - jMin);
                double rDep = dep / DepositPerKm.Value * 1000.0;                       // m
                double mass = rho * 4.0 / 3.0 * Math.PI * rDep * rDep * rDep * (1 + junk); // kg
                double r = rDep * Math.Pow(1 + junk, 1.0 / 3.0);                        // m

                var nb = o.NBody;
                if (nb != null) nb.mass = (float)(mass / 1e24);
                if (fMassFrozen(o).HasValue) fMassFrozen(o) = mass;          // pushed into a planet's orbit: the game froze the mass
                fDiameter(o) = (float)(2 * r / 1000.0);                      // km
                if (fCopyRadius(o).HasValue) fCopyRadius(o) = r;
                if (o.SolarBody != null) o.SolarBody.radiusKm = (float)(r / 1000.0);
                done.Add(o);
                info[o] = new Info { deposit = dep, rho = rho, junk = junk, radius = r, mass = mass, type = ShortType(o, subType) };

                if (LogBodies.Value && logged++ < 600)
                {
                    int n = Count(o);
                    Plugin.Log.LogInfo(string.Format("Push mass {0}: deposit total {1:N0} t{2}, {3} {4:N0} kg/m3, junk +{5:0}%, radius {6:0.##} km, mass {7:E2} kg -> {8} Atlas",
                        o.ObjectName, dep, remembered ? "" : (now > 0 ? " (first seen)" : " (none left; minimum)"), ShortType(o, subType), rho, junk * 100, r / 1000, mass, n < 0 ? "?" : n.ToString()));
                }
            }
            catch (Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("Push mass for " + (o == null ? "?" : o.ObjectName) + " skipped: " + e.Message); }
        }

        static string ShortType(ObjectInfo o, string s)
        {
            var id = o.idTranslation ?? "";
            if (id.StartsWith("CEN-") || id.StartsWith("KBO-")) return "icy";
            if (string.IsNullOrEmpty(s)) return "?";
            int dot = s.LastIndexOf('.'); return dot >= 0 ? s.Substring(dot + 1) : s;
        }

        static int Count(ObjectInfo o)
        {
            try
            {
                if (company == null)
                {
                    var gm = AccessTools.Property(typeof(Manager.GameManager).BaseType, "Instance").GetValue(null, null);
                    company = gm == null ? null : Traverse.Create(gm).Property("Player").GetValue();
                }
                if (atlas == null) atlas = Resources.FindObjectsOfTypeAll<Data.ScriptableObject.SpacecraftType>().FirstOrDefault(x => x != null && x.name == "Atlas");
                if (company == null || atlas == null || howMuch == null) return -1;
                return (int)howMuch.Invoke(o, new object[] { company, atlas });
            }
            catch { return -1; }
        }

        // Every spawned asteroid, a few at a time, so lists show the right counts without being opened first.
        internal static void Tick()
        {
            if (!On || loading) return;
            var mgr = Manager(); if (mgr == null) return;
            var all = Traverse.Create(mgr).Field("allObjectInfos").GetValue<List<ObjectInfo>>();
            if (all == null || all.Count < 50) return;
            int before = done.Count;
            foreach (var o in all.ToList()) Ensure(o);
            if (done.Count > before && LogBodies.Value) Plugin.Log.LogInfo("Push mass: " + (done.Count - before) + " asteroids checked (" + done.Count + " this session)");
        }

        internal static void Reset() { done.Clear(); info.Clear(); createdCount = -1; company = null; }

        internal class Info { public double deposit, rho, junk, radius, mass; public string type; }
        internal static readonly Dictionary<ObjectInfo, Info> info = new Dictionary<ObjectInfo, Info>();

        // Lines added under the game's mass tooltip on the asteroid page.
        internal static string TooltipLines(ObjectInfo o)
        {
            Info i;
            if (!On || o == null || !info.TryGetValue(o, out i)) return null;
            double rock = 1.0 / (1.0 + i.junk);   // deposit-bearing rock vs junk rock
            // Deposit grade: how easy the deposits are to get at (mining factor, deposit-weighted, vs the best surface deposits).
            double sum = 0, good = 0;
            var rows = o.ListRowResourcesData;
            if (rows != null) foreach (var d in rows) if (d != null && d.Value > 0) { sum += d.Value; object mfo = d.MiningFactor; double mf = mfo == null ? 0 : Convert.ToDouble(mfo); good += d.Value * Math.Min(1.0, Math.Max(0.0, mf / FullMiningFactor.Value)); }
            double g = sum > 0 ? good / sum : 0;
            double q = g * rock;
            string grade = q >= 0.5 ? "RICH" : q >= 0.25 ? "FAIR" : q >= 0.1 ? "POOR" : "JUNK";
            string col = q >= 0.5 ? "#6BD66B" : q >= 0.25 ? "#E8D44D" : q >= 0.1 ? "#E89A3C" : "#E05555";
            return string.Format("\n<color={0}>Quality {1:0}% [{2}]</color>", col, q * 100, grade);
        }
    }

    [HarmonyPatch(typeof(Game.UI.Windows.Elements.ObjectInfoElements.UIBasicInfo), "UpdateToolTip")]
    static class MassTooltipPatch
    {
        static int warned;
        static void Postfix(Game.UI.Windows.Elements.ObjectInfoElements.UIBasicInfo __instance)
        {
            try
            {
                var t = Traverse.Create(__instance);
                var o = t.Field("objectInfo").GetValue<ObjectInfo>();
                var extra = RealisticMass.TooltipLines(o) + ImpactLimit.TooltipLine(o);
                if (string.IsNullOrEmpty(extra)) return;
                var tip = t.Field("showToolTipMass").GetValue();
                if (tip == null) return;
                var p = Traverse.Create(tip).Property("CustomTextFromCode");
                var text = p.GetValue<string>() ?? "";
                if (!text.Contains("Quality:") && !text.EndsWith(extra)) p.SetValue(text + extra);
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Mass tooltip skipped: " + e.Message); }
        }
    }

    // The pusher count and the push check: make sure the mass is ours before the game reads it.
    [HarmonyPatch(typeof(ObjectInfo), "AsteroidCanBePushHowMuch")]
    static class HowMuchPatch { static void Prefix(ObjectInfo __instance) { RealisticMass.Ensure(__instance); } }

    // Same check as the game (p1 x n x p2^clamp(n/2) / mass > p3), with each pusher moving PushPerAtlas times more.
    [HarmonyPatch(typeof(ObjectInfo), "AsteroidCanBePush")]
    static class CanPushPatch
    {
        static int warned;
        static bool Prefix(ObjectInfo __instance, Data.ScriptableObject.SpacecraftType __1, int __2, ref bool __result)
        {
            RealisticMass.Ensure(__instance);
            double p = RealisticMass.PushCurve == null ? 1 : RealisticMass.PushCurve.Value;
            double anchor = RealisticMass.PushAnchor == null ? 9.38e20 : RealisticMass.PushAnchor.Value;
            if (p == 1 || anchor <= 0 || __1 == null) return true;
            try
            {
                int type = (int)Traverse.Create(__instance).Field("objectTypes").GetValue<Data.EObjectTypes>();
                if (type != 2 && type != 7) { __result = false; return false; }
                float ex = Mathf.Clamp(__2 / 2f, __1.asteroidPullingParameterMin, __1.asteroidPullingParameterMax);
                // Push effort follows the real mass on a curve pinned at Ceres: Ceres-sized bodies need what they always
                // did, smaller rocks get easier faster than the game's own curve (exponent > 1).
                double mass = anchor * Math.Pow(Math.Max(__instance.Mass, 1) / anchor, p);
                __result = __1.asteroidPullingParameter1 * __2 * Math.Pow(__1.asteroidPullingParameter2, ex) / mass > __1.asteroidPullingParameter3;
                return false;
            }
            catch (Exception e) { if (warned++ < 3) Plugin.Log.LogWarning("Push check left to the game: " + e.Message); return true; }
        }
    }

    // Deposits are swapped in while a save loads; wait until it is done.
    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "BeforeLoadState")]
    static class MassBeforeLoad { static void Prefix() { RealisticMass.loading = true; RealisticMass.Reset(); } }

    [HarmonyPatch(typeof(Manager.ObjectInfoManager), "AfterLoadState")]
    static class MassAfterLoad
    {
        static void Postfix()
        {
            RealisticMass.loading = false;
            try { RealisticMass.Tick(); } catch (Exception e) { Plugin.Log.LogWarning("Push mass after load: " + e.Message); }
        }
    }
}
