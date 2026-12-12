using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The game sinks each island below the horizon for the player's camera alone (IslandHorizon.ApplyNewHorizon):
    /// a lookout aloft would see more of it, and one at the rail less, than the island's transform shows. This is
    /// the same sinking worked out for any eye, so the lookout judges land from their own height.
    /// </summary>
    public static class LookoutHorizon
    {
        /// <summary>IslandHorizon's horizon radius (world units).</summary>
        public const float HorizonRadius = 515662f;

        /// <summary>
        /// How far the game would sink an island below its initial height for an eye <paramref name="eyeHeight"/>
        /// above the sea, <paramref name="distance"/> from the island: distance² / 2R less twice the eye height,
        /// faded in from <paramref name="fullyEmergedDistance"/> to 2.25 times it, and never below
        /// <paramref name="maxDrop"/> (negative: the most an island is ever raised).
        /// </summary>
        public static float Drop(float distance, float eyeHeight, float fullyEmergedDistance, float maxDrop)
        {
            float drop = distance * distance / (2f * HorizonRadius) - 2f * eyeHeight;
            drop *= InverseLerp(fullyEmergedDistance, fullyEmergedDistance * 2.25f, distance);
            return drop < maxDrop ? maxDrop : drop;
        }

        // Mathf.InverseLerp, which clamps to [0, 1].
        private static float InverseLerp(float a, float b, float value)
        {
            if (a == b)
                return 0f;
            float t = (value - a) / (b - a);
            return t < 0f ? 0f : t > 1f ? 1f : t;
        }
    }
}
