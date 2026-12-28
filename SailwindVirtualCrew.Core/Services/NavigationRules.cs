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
    /// The navigator's rules (architecture step 6): how far off a reading can be, which local day it is, and where a reading is charted.
    /// </summary>
    public static class NavigationRules
    {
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
            string sun = Instruments.SunCompass.Label, chronometer = Instruments.Chronometer.Label;
            return ((labelA == sun && labelB == chronometer) || (labelA == chronometer && labelB == sun))
                && Math.Abs(hoursA - hoursB) <= PairedHours + 1e-6 && takerA == takerB;
        }

        /// <summary>
        /// The worst error of a reading in degrees: 5 at intelligence 1, 1 at 2, then shrinking by a quarter per point to
        /// a quarter at 5; an eighth at 6, and none at 7.
        /// </summary>
        public static float MaxErrorDegrees(int intelligence) =>
            intelligence == 1 ? 5f : intelligence == 6 ? 0.125f : Math.Max(0f, (6 - intelligence) * 0.25f);

        /// <summary>How far away a navigator of Intelligence 1 thinks a mod's instrument puts the ship, whatever it is, on each axis.</summary>
        public const float LostDegrees = 5f;

        /// <summary>How finely ours read, set beside a mod's: about what an Intelligence 4 or 5 navigator makes of them.</summary>
        private const double OurPrecisionDegrees = 0.125;

        /// <summary>The Captain's own entries are taken at their word: to the minute.</summary>
        public const double CaptainsEntryPrecision = 1 / 60.0;

        /// <summary>A mod's instrument is misread by at most its precision times this (docs/CrewApi.md, "Errors").</summary>
        public static double MisreadTimes(int intelligence) =>
            intelligence >= 7 ? 1 : intelligence == 6 ? 1.5 : intelligence == 5 ? 2 : intelligence == 4 ? 3 : intelligence == 3 ? 5 : 8;

        /// <summary>The worst error (degrees) of a mod's instrument that reads to <paramref name="precision"/>.</summary>
        public static double SightErrorDegrees(double precision, int intelligence) =>
            precision * MisreadTimes(intelligence) + (intelligence <= 1 ? LostDegrees : 0);

        /// <summary>A reading's weight in its session's average, by how finely it was read. Ours (0) all weigh 1.</summary>
        public static double SightWeight(double precision) => Math.Pow(OurPrecisionDegrees / LinePrecision(precision), 2);

        /// <summary>How finely (degrees) a latitude or longitude counts as read: ours (0) alike, and no mod's as perfect.</summary>
        public static double LinePrecision(double precision) => precision <= 0 ? OurPrecisionDegrees : Math.Max(precision, 1 / 600.0);

        /// <summary>
        /// How far (degrees, either axis) a fix may be off: as far as its taker claims, the same bound the Island Log gives
        /// a sight of theirs: <see cref="NavigationResult.TakerClaimedIntelligence"/>, their Intelligence as the crew
        /// believe it when it was taken (advertised, less any bluster a First Officer has seen through), never more.
        /// </summary>
        public static float FixErrorDegrees(NavigationResult result) =>
            result?.OwnErrorDegrees ?? MaxErrorDegrees(Math.Max(1, Math.Min(7, result?.TakerClaimedIntelligence ?? 5)));

        /// <summary>A fix's bound when its taker wasn't recorded (saves from before): an Intelligence 5 navigator's, as old sights load.</summary>
        public static float UnknownFixErrorDegrees => MaxErrorDegrees(5);

        /// <summary>
        /// Of the instruments left alone for another, those to use after all: ours that measure what the fix still lacks,
        /// and any mod's while it lacks anything.
        /// </summary>
        public static List<Instrument> StillWanted(IEnumerable<Instrument> leftAlone, NavigationResult fix)
        {
            bool latitude = fix == null || !fix.HasLatitude, longitude = fix == null || !fix.HasLongitude;
            return leftAlone?.Where(i => i.IsOurs ? (latitude && i.MeasuresLatitude) || (longitude && i.MeasuresLongitude) : latitude || longitude)
                .ToList() ?? new List<Instrument>();
        }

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
