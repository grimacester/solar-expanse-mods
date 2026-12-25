// Realistic Climate 1.19.0
// [Terraforming] ExtraProjects: one switch for the terraforming projects this mod adds as Teddit data (Bosch Reactor,
// super greenhouse gas project). Off: their techs show as locked and cannot be started, and new ones cannot be built.
// Nothing is removed: techs already finished stay finished, and buildings already standing stay and keep working
// (the building data still loads, so the game never drops them from a save). Scrap them in game to be rid of them.
// Game hooks (build 0.26.12.2.15): ResearchManager.GetStage (both overloads) decides Lock / ReadyToResearch / Finish
// for the tree and for CheckCanStartResearch and AutoPickResearch; CanBuildParameter.CanBuild / GetText decide
// whether a facility can be built and why not.
using System;
using HarmonyLib;
using Data.ScriptableObject;
using Game;
using Game.CompanyScripts;
using Game.Info;
using Game.ObjectInfoDataScripts;
using Manager;
using ScriptableObjectScripts;

namespace RealisticClimate
{
    static partial class Climate
    {
        static readonly string[] ProjectResearch = { "research_rc_bosch_reactor", "research_rc_super_gas" };
        static readonly string[] ProjectBuildings = { "build_rc_bosch_reactor", "build_rc_super_gas" };
        const string ProjectsOffText = "Turned off: [Terraforming] ExtraProjects in Realistic Climate's config.";
        static int projectErrors;

        static bool ProjectsOn => Plugin.ExtraProjects == null || Plugin.ExtraProjects.Value;

        internal static void PatchProjects(Harmony h, ref int ok)
        {
            try
            {
                int n = 0;
                foreach (var m in typeof(ResearchManager).GetMethods(AccessTools.all))
                {
                    if (m.Name != "GetStage" || m.ReturnType != typeof(ResearchManager.EResearchState)) continue;
                    var p = m.GetParameters();
                    if (p.Length < 1 || p[0].ParameterType != typeof(ResearchDefinition)) continue;
                    h.Patch(m, postfix: new HarmonyMethod(typeof(Climate), "ProjectStagePostfix"));
                    n++;
                }
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "CanBuild", new[] { typeof(ObjectInfoData), typeof(FacilityBaseDescriptor), typeof(bool) }), postfix: new HarmonyMethod(typeof(Climate), "ProjectCanBuildPostfix"));
                h.Patch(AccessTools.Method(typeof(CanBuildParameter), "GetText", new[] { typeof(ObjectInfo), typeof(FacilityBaseDescriptor) }), postfix: new HarmonyMethod(typeof(Climate), "ProjectWhyNotPostfix"));
                if (n > 0) ok++;
                else Plugin.Log.LogWarning("Terraforming projects switch: ResearchManager.GetStage not found; the techs stay available when it is off.");
            }
            catch (Exception e) { Plugin.Log.LogError("Terraforming projects switch hook failed: " + e); }
        }

        static bool IsProjectResearch(ResearchDefinition rd)
        {
            if (rd == null) return false;
            string id = rd.ID;
            return id == ProjectResearch[0] || id == ProjectResearch[1];
        }

        static bool IsProjectBuilding(FacilityBaseDescriptor d)
        {
            if (d == null) return false;
            string id = d.ID;
            return id == ProjectBuildings[0] || id == ProjectBuildings[1];
        }

        public static void ProjectStagePostfix(ResearchDefinition __0, ref ResearchManager.EResearchState __result)
        {
            if (ProjectsOn) return;
            try
            {
                if (__result == ResearchManager.EResearchState.Finish || !IsProjectResearch(__0)) return;
                __result = ResearchManager.EResearchState.Lock;
            }
            catch (Exception e) { if (projectErrors++ < 5) Plugin.Log.LogError("Terraforming projects switch left to the game: " + e); }
        }

        public static void ProjectCanBuildPostfix(ref bool __result, FacilityBaseDescriptor __1)
        {
            if (!__result || ProjectsOn) return;
            try { if (IsProjectBuilding(__1)) __result = false; }
            catch (Exception e) { if (projectErrors++ < 5) Plugin.Log.LogError("Terraforming projects switch left to the game: " + e); }
        }

        public static void ProjectWhyNotPostfix(ref string __result, FacilityBaseDescriptor __1)
        {
            if (ProjectsOn) return;
            try { if (IsProjectBuilding(__1)) __result = ProjectsOffText; }
            catch (Exception e) { if (projectErrors++ < 5) Plugin.Log.LogError("Terraforming projects switch left to the game: " + e); }
        }
    }
}
