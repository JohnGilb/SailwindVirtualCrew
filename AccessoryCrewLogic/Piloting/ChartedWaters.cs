using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The charted land round the ship, for a pilot making for a destination (<see cref="LandAvoidance"/>). Only what the
    /// crew know: islands the Navigator has plotted, where the chart has them, seen from where the Navigator puts the ship,
    /// or where the Lookout sees them once in sight. Uncharted land stays the lookout's business (the grounding bell).
    /// </summary>
    internal static class ChartedWaters
    {
        private const float MetresPerDegree = 9000f;
        /// <summary>How far ahead a course is projected, metres: half an hour at 5 m/s.</summary>
        internal const float LookAhead = 9000f;
        /// <summary>Beating, she can go about whenever she needs to: only the next few minutes of this tack matter.</summary>
        internal const float BeatLookAhead = 1200f;
        /// <summary>Charted land further than this can't foul a course: the furthest shores lie 2 km from their mark.</summary>
        private const float Farthest = LookAhead + 4000f;
        /// <summary>How far an island whose coastline isn't drawn yet is taken to reach.</summary>
        private const float UnknownRadius = 600f;
        /// <summary>The most a plot's doubt widens the berth.</summary>
        private const float MaxUncertainty = 600f;

        /// <param name="boat">The ship, in the world: for land in sight.</param>
        /// <param name="ship">Where the chart has her, longitude and latitude; null when nobody knows.</param>
        /// <param name="goal">The destination, metres from the ship.</param>
        /// <param name="destinationLand">The destination's own land, when its coastline is known; also in the list.</param>
        internal static List<ChartedLand> Around(Vector3 boat, Vector2? ship, string destinationKey, bool destinationIsMark,
            Vector3 goal, out ChartedLand destinationLand)
        {
            destinationLand = null;
            var lands = new List<ChartedLand>();
            var mgr = VirtualCrewManager.Instance;
            foreach (var chart in mgr.NavigatorLog.PlottedIslands())
            {
                bool isDestination = chart.Key == destinationKey;
                // She goes right up to the lookout's mark.
                if (isDestination && destinationIsMark)
                    continue;
                var island = IslandNaming.FindByKey(chart.Key);
                // The middle of scattered land is open water, and no coastline is kept of it.
                if (IslandNames.IsScatteredLand(chart.Key) || ScatteredLand.Is(island))
                    continue;
                int index = island != null ? island.islandIndex : IslandNaming.IndexFromKey(chart.Key);

                Vector2 at;
                bool sighted = false;
                if (isDestination)
                    at = new Vector2(goal.x, goal.z);
                else
                {
                    at = ship.HasValue ? (new Vector2(chart.Longitude, chart.Latitude) - ship.Value) * MetresPerDegree : Vector2.zero;
                    if (at.magnitude > Farthest)
                        continue;
                    if (mgr.TryGetLookoutSightedIsland(chart.Key, out Vector3 centre))
                    {
                        sighted = true;
                        Vector3 to = Coastlines.AnchorOf(island, centre) - boat;
                        at = new Vector2(to.x, to.z);
                    }
                    else if (!ship.HasValue)
                        continue;
                }

                var shape = Coastlines.Get(index);
                bool drawn = shape != null && shape.Polygons.Count > 0;
                if (isDestination && !drawn)
                    continue; // nothing to go round: she arrives off it, as ever
                var land = new ChartedLand
                {
                    Name = chart.DisplayName,
                    East = at.x,
                    North = at.y,
                    Radius = UnknownRadius,
                    Uncertainty = sighted ? 0f : Mathf.Min(MaxUncertainty, chart.TrustDegrees * MetresPerDegree),
                };
                if (drawn)
                {
                    land.Outlines = new List<double[]>();
                    foreach (var polygon in shape.Polygons)
                    {
                        var outline = new double[polygon.Length * 2];
                        for (int i = 0; i < polygon.Length; i++)
                        {
                            outline[2 * i] = at.x + polygon[i].x * MetresPerDegree;
                            outline[2 * i + 1] = at.y + polygon[i].y * MetresPerDegree;
                        }
                        land.Outlines.Add(outline);
                    }
                }
                if (isDestination)
                    destinationLand = land;
                lands.Add(land);
            }
            return lands;
        }
    }
}
