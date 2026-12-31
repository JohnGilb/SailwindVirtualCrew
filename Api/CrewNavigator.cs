using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    // The navigator's records for other mods (the guide, "The navigator's records"): what the crew know of where the
    // ship and the islands are, as they know it. Every position here is the navigators' work, errors and all: never the
    // ship's or an island's true position. Latitude is degrees north and longitude degrees east, as the game's
    // instruments read them; both axes are the same length (a degree is a degree either way on Sailwind's chart).

    /// <summary>Where the navigator puts the ship (<see cref="CrewNavigator.Position"/>).</summary>
    public sealed class NavigatorPosition
    {
        internal NavigatorPosition(double latitude, double longitude, bool reckoned, GameHours at, double errorDegrees)
        {
            Latitude = latitude; Longitude = longitude; Reckoned = reckoned; At = at; ErrorDegrees = errorDegrees;
        }

        public double Latitude { get; }
        public double Longitude { get; }
        /// <summary>From the dead reckoning (it runs later than the last fix); false: the last fix itself.</summary>
        public bool Reckoned { get; }
        /// <summary>When it dates from: the reckoning's last leg, or the fix.</summary>
        public GameHours At { get; }
        /// <summary>
        /// How far it may be off, degrees on either axis: a reckoned position's from its start and the miles run; a fix's
        /// by its takers' word (the worse of its two coordinates).
        /// </summary>
        public double ErrorDegrees { get; }
    }

    /// <summary>One sight in an island's chart entry: a reading taken there, or a reckoned arrival.</summary>
    public sealed class NavigatorIslandSight
    {
        internal NavigatorIslandSight(IslandSight s)
        {
            At = new GameHours(s.Hours);
            HasLatitude = s.HasLatitude; Latitude = s.Latitude;
            HasLongitude = s.HasLongitude; Longitude = s.Longitude;
            Navigator = s.Navigator; Method = s.Method; ErrorDegrees = s.BoundDegrees;
        }

        /// <summary>When it was taken; 0 for sights from an old save's log.</summary>
        public GameHours At { get; }
        public bool HasLatitude { get; }
        public double Latitude { get; }
        public bool HasLongitude { get; }
        public double Longitude { get; }
        /// <summary>Who took it; null when not known.</summary>
        public string Navigator { get; }
        /// <summary>How, as the Island Log says it: "Quadrant", "Chronometer+Sun Compass", "Dead reckoning"... Null when not known.</summary>
        public string Method { get; }
        /// <summary>How far it may be off, degrees on either axis, by its taker's word (or the reckoning's run).</summary>
        public double ErrorDegrees { get; }
    }

    /// <summary>An island on the navigator's chart (<see cref="CrewNavigator.Islands"/>).</summary>
    public sealed class NavigatorIsland
    {
        internal NavigatorIsland(ChartIsland chart, bool landed, int islandIndex)
        {
            Key = chart.Key;
            Name = chart.DisplayName;
            IslandIndex = islandIndex;
            HasLatitude = chart.HasLatitude; Latitude = chart.Latitude;
            HasLongitude = chart.HasLongitude; Longitude = chart.Longitude;
            TrustDegrees = chart.TrustDegrees;
            SightsDisagree = chart.SightsDisagree;
            Landed = landed;
            Sights = chart.Sights.Where(s => s != null).Select(s => new NavigatorIslandSight(s)).ToList();
        }

        /// <summary>Stable across saves; the key every event and order names the island by.</summary>
        public string Key { get; }
        /// <summary>As the Island Log names it: a port's name, a landed island's, or "Island #5" for one not yet set foot on.</summary>
        public string Name { get; }
        /// <summary>The game's island index (IslandHorizon.islandIndex), or -1 when not known.</summary>
        public int IslandIndex { get; }
        /// <summary>
        /// The charted position: the sights averaged, the newest counting most. One axis may be missing. An island the
        /// game's world map names, once the Captain has had that map, is exactly placed (TrustDegrees 0), sights or none.
        /// </summary>
        public bool HasLatitude { get; }
        public double Latitude { get; }
        public bool HasLongitude { get; }
        public double Longitude { get; }
        public bool HasPosition => HasLatitude && HasLongitude;
        /// <summary>How far the charted position may be off (degrees, the worse axis) if every sight was as good as its taker claims.</summary>
        public double TrustDegrees { get; }
        /// <summary>Some sight lies further off than honest sights could: one of the navigators is worse than they claim.</summary>
        public bool SightsDisagree { get; }
        /// <summary>The Captain has set foot on it.</summary>
        public bool Landed { get; }
        /// <summary>Newest first; at most 12 are kept.</summary>
        public IReadOnlyList<NavigatorIslandSight> Sights { get; }
    }

    /// <summary>One day of the voyage track: that day's noon sights at sea, averaged (<see cref="CrewNavigator.Track"/>).</summary>
    public sealed class NavigatorTrackDay
    {
        internal NavigatorTrackDay(NavigatorShipLogEntrySaveData e)
        {
            Day = e.localDay;
            HasLatitude = e.HasLatitude; Latitude = e.Latitude; LatitudeReadings = e.latitudeCount;
            HasLongitude = e.HasLongitude; Longitude = e.Longitude; LongitudeReadings = e.longitudeCount;
            LastReadingAt = new GameHours(NavigationRules.FixHours(e));
        }

        /// <summary>The ship's local day (the noon the readings were taken around).</summary>
        public int Day { get; }
        public bool HasLatitude { get; }
        public double Latitude { get; }
        public int LatitudeReadings { get; }
        public bool HasLongitude { get; }
        public double Longitude { get; }
        public int LongitudeReadings { get; }
        /// <summary>The day's latest reading (local noon of the day for old saves).</summary>
        public GameHours LastReadingAt { get; }
    }

    /// <summary>
    /// One fix on the voyage track (<see cref="CrewNavigator.Fixes"/>): what one sight session came to, its readings
    /// averaged. A session takes in every position reading for three game hours from its first. It may have a latitude or
    /// a longitude alone.
    /// </summary>
    public sealed class NavigatorTrackFix
    {
        internal NavigatorTrackFix(NavigatorShipLogEntrySaveData e)
        {
            Label = NavigationRules.TrackLabel(e);
            Day = e.localDay; Night = e.night; Number = Math.Max(1, e.number);
            HasLatitude = e.HasLatitude; Latitude = e.Latitude; LatitudeReadings = e.latitudeCount;
            HasLongitude = e.HasLongitude; Longitude = e.Longitude; LongitudeReadings = e.longitudeCount;
            LastReadingAt = new GameHours(NavigationRules.FixHours(e));
        }

        /// <summary>The session's name, as the charts letter it: "D125-Day-1". Its fix keeps it as more readings join.</summary>
        public string Label { get; }
        /// <summary>The ship's local day; a night's is the day it began on.</summary>
        public int Day { get; }
        /// <summary>Started between 18:00 and 6:00 local time.</summary>
        public bool Night { get; }
        /// <summary>Which of that day's or night's sessions, from 1.</summary>
        public int Number { get; }
        public bool HasLatitude { get; }
        public double Latitude { get; }
        public int LatitudeReadings { get; }
        public bool HasLongitude { get; }
        public double Longitude { get; }
        public int LongitudeReadings { get; }
        /// <summary>The newest reading (local noon of the day for old saves).</summary>
        public GameHours LastReadingAt { get; }
    }

    /// <summary>One leg of dead reckoning: a chip log speed held on a compass point since the reading before.</summary>
    public sealed class NavigatorReckoningLeg
    {
        internal NavigatorReckoningLeg(DeadReckoningLegSaveData leg, double east, double north, bool absolute, double anchorLat, double anchorLon)
        {
            From = new GameHours(leg.startHours);
            To = new GameHours(leg.endHours);
            HeadingDegrees = DeadReckoningRules.PointDegrees(leg.point);
            Knots = leg.knots;
            Navigator = leg.navigator;
            EndEastDegrees = east;
            EndNorthDegrees = north;
            HasEndPosition = absolute;
            EndLatitude = absolute ? anchorLat + north : 0;
            EndLongitude = absolute ? anchorLon + east : 0;
        }

        public GameHours From { get; }
        public GameHours To { get; }
        /// <summary>The ship's head off the compass, to the nearest of 32 points (11.25° each).</summary>
        public double HeadingDegrees { get; }
        /// <summary>As read off the chip log, with the navigator's error.</summary>
        public double Knots { get; }
        public string Navigator { get; }
        /// <summary>Where the leg ends, degrees east and north of the chain's start: always known.</summary>
        public double EndEastDegrees { get; }
        public double EndNorthDegrees { get; }
        /// <summary>The chain's start has a latitude and longitude, so the leg's end does too.</summary>
        public bool HasEndPosition { get; }
        public double EndLatitude { get; }
        public double EndLongitude { get; }
    }

    /// <summary>
    /// A chain of dead reckoning (<see cref="CrewNavigator.Reckoning"/>): legs run from an anchor (a fix, or an island the
    /// ship cast off from) until the next anchor, mooring, or a change of vessel. A chain from an island that isn't
    /// charted is known only relative to it: draw it from wherever you put that island.
    /// </summary>
    public sealed class NavigatorReckoningChain
    {
        internal NavigatorReckoningChain(DeadReckoningChainSaveData c, double blindSince)
        {
            Id = c.id;
            StartedAt = new GameHours(c.startHours);
            ReckonedTo = new GameHours(DeadReckoningRules.EndHours(c));
            Open = !c.closed;
            FromIslandKey = c.anchorIsland;
            HasStartPosition = c.anchorAbsolute;
            StartLatitude = c.anchorAbsolute ? c.anchorLatitude : 0;
            StartLongitude = c.anchorAbsolute ? c.anchorLongitude : 0;
            ErrorDegrees = DeadReckoningRules.ErrorDegrees(c);
            BlindSince = new GameHours(blindSince);
            var legs = new List<NavigatorReckoningLeg>();
            double east = 0, north = 0;
            foreach (var leg in c.legs)
            {
                if (leg == null) continue;
                DeadReckoningRules.LegOffset(leg, out double e, out double n);
                east += e;
                north += n;
                legs.Add(new NavigatorReckoningLeg(leg, east, north, c.anchorAbsolute, c.anchorLatitude, c.anchorLongitude));
            }
            Legs = legs;
        }

        /// <summary>Unique within a game: <see cref="CrewNavigatorRecordsChanged.ChainId"/> names it.</summary>
        public int Id { get; }
        public GameHours StartedAt { get; }
        /// <summary>Its last leg's end, or its start with none.</summary>
        public GameHours ReckonedTo { get; }
        /// <summary>Still being reckoned: legs will be added. At most one chain is open.</summary>
        public bool Open { get; }
        /// <summary>The island it started from (cast off), or null for a chain from a fix.</summary>
        public string FromIslandKey { get; }
        /// <summary>The start has a latitude and longitude: a fix, or a charted island.</summary>
        public bool HasStartPosition { get; }
        public double StartLatitude { get; }
        public double StartLongitude { get; }
        /// <summary>How far its last position may be off, degrees on either axis: the start's own error and the miles run.</summary>
        public double ErrorDegrees { get; }
        /// <summary>
        /// The open chain only: since this time the chip log has been read with no compass aboard, so no legs were added
        /// and the reckoning has lost the ship's track. 0 when it hasn't.
        /// </summary>
        public GameHours BlindSince { get; }
        public IReadOnlyList<NavigatorReckoningLeg> Legs { get; }
    }

    /// <summary>
    /// The navigator's records, for other mods: the ship's position as the navigator has it, the charted islands, the
    /// voyage track and the dead reckoning. Follow <see cref="CrewNavigatorReading"/> and
    /// <see cref="CrewNavigatorRecordsChanged"/> to know when to read again. The records are the crew's, kept whether or
    /// not a navigator is aboard now.
    /// </summary>
    public static class CrewNavigator
    {
        /// <summary>
        /// Where the navigator puts the ship now: the dead reckoning when it runs later than the last fix on this vessel,
        /// else that fix. What the pilot steers a destination by. Null when they have neither.
        /// </summary>
        public static NavigatorPosition Position()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || !mgr.TryGetNavigatorPosition(out float lat, out float lon, out bool reckoned, out double hours, out float error))
                return null;
            return new NavigatorPosition(lat, lon, reckoned, new GameHours(hours), error);
        }

        /// <summary>Every island on the chart, a position or not (one axis may be measured alone), by name.</summary>
        /// <remarks>Cost: builds new lists, a few hundred objects with a big chart. Read it on the events, not every frame.</remarks>
        public static IReadOnlyList<NavigatorIsland> Islands()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return Array.Empty<NavigatorIsland>();
            return mgr.NavigatorLog.Islands.Values.Where(i => i != null && (i.Sights.Count > 0 || i.Exact))
                .OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(i => Make(mgr, i)).ToList();
        }

        /// <summary>One island's chart entry, or null when it has none.</summary>
        public static NavigatorIsland Island(string key)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || string.IsNullOrEmpty(key) || !mgr.NavigatorLog.Islands.TryGetValue(key, out var chart) || (chart.Sights.Count == 0 && !chart.Exact))
                return null;
            return Make(mgr, chart);
        }

        private static NavigatorIsland Make(VirtualCrewManager mgr, ChartIsland chart)
        {
            var island = IslandNaming.FindByKey(chart.Key);
            int index = island != null ? island.islandIndex : IslandNaming.IndexFromKey(chart.Key);
            return new NavigatorIsland(chart, mgr.NavigatorLog.HasLanded(chart.Key), index);
        }

        /// <summary>
        /// The voyage track by day: each day's noon sights taken at sea, one entry a day, oldest first. It follows the
        /// Captain across vessels. <see cref="Fixes"/> has the sights of every hour.
        /// </summary>
        /// <remarks>Cost: builds a new list.</remarks>
        public static IReadOnlyList<NavigatorTrackDay> Track()
        {
            var service = NavigatorMapService.Instance;
            if (service == null)
                return Array.Empty<NavigatorTrackDay>();
            return NavigationRules.NoonOfEachDay(service.Track).Select(e => new NavigatorTrackDay(e)).ToList();
        }

        /// <summary>
        /// The voyage track in full, as the charts draw it: one fix for each sight session at sea, and for noon positions
        /// in port, oldest first. A session of lines that make no position isn't among them. It follows the Captain across vessels. New in API 1.2.
        /// </summary>
        /// <remarks>Cost: builds a new list.</remarks>
        public static IReadOnlyList<NavigatorTrackFix> Fixes()
        {
            var service = NavigatorMapService.Instance;
            if (service == null)
                return Array.Empty<NavigatorTrackFix>();
            return service.Track.Where(e => e != null && (e.HasLatitude || e.HasLongitude)).Select(e => new NavigatorTrackFix(e)).ToList();
        }

        /// <summary>
        /// The dead reckoning, oldest chain first: the last 30 days' worth (older chains are forgotten). The open chain,
        /// if any, is last.
        /// </summary>
        /// <remarks>Cost: builds new lists, one object a leg (a leg an hour under way). Read it on the events, not every frame.</remarks>
        public static IReadOnlyList<NavigatorReckoningChain> Reckoning()
        {
            var log = NavigatorMapService.Instance?.Reckoning.Log;
            if (log == null)
                return Array.Empty<NavigatorReckoningChain>();
            var open = log.Open;
            return log.Chains.Where(c => c != null).Select(c => new NavigatorReckoningChain(c, c == open ? log.NoCompassSince : 0)).ToList();
        }

        /// <summary>
        /// Adds an instrument for the navigator to use. Throws for a bad or taken id, or when it lacks a name or items.
        /// New in API 1.2.
        /// </summary>
        public static void Register(NavigationInstrument instrument) => ModInstruments.Register(instrument);

        /// <summary>Takes it out again; false when it wasn't registered. New in API 1.2.</summary>
        public static bool Unregister(NavigationInstrument instrument) => ModInstruments.Unregister(instrument);

        /// <summary>
        /// The bearing of an island on the navigator's chart, from where they have it, right or wrong; the instrument reads it
        /// where it truly is. Null when they have no position for it. New in API 1.2.
        /// </summary>
        public static Measurement BearingToIsland(string islandKey, double precisionDegrees) =>
            ToIsland(islandKey, (name, latitude, longitude) => Measurement.BearingTo(name, latitude, longitude, precisionDegrees),
                (latitude, longitude, toLatitude, toLongitude) => SolverLine.Bearing(latitude, longitude, toLatitude, toLongitude));

        /// <summary>The distance to an island on the navigator's chart, as <see cref="BearingToIsland"/>. New in API 1.2.</summary>
        public static Measurement MilesToIsland(string islandKey, double precisionMiles) =>
            ToIsland(islandKey, (name, latitude, longitude) => Measurement.MilesTo(name, latitude, longitude, precisionMiles),
                (latitude, longitude, toLatitude, toLongitude) => SolverLine.Miles(latitude, longitude, toLatitude, toLongitude));

        // An island is charted where ships lie, not at its middle: this much, in miles, besides the chart's own error.
        private const double PortOffsetMiles = 8;

        private static Measurement ToIsland(string islandKey, Func<string, double, double, Measurement> make, Func<double, double, double, double, double> reads)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || string.IsNullOrEmpty(islandKey) || !mgr.NavigatorLog.Islands.TryGetValue(islandKey, out var chart) || !chart.HasPosition)
                return null;
            var measurement = ApiHost.Charted(make(chart.DisplayName, chart.Latitude, chart.Longitude), chart.TrustDegrees + PortOffsetMiles / NavigatorMapRules.MilesPerDegree);
            measurement.Reads = () =>
            {
                var island = IslandNaming.FindByKey(islandKey);
                var boat = CrewBoatContextResolver.GetActiveWorldBoat();
                if (island == null || boat == null)
                    throw new InvalidOperationException("the island " + islandKey + " isn't in this world");
                var origin = FloatingOriginManager.instance;
                var here = origin.GetGlobeCoords(boat);
                var there = origin.GetGlobeCoords(island.overrideCenter ? island.overrideCenter : island.transform);
                return reads(here.z, here.x, there.z, there.x);
            };
            return measurement;
        }

        /// <summary>The navigator's instruments, aboard or not: ours, then other mods'. New in API 1.2.</summary>
        public static IReadOnlyList<InstrumentInfo> Instruments()
        {
            var mgr = VirtualCrewManager.Instance;
            var tools = NavigatorTools.Instance;
            if (mgr == null || tools == null)
                return Array.Empty<InstrumentInfo>();
            return Core.Instruments.All.Select(i => new InstrumentInfo(i.Id, i.Label, tools.Has(i), mgr.Settings.Navigator.IsAllowed(i),
                !tools.Has(i) ? (i.IsOurs ? "Can't find " + i.Label.ToLowerInvariant() + " nearby!" : ModInstruments.WhyNotNow(i) ?? "Not found yet.")
                : mgr.WhyInstrumentNotReady(i) ?? (i.IsOurs ? null : ModInstruments.WhyNotNow(i)))).ToList();
        }

        /// <summary>The island the ship is moored or anchored at, as the reckoning has it (the next chain starts there), else null.</summary>
        public static string MooredAtIslandKey => NavigatorMapService.Instance?.Reckoning.Log.PendingIsland;
    }
}
