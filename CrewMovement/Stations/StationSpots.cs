using System;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Finds where to stand at a control. One wide NavMesh search will not do: it prefers a floor right underneath, however
    /// far down, to a nearer deck a little to the side.
    /// </summary>
    internal static class StationSpots
    {
        private static readonly float[] Radii = { 0.6f, 1f, 1.75f, 2.5f, 4f };
        private static readonly float[] Drops = { 0f, 0.4f, 0.8f, 1.2f, 1.6f };

        /// <param name="sample">The NavMesh near a boat-local point, within a distance; null when there is none.</param>
        /// <param name="onDeck">Whether a boat-local place is on a deck, rather than on a loose piece of NavMesh.</param>
        internal static bool TryFind(Vector3 requested, float controlHeight, Func<Vector3, float, Vector3?> sample, Func<Vector3, bool> onDeck, out Vector3 spot)
        {
            spot = requested;
            float best = float.MaxValue;
            foreach (float radius in Radii)
                foreach (float drop in Drops)
                {
                    Vector3? found = sample(requested + Vector3.down * drop, radius);
                    if (!found.HasValue)
                        continue;
                    Vector3 place = found.Value;
                    float aside = new Vector2(place.x - requested.x, place.z - requested.z).magnitude;
                    // Which deck it is on takes a path search: only for one that could still win.
                    if (StationSpotRules.Cost(aside, controlHeight - place.y, true) >= best)
                        continue;
                    float cost = StationSpotRules.Cost(aside, controlHeight - place.y, onDeck(place));
                    if (cost >= best)
                        continue;
                    best = cost;
                    spot = place;
                }
            return best < float.MaxValue;
        }
    }
}
