using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a session's readings come to so far: one fix, or a latitude or longitude alone.</summary>
    public sealed class SightFix
    {
        internal SightFix(SightSessionSaveData session, SightSum sum, double hours, string timeText)
        {
            Session = session; Result = sum.Result; Hours = hours; TimeText = timeText;
            LatitudeReadings = sum.Latitudes; LongitudeReadings = sum.Longitudes; Shape = sum.Shape;
            Marks = sum.Marks; Nearest = sum.Nearest;
            Instruments = string.Join("+", session.readings.Select(r => r.method).Distinct());
        }

        public SightSessionSaveData Session { get; }
        public string Name => Session.name;
        /// <summary>The averaged position, as a reading of the newest instrument at the newest reading's time.</summary>
        public NavigationResult Result { get; }
        public double Hours { get; }
        public string TimeText { get; }
        public int LatitudeReadings { get; }
        public int LongitudeReadings { get; }
        /// <summary>Every instrument used, once each: "Chronometer+Sun Compass".</summary>
        public string Instruments { get; }
        public SightShape Shape { get; }
        public bool HasPosition => Result.HasLatitude && Result.HasLongitude;
        /// <summary>A position, or a latitude or longitude alone. Else only lines, which place nothing yet.</summary>
        public bool HasCoordinate => Result.HasLatitude || Result.HasLongitude;
        /// <summary>Its lines as they are drawn; null when it is of latitudes and longitudes only, or they lie nowhere known.</summary>
        public List<SightMarkSaveData> Marks { get; }
        /// <summary>No position, but a line: the nearest point on it to where the navigator had the ship, and how far off it may be.</summary>
        public (double Latitude, double Longitude, double Error)? Nearest { get; }
        /// <summary>It has something to draw at sea.</summary>
        public bool CanBeTracked => HasCoordinate || Marks != null;
        /// <summary>What a fix with no coordinate is made of, for the Captain: "A line from Vega"; "No fix yet: Vega, Deneb".</summary>
        public string LinesText => (Session.readings.Count == 1 ? "A line from " : "No fix yet: ")
            + string.Join(", ", Session.readings.Select(r => r.measured).Where(m => m != null).Distinct());

        /// <summary>
        /// The session on the voyage track. <paramref name="reckoned"/>: for a latitude or longitude alone, the other
        /// coordinate as the navigator puts it, which says where along its line to draw it; null when they have no idea.
        /// </summary>
        public NavigatorShipLogEntrySaveData TrackEntry(float? reckoned = null) => new NavigatorShipLogEntrySaveData
        {
            name = Name, localDay = Session.day, night = Session.night, number = Session.number, noon = Session.noon, lastReadingHours = Hours,
            latitudeSum = Result.HasLatitude ? Result.Latitude * LatitudeReadings : 0f, latitudeCount = LatitudeReadings,
            longitudeSum = Result.HasLongitude ? Result.Longitude * LongitudeReadings : 0f, longitudeCount = LongitudeReadings,
            dialMinutes = Result.DialMinutes == 15 ? 0 : Result.DialMinutes,
            marks = Marks, shape = Marks == null ? 0 : (int)Shape,
            hasReckoned = !HasPosition && reckoned.HasValue, reckoned = !HasPosition ? reckoned ?? 0f : 0f,
        };
    }

    /// <summary>What some readings come to.</summary>
    public sealed class SightSum
    {
        /// <summary>As one reading by the newest instrument. With neither coordinate when their lines give none.</summary>
        public NavigationResult Result;
        /// <summary>How many had a say in each coordinate.</summary>
        public int Latitudes, Longitudes;
        public SightShape Shape;
        /// <summary>As <see cref="SightFix.Marks"/> and <see cref="SightFix.Nearest"/>.</summary>
        public List<SightMarkSaveData> Marks;
        public (double Latitude, double Longitude, double Error)? Nearest;
    }

    /// <summary>What the navigator knows besides the readings.</summary>
    public struct SightAids
    {
        /// <summary>The reckoning, whose legs move earlier readings along with the ship.</summary>
        public IReadOnlyList<DeadReckoningChainSaveData> Chains;
        /// <summary>Where they think the ship is.</summary>
        public (double Latitude, double Longitude)? Estimate;
        /// <summary>Her speed by the last chip log reading, for the way made that no leg covers; 0 moored or not known.</summary>
        public double Knots;
    }

    /// <summary>
    /// Sight sessions (docs/CrewApi.md, "Sessions: what makes a fix"): every position reading belongs to one, and each
    /// gives one fix, worked out again with every reading. A session starts with the first good reading and takes in
    /// those of the next <see cref="LengthHours"/>, whoever ordered them. Another navigator, another ship, or mooring
    /// and casting off end it early.
    /// </summary>
    public sealed class SightSessionLog
    {
        public const double LengthHours = 3.0;
        private int _lastDay, _lastNumber;
        private bool _lastNight;

        /// <summary>The newest session, until something ends it. It may have run its three hours: the next reading finds that out.</summary>
        public SightSessionSaveData Open { get; private set; }

        /// <summary>The session a reading taken now would join; null when it would start one.</summary>
        public SightSessionSaveData Joined(string navigator, double hours, string vessel, bool moored) =>
            Open != null && hours >= Open.startHours && hours - Open.startHours <= LengthHours + 1e-6
                && Open.vessel == vessel && Open.moored == moored && Open.navigator == navigator ? Open : null;

        /// <summary>
        /// Takes in a position reading and gives its session's fix so far; null for anything else. Earlier readings are
        /// moved along by the legs of <paramref name="chains"/> since. <paramref name="track"/>: the names already used.
        /// </summary>
        public SightFix Add(NavigationResult reading, double hours, string vessel, bool moored,
            IEnumerable<DeadReckoningChainSaveData> chains = null, IEnumerable<NavigatorShipLogEntrySaveData> track = null) =>
            Add(reading, hours, vessel, moored, new SightAids { Chains = chains?.ToList() }, track);

        public SightFix Add(NavigationResult reading, double hours, string vessel, bool moored, SightAids aids, IEnumerable<NavigatorShipLogEntrySaveData> track)
        {
            if (reading == null || reading.IsFailure || (!reading.HasLatitude && !reading.HasLongitude && reading.Line == null))
                return null;
            if (Joined(reading.TakenBy, hours, vessel, moored) == null)
                Open = Start(reading, hours, vessel, moored, track);
            Open.noon |= NavigatorLog.IsNearLocalNoon(reading.LocalTime);
            Open.readings.Add(new SightReadingSaveData
            {
                hours = hours, method = reading.Instrument.Label, claimedIntelligence = reading.TakerClaimedIntelligence,
                hasLatitude = reading.HasLatitude, latitude = reading.Latitude, hasLongitude = reading.HasLongitude, longitude = reading.Longitude,
                instrument = reading.Instrument.Id, measured = reading.Measured, precision = reading.Precision, line = reading.Line,
            });
            return new SightFix(Open, Combine(reading, Open.readings, hours, aids), hours, reading.TimeText);
        }

        private SightSessionSaveData Start(NavigationResult reading, double hours, string vessel, bool moored, IEnumerable<NavigatorShipLogEntrySaveData> track)
        {
            NavigationRules.SessionDay(reading.Day, reading.LocalTime, out int day, out bool night);
            int number = _lastNumber > 0 && _lastDay == day && _lastNight == night ? _lastNumber : 0;
            if (track != null)
                foreach (var e in track)
                    if (e != null && e.localDay == day && e.night == night)
                        number = Math.Max(number, Math.Max(1, e.number));
            number++;
            _lastDay = day;
            _lastNight = night;
            _lastNumber = number;
            return new SightSessionSaveData
            {
                name = NavigationRules.SessionName(day, night, number), day = day, night = night, number = number,
                startHours = hours, vessel = vessel, moored = moored, navigator = reading.TakenBy,
            };
        }

        /// <summary>
        /// What some readings come to, as one by the instrument and at the time of <paramref name="newest"/>, each moved along
        /// with the ship since. Latitudes and longitudes alone are averaged by how finely each was read
        /// (<see cref="NavigationRules.SightWeight"/>); with any other line among them, <see cref="PositionSolver"/> finds
        /// the position that fits them all.
        /// </summary>
        public static SightSum Combine(NavigationResult newest, IReadOnlyList<SightReadingSaveData> readings, double hours, SightAids aids)
        {
            if (readings.Any(r => r.line != null))
            {
                var solved = Solve(readings, hours, aids);
                if (solved.HasPosition)
                    return new SightSum
                    {
                        Result = Result(newest, readings, true, solved.Latitude, true, solved.Longitude, Math.Max(solved.LatitudeError, solved.LongitudeError)),
                        Latitudes = readings.Count, Longitudes = readings.Count, Shape = solved.Shape, Marks = solved.Marks,
                    };
                var sum = Average(newest, readings, hours, aids);
                if (!sum.Result.HasLatitude || !sum.Result.HasLongitude)
                {
                    sum.Shape = solved.Shape;
                    sum.Marks = solved.Marks.Count > 0 ? solved.Marks : null;
                    sum.Nearest = solved.Nearest;
                }
                return sum;
            }
            return Average(newest, readings, hours, aids);
        }

        private static SightSum Average(NavigationResult newest, IReadOnlyList<SightReadingSaveData> readings, double hours, SightAids aids)
        {
            double latitude = 0, longitude = 0, latitudeWeight = 0, longitudeWeight = 0, latitudeError = 0, longitudeError = 0;
            int latitudes = 0, longitudes = 0;
            foreach (var r in readings)
            {
                double way = Moved(r, hours, aids, out double north, out double east);
                double weight = NavigationRules.SightWeight(r.precision);
                // A weighted mean of values each within its bound is within the same mean of the bounds.
                double error = ErrorOf(r) + way;
                if (r.hasLatitude) { latitude += weight * (r.latitude + north); latitudeWeight += weight; latitudeError += weight * error; latitudes++; }
                if (r.hasLongitude) { longitude += weight * (r.longitude + east); longitudeWeight += weight; longitudeError += weight * error; longitudes++; }
            }
            return new SightSum
            {
                Result = Result(newest, readings, latitudes > 0, latitudes > 0 ? latitude / latitudeWeight : 0, longitudes > 0, longitudes > 0 ? longitude / longitudeWeight : 0,
                    Math.Max(latitudes > 0 ? latitudeError / latitudeWeight : 0, longitudes > 0 ? longitudeError / longitudeWeight : 0)),
                Latitudes = latitudes, Longitudes = longitudes,
                Shape = latitudes > 0 && longitudes > 0 ? SightShape.Crossing : latitudes + longitudes > 0 ? SightShape.Line : SightShape.None,
            };
        }

        private static NavigationResult Result(NavigationResult newest, IReadOnlyList<SightReadingSaveData> readings,
            bool hasLatitude, double latitude, bool hasLongitude, double longitude, double error) =>
            new NavigationResult(newest.Instrument, newest.Day, newest.LocalTime, hasLatitude, (float)latitude, hasLongitude, (float)longitude)
            {
                TakenBy = newest.TakenBy, TakerClaimedIntelligence = readings.Min(r => r.claimedIntelligence),
                DialMinutes = readings.Min(r => Instruments.Find(r.instrument)?.DialMinutes ?? 15),
                // Ours alone go by the claimed Intelligence, as they always have.
                OwnErrorDegrees = readings.Any(r => r.precision > 0) ? (float)error : (float?)null,
            };

        // The error of a latitude or longitude, by its taker's word.
        private static double ErrorOf(SightReadingSaveData r) =>
            r.precision > 0 ? NavigationRules.SightErrorDegrees(r.precision, r.claimedIntelligence)
                : NavigationRules.MaxErrorDegrees(Math.Max(1, Math.Min(7, r.claimedIntelligence)));

        // How far the ship was reckoned to sail since a reading, and (returned) how far she may have in hours no leg covers.
        private static double Moved(SightReadingSaveData r, double hours, SightAids aids, out double north, out double east)
        {
            DeadReckoningRules.Sailed(aids.Chains, r.hours, hours, out east, out north, out double reckoned);
            return Math.Max(0, hours - r.hours - reckoned) * Math.Max(0, aids.Knots) / NavigatorMapRules.MilesPerDegree;
        }

        // The position that fits the readings, each line's place and slope kept as it is found.
        private static SolvedPosition Solve(IReadOnlyList<SightReadingSaveData> readings, double hours, SightAids aids)
        {
            var lines = new List<SolverLine>();
            var from = new List<SightLineSaveData>();
            foreach (var r in readings)
            {
                double way = Moved(r, hours, aids, out double north, out double east);
                void Put(SolverLine line, SightLineSaveData saved)
                {
                    line.MovedNorth = north;
                    line.MovedEast = east;
                    line.WayError = way;
                    lines.Add(line);
                    from.Add(saved);
                }
                double precision = NavigationRules.LinePrecision(r.precision);
                if (r.hasLatitude) Put(new SolverLine { Kind = MeasurementKind.Latitude, Read = r.latitude, Precision = precision, Error = ErrorOf(r) }, null);
                if (r.hasLongitude) Put(new SolverLine { Kind = MeasurementKind.Longitude, Read = r.longitude, Precision = precision, Error = ErrorOf(r) }, null);
                var l = r.line;
                if (l == null || !(r.precision > 0) || (l.kind == (int)MeasurementKind.Other && l.at == null && !l.hasPoint))
                    continue;
                Put(new SolverLine
                {
                    Kind = (MeasurementKind)l.kind, Read = l.read, WrapsAt = l.wrapsAt, TargetLatitude = l.targetLatitude, TargetLongitude = l.targetLongitude,
                    // Without the mod's function, straight on from where it was last worked out.
                    At = l.at ?? ((latitude, longitude) => l.read + l.slopeNorth * (latitude - l.pointLatitude) + l.slopeEast * (longitude - l.pointLongitude)),
                    Precision = r.precision, Error = r.precision * NavigationRules.MisreadTimes(r.claimedIntelligence),
                    PlaceError = l.placeError + (r.claimedIntelligence <= 1 ? NavigationRules.LostDegrees : 0),
                }, l);
            }
            var solved = PositionSolver.Solve(lines, aids.Estimate);
            for (int i = 0; i < solved.Lines.Length; i++)
            {
                var at = solved.Lines[i];
                if (from[i] == null || !at.Known) continue;
                from[i].hasPoint = true;
                from[i].pointLatitude = at.Latitude;
                from[i].pointLongitude = at.Longitude;
                from[i].slopeNorth = at.SlopeNorth;
                from[i].slopeEast = at.SlopeEast;
            }
            return solved;
        }

        /// <summary>How a session's readings change to the north and east, over their precision, for choosing what crosses them best.</summary>
        public static IEnumerable<(double North, double East)> Slopes(SightSessionSaveData session)
        {
            foreach (var r in session?.readings ?? new List<SightReadingSaveData>())
            {
                double precision = NavigationRules.LinePrecision(r.precision);
                if (r.hasLatitude) yield return (1 / precision, 0);
                if (r.hasLongitude) yield return (0, 1 / precision);
                if (r.line != null && r.line.hasPoint) yield return (r.line.slopeNorth / r.precision, r.line.slopeEast / r.precision);
            }
        }

        /// <summary>The next reading starts a new session.</summary>
        public void End() => Open = null;

        /// <summary>Where the ship is now: another ship, mooring or anchoring, or casting off ends the session.</summary>
        public void Watch(string vessel, bool moored)
        {
            if (Open != null && !string.IsNullOrEmpty(vessel) && (Open.vessel != vessel || Open.moored != moored))
                End();
        }

        public SightSessionsSaveData Snapshot() =>
            new SightSessionsSaveData { open = Open, lastDay = _lastDay, lastNight = _lastNight, lastNumber = _lastNumber };

        public void Restore(SightSessionsSaveData data)
        {
            Open = data?.open;
            if (Open != null)
                Open.readings = Open.readings?.Where(r => r != null).ToList() ?? new List<SightReadingSaveData>();
            _lastDay = data?.lastDay ?? 0;
            _lastNight = data?.lastNight ?? false;
            _lastNumber = data?.lastNumber ?? 0;
        }
    }
}
