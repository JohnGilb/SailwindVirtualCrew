using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a session's readings come to so far: one fix, or a latitude or longitude alone.</summary>
    public sealed class SightFix
    {
        internal SightFix(SightSessionSaveData session, NavigationResult result, double hours, string timeText, int latitudes, int longitudes)
        {
            Session = session; Result = result; Hours = hours; TimeText = timeText;
            LatitudeReadings = latitudes; LongitudeReadings = longitudes;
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
        public bool HasPosition => Result.HasLatitude && Result.HasLongitude;

        /// <summary>
        /// The session on the voyage track. <paramref name="reckoned"/>: for a latitude or longitude alone, the other
        /// coordinate as the navigator puts it, which says where along its line to draw it; null when they have no idea.
        /// </summary>
        public NavigatorShipLogEntrySaveData TrackEntry(float? reckoned = null) => new NavigatorShipLogEntrySaveData
        {
            name = Name, localDay = Session.day, night = Session.night, number = Session.number, noon = Session.noon, lastReadingHours = Hours,
            latitudeSum = Result.HasLatitude ? Result.Latitude * LatitudeReadings : 0f, latitudeCount = LatitudeReadings,
            longitudeSum = Result.HasLongitude ? Result.Longitude * LongitudeReadings : 0f, longitudeCount = LongitudeReadings,
            hasReckoned = !HasPosition && reckoned.HasValue, reckoned = !HasPosition ? reckoned ?? 0f : 0f,
        };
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

        /// <summary>
        /// Takes in a position reading and gives its session's fix so far; null for anything else. Earlier readings are
        /// moved along by the legs of <paramref name="chains"/> since. <paramref name="track"/>: the names already used.
        /// </summary>
        public SightFix Add(NavigationResult reading, double hours, string vessel, bool moored,
            IEnumerable<DeadReckoningChainSaveData> chains = null, IEnumerable<NavigatorShipLogEntrySaveData> track = null)
        {
            if (reading == null || reading.IsFailure || (!reading.HasLatitude && !reading.HasLongitude))
                return null;
            bool joins = Open != null && hours >= Open.startHours && hours - Open.startHours <= LengthHours + 1e-6
                && Open.vessel == vessel && Open.moored == moored && Open.navigator == reading.TakenBy;
            if (!joins)
                Open = Start(reading, hours, vessel, moored, track);
            Open.noon |= NavigatorLog.IsNearLocalNoon(reading.LocalTime);
            Open.readings.Add(new SightReadingSaveData
            {
                hours = hours, method = NavigationRules.ToolLabel(reading.Method), claimedIntelligence = reading.TakerClaimedIntelligence,
                hasLatitude = reading.HasLatitude, latitude = reading.Latitude, hasLongitude = reading.HasLongitude, longitude = reading.Longitude,
            });
            return WorkOut(Open, reading, hours, chains?.ToList());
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

        private static SightFix WorkOut(SightSessionSaveData session, NavigationResult newest, double hours, IReadOnlyList<DeadReckoningChainSaveData> chains)
        {
            double latitude = 0, longitude = 0;
            int latitudes = 0, longitudes = 0, claimed = int.MaxValue;
            foreach (var r in session.readings)
            {
                DeadReckoningRules.Sailed(chains, r.hours, hours, out double east, out double north);
                if (r.hasLatitude) { latitude += r.latitude + north; latitudes++; }
                if (r.hasLongitude) { longitude += r.longitude + east; longitudes++; }
                claimed = Math.Min(claimed, r.claimedIntelligence);
            }
            var result = new NavigationResult(newest.Method, newest.Day, newest.LocalTime,
                latitudes > 0, latitudes > 0 ? (float)(latitude / latitudes) : 0f,
                longitudes > 0, longitudes > 0 ? (float)(longitude / longitudes) : 0f)
            {
                TakenBy = newest.TakenBy, TakerClaimedIntelligence = claimed,
            };
            return new SightFix(session, result, hours, newest.TimeText, latitudes, longitudes);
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
