using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Simple Tides' tide in the hours to come (its GetTide): the moon's and the sun's, each a cosine. Heights are metres above the
    /// sea with no tide on it; hours are game hours from now.
    /// </summary>
    public sealed class TideForecast
    {
        /// <summary>Each one's angle now, 0 at its high water, and how far it turns in an hour.</summary>
        public double LunarAngle, LunarRate, SolarAngle, SolarRate;
        /// <summary>The sun's pull beside the moon's: 0 with solar tides off.</summary>
        public double SolarInfluence;
        /// <summary>Metres between the highest and the lowest water, and the highest.</summary>
        public float Magnitude, Offset;

        private const double Step = 0.1;
        /// <summary>Long enough to meet low water even with one tide a day.</summary>
        private const double FullDay = 25;

        public float At(double hours) =>
            (float)((Math.Cos(LunarAngle + LunarRate * hours) + SolarInfluence * Math.Cos(SolarAngle + SolarRate * hours))
                / (1 + SolarInfluence) * Magnitude / 2 - Magnitude / 2 + Offset);

        /// <summary>The lowest it stands from now until then.</summary>
        public float Lowest(double hours)
        {
            float lowest = Math.Min(At(0), At(Math.Max(0, hours)));
            for (double h = Step; h < hours; h += Step) lowest = Math.Min(lowest, At(h));
            return lowest;
        }

        /// <summary>Hours until it stands below this; null when it won't within a day.</summary>
        public double? HoursUntilBelow(float height)
        {
            for (double h = 0; h <= FullDay; h += Step)
                if (At(h) < height) return h;
            return null;
        }

        /// <summary>For the log.</summary>
        public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "tide {0:0.00} m now, {1:0.00} in an hour, {2:0.00} in three, {3:0.00} in six", At(0), At(1), At(3), At(6));
    }
}
