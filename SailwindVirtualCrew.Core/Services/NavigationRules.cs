using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Where a reading goes on the chart.</summary>
    public struct ChartPlacement
    {
        /// <summary>Kept in the ship's log and on the voyage track.</summary>
        public bool ShipLog;
        /// <summary>Added to the island the ship is moored at.</summary>
        public bool Island;
    }

    /// <summary>
    /// The navigator's rules (architecture step 6): when each instrument may be used and what it measures, how long
    /// it is spent for, how far off a reading can be, which local day it is, and where a reading is charted.
    /// </summary>
    public static class NavigationRules
    {
        public static string ToolLabel(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant:      return "Quadrant";
                case NavigationMethod.SunCompass:    return "Sun Compass";
                case NavigationMethod.Chronometer:   return "Chronometer";
                case NavigationMethod.Chronocompass: return "Chronocompass";
                case NavigationMethod.ChipLog:       return "Chip Log";
                default: return method.ToString();
            }
        }

        /// <summary>A session's name, as charts, reports and logs give it: "D125-Day-1".</summary>
        public static string SessionName(int day, bool night, int number) => "D" + day + (night ? "-Night-" : "-Day-") + number;

        /// <summary>What a track entry goes by; a day's entry from before sessions is that day's first.</summary>
        public static string TrackLabel(NavigatorShipLogEntrySaveData entry) => entry.name ?? SessionName(entry.localDay, entry.night, Math.Max(1, entry.number));

        /// <summary>
        /// The day or night a session started at this local time belongs to: day from 6:00 up to 18:00, and a night to
        /// the day it began on, so before 6:00 it is still the day before's.
        /// </summary>
        public static void SessionDay(int localDay, float localHour, out int day, out bool night)
        {
            float hour = WatchClock.NormalizeHour(localHour);
            night = hour < 6f || hour >= 18f;
            day = hour < 6f ? Math.Max(0, localDay - 1) : localDay;
        }

        /// <summary>
        /// A track entry the navigator reports as the last fix: a position, or a noon latitude or longitude alone. A
        /// night's lone latitude corrects the reckoning, but isn't where the ship is.
        /// </summary>
        public static bool CountsAsFix(NavigatorShipLogEntrySaveData entry) =>
            entry != null && (entry.HasPosition || (!entry.night && (entry.HasLatitude || entry.HasLongitude)));

        /// <summary>How a chronometer's longitude and a sun compass' latitude taken together were entered before sessions.</summary>
        public const string PairedLabel = "Chronometer+Sun Compass";
        /// <summary>Game hours a chronometer and a sun compass reading may be apart to count as one sight.</summary>
        public const double PairedHours = 0.5;

        /// <summary>
        /// Whether two sights from before sessions (by tool label, game hours and taker) make one: a chronometer's and a sun
        /// compass', in either order, within <see cref="PairedHours"/>, by the same navigator.
        /// </summary>
        public static bool IsPair(string labelA, double hoursA, string takerA, string labelB, double hoursB, string takerB)
        {
            string sun = ToolLabel(NavigationMethod.SunCompass), chronometer = ToolLabel(NavigationMethod.Chronometer);
            return ((labelA == sun && labelB == chronometer) || (labelA == chronometer && labelB == sun))
                && Math.Abs(hoursA - hoursB) <= PairedHours + 1e-6 && takerA == takerB;
        }

        /// <summary>The game item the instrument is.</summary>
        public static string ToolItemName(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant:      return "quadrant";
                case NavigationMethod.SunCompass:    return "sun compass";
                case NavigationMethod.Chronometer:   return "chronometer";
                case NavigationMethod.Chronocompass: return "chronocompass";
                case NavigationMethod.ChipLog:       return "chip log";
                default: return method.ToString().ToLowerInvariant();
            }
        }

        public static bool MeasuresLatitude(NavigationMethod method) =>
            method == NavigationMethod.Quadrant || method == NavigationMethod.SunCompass || method == NavigationMethod.Chronocompass;

        public static bool MeasuresLongitude(NavigationMethod method) =>
            method == NavigationMethod.Chronometer || method == NavigationMethod.Chronocompass;

        /// <summary>The chip log measures the ship's speed, not where it is.</summary>
        public static bool MeasuresSpeed(NavigationMethod method) => method == NavigationMethod.ChipLog;

        /// <summary>Whether the instrument needs a clear sky: all but the chip log, which reads the water.</summary>
        public static bool NeedsSky(NavigationMethod method) => method != NavigationMethod.ChipLog;

        /// <summary>
        /// The local hours the instrument works in: the quadrant by the stars (18:00-06:00), the sun compass and
        /// chronometer around noon (11:00-13:00), the chronocompass by day (08:00-16:00), the chip log at any hour.
        /// </summary>
        public static bool IsInTimeWindow(NavigationMethod method, float localHour)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant:      return WatchClock.IsHourInWindow(localHour, 18f, 6f);
                case NavigationMethod.SunCompass:    return WatchClock.IsHourInWindow(localHour, 11f, 13f);
                case NavigationMethod.Chronometer:   return WatchClock.IsHourInWindow(localHour, 11f, 13f);
                case NavigationMethod.Chronocompass: return WatchClock.IsHourInWindow(localHour, 8f, 16f);
                case NavigationMethod.ChipLog:       return true;
                default: return false;
            }
        }

        /// <summary>Game hours an instrument is spent for after a reading: the quadrant 8, the chip log none, the others 2.</summary>
        public static float CooldownHours(NavigationMethod method) =>
            method == NavigationMethod.Quadrant ? 8f : method == NavigationMethod.ChipLog ? 0f : 2f;

        /// <summary>
        /// The worst error of a reading in degrees: 5 at intelligence 1, 1 at 2, then shrinking by a quarter per point to
        /// a quarter at 5; an eighth at 6, and none at 7.
        /// </summary>
        public static float MaxErrorDegrees(int intelligence) =>
            intelligence == 1 ? 5f : intelligence == 6 ? 0.125f : Math.Max(0f, (6 - intelligence) * 0.25f);

        /// <summary>
        /// How far (degrees, either axis) a fix may be off: as far as its taker claims, the same bound the Island Log gives
        /// a sight of theirs: <see cref="NavigationResult.TakerClaimedIntelligence"/>, their Intelligence as the crew
        /// believe it when it was taken (advertised, less any bluster a First Officer has seen through), never more.
        /// </summary>
        public static float FixErrorDegrees(NavigationResult result) =>
            MaxErrorDegrees(Math.Max(1, Math.Min(7, result?.TakerClaimedIntelligence ?? 5)));

        /// <summary>A fix's bound when its taker wasn't recorded (saves from before): an Intelligence 5 navigator's, as old sights load.</summary>
        public static float UnknownFixErrorDegrees => MaxErrorDegrees(5);

        /// <summary>The noon readings, best first, that the first officer orders with whatever instruments are aboard and allowed (<see cref="NavigatorSettings"/>).</summary>
        public static readonly NavigationMethod[] NoonMethods =
            { NavigationMethod.Chronocompass, NavigationMethod.Chronometer, NavigationMethod.SunCompass };

        /// <summary>The day by the local clock: a local time far ahead of or behind the global one is the next or previous day.</summary>
        public static int LocalDay(int globalDay, float globalHour, float localHour)
        {
            float delta = WatchClock.NormalizeHour(localHour) - WatchClock.NormalizeHour(globalHour);
            if (delta < -12f)
                return globalDay + 1;
            if (delta > 12f)
                return globalDay - 1;
            return globalDay;
        }

        /// <summary>
        /// Under way every session goes in the ship's log. Moored at an island it charts the island, and goes in the log
        /// only with a position from around noon, or each night in port would add a line. Moored away from any island,
        /// it goes nowhere.
        /// </summary>
        public static ChartPlacement Place(bool noon, bool hasPosition, bool mooredOrAnchored, bool nearIsland)
        {
            if (!mooredOrAnchored)
                return new ChartPlacement { ShipLog = true };
            if (!nearIsland)
                return new ChartPlacement();
            return new ChartPlacement { ShipLog = noon && hasPosition, Island = true };
        }

        /// <summary>Puts a session's entry in the log, in place of what it came to before.</summary>
        public static void RecordInShipLog(List<NavigatorShipLogEntrySaveData> log, NavigatorShipLogEntrySaveData entry)
        {
            if (log == null || entry == null)
                return;
            int at = log.FindIndex(e => e != null && e.name != null && e.name == entry.name);
            if (at >= 0)
                log[at] = entry;
            else
                log.Add(entry);
        }

        /// <summary>When a session's or day's fix was taken: its latest reading, or local noon of its day for entries from before that was kept.</summary>
        public static double FixHours(NavigatorShipLogEntrySaveData entry) =>
            entry == null ? 0 : entry.lastReadingHours > 0 ? entry.lastReadingHours : entry.localDay * 24.0 + 12.0;

        /// <summary>
        /// The track as API 1.1 promised it: one entry a day, from that day's noon sights, oldest first. Of two noon
        /// sessions the one with a position counts, else the later. The rest of the track is in the API's Fixes().
        /// </summary>
        public static List<NavigatorShipLogEntrySaveData> NoonOfEachDay(IEnumerable<NavigatorShipLogEntrySaveData> track) =>
            track.Where(e => e != null && (e.HasLatitude || e.HasLongitude) && (e.noon || string.IsNullOrEmpty(e.name)))
                .GroupBy(e => e.localDay)
                .Select(day => day.OrderBy(e => e.HasPosition).ThenBy(FixHours).Last())
                .OrderBy(e => e.localDay).ToList();

        /// <summary>
        /// The voyage track from the per-vessel ship logs of a save from before it was kept: every day once, in day
        /// order. Two vessels with the same day (a change of vessel around noon) give the entry with more readings.
        /// </summary>
        public static List<NavigatorShipLogEntrySaveData> MergeShipLogs(IEnumerable<IEnumerable<NavigatorShipLogEntrySaveData>> logs)
        {
            var byDay = new Dictionary<int, NavigatorShipLogEntrySaveData>();
            if (logs != null)
                foreach (var log in logs)
                {
                    if (log == null)
                        continue;
                    foreach (var e in log)
                    {
                        if (e == null || (!e.HasLatitude && !e.HasLongitude))
                            continue;
                        if (!byDay.TryGetValue(e.localDay, out var have)
                            || e.latitudeCount + e.longitudeCount > have.latitudeCount + have.longitudeCount)
                            byDay[e.localDay] = e.Clone();
                    }
                }
            return byDay.Values.OrderBy(e => e.localDay).ToList();
        }

        /// <summary>Keeps the latest reading of each coordinate separately, since some instruments measure only one.</summary>
        public static NavigatorFixSaveData RecordFix(NavigatorFixSaveData fix, NavigationResult result, double gameHours = 0)
        {
            if (result == null || result.IsFailure || (!result.HasLatitude && !result.HasLongitude))
                return fix;
            fix = fix ?? new NavigatorFixSaveData();
            float error = FixErrorDegrees(result);
            if (!fix.errorsKnown)
            {
                // The coordinate kept from before errors were recorded gets the old sights' bound.
                fix.latitudeErrorDegrees = fix.longitudeErrorDegrees = UnknownFixErrorDegrees;
                fix.errorsKnown = true;
            }
            if (result.HasLatitude)
            {
                fix.hasLatitude = true;
                fix.latitude = result.Latitude;
                fix.latitudeHours = gameHours;
                fix.latitudeErrorDegrees = error;
            }
            if (result.HasLongitude)
            {
                fix.hasLongitude = true;
                fix.longitude = result.Longitude;
                fix.longitudeHours = gameHours;
                fix.longitudeErrorDegrees = error;
            }
            return fix;
        }
    }
}
