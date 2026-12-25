using System;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Our instruments, as saves from before <see cref="Core.Instrument.Id"/>s number them: the bits of
    /// NavigatorSettings.DisallowedMask. Closed: an instrument now is an <see cref="Core.Instrument"/>.
    /// </summary>
    public enum NavigationMethod { Quadrant, SunCompass, Chronometer, Chronocompass, ChipLog }

    /// <summary>What the navigator reports from one reading (architecture step 6: model in the core).</summary>
    public class NavigationResult
    {
        public Instrument Instrument { get; }
        public int Day { get; }
        public float LocalTime { get; }
        public bool HasLatitude   { get; }
        public bool HasLongitude  { get; }
        public float Latitude { get; }
        public float Longitude { get; }
        public string LatitudeText  => HasLatitude ? FormatLat(Latitude, DialMinutes) : null;
        public string LongitudeText => HasLongitude ? FormatLon(Longitude, DialMinutes) : null;
        /// <summary>Positions are written to the nearest this many minutes: the instrument's, or a session's finest.</summary>
        public int DialMinutes { get; set; } = 15;
        public string Header        { get; }
        /// <summary>When it was taken, as the navigator writes it: "H12:24" with a timepiece aboard, else "Day".</summary>
        public string TimeText      { get; }
        public string FailureMessage { get; }
        public bool IsFailure => FailureMessage != null;
        /// <summary>A chip log reading: the ship's speed in knots as the navigator read the dial.</summary>
        public bool HasSpeed { get; }
        public float Knots { get; }
        public string SpeedText => HasSpeed ? NavigatorMapRules.SayKnots(Knots) : null;
        /// <summary>Who took the reading, for the Island Log; null when not known.</summary>
        public string TakenBy { get; set; }
        /// <summary>The taker's advertised Intelligence (exhaustion not counted): what an island sight is trusted to.</summary>
        public int TakerClaimedIntelligence { get; set; } = 5;
        /// <summary>
        /// How finely a mod's instrument reads (degrees): the most a navigator of Intelligence 7 is out by. 0: ours, which
        /// have an error of their own (<see cref="NavigationRules.MaxErrorDegrees"/>).
        /// </summary>
        public double Precision { get; set; }
        /// <summary>What a mod's instrument measured, as the mod names it ("the pole star"); else null.</summary>
        public string Measured { get; set; }
        /// <summary>The line it puts the ship on, when that is neither a latitude nor a longitude; else null.</summary>
        public SightLineSaveData Line { get; set; }
        /// <summary>How far it may be off by its taker's word (degrees, either axis), when a mod's instrument had a part in it; else null.</summary>
        public float? OwnErrorDegrees { get; set; }

        public NavigationResult(Instrument instrument, int day, float localTime,
            bool hasLat, float lat, bool hasLon, float lon)
            : this(instrument, day, localTime, hasLat, lat, hasLon, lon, false)
        {
        }

        public NavigationResult(Instrument instrument, int day, float localTime,
            bool hasLat, float lat, bool hasLon, float lon, bool hasPreciseTime)
            : this(instrument, day, localTime, hasLat, lat, hasLon, lon, hasPreciseTime, false, 0f)
        {
        }

        private NavigationResult(Instrument instrument, int day, float localTime,
            bool hasLat, float lat, bool hasLon, float lon, bool hasPreciseTime, bool hasSpeed, float knots)
        {
            HasSpeed      = hasSpeed;
            Knots         = knots;
            Instrument    = instrument;
            Day           = day;
            LocalTime     = localTime;
            HasLatitude   = hasLat;
            HasLongitude  = hasLon;
            Latitude      = lat;
            Longitude     = lon;
            DialMinutes   = instrument.DialMinutes;
            TimeText = FormatTime(instrument, localTime, hasPreciseTime);
            Header = $"D{day} {TimeText} {instrument.Label}";
        }

        /// <summary>A chip log reading: a speed, no position.</summary>
        public static NavigationResult Speed(int day, float localTime, float knots, bool hasPreciseTime)
        {
            return new NavigationResult(Instruments.ChipLog, day, localTime, false, 0f, false, 0f, hasPreciseTime, true, knots);
        }

        /// <summary>A reading the weather prevented; <paramref name="conditions"/> as in "the rain".</summary>
        public static NavigationResult Failure(Instrument instrument, string conditions)
        {
            string tool = instrument.Label;
            return new NavigationResult(instrument, $"I can't use the {tool}; I can't see through {conditions}!");
        }

        private NavigationResult(Instrument instrument, string failureMessage)
        {
            Instrument = instrument;
            FailureMessage = failureMessage;
        }

        private static string FormatTime(Instrument instrument, float localTime, bool hasPreciseTime)
        {
            bool preciseTime = hasPreciseTime
                            || instrument == Instruments.Chronometer
                            || instrument == Instruments.Chronocompass;
            return preciseTime ? FormatPreciseTime(localTime) : GetTimePeriod(localTime);
        }

        private static string FormatPreciseTime(float localTime)
        {
            int totalMinutes = (int)Math.Round(localTime * 60f);
            totalMinutes %= 24 * 60;
            if (totalMinutes < 0)
                totalMinutes += 24 * 60;

            int hour = totalMinutes / 60;
            int minute = totalMinutes % 60;
            return $"H{hour:00}:{minute:00}";
        }

        private static string GetTimePeriod(float localTime)
        {
            if (localTime >= 4f  && localTime < 8f)  return "Dawn";
            if (localTime >= 8f  && localTime < 18f) return "Day";
            if (localTime >= 18f && localTime < 20f) return "Dusk";
            return "Night";
        }

        public static string FormatLat(float lat, int dialMinutes = 15) => Format(lat, dialMinutes, "N", "S");

        public static string FormatLon(float lon, int dialMinutes = 15) => Format(lon, dialMinutes, "E", "W");

        private static string Format(float degrees, int dialMinutes, string positive, string negative)
        {
            int minutes = (int)Math.Round(Math.Abs((double)degrees) * 60.0 / dialMinutes) * dialMinutes;
            return $"{minutes / 60}° {minutes % 60:D2}' {(degrees < 0 && minutes > 0 ? negative : positive)}";
        }
    }
}
