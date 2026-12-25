using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>What a <see cref="Measurement"/> or <see cref="PositionLine"/> is of. More kinds come in minor versions. New in API 1.3.</summary>
    public enum MeasurementKind
    {
        /// <summary>Degrees north.</summary>
        Latitude = 0,
        /// <summary>Degrees east.</summary>
        Longitude = 1,
    }

    /// <summary>
    /// One thing for the navigator to measure with a mod's instrument (NavigationInstrument.Take). The mod says what and
    /// how finely; Virtual Crew reads it where the ship truly is, adds the navigator's error and works out the position.
    /// New in API 1.3.
    /// </summary>
    public sealed class Measurement
    {
        private string _name;
        private double _precision;

        private Measurement(MeasurementKind kind, double precisionDegrees)
        {
            Kind = kind;
            Precision = precisionDegrees;
        }

        public MeasurementKind Kind { get; }

        /// <summary>What is measured, for the crew's lines and the event: "the pole star". Default: "the latitude" or "the longitude".</summary>
        public string Name
        {
            get => _name ?? (Kind == MeasurementKind.Latitude ? "the latitude" : "the longitude");
            set => _name = string.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// The most a navigator of Intelligence 7 misreads it by, in degrees; lesser ones misread it by more. More than 0.
        /// </summary>
        public double Precision
        {
            get => _precision;
            set
            {
                if (!(value > 0) || value > 90) throw new ArgumentOutOfRangeException(nameof(Precision), value, "more than 0 degrees, and no more than 90");
                _precision = value;
            }
        }

        /// <summary>The ship's latitude itself, as a quadrant reads it.</summary>
        public static Measurement Latitude(double precisionDegrees) => new Measurement(MeasurementKind.Latitude, precisionDegrees);

        /// <summary>The ship's longitude itself, as a chronometer reads it.</summary>
        public static Measurement Longitude(double precisionDegrees) => new Measurement(MeasurementKind.Longitude, precisionDegrees);
    }

    /// <summary>
    /// One measurement as the navigator read it, error and all. It says the ship is somewhere along a line: a latitude's
    /// or longitude's. New in API 1.3.
    /// </summary>
    public sealed class PositionLine
    {
        private PositionLine(SightReadingSaveData r, MeasurementKind kind)
        {
            InstrumentId = r.instrument ?? Instruments.All.FirstOrDefault(i => i.IsOurs && i.Label == r.method)?.Id;
            Kind = kind;
            Name = r.measured ?? (kind == MeasurementKind.Latitude ? "the latitude" : "the longitude");
            Read = kind == MeasurementKind.Latitude ? r.latitude : r.longitude;
            At = new GameHours(r.hours);
        }

        /// <summary>What it was taken with: <see cref="NavigatorInstrumentIds"/>, or another mod's id.</summary>
        public string InstrumentId { get; }
        public MeasurementKind Kind { get; }
        /// <summary>What was measured (<see cref="Measurement.Name"/>).</summary>
        public string Name { get; }
        /// <summary>As read: degrees north, or degrees east.</summary>
        public double Read { get; }
        public GameHours At { get; }

        internal static IReadOnlyList<PositionLine> Of(IEnumerable<SightReadingSaveData> readings)
        {
            var lines = new List<PositionLine>();
            if (readings != null)
                foreach (var r in readings)
                {
                    if (r.hasLatitude) lines.Add(new PositionLine(r, MeasurementKind.Latitude));
                    if (r.hasLongitude) lines.Add(new PositionLine(r, MeasurementKind.Longitude));
                }
            return lines;
        }
    }
}
