using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The chip log (docs/GameDistancesAndSpeeds.md): the game's needle turns 28° for each m/s the bobber moves,
    /// and the dial is marked 0-24 at 15° a mark, so the dial reads 28/15 = 1.867 x m/s. That is knots, about 4% low
    /// against the game's true 1.944. The navigator reads the dial with an error that shrinks with Intelligence.
    /// </summary>
    public static class ChipLogRules
    {
        /// <summary>Needle degrees per m/s (ChipLogRopeEnd.callibrationMult on every chip log).</summary>
        public const double NeedleDegreesPerMetrePerSecond = 28.0;

        /// <summary>Dial degrees per marked knot: 24 marks around the full circle.</summary>
        public const double DialDegreesPerKnot = 15.0;

        /// <summary>The highest mark; the needle wraps past it.</summary>
        public const double DialMaxKnots = 24.0;

        /// <summary>What the dial shows for a ship making <paramref name="metresPerSecond"/> through the water.</summary>
        public static double DialKnots(double metresPerSecond) =>
            Math.Max(0.0, metresPerSecond) * NeedleDegreesPerMetrePerSecond / DialDegreesPerKnot;

        /// <summary>
        /// The worst misreading as a fraction of the dial: half at Intelligence 1, then 20% at 2, 15% at 3,
        /// 10% at 4, 5% at 5, 2.5% at 6 and none at 7. The same shape as <see cref="NavigationRules.MaxErrorDegrees"/>.
        /// </summary>
        public static double MaxErrorFraction(int intelligence) =>
            intelligence <= 1 ? 0.5 : intelligence == 6 ? 0.025 : Math.Max(0.0, (6 - intelligence) * 0.05);

        /// <summary>
        /// The speed the navigator reports: the dial (capped at its last mark) off by up to
        /// <see cref="MaxErrorFraction"/>, where <paramref name="unitRandom"/> in [-1, 1] picks how far and which way.
        /// </summary>
        public static double Reading(double metresPerSecond, int intelligence, double unitRandom)
        {
            double dial = Math.Min(DialMaxKnots, DialKnots(metresPerSecond));
            double r = Math.Max(-1.0, Math.Min(1.0, unitRandom));
            return Math.Max(0.0, dial * (1.0 + r * MaxErrorFraction(intelligence)));
        }
    }
}
