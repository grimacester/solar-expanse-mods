// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Flight Memory Fix 1.0.0 - BepInEx 5 plugin for Solar Expanse (part of the Bug Fixes bundle).
// Problem: the game uses more and more memory the longer it runs, about 0.4 MB for every flight, until it is closed.
// Cause: each flight path is drawn with two line meshes of up to 1,000 points and a material of its own. When the flight is over
// the game destroys the path, but Unity does not destroy meshes and materials along with it, and the game never does either.
// The finished flight stays in the flight list and still points to the path's lists of points, so those stay too.
// Fix: when a flight path is destroyed, its meshes and its material are destroyed and its lists of points let go.
// The flight itself stays in the list with its start, target and dates: contracts, statistics and saves read those.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using Game.VisualizationScripts;
using HarmonyLib;
using UnityEngine;

namespace FlightMemoryFix
{
    [BepInPlugin("com.grimacester.solarexpanse.flightmemoryfix", "Flight Memory Fix", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        const string HarmonyId = "com.grimacester.solarexpanse.flightmemoryfix";
        static ManualLogSource Log;
        static bool started, quitting;
        static int paths, meshes, errors;

        static AccessTools.FieldRef<TrajectoryObject, LineMesh> path, target;
        static AccessTools.FieldRef<TrajectoryObject, Material> material;
        static AccessTools.FieldRef<TrajectoryObject, Vector3[]> startPoints, points;
        static AccessTools.FieldRef<LineMesh, LineMeshData> data;
        static AccessTools.FieldRef<LineMeshData, Mesh> dataMesh;
        static AccessTools.FieldRef<LineMesh, List<List<Vector3>>> cut;
        static AccessTools.FieldRef<LineMesh, List<Vector3>> cutPoints;

        void Awake()
        {
            if (started || Harmony.HasAnyPatches(HarmonyId)) { Logger.LogInfo("Second copy loaded by the game's mod loader; already active, skipping"); return; }
            Logger.LogInfo(ModCredit.Line);
            started = true;
            Log = Logger;
            if (!Config.Bind("General", "Enabled", true, "Finished flights give their memory back instead of keeping it until the game is closed. Saves are not affected.").Value)
            { Log.LogInfo("Flight Memory Fix 1.0.0 disabled in config"); return; }
            try
            {
                path = AccessTools.FieldRefAccess<TrajectoryObject, LineMesh>("lineMeshOrbitPredictor");
                target = AccessTools.FieldRefAccess<TrajectoryObject, LineMesh>("lineMeshOrbitPredictorTarget");
                material = AccessTools.FieldRefAccess<TrajectoryObject, Material>("materialLineMeshOrbitPredictorTargetMeshRender");
                startPoints = AccessTools.FieldRefAccess<TrajectoryObject, Vector3[]>("pStartTab");
                points = AccessTools.FieldRefAccess<TrajectoryObject, Vector3[]>("positions");
                data = AccessTools.FieldRefAccess<LineMesh, LineMeshData>("_meshData");
                dataMesh = AccessTools.FieldRefAccess<LineMeshData, Mesh>("mesh");
                cut = AccessTools.FieldRefAccess<LineMesh, List<List<Vector3>>>("pNew");
                cutPoints = AccessTools.FieldRefAccess<LineMesh, List<Vector3>>("pNewNew");
                Application.quitting += OnQuitting;
                new Harmony(HarmonyId).Patch(AccessTools.DeclaredMethod(typeof(TrajectoryObject), "OnDestroy"), postfix: new HarmonyMethod(typeof(Plugin), nameof(PathGone)));
                Log.LogInfo("Flight Memory Fix 1.0.0: 1/1 hooks");
            }
            catch (Exception e) { Log.LogError("Flight Memory Fix not active: " + e.Message); }
        }

        static void OnQuitting()
        {
            quitting = true;
            Log.LogInfo("Closing the game: memory of " + paths + " flight paths (" + meshes + " line meshes) was given back while playing");
        }

        static void PathGone(TrajectoryObject __instance)
        {
            if (quitting) return; // everything goes at once then
            try
            {
                Free(path(__instance));
                Free(target(__instance));
                var m = material(__instance);
                if (m != null) Destroy(m); // the path's own copy, made in TrajectoryObject.Awake
                startPoints(__instance) = null;
                points(__instance) = null;
                paths++;
            }
            catch (Exception e) { if (errors++ < 3) Log.LogWarning("Flight path not cleaned up: " + e.Message); }
        }

        static void Free(LineMesh line)
        {
            // By reference: the line goes together with the path, so Unity may already report it as "null".
            if (ReferenceEquals(line, null)) return;
            // LineMeshData exists only when the line made a mesh of its own (LineMesh.get_MeshData), never for one from the game's files.
            var d = data(line);
            if (d != null)
            {
                var mesh = dataMesh(d);
                if (mesh != null) { Destroy(mesh); meshes++; }
            }
            data(line) = null;
            line.Positions = null;
            cut(line) = null;
            cutPoints(line) = null;
        }
    }
}
