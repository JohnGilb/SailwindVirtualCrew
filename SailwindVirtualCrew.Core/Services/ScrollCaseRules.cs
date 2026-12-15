using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A place as the navigators know it: a latitude and longitude, or (Scrambled Seas, or an island never fixed) only
    /// so far from an island, or both. Offsets are in degrees; the world is flat, so one is as long either way.
    /// </summary>
    public sealed class KnownPlace
    {
        public bool HasPosition;
        public double Latitude, Longitude;
        /// <summary>The island (its key) it is known relative to, or null.</summary>
        public string Island;
        public double East, North;
    }

    /// <summary>How far east and north (degrees) one island lies of another, as best known. False when it isn't.</summary>
    public delegate bool IslandOffset(string from, string to, out double east, out double north);

    /// <summary>Rules for the navigator's scroll case (docs/NavigatorMaps.md 13).</summary>
    public static class ScrollCaseRules
    {
        public const int Columns = 4, Rows = 2;
        public const int Slots = Columns * Rows;
        /// <summary>Its size against the charting kit it looks like.</summary>
        public const float Scale = 0.75f;
        public const string DefaultName = "scroll case";

        /// <summary>What a case goes by: the Captain's name for it, else <see cref="DefaultName"/>.</summary>
        public static string CaseName(ScrollCaseSaveData scrollCase) => GivenName(scrollCase?.name) ?? DefaultName;

        /// <summary>A typed name made fit to keep. Null for nothing typed, or what it goes by anyway.</summary>
        public static string GivenName(string typed)
        {
            string name = IslandNames.CleanGivenName(typed);
            return name == DefaultName ? null : name;
        }

        /// <summary>Degrees from the ship to the middle of a chart, or null when the navigators can't tell.</summary>
        public static double? Distance(KnownPlace ship, KnownPlace chart, IslandOffset between = null)
        {
            if (ship == null || chart == null)
                return null;
            bool related = !string.IsNullOrEmpty(ship.Island) && !string.IsNullOrEmpty(chart.Island);
            if (related && ship.Island == chart.Island)
                return Length(chart.East - ship.East, chart.North - ship.North);
            if (ship.HasPosition && chart.HasPosition)
                return Length(chart.Longitude - ship.Longitude, chart.Latitude - ship.Latitude);
            if (related && between != null && between(ship.Island, chart.Island, out double east, out double north))
                return Length(east + chart.East - ship.East, north + chart.North - ship.North);
            return null;
        }

        /// <summary>Closest first; those whose distance isn't known after the rest. Ties and unknowns keep their order.</summary>
        public static List<T> ClosestFirst<T>(IEnumerable<T> charts, Func<T, double?> distance) =>
            charts.Select(c => new KeyValuePair<T, double>(c, distance(c) ?? double.MaxValue)).OrderBy(c => c.Value).Select(c => c.Key).ToList();

        private static double Length(double x, double y) => Math.Sqrt(x * x + y * y);
    }
}
