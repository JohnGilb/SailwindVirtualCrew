using System;
using System.Collections.Generic;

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
        /// <summary>Land, a dock or another vessel lies there, or on the way.</summary>
        Blocked,
    }

    /// <summary>What kept the anchor from going where the Captain looked, when it goes somewhere else on that bearing.</summary>
    public enum KedgeLimit
    {
        /// <summary>It goes where he looked.</summary>
        None,
        /// <summary>Further out the rope doesn't reach the ground, or not at an angle that holds.</summary>
        Rope,
        /// <summary>Further in there is too little to haul on.</summary>
        Haul,
        /// <summary>Further out something lies in the way.</summary>
        Way,
    }

    /// <summary>The ground at one distance from the bow.</summary>
    public struct KedgeSounding
    {
        public float Distance;
        /// <summary>Of the point on the bow above the ground there.</summary>
        public float Height;
        /// <summary>Against the hull, or under it: no place for the anchor, though the swimmer gets past.</summary>
        public bool AtHull;

        public KedgeSounding(float distance, float height, bool atHull = false)
        {
            Distance = distance;
            Height = height;
            AtHull = atHull;
        }
    }

    /// <summary>Where the anchor goes for a spot the Captain looked at; with a refusal, nowhere.</summary>
    public struct KedgeSpot
    {
        public KedgeRefusal Refusal;
        public KedgeLimit Limit;
        public float Distance;
        /// <summary>Of the point on the bow above the ground there.</summary>
        public float Height;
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

        /// <summary>A spot that had to be moved goes this far inside the limit: the ship can drift during the swim.</summary>
        public const float SpotMargin = 2f;
        /// <summary>Short of something in the way, she is hauled towards it and may keep some way on: more room.</summary>
        public const float WayMargin = 8f;

        /// <summary>
        /// The spot for the anchor, given the distance the Captain picked: that one when it works, otherwise the nearest on
        /// the same bearing that does, and <see cref="SpotMargin"/> inside the limit (or in the middle of a narrow band).
        /// <paramref name="soundings"/> run outward along the bearing, no further than <see cref="LongestRun"/>, with one at
        /// the picked distance if that is within it; the answer is always one of them. They end short of the first place
        /// that can't be swum past: <paramref name="blocked"/> says that there was one.
        /// </summary>
        public static KedgeSpot NearestSpot(float picked, float ropeLength, IReadOnlyList<KedgeSounding> soundings, bool blocked)
        {
            int count = soundings.Count;
            bool Works(int i) => !soundings[i].AtHull && Check(soundings[i].Distance, soundings[i].Height, ropeLength) == KedgeRefusal.None;
            KedgeSpot At(int i, KedgeLimit limit) =>
                new KedgeSpot { Distance = soundings[i].Distance, Height = soundings[i].Height, Limit = limit };

            for (int i = 0; i < count; i++)
                if (Math.Abs(soundings[i].Distance - picked) < 0.001f && Works(i))
                    return At(i, KedgeLimit.None);
            // Within reach, but behind something or on it: that isn't a question of near or far.
            if (blocked && picked <= LongestRun(ropeLength) && (count == 0 || picked > soundings[count - 1].Distance))
                return new KedgeSpot { Refusal = KedgeRefusal.Blocked };

            // The stretches that work: more than one where the ground falls away and rises again.
            int first = -1, last = -1;
            float nearestOff = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                if (!Works(i))
                    continue;
                int from = i;
                while (i + 1 < count && Works(i + 1))
                    i++;
                float off = Math.Max(soundings[from].Distance - picked, picked - soundings[i].Distance);
                if (off >= nearestOff)
                    continue;
                nearestOff = off;
                first = from;
                last = i;
            }
            if (first < 0)
            {
                // All of it under the hull: depth has nothing to do with it.
                if (!blocked && count > 0 && soundings[count - 1].AtHull)
                    return new KedgeSpot { Refusal = KedgeRefusal.TooClose };
                bool deep = count == 0 || Check(soundings[count - 1].Distance, soundings[count - 1].Height, ropeLength) == KedgeRefusal.TooDeep;
                return new KedgeSpot { Refusal = blocked && (count == 0 || !deep) ? KedgeRefusal.Blocked : KedgeRefusal.TooDeep };
            }

            float near = soundings[first].Distance, far = soundings[last].Distance;
            bool inward = picked > far, way = inward && blocked && last == count - 1;
            float target = far - near < 2f * SpotMargin ? (near + far) / 2f : inward ? (way ? Math.Max((near + far) / 2f, far - WayMargin) : far - SpotMargin) : near + SpotMargin;
            // Of two as near to it, the further out: too close, the anchor would be brought back.
            int best = first;
            for (int i = first + 1; i <= last; i++)
                if (Math.Abs(soundings[i].Distance - target) <= Math.Abs(soundings[best].Distance - target))
                    best = i;
            return At(best, !inward ? KedgeLimit.Haul : way ? KedgeLimit.Way : KedgeLimit.Rope);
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
