using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>What a <see cref="Measurement"/> or <see cref="PositionLine"/> is of. More kinds may come in minor versions. New in API 1.2.</summary>
    public enum MeasurementKind
    {
        /// <summary>Degrees north.</summary>
        Latitude = 0,
        /// <summary>Degrees east.</summary>
        Longitude = 1,
        /// <summary>The bearing of a place the navigator knows, in degrees from true north.</summary>
        Bearing = 2,
        /// <summary>The distance to a place the navigator knows, in miles.</summary>
        Distance = 3,
        /// <summary>Anything else that depends on where the ship is: the height of a star.</summary>
        Other = 4,
    }

    /// <summary>What a session's lines make, those that run within 10° of each other counting as one. New in API 1.2.</summary>
    public enum SightShape
    {
        /// <summary>Lines, but no position: they cross at under 30°, or fit two places as well.</summary>
        None = 0,
        /// <summary>One line: the ship is somewhere along it.</summary>
        Line = 1,
        /// <summary>Two that cross: a position with nothing to show how good it is.</summary>
        Crossing = 2,
        /// <summary>Three, and the triangle between them, with the position inside.</summary>
        Triangle = 3,
        /// <summary>Four or more, or three that make too thin a triangle: a ring round the position that touches them all.</summary>
        Ring = 4,
    }

    /// <summary>
    /// One thing for the navigator to measure with a mod's instrument (NavigationInstrument.Take): any number that depends
    /// on where the ship is. The mod says what it is and how finely it can be read; Virtual Crew reads it where the ship
    /// truly is, adds the navigator's error and works out the position. New in API 1.2.
    /// </summary>
    /// <remarks>
    /// The world is flat, and a degree is 140 miles both ways. Two measurements make a position when their lines cross at 30°
    /// or more. A bearing and a distance to one place always do, wherever the navigator thinks the ship is; two distances fit
    /// two places, and the navigator takes the one nearer to where they thought they were.
    /// </remarks>
    public sealed class Measurement
    {
        private string _name;
        private double _precision, _wrapsAt;

        private Measurement(MeasurementKind kind, string name, double precision, Func<double, double, GameHours, double> at)
        {
            Kind = kind;
            At = at ?? throw new ArgumentNullException(nameof(at));
            Precision = precision;
            Name = name;
        }

        public MeasurementKind Kind { get; }

        /// <summary>What is measured, for the crew's lines and the event: "the pole star". A default for each kind.</summary>
        public string Name
        {
            get => _name ?? DefaultName(Kind);
            set => _name = string.IsNullOrEmpty(value) ? null : value;
        }

        internal static string DefaultName(MeasurementKind kind) => kind == MeasurementKind.Latitude ? "the latitude"
            : kind == MeasurementKind.Longitude ? "the longitude" : kind == MeasurementKind.Bearing ? "a bearing"
            : kind == MeasurementKind.Distance ? "a distance" : "a sight";

        /// <summary>
        /// The most a navigator of Intelligence 7 misreads it by, in its own units; lesser ones misread it by more. More
        /// than 0, and no more than 90 if it is in degrees north, east or of bearing.
        /// </summary>
        public double Precision
        {
            get => _precision;
            set
            {
                bool degrees = Kind == MeasurementKind.Latitude || Kind == MeasurementKind.Longitude || Kind == MeasurementKind.Bearing;
                if (!(value > 0) || double.IsInfinity(value) || (degrees && value > 90))
                    throw new ArgumentOutOfRangeException(nameof(Precision), value, degrees ? "more than 0 degrees, and no more than 90" : "more than 0");
                _precision = value;
            }
        }

        /// <summary>
        /// What it reads at a latitude and longitude, at a time, as the navigator believes. Arithmetic only: it may be
        /// called some thousands of times for one sight, and goes on being called until the session ends.
        /// </summary>
        public Func<double, double, GameHours, double> At { get; }

        /// <summary>
        /// What it really reads at this moment, when that can differ from <see cref="At"/>: a light the navigator has in the
        /// wrong place, a crooked compass. Null: as <see cref="At"/> has it where the ship truly is. Asked once.
        /// </summary>
        public Func<double> Reads { get; set; }

        /// <summary>What the instrument can read. A sight outside it takes its time and gives no line. Default: anything.</summary>
        public double Lowest { get; set; } = double.NegativeInfinity;
        public double Highest { get; set; } = double.PositiveInfinity;

        /// <summary>Where it starts again from 0: 360 for a bearing. 0: it doesn't.</summary>
        public double WrapsAt
        {
            get => _wrapsAt;
            set => _wrapsAt = value >= 0 && !double.IsInfinity(value) ? value : throw new ArgumentOutOfRangeException(nameof(WrapsAt), value, "0 or more");
        }

        internal double TargetLatitude, TargetLongitude;
        /// <summary>How far off the navigator may have the target, degrees on each axis, when they charted it themself.</summary>
        internal double PlaceError;

        /// <summary>The ship's latitude itself, as a quadrant reads it.</summary>
        public static Measurement Latitude(double precisionDegrees) =>
            new Measurement(MeasurementKind.Latitude, null, precisionDegrees, (latitude, longitude, time) => latitude);

        /// <summary>The ship's longitude itself, as a chronometer reads it.</summary>
        public static Measurement Longitude(double precisionDegrees) =>
            new Measurement(MeasurementKind.Longitude, null, precisionDegrees, (latitude, longitude, time) => longitude);

        /// <summary>The bearing of a place, in degrees from true north. The farther off it is, the less it tells.</summary>
        /// <remarks>For an island on the navigator's chart: <c>CrewNavigator.BearingToIsland</c>.</remarks>
        public static Measurement BearingTo(string name, double latitude, double longitude, double precisionDegrees) =>
            new Measurement(MeasurementKind.Bearing, name, precisionDegrees, (lat, lon, time) => SolverLine.Bearing(lat, lon, latitude, longitude))
            {
                TargetLatitude = latitude, TargetLongitude = longitude, WrapsAt = 360,
            };

        /// <summary>The distance to a place, in miles. Give a bearing with it if you can: two distances fit two places.</summary>
        /// <remarks>For an island on the navigator's chart: <c>CrewNavigator.MilesToIsland</c>.</remarks>
        public static Measurement MilesTo(string name, double latitude, double longitude, double precisionMiles) =>
            new Measurement(MeasurementKind.Distance, name, precisionMiles, (lat, lon, time) => SolverLine.Miles(lat, lon, latitude, longitude))
            {
                TargetLatitude = latitude, TargetLongitude = longitude, Lowest = 0,
            };

        /// <summary>
        /// Anything else, in units of your own: the height of a star, by your own sky. It must change steadily with latitude or
        /// longitude, and not depend on the ship's speed or heading.
        /// </summary>
        public static Measurement Of(string name, double precision, Func<double, double, GameHours, double> at) =>
            new Measurement(MeasurementKind.Other, name, precision, at);

        internal static List<Measurement> BestOf(IReadOnlyList<Measurement> candidates, int count, SightSessionSaveData session, double latitude, double longitude, GameHours time)
        {
            var readable = candidates.Where(m =>
            {
                double reads = m.At(latitude, longitude, time);
                return reads >= m.Lowest && reads <= m.Highest;
            }).ToList();
            var slopes = readable.Select(m =>
            {
                new SolverLine
                {
                    Kind = m.Kind, At = (lat, lon) => m.At(lat, lon, time), WrapsAt = m.WrapsAt, TargetLatitude = m.TargetLatitude, TargetLongitude = m.TargetLongitude,
                }.Slope(latitude, longitude, out double north, out double east);
                return (north / m.Precision, east / m.Precision);
            }).ToList();
            return PositionSolver.Best(slopes, count, SightSessionLog.Slopes(session)).Select(i => readable[i]).ToList();
        }

        /// <summary>The line it makes when it reads this; null for a latitude or longitude, which a reading keeps as itself.</summary>
        internal SightLineSaveData Line(double read, Func<double, double, double> at) =>
            Kind == MeasurementKind.Latitude || Kind == MeasurementKind.Longitude ? null : new SightLineSaveData
            {
                kind = (int)Kind, read = read, wrapsAt = WrapsAt, targetLatitude = TargetLatitude, targetLongitude = TargetLongitude,
                placeError = PlaceError, at = Kind == MeasurementKind.Other ? at : null,
            };
    }

    /// <summary>
    /// One measurement as the navigator read it, error and all. It says the ship is somewhere along a line: a latitude's
    /// or longitude's, one from a known place, a circle round it, or any other. New in API 1.2.
    /// </summary>
    public sealed class PositionLine
    {
        private PositionLine(SightReadingSaveData r, MeasurementKind kind, double read)
        {
            InstrumentId = r.instrument ?? Instruments.All.FirstOrDefault(i => i.IsOurs && i.Label == r.method)?.Id;
            Kind = kind;
            Name = r.measured ?? Measurement.DefaultName(kind);
            Read = read;
            At = new GameHours(r.hours);
            if (r.line == null)
                return;
            HasTarget = kind == MeasurementKind.Bearing || kind == MeasurementKind.Distance;
            TargetLatitude = r.line.targetLatitude;
            TargetLongitude = r.line.targetLongitude;
            HasPoint = r.line.hasPoint;
            Latitude = r.line.pointLatitude;
            Longitude = r.line.pointLongitude;
            // Square to the way it changes fastest.
            if (HasPoint) DirectionDegrees = (SolverLine.Bearing(0, 0, r.line.slopeNorth, r.line.slopeEast) + 90) % 180;
        }

        /// <summary>What it was taken with: <see cref="NavigatorInstrumentIds"/>, or another mod's id.</summary>
        public string InstrumentId { get; }
        public MeasurementKind Kind { get; }
        /// <summary>What was measured (<see cref="Measurement.Name"/>).</summary>
        public string Name { get; }
        /// <summary>As read, in the measurement's own units: degrees north or east, degrees of bearing, miles.</summary>
        public double Read { get; }
        public GameHours At { get; }
        /// <summary>A bearing or a distance: the place it is to, as the navigator has it.</summary>
        public bool HasTarget { get; }
        public double TargetLatitude { get; }
        public double TargetLongitude { get; }
        /// <summary>
        /// A bearing, a distance or another measurement, once the navigator has some idea where the ship is: a point on the
        /// line, near the ship, and the way it runs there. Where it was when it was read: the ship may have sailed since.
        /// </summary>
        public bool HasPoint { get; }
        public double Latitude { get; }
        public double Longitude { get; }
        /// <summary>From true north, 0 to 180: a line has no front.</summary>
        public double DirectionDegrees { get; }

        internal static IReadOnlyList<PositionLine> Of(IEnumerable<SightReadingSaveData> readings)
        {
            var lines = new List<PositionLine>();
            if (readings != null)
                foreach (var r in readings)
                {
                    if (r.hasLatitude) lines.Add(new PositionLine(r, MeasurementKind.Latitude, r.latitude));
                    if (r.hasLongitude) lines.Add(new PositionLine(r, MeasurementKind.Longitude, r.longitude));
                    if (r.line != null) lines.Add(new PositionLine(r, (MeasurementKind)r.line.kind, r.line.read));
                }
            return lines;
        }
    }
}
