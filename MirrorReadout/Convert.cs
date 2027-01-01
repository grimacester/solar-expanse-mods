// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// 1.7.0: mirrors built under the game's rules and aimed at another planet (Mercury mirrors heating Mars) do almost nothing with
// realistic optics. The first time a playthrough is loaded with this version, each such mirror stack becomes a Solar Cannon
// stack with the same count and aim (the player paid about a cannon's price for them in the base game). Mirrors orbiting the
// world they aim at stay mirrors. A stack that also aims at its own planet system is left alone and logged.
// Once per playthrough: remembered by the game's own id of the playthrough with the in-game date of the conversion ([Convert] Done), so an
// older save of the same game (from before that date) is converted again, and mirrors aimed elsewhere later on purpose are not.
// Needs the Solar Cannon building (Teddit data in this mod's folder); without it nothing changes and the log says why.
// [Convert] RevertCannonsToMirrors (before unsubscribing): on load, every Solar Cannon stack of the player (built or being built)
// becomes a base-game mirror stack with the same count and aim, and that game is marked so it is never converted again. 1.19.3: also
// when none of them is aimed yet, also the ones still waiting for resources, and also those of rival companies.
// Without this mod the save would point at a building the game no longer has.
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
        internal static ConfigEntry<bool> Enabled, Revert;
        internal static ConfigEntry<string> Done;

        static object lastPlayer;
        static DateTime lastTime;
        static bool open;
        static string key;
        static bool maybeDone;    // an entry from before 1.19.3 may be about this game or about another one of the same company
        static readonly HashSet<SpaceMirrorOrShadeFacility> seen = new HashSet<SpaceMirrorOrShadeFacility>();
        static readonly HashSet<Facility> made = new HashSet<Facility>();   // cannons this load made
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
            Revert = c.Bind("Convert", "RevertCannonsToMirrors", false,
                "Before you remove this mod: true = when a game loads, every Solar Cannon you own (built or being built) becomes a base-game orbital mirror " +
                "with the same count and aim (unassigned ones aim at the body they orbit, the base game's rule); save the game afterwards. That game is also never converted to cannons again. Works with either Physics.Model.");
            Done = c.Bind("Convert", "Done", "",
                "Games already converted (the game's id=in-game date of the conversion), kept by the mod. A save older than that date is converted again; " +
                "delete a game's entry to convert it again.");
        }

        // Called from Physics.Prefix for every mirror or shade stack the game evaluates.
        internal static void Check(SpaceMirrorOrShadeFacility f)
        {
            if (f == null || (!Enabled.Value && !Revert.Value)) return;
            try
            {
                NewLoadCheck();
                if (Revert.Value || !Enabled.Value || !Physics.Realistic) return;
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
            lastPlayer = gm.Player; lastTime = now; seen.Clear(); made.Clear();
            // 1.19.3: the start date is the same for every game, so a second game of the same company counted as converted
            var cfg = gm.StartGameConfig;
            string old = (gm.Player.ID ?? "player").Replace("|", "/").Replace("=", "-").Replace(";", ",") + "|" + tc.StartDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            key = cfg != null && !string.IsNullOrEmpty(cfg.gameplayID) ? cfg.gameplayID : old;
            var map = Entries();
            DateTime when;
            maybeDone = false;
            if (Revert.Value)
            {
                open = false;
                map[key] = DateTime.MinValue.Date;   // no save of this game is older: never converted again
                Done.Value = string.Join(";", map.Select(kv => kv.Key + "=" + kv.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray());
                RevertAll();
                return;
            }
            open = !map.TryGetValue(key, out when) || now <= when;
            if (open && key != old && map.TryGetValue(old, out when) && now > when)
            {
                if (when == DateTime.MinValue.Date) { open = false; return; }   // changed back before unsubscribing
                maybeDone = true;
            }
            if (open)
            {
                map[key] = now.Date;
                Done.Value = string.Join(";", map.Select(kv => kv.Key + "=" + kv.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray());
            }
        }

        static FacilityBaseDescriptor mirror;
        static FacilityBaseDescriptor Mirror()
        {
            if (mirror != null) return mirror;
            var all = AllScriptableObjectManager.Instance != null ? AllScriptableObjectManager.Instance.AllMyIDScriptableObjects : null;
            if (all != null) foreach (var so in all) { var fd = so as FacilityBaseDescriptor; if (fd != null && fd.ID == Plugin.MirrorId) { mirror = fd; break; } }
            return mirror;
        }

        // Before 1.19.3 this ran only when the game asked a mirror, shade or aimed cannon for its strength.
        static float nextRevert;
        internal static void Tick()
        {
            if (!Revert.Value || UnityEngine.Time.unscaledTime < nextRevert || LoadSaveManager.OnExtractAllFromSaveData) return;
            nextRevert = UnityEngine.Time.unscaledTime + 3f;
            var gm = MonoBehaviourSingleton<GameManager>.InstanceIsNull ? null : MonoBehaviourSingleton<GameManager>.Instance;
            if (gm == null || gm.Player == null || MonoBehaviourSingleton<ObjectInfoManager>.InstanceIsNull || MonoBehaviourSingleton<TimeController>.InstanceIsNull) return;
            try { NewLoadCheck(); RevertAll(true); }
            catch (Exception e) { if (warned++ < 5) Plugin.Log.LogWarning("cannon revert: " + e); }
        }

        static IEnumerable<ObjectInfoData> AllData()
        {
            var oim = MonoBehaviourSingleton<ObjectInfoManager>.Instance;
            if (oim == null || oim.allObjectInfos == null) yield break;
            foreach (var o in oim.allObjectInfos.ToArray())
                if (o != null && o.ObjectsInfoData != null) foreach (var d in o.ObjectsInfoData.ToArray()) if (d != null) yield return d;
        }

        static void RevertAll(bool again = false)
        {
            var md = Mirror();
            var datas = AllData().ToList();
            if (md == null || datas.Count == 0) { if (!again) Plugin.Log.LogWarning("cannon revert: " + (md == null ? "base-game mirror not found" : "no player data yet") + "; nothing changed"); return; }
            int stacks = 0; long units = 0; var places = new List<string>();
            var redraw = new List<ObjectInfoData>();
            foreach (var d in datas)
            {
                if (d.ListProductionQuery != null) foreach (var q in d.ListProductionQuery)
                {
                    var qd = q != null ? q.MyIDScriptableObjectProductionItem as FacilityBaseDescriptor : null;
                    if (qd == null || qd.ID != Plugin.CannonId) continue;
                    q.MyIDScriptableObjectProductionItem = md;
                    if (d.DictionaryFacilityNotYetPayCash != null && d.DictionaryFacilityNotYetPayCash.TryGetValue(q, out var w8) && w8 != null) Swap(w8, md, Plugin.MirrorId);
                    stacks++; units += q.countToBuild;
                    if (d.ObjectInfo != null && !places.Contains(Name(d.ObjectInfo))) places.Add(Name(d.ObjectInfo));
                }
                var facs = listFacility(d);
                if (facs == null) continue;
                foreach (var f in facs)
                {
                    if (f == null || f.facilityDescriptor == null || f.facilityDescriptor.ID != Plugin.CannonId) continue;
                    CannonTargets.RestoreDefault(f as SpaceMirrorOrShadeFacility);   // 1.9.0: the base game has no unassigned mirrors
                    Swap(f, md, Plugin.MirrorId);
                    stacks++; units += f.Quantity;
                    string w = d.ObjectInfo != null ? Name(d.ObjectInfo) : "?";
                    if (!places.Contains(w)) places.Add(w);
                    if (!redraw.Contains(d)) redraw.Add(d);
                }
            }
            if (stacks == 0 && again) return;
            string text = stacks == 0 ? "cannon revert: no Solar Cannons in this game"
                : "cannon revert: " + units + " Solar Cannons (" + stacks + " stacks, built or being built) at " + string.Join(", ", places.ToArray()) +
                  " are base-game orbital mirrors again, same count and aim. Save the game before removing Realistic Mirrors and Shades.";
            foreach (var d in redraw) MirrorStationKeeping.ExtraModelsPatch.DrawMirrors(d, md);
            Plugin.Log.LogInfo(text);
            var place = redraw.Count > 0 ? redraw[0].ObjectInfo : datas[0].ObjectInfo;
            if (stacks > 0 && place != null) Notice(place, text.Substring("cannon revert: ".Length));
        }

        static void Swap(Facility f, FacilityBaseDescriptor d, string id)
        {
            var tr = Traverse.Create(f);
            tr.Field("facilityDescriptor").SetValue(d);
            tr.Field("productionItemType").SetValue(d);
            tr.Field("idProductionItemType").SetValue(id);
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
            // cannons elsewhere: this is the game the old entry was about, and these mirrors were aimed away on purpose later
            if (maybeDone && AllData().Any(x => listFacility(x) != null && listFacility(x).Any(y => y != null && y.facilityDescriptor != null && y.facilityDescriptor.ID == Plugin.CannonId && y != f && !made.Contains(y)))) return;
            Swap(f, cd, Plugin.CannonId);
            made.Add(f);
            MirrorStationKeeping.ExtraModelsPatch.Recheck(d);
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
