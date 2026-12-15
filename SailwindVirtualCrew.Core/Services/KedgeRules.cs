using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Why the anchor can't usefully be taken out to a spot.</summary>
    public enum KedgeRefusal
    {
        None,
        /// <summary>The rope doesn't reach.</summary>
        TooFar,
        /// <summary>She would hardly move before the anchor came out of the ground.</summary>
        TooClose,
        /// <summary>So deep that no spot the rope reaches gives a worthwhile haul.</summary>
        TooDeep,
    }

    /// <summary>
    /// How far out an anchor can be taken, and how close she can be hauled to it (docs/Kedging.md, section 3). Distances
    /// are metres, horizontal, from the point on the bow the anchor rope runs from. Heights are from the ground where
    /// the anchor lies up to that point. The rope is taken to run straight.
    /// </summary>
    public static class KedgeRules
    {
        /// <summary>The share of the rope that may be out: the game takes the anchor from the player's hands past it.</summary>
        public const float UsableRopeShare = 0.97f;

        /// <summary>Rope kept over the straight run, so the anchor reaches the ground and isn't tugged by the swell.</summary>
        public const float SlackMeters = 2f;

        /// <summary>At this angle from the vertical, or flatter, the game's anchor does not break out whatever the load.</summary>
        public const float HoldAngleDegrees = 60f;

        /// <summary>The game's anchor lets go once its rope is this short.</summary>
        public const float ShortestHoldingRope = 8f;

        /// <summary>No kedging closer than this: the anchor only sets with more than 9 m of rope out.</summary>
        public const float LeastDistance = 10f;

        /// <summary>The haul must be sure of bringing her at least this far.</summary>
        public const float LeastAssuredHaul = 5f;

        private static readonly double HoldTangent = Math.Tan(HoldAngleDegrees * Math.PI / 180.0);

        /// <summary>The longest straight run from bow to anchor on a rope of <paramref name="ropeLength"/>.</summary>
        public static float LongestRun(float ropeLength) => Math.Max(0f, ropeLength * UsableRopeShare - SlackMeters);

        /// <summary>The furthest the anchor can be taken out, or 0 when the rope doesn't reach the ground at all.</summary>
        public static float FurthestDistance(float ropeLength, float height)
        {
            double run = LongestRun(ropeLength), h = Math.Max(0f, height);
            return run <= h ? 0f : (float)Math.Sqrt(run * run - h * h);
        }

        /// <summary>The anchor is sure to hold until she is this close to it; nearer, the load may break it out.</summary>
        public static float HoldDistance(float height)
        {
            double h = Math.Max(0f, height);
            double byAngle = h * HoldTangent;
            double byRope = h >= ShortestHoldingRope ? 0.0 : Math.Sqrt(ShortestHoldingRope * ShortestHoldingRope - h * h);
            return (float)Math.Max(byAngle, byRope);
        }

        /// <summary>How far she is sure to be hauled from <paramref name="distance"/> away. Never below 0.</summary>
        public static float AssuredHaul(float distance, float height) => Math.Max(0f, distance - HoldDistance(height));

        /// <summary>The nearest spot worth taking the anchor to.</summary>
        public static float NearestDistance(float height) => Math.Max(LeastDistance, HoldDistance(height) + LeastAssuredHaul);

        /// <summary>Whether the anchor can usefully be taken to a spot, and if not, why not.</summary>
        public static KedgeRefusal Check(float distance, float height, float ropeLength)
        {
            float furthest = FurthestDistance(ropeLength, height), nearest = NearestDistance(height);
            if (nearest > furthest)
                return KedgeRefusal.TooDeep;
            if (distance > furthest)
                return KedgeRefusal.TooFar;
            return distance < nearest ? KedgeRefusal.TooClose : KedgeRefusal.None;
        }

        /// <summary>Rope to have out before the anchor is let go at a spot: the straight run and the slack, as far as the rope allows.</summary>
        public static float RopeToLetGo(float distance, float height, float ropeLength) =>
            Math.Min(ropeLength * UsableRopeShare, (float)Math.Sqrt(distance * distance + height * height) + SlackMeters);

        /// <summary>Coming in faster than this she has broken free on a stretched rope, and the crew let it run.</summary>
        public const float SurgeSpeed = 1.5f;

        /// <summary>
        /// The rope to have out, given what is out now. Held fast by the ground she stretches the rope several metres
        /// before she comes free, and would shoot off on it: past <see cref="SurgeSpeed"/> it is let out to its straight
        /// run, which takes the pull off her. Never shortened here: the winch does that.
        /// </summary>
        public static float EaseSurge(float ropeOut, float run, float closingSpeed, float ropeLength) =>
            closingSpeed > SurgeSpeed && run > ropeOut ? Math.Min(run, Math.Max(ropeOut, ropeLength * UsableRopeShare)) : ropeOut;

        /// <summary>The rope's angle from the vertical in degrees, as the game measures it: 0 straight down, 90 level.</summary>
        public static float RopeAngle(float distance, float height) =>
            (float)(Math.Atan2(Math.Max(0f, distance), height) * 180.0 / Math.PI);
    }
}
