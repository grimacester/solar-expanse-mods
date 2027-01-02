// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Simple Research Changes: the Science and Education Complex.
// Every company does 100 research an hour from the first day, and the game never says where that comes from. This building on the home
// world shows it. It is free, needs nobody and no power, and carries what the game charges for research (Upkeep.cs). The
// research itself stays where the game counts it, so the numbers are the same with and without the mod, unless the player scraps the building.
// The building is never written into a save (it is taken out while the game saves and put back right after), so saves work without the mod.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Language;
using Manager;

namespace SimpleResearchChanges
{
    static class Complex
    {
        internal const string Id = "simpleresearch_complex";
        const int ItemId = -71400001; // never one of the game's own numbers
        static GroundFacilityDescriptor kind;
        static readonly System.Reflection.FieldInfo fBase = AccessTools.Field(typeof(ResearchManager), "researchPoint1PerHour");

        internal static bool Is(FacilityBaseDescriptor d) { return d != null && d.ID == Id; }

        static void Set(object o, string field, object value)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly);
                if (f != null) { f.SetValue(o, value); return; }
            }
            throw new MissingFieldException(o.GetType().Name, field);
        }

        static GroundFacilityDescriptor Kind()
        {
            if (kind != null) return kind;
            var lab = Resources.FindObjectsOfTypeAll<GroundFacilityDescriptor>().FirstOrDefault(x => x.ID == "build_lab");
            if (lab == null) return null;
            var k = UnityEngine.Object.Instantiate(lab);
            k.hideFlags = HideFlags.DontSave;
            k.name = k.ID = Id;
            k.labData = null;
            k.specialAbilityFacilityNew = ESpecialAbilityFacilityNew.None; // not a lab: nothing may count it as one
            Set(k, "facilityItemClass", null);
            Set(k, "price", new Game.UI.Windows.Elements.SpaceCraftConstructElements.ResourcePrice(new List<Game.UI.Windows.Elements.SpaceCraftConstructElements.ResourcePriceOne>(), 0));
            Set(k, "maintenanceCostPerDay", 0f);
            Set(k, "needWorkersToWork", 0);
            Set(k, "energyConsumption", 0d);
            Set(k, "canBeScrapped", true); // see Upkeep.cs
            Set(k, "canBeTurnedOff", false);
            Set(k, "blockStacking", true);
            k.resourceExplorationBonus = 0;
            var icon = Icon();
            if (icon != null)
            {
                // hover texts show the picture by its name; without our entry there, the lab's picture has to do
                if (lab.Sprite != null && !AddToTexts(icon, lab.Sprite.name)) icon.name = lab.Sprite.name;
                Set(k, "sprite", icon);
            }
            Set(k, "canBuildParameter", new CanBuildParameter()); // not the lab's "one on each body"
            return kind = k;
        }

        static Sprite Icon()
        {
            using (var s = typeof(Complex).Assembly.GetManifestResourceStream("complex-icon.png"))
            {
                if (s == null) return null;
                var m = new MemoryStream();
                s.CopyTo(m);
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = Id, hideFlags = HideFlags.DontSave };
                if (!t.LoadImage(m.ToArray())) return null;
                var icon = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(.5f, .5f), 100);
                icon.name = Id;
                icon.hideFlags = HideFlags.DontSave;
                return icon;
            }
        }

        // Gives the hover texts our picture, as large as the lab's: a small picture sheet of our own behind the game's.
        static bool AddToTexts(Sprite icon, string like)
        {
            try
            {
                var sheets = Resources.FindObjectsOfTypeAll<TMP_SpriteAsset>().Where(a => a != null && a.GetSpriteIndexFromName(like) >= 0).ToList();
                if (sheets.Count == 0) return false;
                var from = sheets[0];
                var model = from.spriteCharacterTable[from.GetSpriteIndexFromName(like)];
                var own = UnityEngine.Object.Instantiate(from);
                own.name = Id;
                own.hideFlags = HideFlags.DontSave;
                own.hashCode = TMP_TextUtilities.GetSimpleHashCode(Id);
                own.spriteSheet = icon.texture;
                own.material = new Material(from.material) { name = Id, hideFlags = HideFlags.DontSave, mainTexture = icon.texture };
                own.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(Id);
                own.fallbackSpriteAssets = new List<TMP_SpriteAsset>();
                own.spriteInfoList = new List<TMP_Sprite>();
                var glyph = new TMP_SpriteGlyph(0, model.glyph.metrics, new UnityEngine.TextCore.GlyphRect(0, 0, icon.texture.width, icon.texture.height), model.glyph.scale, 0, icon);
                own.spriteGlyphTable.Clear();
                own.spriteGlyphTable.Add(glyph);
                own.spriteCharacterTable.Clear();
                own.spriteCharacterTable.Add(new TMP_SpriteCharacter(0xFFFE, glyph) { name = Id, scale = model.scale });
                own.UpdateLookupTables();
                foreach (var a in sheets)
                {
                    if (a.fallbackSpriteAssets == null) a.fallbackSpriteAssets = new List<TMP_SpriteAsset>();
                    a.fallbackSpriteAssets.Add(own);
                }
                return true;
            }
            catch (Exception e) { Labs.Warn("Picture in hover texts", e); return false; }
        }

        static Facility Make(ObjectInfoData d)
        {
            var f = new Facility(Kind(), d, ItemId);
            // finished from the start; not through AddFacility, which would send messages and count as construction
            Set(f, "countToBuild", 1);
            Set(f, "countBuild", 1);
            Set(f, "startBuild", true);
            Set(f, "build", true);
            Set(f, "buildProgress", 1f);
            Set(f, "listBuildProgress", new List<float> { 1f });
            Set(f, "quantity", 1L);
            Set(f, "enabled", 1L);
            return f;
        }

        // Every company except the world government has one on its home world.
        internal static void Place()
        {
            if (!MonoBehaviourSingleton<GameManager>.InstanceIsNull && MonoBehaviourSingleton<GameManager>.Instance.Companies != null && Kind() != null)
                foreach (var c in MonoBehaviourSingleton<GameManager>.Instance.Companies)
                {
                    if (c == null || c.mainObjectInfo == null || c == MonoBehaviourSingleton<GameManager>.Instance.WorldGovernmentCompany || Upkeep.Gone(c)) continue;
                    var d = c.mainObjectInfo.GetObjectInfoData(c);
                    if (d == null || d.ListFacility == null || d.ListFacility.Any(f => f != null && Is(f.facilityDescriptor))) continue;
                    d.ListFacility.Add(Make(d));
                    d.MarkIsDirty(true);
                }
        }

        // A copy of the page list with the complex right after the headquarters, or first when there is none.
        internal static List<Facility> AfterHq(List<Facility> list)
        {
            var c = list == null ? null : list.FirstOrDefault(f => f != null && Is(f.facilityDescriptor));
            if (c == null) return list;
            var l = list.Where(f => f != c).ToList();
            l.Insert(l.FindIndex(f => f != null && f.facilityDescriptor != null && f.facilityDescriptor.ID == "build_hq" && f.FinishConstructionBool) + 1, c);
            return l;
        }

        internal static List<KeyValuePair<ObjectInfoData, Facility>> TakeOut(Func<Company, bool> whose = null)
        {
            var taken = new List<KeyValuePair<ObjectInfoData, Facility>>();
            if (MonoBehaviourSingleton<GameManager>.InstanceIsNull) return taken;
            foreach (var c in MonoBehaviourSingleton<GameManager>.Instance.Companies)
            {
                if (c != null && whose != null && !whose(c)) continue;
                var d = c != null && c.mainObjectInfo != null ? c.mainObjectInfo.GetObjectInfoData(c) : null;
                if (d == null || d.ListFacility == null) continue;
                foreach (var f in d.ListFacility.Where(f => f != null && Is(f.facilityDescriptor)).ToList())
                {
                    d.ListFacility.Remove(f);
                    taken.Add(new KeyValuePair<ObjectInfoData, Facility>(d, f));
                }
            }
            return taken;
        }

        static FacilityBaseDescriptor ground, station;

        // The game gives a station lab 1 an hour and a ground lab 3, for the same price and crew. Here both give what the ground lab gives.
        internal static void RaiseStationLab()
        {
            if (ground == null) ground = Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>().FirstOrDefault(d => d.ID == "build_lab");
            if (station == null) station = Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>().FirstOrDefault(d => d.ID == "module_station_lab");
            if (ground == null || station == null || ground.labData == null || station.labData == null || station.labData.bonusToResearchInPerHour >= ground.labData.bonusToResearchInPerHour) return;
            Plugin.Log.LogInfo("Station labs: " + station.labData.bonusToResearchInPerHour + " -> " + ground.labData.bonusToResearchInPerHour + " research per hour");
            station.labData.bonusToResearchInPerHour = ground.labData.bonusToResearchInPerHour;
        }

        // The game says "boosts research by 3%" on the ground and nothing at all at a station. A lab adds a plain number, so say that.
        internal static string LabText(bool atStation)
        {
            RaiseStationLab();
            var lab = atStation ? station : ground;
            return lab == null || lab.labData == null ? null : Lang.F("Adds {0} research per hour with full crew and power.", lab.labData.bonusToResearchInPerHour);
        }

        internal static string Name { get { return Lang.T("Science and Education Complex"); } }

        internal static string About
        {
            get
            {
                int n = 100;
                var p = MonoBehaviourSingleton<GameManager>.InstanceIsNull ? null : MonoBehaviourSingleton<GameManager>.Instance.Player;
                if (p != null && p.ResearchManager != null && fBase != null) n = (int)fBase.GetValue(p.ResearchManager);
                return Lang.F("The universities and research centers of your home world. All of your basic research is done here: {0} per hour, before bonuses.", n);
            }
        }
    }

    // New games, loaded games and new companies: look once a second, it is a short list.
    [HarmonyPatch(typeof(TimeController), "Update")]
    static class PlacePatch
    {
        static float next;

        static void Postfix()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 1;
            try { Complex.RaiseStationLab(); Complex.Place(); }
            catch (Exception e) { next += 60; Labs.Warn("Science and Education Complex", e); }
        }
    }

    [HarmonyPatch(typeof(LoadSaveManager), "SaveToFile")]
    static class SavePatch
    {
        [HarmonyPriority(Priority.First)]
        static void Prefix(out List<KeyValuePair<ObjectInfoData, Facility>> __state)
        {
            __state = null;
            try { __state = Complex.TakeOut(); }
            catch (Exception e) { Labs.Warn("Before saving", e); }
        }

        static void Finalizer(List<KeyValuePair<ObjectInfoData, Facility>> __state)
        {
            if (__state != null) foreach (var x in __state) x.Key.ListFacility.Add(x.Value);
        }
    }

    // The game looks the building up in its own list here, and ours isn't in it.
    [HarmonyPatch(typeof(BonusController), "GetBonusMaintenanceReduce", new[] { typeof(MyIDScriptableObject) })]
    static class UpkeepPatch
    {
        static bool Prefix(MyIDScriptableObject __0, ref float __result)
        {
            if (!Complex.Is(__0 as FacilityBaseDescriptor)) return true;
            __result = 1;
            return false;
        }
    }

    [HarmonyPatch(typeof(LEManager), "GetLocString")]
    static class TextPatch
    {
        static bool Prefix(string __0, ref string __1, ref bool __result)
        {
            if (__0 == null) return true;
            if (__0 == "build_lab_Description" || __0 == "ToolTip_build_lab" || __0 == "module_station_lab_Description")
            {
                string t = null;
                try { t = Complex.LabText(__0 == "module_station_lab_Description"); } catch (Exception e) { Labs.Warn("Lab text", e); }
                if (t == null) return true;
                __1 = t;
                __result = true;
                return false;
            }
            if (!__0.StartsWith(Complex.Id, StringComparison.Ordinal)) return true;
            if (__0 == Complex.Id) __1 = Complex.Name;
            else if (__0 == Complex.Id + "_Description") __1 = Complex.About;
            else return true;
            __result = true;
            return false;
        }
    }
}
