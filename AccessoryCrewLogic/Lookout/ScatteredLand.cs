using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Misty Fragments: the bed of Fire Fish Lagoon, one island to the game (index -1) but really a dozen or more
    /// pieces of land over 4 km, about a centre that is open water. The lookout sights and points to the pieces, not the
    /// centre. Scrambled Seas moves it whole, away from the lagoon's other islands.
    /// </summary>
    internal static class ScatteredLand
    {
        private const string Phase = "ScatteredLand";
        private const float SurveyStep = 25f;
        private const int SquareCells = 8;
        // Clear of shoals awash, as LookoutMark's shore check.
        private const float MinHeight = 1f;
        // How long the piece last sighted stands for the whole, before the nearest does.
        private const float SightedSeconds = 30f;

        private static IslandHorizon _island;
        // From the island's transform, which the game moves and sinks but never turns.
        private static readonly List<Vector3> Offsets = new List<Vector3>();
        private static Vector3 _sighted;
        private static float _sightedUntil = float.NegativeInfinity;

        internal static bool Is(IslandHorizon island) =>
            island && island.islandIndex < 0 && IslandNames.IsScatteredLand(island.gameObject.name);

        /// <summary>
        /// Where an island lies, for pointing at it and telling how near it is: its centre, or for scattered land the
        /// piece the lookout last had in sight, else the piece nearest <paramref name="from"/>.
        /// </summary>
        internal static Vector3 PositionOf(IslandHorizon island, Vector3 from)
        {
            if (!Is(island))
                return island.GetPosition();
            var offsets = OffsetsOf(island);
            if (offsets.Count == 0)
                return island.GetPosition();
            Vector3 root = island.transform.position;
            if (Time.time < _sightedUntil)
                return root + _sighted;
            Vector3 nearest = offsets[0];
            foreach (var offset in offsets)
                if (Flat(root + offset - from) < Flat(root + nearest - from))
                    nearest = offset;
            return root + nearest;
        }

        /// <summary>The high points of scattered land, nearest first; empty when it has no ground to survey.</summary>
        internal static List<Vector3> HighPoints(IslandHorizon island, Vector3 from)
        {
            Vector3 root = island.transform.position;
            return OffsetsOf(island).Select(o => root + o).OrderBy(p => Flat(p - from)).ToList();
        }

        /// <summary>The lookout has this high point in sight.</summary>
        internal static void NoteSighted(IslandHorizon island, Vector3 point)
        {
            _sighted = point - island.transform.position;
            _sightedUntil = Time.time + SightedSeconds;
        }

        private static float Flat(Vector3 v) => v.x * v.x + v.z * v.z;

        // Surveyed once for each island object (about 20 ms).
        private static List<Vector3> OffsetsOf(IslandHorizon island)
        {
            if (ReferenceEquals(_island, island))
                return Offsets;
            _island = island;
            _sightedUntil = float.NegativeInfinity;
            Offsets.Clear();
            Vector3 root = island.transform.position;
            foreach (var ground in island.GetComponentsInChildren<Collider>())
                if (!ground.isTrigger)
                    Survey(ground, root);
            CrewDebugLog.Info(Phase, "Surveyed " + island.gameObject.name + ": " + Offsets.Count + " high points.");
            return Offsets;
        }

        private static void Survey(Collider ground, Vector3 root)
        {
            Bounds b = ground.bounds;
            var heights = new float[(int)(b.size.x / SurveyStep) + 1, (int)(b.size.z / SurveyStep) + 1];
            for (int x = 0; x < heights.GetLength(0); x++)
                for (int z = 0; z < heights.GetLength(1); z++)
                {
                    var ray = new Ray(new Vector3(b.min.x + x * SurveyStep, b.max.y + 10f, b.min.z + z * SurveyStep), Vector3.down);
                    heights[x, z] = ground.Raycast(ray, out var hit, b.size.y + 20f) ? hit.point.y - root.y : float.NegativeInfinity;
                }
            foreach (var p in LandHighPoints.Find(heights, SurveyStep, SquareCells, MinHeight))
                Offsets.Add(new Vector3(b.min.x + p.X - root.x, p.Height, b.min.z + p.Z - root.z));
        }
    }
}
