using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What the sea is doing, as a navigator reports it.</summary>
    public enum TideState
    {
        /// <summary>No tide worth the name (far from land, or a region without one).</summary>
        None,
        High,
        Low,
        Rising,
        Falling,
    }

    /// <summary>The tide as a navigator reports it (docs/NavigatorMaps.md 2.1), from Simple Tides' moon and sun.</summary>
    public static class TideRules
    {
        /// <summary>A smaller range than this, in metres between high and low water, is no tide to speak of.</summary>
        public const float LeastRange = 0.1f;

        /// <summary>
        /// The tide stands at high or low water within this angle of the turn: a twelfth of a cycle either side, so an
        /// hour either side with two high tides a day.
        /// </summary>
        public const double StandAngle = Math.PI / 6.0;

        /// <summary>
        /// The state of a tide of cos(<paramref name="lunarAngle"/>) + <paramref name="solarInfluence"/> *
        /// cos(<paramref name="solarAngle"/>), both angles growing with time. The two run at all but the same speed, so
        /// they add up to one tide whose own angle says how near the turn it is: high water is called even at neaps,
        /// when it falls well short of the region's highest.
        /// </summary>
        /// <param name="solarInfluence">The sun's pull beside the moon's; 0 with solar tides off.</param>
        /// <param name="range">Metres between the highest and lowest water here now.</param>
        public static TideState State(double lunarAngle, double solarAngle, double solarInfluence, float range)
        {
            if (!(range >= LeastRange))
                return TideState.None;
            double angle = Math.Atan2(Math.Sin(lunarAngle) + solarInfluence * Math.Sin(solarAngle),
                                      Math.Cos(lunarAngle) + solarInfluence * Math.Cos(solarAngle));
            if (Math.Abs(angle) <= StandAngle)
                return TideState.High;
            if (Math.Abs(angle) >= Math.PI - StandAngle)
                return TideState.Low;
            return angle < 0 ? TideState.Rising : TideState.Falling;
        }
    }
}
