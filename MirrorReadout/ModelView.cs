// The building icons and the turning 3D picture in the building's info window, so that both show the new mirror and cannon.
// The cannon's icon comes from the Teddit part of the mod (icons\cannon.png). The mirror's icon is painted over the game's own texture,
// which its lists, windows and texts all share.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Data.ScriptableObject;
using Game.UI.Windows.Windows;
using HarmonyLib;
using MirrorStationKeeping;
using UnityEngine;

namespace MirrorReadout
{
    static class ModelView
    {
        const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        internal const int Hooks = 2;
        static GameObject shelf, mirrorView, cannonView;
        static Texture2D icon; static Sprite iconSprite; static bool noIcon, told;
        static FieldInfo shown;

        internal static int Init(Harmony h)
        {
            int ok = 0;
            try
            {
                shown = AccessTools.Field(typeof(ThreeDObjectView), "currentlyDisplayedObject");
                h.Patch(AccessTools.Method(typeof(ThreeDObjectView), "InitializeSingleton"), prefix: new HarmonyMethod(typeof(ModelView), "All"));
                h.Patch(AccessTools.Method(typeof(ThreeDObjectView), "Show"), postfix: new HarmonyMethod(typeof(ModelView), "Dress"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Info window model hook failed: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(FacilityInfoWindow), "SetData", new[] { typeof(FacilityBaseDescriptor), typeof(bool) }), prefix: new HarmonyMethod(typeof(ModelView), "One"));
                ok++;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Info window hook failed: " + e.Message); }
            return ok;
        }

        static void One(FacilityBaseDescriptor __0) { if (__0 != null && (__0.ID == Plugin.MirrorId || Plugin.IsCannon(__0))) All(); }

        internal static void All()
        {
            try
            {
                FacilityBaseDescriptor mirror = null, cannon = null;
                foreach (var d in Resources.FindObjectsOfTypeAll<FacilityBaseDescriptor>()) if (d != null) { if (d.ID == Plugin.MirrorId) mirror = d; else if (Plugin.IsCannon(d)) cannon = d; }
                if (mirror == null) return;
                Icon(mirror);
                if (cannon != null) CannonModel.Ensure(cannon);
                string from = "";
                if (MirrorModel.On) from += Own(mirror, mirror, ref mirrorView, "MirrorView");
                if (cannon != null && SolarCannonModel.On) from += Own(cannon, mirror, ref cannonView, "CannonView");
                if (from != "") Plugin.Log.LogInfo("Info window:" + from);
            }
            catch (Exception e) { Plugin.Log.LogWarning("Icons and info window models: " + e); }
        }

        // Gives a building a copy of the game's mirror as its picture, one for each building: the window keeps one object per prefab.
        static string Own(FacilityBaseDescriptor d, FacilityBaseDescriptor mirror, ref GameObject view, string name)
        {
            var mode = typeof(FacilityBaseDescriptor).GetField("modeThreeDView", F);
            if (view == null)
            {
                var old = mirror.ThreeDViewPrefab;
                if (old == null) return "";
                if (shelf == null) { shelf = new GameObject("MirrorsAndShadesViews") { hideFlags = HideFlags.HideAndDontSave }; shelf.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(shelf); }
                view = UnityEngine.Object.Instantiate(old, shelf.transform, false);
                view.name = name;
            }
            if (d.ThreeDViewPrefab == view) return "";
            mode.SetValue(d, mode.GetValue(mirror));
            typeof(FacilityBaseDescriptor).GetField((int)mode.GetValue(d) == 1 ? "threeDViewPrefab" : "threeDViewInSpace", F).SetValue(d, view);
            return " " + name + " ready.";
        }

        static void Dress(ThreeDObjectView __instance, GameObject __0)
        {
            if (__0 == null || (__0 != mirrorView && __0 != cannonView)) return;
            try
            {
                var host = shown.GetValue(__instance) as GameObject;
                if (host == null) return;
                bool cannon = __0 == cannonView; var name = cannon ? "SolarCannon" : "SpaceMirror";
                if (host.transform.Find(name) == null)
                {
                    var box = new Bounds(); bool any = false;
                    foreach (var r in host.GetComponentsInChildren<MeshRenderer>()) if (r.enabled) { if (any) box.Encapsulate(r.bounds); else box = r.bounds; any = true; }
                    if (!any) return;
                    var go = cannon ? SolarCannonModel.Dress(host) : MirrorModel.Dress(host);
                    float size = Mathf.Max(box.size.x, Mathf.Max(box.size.y, box.size.z)), units = cannon ? 12.2f : 14.8f, unit = Mathf.Max(1e-9f, Mathf.Abs(host.transform.lossyScale.x));
                    go.localScale = Vector3.one * (size / units / unit); go.position = box.center;
                    foreach (var g in go.GetComponentsInChildren<LODGroup>(true)) g.RecalculateBounds();
                    Plugin.Log.LogInfo("Info window: new " + (cannon ? "cannon" : "mirror") + " model shown, " + size.ToString("0.###") + " units");
                }
                var up = host.transform.parent != null ? host.transform.parent.up : Vector3.up;
                var sun = Vector3.ProjectOnPlane((Vector3)Shader.GetGlobalVector("SystemCenterPosition") - host.transform.position, up);
                if (sun.sqrMagnitude < 1e-6f) sun = host.transform.parent != null ? host.transform.parent.forward : Vector3.forward;
                sun.Normalize();
                if (cannon) SolarCannonModel.Pose(host, sun, up); else host.transform.rotation = Quaternion.LookRotation(sun, up);
            }
            catch (Exception e) { if (!told) { told = true; Plugin.Log.LogWarning("Info window model: " + e); } }
        }

        // ---- the mirror's icon ----

        static void Icon(FacilityBaseDescriptor mirror)
        {
            if (noIcon) return;
            var field = typeof(FacilityBaseDescriptor).GetField("sprite", F); var now = field != null ? field.GetValue(mirror) as Sprite : null;
            if (now == null || now == iconSprite || now.texture == null) return;
            var tex = now.texture;
            if (icon == null)
            {
                byte[] png;
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("mirror_icon.png")) using (var m = new MemoryStream()) { s.CopyTo(m); png = m.ToArray(); }
                icon = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "MirrorIcon", hideFlags = HideFlags.HideAndDontSave };
                if (!ImageConversion.LoadImage(icon, png, false)) { noIcon = true; Plugin.Log.LogWarning("Mirror icon did not load"); return; }
                icon.wrapMode = TextureWrapMode.Clamp;
                bool same = icon.width == tex.width && icon.height == tex.height && tex.format == TextureFormat.DXT5 && icon.mipmapCount == tex.mipmapCount && (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) != 0;
                if (same) { icon.Compress(true); icon.Apply(false, false); same = icon.format == tex.format; }
                if (!same) iconSprite = Sprite.Create(icon, new Rect(0, 0, icon.width, icon.height), new Vector2(0.5f, 0.5f), 100, 0, SpriteMeshType.FullRect);
                if (iconSprite != null) { iconSprite.name = now.name; iconSprite.hideFlags = HideFlags.HideAndDontSave; }
                Plugin.Log.LogInfo("Mirror icon: " + (same ? "painted over the game's" : "own picture (the game's is " + tex.width + "x" + tex.height + " " + tex.format + ", " + tex.mipmapCount + " sizes)"));
            }
            if (iconSprite != null) field.SetValue(mirror, iconSprite); else Graphics.CopyTexture(icon, tex);
        }
    }
}
