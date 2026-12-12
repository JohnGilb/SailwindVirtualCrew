using System;
using System.Globalization;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The pure parts of the role calls (docs/CrewLinesCatalogue.md sections 5–8, phase 9): how the navigator says a
    /// position and a voyage's length, when the helm is in irons, and the quartermaster's levels. Unit tested.
    /// </summary>
    public static class RoleWords
    {
        /// <summary>"34 degrees north", "2 degrees south": a latitude as a navigator says it.</summary>
        public static string Latitude(double degrees) => Degrees(degrees, "north", "south");

        /// <summary>"12 degrees east", "5 degrees west".</summary>
        public static string Longitude(double degrees) => Degrees(degrees, "east", "west");

        private static string Degrees(double value, string positive, string negative)
        {
            int whole = (int)Math.Round(Math.Abs(value));
            string unit = whole == 1 ? " degree " : " degrees ";
            return whole.ToString(CultureInfo.InvariantCulture) + unit + (value < 0 ? negative : positive);
        }

        /// <summary>
        /// A voyage's remaining length as a sailor puts it: "less than half a day", "half a day", "a day", "a day
        /// and a half", "2 days"…
        /// </summary>
        public static string Days(double days)
        {
            if (days < 0.4) return "less than half a day";
            if (days < 0.75) return "half a day";
            if (days < 1.25) return "a day";
            if (days < 1.75) return "a day and a half";
            return Math.Round(days).ToString(CultureInfo.InvariantCulture) + " days";
        }

        /// <summary>
        /// Game days to cover <paramref name="metres"/> at <paramref name="metresPerSecond"/> when the game clock runs
        /// <paramref name="gameHoursPerSecond"/>; null when the ship is barely moving or the clock is unknown.
        /// </summary>
        public static double? DaysToGo(double metres, double metresPerSecond, double gameHoursPerSecond)
        {
            if (metresPerSecond < 0.3 || gameHoursPerSecond <= 0 || metres < 0)
                return null;
            return metres / metresPerSecond * gameHoursPerSecond / 24.0;
        }
    }

    /// <summary>
    /// In irons: steering a course with the wind nearly dead ahead and almost no way on. Held a while before the pilot
    /// calls it, so a tack swinging through the wind doesn't count.
    /// </summary>
    public static class Irons
    {
        public const double NoGoDegrees = 25;
        public const double SlowMetresPerSecond = 0.6;
        public const double HoldSeconds = 12;

        /// <summary>Whether the ship is stalled head to wind now (apparent wind angle off the bow, either side).</summary>
        public static bool Stalled(double apparentWindAngle, double metresPerSecond) =>
            Math.Abs(apparentWindAngle) < NoGoDegrees && metresPerSecond < SlowMetresPerSecond;
    }

    /// <summary>The quartermaster's watch over the bilge: low, high or critical, with edges both ways.</summary>
    public static class BilgeLevels
    {
        public const double High = 0.25, Critical = 0.5, Low = 0.08;

        /// <summary>"low" (nearly dry), "normal", "high" or "critical" for a bilge water fraction 0..1.</summary>
        public static string Band(double level) =>
            level >= Critical ? "critical" : level >= High ? "high" : level <= Low ? "low" : "normal";

        /// <summary>
        /// The band to report when the level moves from <paramref name="before"/> to <paramref name="now"/>: a band
        /// that is crossed rising (high, critical) or falling back to low after it was high; null otherwise.
        /// </summary>
        public static string Crossed(string before, string now)
        {
            if (before == null || before == now) return null;
            if (Rank(now) > Rank(before) && Rank(now) >= Rank("high")) return now;
            if (now == "low" && Rank(before) >= Rank("high")) return "low";
            return null;
        }

        private static int Rank(string band) => band == "critical" ? 3 : band == "high" ? 2 : band == "normal" ? 1 : 0;
    }
}
