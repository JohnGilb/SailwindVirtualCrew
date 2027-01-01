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

        /// <param name="control">The middle of the control.</param>
        /// <param name="sample">The NavMesh near a boat-local point, within a distance; null when there is none.</param>
        /// <param name="onDeck">Whether a boat-local place is on a deck, rather than on a loose piece of NavMesh.</param>
        internal static bool TryFind(Vector3 requested, Vector3 control, Func<Vector3, float, Vector3?> sample, Func<Vector3, bool> onDeck, out Vector3 spot)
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
                    if (StationSpotRules.Cost(aside, control.y - place.y, true) >= best)
                        continue;
                    float cost = StationSpotRules.Cost(aside, control.y - place.y, onDeck(place));
                    if (cost >= best)
                        continue;
                    best = cost;
                    spot = place;
                }
            if (best == float.MaxValue)
                return false;
            if (IsOnTop(spot, control) && TryBeside(control, sample, onDeck, out Vector3 beside))
                spot = beside;
            return true;
        }

        private static bool IsOnTop(Vector3 place, Vector3 control) => StationSpotRules.IsOnTop(Aside(place, control), control.y - place.y);

        private static float Aside(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        /// <summary>The best place on the deck round a control, for one they would else stand in the middle of.</summary>
        private static bool TryBeside(Vector3 control, Func<Vector3, float, Vector3?> sample, Func<Vector3, bool> onDeck, out Vector3 spot)
        {
            // The middle of a capstan is hardly above the deck it stands on (0 to 0.4 m on the stock ships), so look from just below it.
            const float near = 0.8f, drop = 0.3f;
            spot = control;
            float best = float.MaxValue;
            for (int turn = 0; turn < 360; turn += 45)
            {
                Vector3 wanted = control + Quaternion.Euler(0f, turn, 0f) * Vector3.forward * StationSpotRules.BesideRadius + Vector3.down * drop;
                if (!(sample(wanted, near) is Vector3 place) || IsOnTop(place, control) || control.y - place.y > StationSpotRules.MaxBelow)
                    continue;
                float cost = StationSpotRules.Cost(Aside(place, wanted), control.y - place.y, true);
                if (cost >= best || !onDeck(place))
                    continue;
                best = cost;
                spot = place;
            }
            return best < float.MaxValue;
        }
    }
}
