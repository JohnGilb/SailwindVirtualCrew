using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The idle roll (docs/DowntimeApi.md): when a long-idle crewman's next action is due, they roll one activity by
    /// weight among those that can start, and an activity that turns out not to be possible after all drops out and
    /// the roll is made again without it. Relax always can: with no place to rest it falls back to the deck, taking a
    /// posture by <see cref="PickDeckPosture"/>.
    /// </summary>
    public static class DowntimeRules
    {
        public const string Relax = "vc.relax";
        public const string Join = "vc.join";
        public const string Browse = "vc.browse";

        public const double RelaxWeight = 75;
        public const double JoinWeight = 25;
        public const double BrowseWeight = 15;

        /// <summary>The deck fallback's odds: stand, sit or lie, as the old idle table had them (25, 40, 10).</summary>
        public const double StandWeight = 25;
        public const double SitWeight = 40;
        public const double LieWeight = 10;

        public enum DeckPosture { Stand, Sit, Lie }

        /// <summary>
        /// The index drawn from <paramref name="weights"/> by <paramref name="u"/> in [0, 1); -1 when no weight is above
        /// zero. Weights of zero or less are never drawn.
        /// </summary>
        public static int PickWeighted(IReadOnlyList<double> weights, double u)
        {
            double total = 0;
            for (int i = 0; i < weights.Count; i++)
                if (weights[i] > 0) total += weights[i];
            if (total <= 0)
                return -1;

            double at = Clamp01(u) * total;
            int last = -1;
            for (int i = 0; i < weights.Count; i++)
            {
                if (weights[i] <= 0)
                    continue;
                last = i;
                if (at < weights[i])
                    return i;
                at -= weights[i];
            }
            return last; // u at the very top, or rounding
        }

        /// <summary>
        /// Rolls among <paramref name="options"/> (id, weight), trying each drawn one with <paramref name="tryStart"/>
        /// and drawing again without it when it fails. Returns the id that started, or null when none did.
        /// </summary>
        public static string Roll(IReadOnlyList<KeyValuePair<string, double>> options, Func<double> random, Func<string, bool> tryStart)
        {
            var left = new List<KeyValuePair<string, double>>(options);
            var weights = new List<double>(left.Count);
            while (left.Count > 0)
            {
                weights.Clear();
                foreach (var o in left) weights.Add(o.Value);
                int i = PickWeighted(weights, random());
                if (i < 0)
                    return null;
                string id = left[i].Key;
                if (tryStart(id))
                    return id;
                left.RemoveAt(i);
            }
            return null;
        }

        /// <summary>The posture for relaxing on the deck, drawn by <paramref name="u"/> in [0, 1).</summary>
        public static DeckPosture PickDeckPosture(double u)
        {
            switch (PickWeighted(new[] { StandWeight, SitWeight, LieWeight }, u))
            {
                case 1: return DeckPosture.Sit;
                case 2: return DeckPosture.Lie;
                default: return DeckPosture.Stand;
            }
        }

        // ---------------------------------------------------------------- wander radius

        /// <summary>A crewman's wander radius when they may go anywhere aboard (the default).</summary>
        public const float NoLimit = -1f;

        /// <summary>The values the Crew Roster steps through, in order.</summary>
        public static readonly float[] WanderRadii = { NoLimit, 0f, 2f, 5f, 10f };

        /// <summary>
        /// How far from the rest stand point "0 m" still allows: the spot itself, a step either way. Also the least any
        /// radius allows, so a place right at the rest spot is always in reach.
        /// </summary>
        public const float AtRestTolerance = 0.5f;

        /// <summary>How far past the radius a path's corners may go: a doorway, the turn round a mast.</summary>
        public const float PathSlack = 0.5f;

        /// <summary>The usual reach of a light-wander step (a couple of minutes idle).</summary>
        public const float LightWanderReach = 1f;

        /// <summary>The next value after <paramref name="radius"/> in <see cref="WanderRadii"/>, wrapping round.</summary>
        public static float NextWanderRadius(float radius)
        {
            float r = Normalize(radius);
            for (int i = 0; i < WanderRadii.Length; i++)
                if (WanderRadii[i] == r)
                    return WanderRadii[(i + 1) % WanderRadii.Length];
            return WanderRadii[0];
        }

        /// <summary>A saved or set radius as one of <see cref="WanderRadii"/>: negative is No Limit, others the nearest step.</summary>
        public static float Normalize(float radius)
        {
            if (radius < 0 || float.IsNaN(radius) || float.IsInfinity(radius))
                return NoLimit;
            float best = WanderRadii[1];
            for (int i = 1; i < WanderRadii.Length; i++)
                if (Math.Abs(WanderRadii[i] - radius) < Math.Abs(best - radius))
                    best = WanderRadii[i];
            return best;
        }

        public static bool IsLimited(float radius) => radius >= 0;

        /// <summary>"No Limit", "0 m", "5 m".</summary>
        public static string WanderLabel(float radius)
        {
            float r = Normalize(radius);
            return r < 0 ? "No Limit" : r.ToString("0") + " m";
        }

        /// <summary>Whether a point <paramref name="distance"/> from the rest stand point is within the radius.</summary>
        public static bool WithinRadius(float radius, float distance) =>
            !IsLimited(radius) || distance <= Math.Max(radius, AtRestTolerance);

        /// <summary>Whether a path corner <paramref name="distance"/> from the rest stand point keeps within the radius.</summary>
        public static bool PathWithinRadius(float radius, float distance) =>
            !IsLimited(radius) || distance <= Math.Max(radius, AtRestTolerance) + PathSlack;

        /// <summary>How far a light-wander step may go: the usual 1 m, less when the radius is smaller; 0 means don't step.</summary>
        public static float LightWanderRadius(float radius) =>
            !IsLimited(radius) ? LightWanderReach : radius <= AtRestTolerance ? 0f : Math.Min(LightWanderReach, radius);

        /// <summary>Whether downtime may walk at all: not with a radius of 0 m.</summary>
        public static bool MayWalk(float radius) => !IsLimited(radius) || radius > AtRestTolerance;

        private static double Clamp01(double u) => u < 0 ? 0 : u >= 1 ? 0.999999999 : u;
    }
}
