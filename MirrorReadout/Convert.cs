// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.7.0: mirrors built under the game's rules and aimed at another planet (Mercury mirrors heating Mars) do almost nothing with
// realistic optics. The first time a playthrough is loaded with this version, each such mirror stack becomes a Solar Cannon
// stack with the same count and aim (the player paid about a cannon's price for them in the base game). Mirrors orbiting the
// world they aim at stay mirrors. A stack that also aims at its own planet system is left alone and logged.
// Once per playthrough: remembered by company and start date with the in-game date of the conversion ([Convert] Done), so an
// older save of the same game (from before that date) is converted again, and mirrors aimed elsewhere later on purpose are not.
// Needs the Solar Cannon building (Teddit data in this mod's folder); without it nothing changes and the log says why.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Game.ObjectInfoDataScripts.CustomFacilitiesAndModules;
using Data.ScriptableObject;
using Manager;
using ScriptableObjectScripts;

namespace MirrorReadout
{
    static class MirrorConvert
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<string> Done;

        static object lastPlayer;
        static DateTime lastTime;
        static bool open;
        static string key;
        static readonly HashSet<SpaceMirrorOrShadeFacility> seen = new HashSet<SpaceMirrorOrShadeFacility>();
        static FacilityBaseDescriptor cannon;
        static bool noCannonLogged;
        static int warned;
        static readonly AccessTools.FieldRef<ObjectInfoData, List<Facility>> listFacility = AccessTools.FieldRefAccess<ObjectInfoData, List<Facility>>("listFacility");

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind("Convert", "OffTargetMirrorsToCannons", true,
                "Realistic model: the first time a game is loaded with this mod, mirror stacks aimed only at other planets (built under the game's rules, " +
                "e.g. Mercury mirrors heating Mars) become Solar Cannons with the same count and aim. Mirrors orbiting the world they aim at stay mirrors. " +
                "Needs the Solar Cannon building (Teddit). false = never convert.");
            Done = c.Bind("Convert", "Done", "",
                "Games already converted (company|start date=in-game date of the conversion), kept by the mod. A save older than that date is converted again; " +
                "delete a game's entry to convert it again.");
        }

        // Called from Physics.Prefix for every mirror or shade stack the game evaluates.
        internal static void Check(SpaceMirrorOrShadeFacility f)
        {
            if (f == null || !Enabled.Value) return;
            try
            {
                NewLoadCheck();
                if (!open || !seen.Add(f)) return;
                Consider(f);
            }
            catch (Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("mirror conversion skipped: " + e.Message); }
        }

        static void NewLoadCheck()
        {
            var gm = MonoBehaviourSingleton<GameManager>.Instance;
            var tc = MonoBehaviourSingleton<TimeController>.Instance;
            if (gm == null || tc == null || gm.Player == null) return;
            DateTime now = tc.CurrentTime;
            if (ReferenceEquals(gm.Player, lastPlayer) && now >= lastTime) { lastTime = now; return; }
            lastPlayer = gm.Player; lastTime = now; seen.Clear();
            key = (gm.Player.ID ?? "player").Replace("|", "/").Replace("=", "-").Replace(";", ",") + "|" + tc.StartDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var map = Entries();
            DateTime when;
            open = !map.TryGetValue(key, out when) || now <= when;
            if (open)
            {
                map[key] = now.Date;
                Done.Value = string.Join(";", map.Select(kv => kv.Key + "=" + kv.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray());
            }
        }

        static Dictionary<string, DateTime> Entries()
        {
            var d = new Dictionary<string, DateTime>();
            foreach (var part in (Done.Value ?? "").Split(';'))
            {
                int eq = part.LastIndexOf('=');
                DateTime t;
                if (eq > 0 && DateTime.TryParseExact(part.Substring(eq + 1).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) d[part.Substring(0, eq).Trim()] = t;
            }
            return d;
        }

        static FacilityBaseDescriptor Cannon()
        {
            if (cannon != null) return cannon;
            var all = AllScriptableObjectManager.Instance != null ? AllScriptableObjectManager.Instance.AllMyIDScriptableObjects : null;
            if (all != null) foreach (var so in all) { var fd = so as FacilityBaseDescriptor; if (fd != null && fd.ID == Plugin.CannonId) { cannon = fd; break; } }
            return cannon;
        }

        static void Consider(SpaceMirrorOrShadeFacility f)
        {
            var desc = f.facilityDescriptor;
            if (desc == null || desc.ID != Plugin.MirrorId || desc.specialAbilityParameter < 0) return;
            var d = f.ObjectInfoData;
            ObjectInfo at = d != null ? d.ObjectInfo : null;
            if (at == null || f.Quantity <= 0) return;
            var home = Physics.Root(at);
            long away = 0, near = 0;
            var names = new List<string>();
            foreach (var t in f.Targets)
            {
                if (t == null || t.mirrorsCount <= 0) continue;
                ObjectInfo o = t.target;
                if (o == null) continue;
                if (Physics.Root(o) == home) near += t.mirrorsCount;
                else { away += t.mirrorsCount; names.Add(Name(o)); }
            }
            if (away <= 0) return;
            string where = Name(at), comp = d.company != null ? d.company.ToString() : "?";
            if (near > 0)
            {
                Plugin.Log.LogInfo("mirror conversion: " + f.Quantity + " mirrors at " + where + " (" + comp + ") aim both at their own planet system and at " +
                                   string.Join(", ", names.ToArray()) + "; left as mirrors (re-aim them, or build Solar Cannons for the far targets)");
                return;
            }
            var cd = Cannon();
            if (cd == null)
            {
                if (!noCannonLogged) Plugin.Log.LogWarning("mirror conversion: mirrors aimed at other planets found (" + where + " -> " + string.Join(", ", names.ToArray()) +
                                                            "), but the Solar Cannon building is not loaded (needs Teddit), so they stay mirrors and deliver almost nothing");
                noCannonLogged = true;
                return;
            }
            foreach (var other in listFacility(d))
                if (other != null && other != f && other.facilityDescriptor != null && other.facilityDescriptor.ID == Plugin.CannonId)
                {
                    Plugin.Log.LogInfo("mirror conversion: " + where + " already has Solar Cannons; its " + f.Quantity + " mirrors aimed at " + string.Join(", ", names.ToArray()) + " are left as mirrors");
                    return;
                }
            var tr = Traverse.Create(f);
            tr.Field("facilityDescriptor").SetValue(cd);
            tr.Field("productionItemType").SetValue(cd);
            tr.Field("idProductionItemType").SetValue(Plugin.CannonId);
            string text = f.Quantity + " orbital " + (f.Quantity == 1 ? "mirror" : "mirrors") + " at " + where + " aimed at " + string.Join(", ", names.ToArray()) +
                          " became Solar " + (f.Quantity == 1 ? "Cannon" : "Cannons") + ": sunlight from a mirror spreads out long before it reaches another planet, a cannon's beam does not.";
            Plugin.Log.LogInfo("mirror conversion (" + comp + "): " + text);
            if (d.company != null && ReferenceEquals(d.company, MonoBehaviourSingleton<GameManager>.Instance.Player)) Notice(at, text);
        }

        static string Name(ObjectInfo o) { try { return o.ObjectName; } catch { return o.idTranslation ?? "?"; } }

        static void Notice(ObjectInfo at, string words)
        {
            try
            {
                var nm = MonoBehaviourSingleton<NotificationManager>.Instance;
                var src = nm != null ? nm.GetNotification((ENotificationActionAfterClick)30) : null;
                var text = AccessTools.Field(typeof(NotificationData), "notification");
                if (src == null || text == null) return;
                var note = UnityEngine.Object.Instantiate(src);
                text.SetValue(note, words.Replace("{", "(").Replace("}", ")"));
                note.addExtraText = false;
                nm.ShowNotification(note, MonoBehaviourSingleton<GameManager>.Instance.Player, at, null, new object[0]);
            }
            catch (Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("mirror conversion notice: " + e.Message); }
        }
    }
}
