using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Dead reckoning arithmetic (docs/DeadReckoning.md 1): compass points, leg offsets, chain positions, the segments
    /// a map draws and the history a map keeps. A dial knot held for a game hour is a game mile, and a degree is
    /// <see cref="NavigatorMapRules.MilesPerDegree"/> miles both ways (the world is flat).
    /// </summary>
    public static class DeadReckoningRules
    {
        public const int Points = 32;
        public const double DegreesPerPoint = 360.0 / Points;
        public const string MethodLabel = "Dead reckoning";

        /// <summary>The nearest of the 32 points to a compass heading (0 north, 90 east).</summary>
        public static int CompassPoint(double headingDegrees)
        {
            double h = ((headingDegrees % 360.0) + 360.0) % 360.0;
            return (int)Math.Round(h / DegreesPerPoint) % Points;
        }

        public static double PointDegrees(int point) => ((point % Points) + Points) % Points * DegreesPerPoint;

        /// <summary>Degrees east and north made good by <paramref name="knots"/> on <paramref name="point"/> for <paramref name="hours"/>.</summary>
        public static void LegOffset(int point, double knots, double hours, out double east, out double north)
        {
            double miles = Math.Max(0.0, knots) * Math.Max(0.0, hours);
            double a = PointDegrees(point) * Math.PI / 180.0;
            east = miles * Math.Sin(a) / NavigatorMapRules.MilesPerDegree;
            north = miles * Math.Cos(a) / NavigatorMapRules.MilesPerDegree;
        }

        public static void LegOffset(DeadReckoningLegSaveData leg, out double east, out double north) =>
            LegOffset(leg.point, leg.knots, leg.endHours - leg.startHours, out east, out north);

        /// <summary>Degrees east and north of its anchor that <paramref name="chain"/> puts the ship after its last leg.</summary>
        public static void Offset(DeadReckoningChainSaveData chain, out double east, out double north)
        {
            east = north = 0;
            if (chain?.legs == null) return;
            foreach (var leg in chain.legs)
            {
                if (leg == null) continue;
                LegOffset(leg, out double e, out double n);
                east += e;
                north += n;
            }
        }

        /// <summary>
        /// Degrees east and north the chains' legs carried the ship between two times, a leg cut by either counting in
        /// part. Nothing for hours no leg covers.
        /// </summary>
        public static void Sailed(IEnumerable<DeadReckoningChainSaveData> chains, double fromHours, double toHours, out double east, out double north) =>
            Sailed(chains, fromHours, toHours, out east, out north, out _);

        /// <summary>As above; <paramref name="reckonedHours"/>: how many of the hours a leg covers.</summary>
        public static void Sailed(IEnumerable<DeadReckoningChainSaveData> chains, double fromHours, double toHours, out double east, out double north, out double reckonedHours)
        {
            east = north = reckonedHours = 0;
            if (chains == null || toHours <= fromHours) return;
            foreach (var chain in chains)
            {
                if (chain?.legs == null) continue;
                foreach (var leg in chain.legs)
                {
                    if (leg == null) continue;
                    double hours = Math.Min(leg.endHours, toHours) - Math.Max(leg.startHours, fromHours);
                    if (hours <= 0) continue;
                    reckonedHours += hours;
                    LegOffset(leg.point, leg.knots, hours, out double e, out double n);
                    east += e;
                    north += n;
                }
            }
        }

        /// <summary>When the chain's reckoning runs to: its last leg's end, else its start.</summary>
        public static double EndHours(DeadReckoningChainSaveData chain)
        {
            if (chain == null) return 0;
            var last = chain.legs?.LastOrDefault(l => l != null);
            return last != null ? last.endHours : chain.startHours;
        }

        /// <summary>The chain's position after its last leg: false for a chain known only relative to an island.</summary>
        public static bool TryPosition(DeadReckoningChainSaveData chain, out float latitude, out float longitude)
        {
            latitude = longitude = 0f;
            if (chain == null || !chain.anchorAbsolute) return false;
            Offset(chain, out double e, out double n);
            latitude = (float)(chain.anchorLatitude + n);
            longitude = (float)(chain.anchorLongitude + e);
            return true;
        }

        /// <summary>How far (degrees) a reckoned position may be off when its anchor's error isn't known (chains from older saves).</summary>
        public const float UnknownAnchorErrorDegrees = 5f;

        /// <summary>Miles sailed on the chain's legs (the run, not the distance made good: error grows with every mile).</summary>
        public static double MilesRun(DeadReckoningChainSaveData chain)
        {
            double miles = 0;
            if (chain?.legs == null) return 0;
            foreach (var leg in chain.legs)
                if (leg != null) miles += Math.Max(0.0, leg.knots) * Math.Max(0.0, leg.endHours - leg.startHours);
            return miles;
        }

        /// <summary>
        /// How far (degrees, either axis) the chain's position after its last leg may be off (docs/DeadReckoning.md 6):
        /// the anchor's own error plus the reckoning tolerance on the miles run (<see cref="BoardLedger.ReckoningToleranceMiles"/>).
        /// <see cref="UnknownAnchorErrorDegrees"/> when the anchor's error wasn't kept.
        /// </summary>
        public static float ErrorDegrees(DeadReckoningChainSaveData chain)
        {
            if (chain == null || !chain.anchorErrorKnown) return UnknownAnchorErrorDegrees;
            return (float)(Math.Max(0f, chain.anchorErrorDegrees)
                + BoardLedger.ReckoningToleranceMiles(MilesRun(chain)) / NavigatorMapRules.MilesPerDegree);
        }

        /// <summary>
        /// The segments a map draws: consecutive legs on the same point run together. Each entry is a segment's end, as
        /// degrees east then north of the anchor ([e0, n0, e1, n1, ...]); legs that made no way are left out.
        /// </summary>
        public static float[] Segments(DeadReckoningChainSaveData chain) => Segments(chain, out _, out _);

        /// <summary>
        /// As <see cref="Segments(DeadReckoningChainSaveData)"/>, plus the legs inside each segment: <paramref name="ticks"/>
        /// holds the end of every leg that is not a segment's end ([e0, n0, ...], in order along the chain), and
        /// <paramref name="tickCounts"/> how many of them fall in each segment, so a map can mark every reading.
        /// </summary>
        public static float[] Segments(DeadReckoningChainSaveData chain, out float[] ticks, out int[] tickCounts)
        {
            var points = new List<float>();
            var tickList = new List<float>();
            var counts = new List<int>();
            if (chain?.legs != null)
            {
                double east = 0, north = 0;
                int? runPoint = null;
                foreach (var leg in chain.legs)
                {
                    if (leg == null) continue;
                    LegOffset(leg, out double e, out double n);
                    if (Math.Abs(e) + Math.Abs(n) < 1e-7) continue;
                    east += e;
                    north += n;
                    if (runPoint == leg.point && points.Count >= 2)
                    {
                        // The run's previous end becomes a leg mark inside it.
                        tickList.Add(points[points.Count - 2]);
                        tickList.Add(points[points.Count - 1]);
                        counts[counts.Count - 1]++;
                        points[points.Count - 2] = (float)east;
                        points[points.Count - 1] = (float)north;
                    }
                    else
                    {
                        points.Add((float)east);
                        points.Add((float)north);
                        counts.Add(0);
                    }
                    runPoint = leg.point;
                }
            }
            ticks = tickList.ToArray();
            tickCounts = counts.ToArray();
            return points.ToArray();
        }

        /// <summary>When each point <see cref="Segments(DeadReckoningChainSaveData, out float[], out int[])"/> draws was reckoned to: the end of every leg that made way.</summary>
        public static double[] PointHours(DeadReckoningChainSaveData chain)
        {
            var hours = new List<double>();
            if (chain?.legs != null)
                foreach (var leg in chain.legs)
                {
                    if (leg == null) continue;
                    LegOffset(leg, out double e, out double n);
                    if (Math.Abs(e) + Math.Abs(n) >= 1e-7) hours.Add(leg.endHours);
                }
            return hours.ToArray();
        }

        /// <summary>Game hours of reckoning a map with this setting shows; 0 for none.</summary>
        public static double KeepHours(NavigatorMapReckoning reckoning)
        {
            switch (reckoning)
            {
                case NavigatorMapReckoning.ThreeDays: return 3 * 24;
                case NavigatorMapReckoning.TenDays: return 10 * 24;
                case NavigatorMapReckoning.ThirtyDays: return 30 * 24;
                default: return 0;
            }
        }

        /// <summary>The longest any map keeps: chains older than this are forgotten.</summary>
        public static double MaxKeepHours => KeepHours(NavigatorMapReckoning.ThirtyDays);

        /// <summary>The chain's reckoning reaches into the last <paramref name="keepHours"/> before <paramref name="nowHours"/>.</summary>
        public static bool InWindow(DeadReckoningChainSaveData chain, double keepHours, double nowHours) =>
            chain != null && keepHours > 0 && EndHours(chain) >= nowHours - keepHours;
    }

    /// <summary>
    /// The navigators' dead reckoning (docs/DeadReckoning.md 2): chains of chip-log legs, each from an anchor to the
    /// next. The plugin reports the events (a chip reading with the ship's head, a fix, mooring at an island, casting
    /// off, a change of vessel); this keeps the chains. Pure code, no Unity.
    /// </summary>
    public sealed class DeadReckoningLog
    {
        private readonly List<DeadReckoningChainSaveData> _chains = new List<DeadReckoningChainSaveData>();
        private int _nextId = 1;

        /// <summary>Changes whenever a chain starts, ends or gains a leg.</summary>
        public int Revision { get; private set; }

        public IReadOnlyList<DeadReckoningChainSaveData> Chains => _chains;

        /// <summary>The chain being reckoned now, or null.</summary>
        public DeadReckoningChainSaveData Open
        {
            get
            {
                var last = _chains.Count > 0 ? _chains[_chains.Count - 1] : null;
                return last != null && !last.closed ? last : null;
            }
        }

        /// <summary>Moored or anchored at this island: the next chain starts there when the ship casts off.</summary>
        public string PendingIsland { get; private set; }

        /// <summary>
        /// Game hours of the first chip reading since the open chain's last leg that had no compass to go with it; 0
        /// when every reading since had one. Cleared by the next leg or a new chain.
        /// </summary>
        public double NoCompassSince { get; private set; }

        /// <summary>A chip reading with no compass aboard: no leg, but the reckoning is blind from here. False with no open chain.</summary>
        public bool NoteNoCompass(double hours)
        {
            if (Open == null) return false;
            if (NoCompassSince <= 0)
            {
                NoCompassSince = Math.Max(1e-3, hours);
                Revision++;
            }
            return true;
        }

        /// <summary>A chip reading: the legs since the last one (or since the anchor) at this speed on this point. False with no open chain.</summary>
        public bool AddLeg(double hours, int point, float knots, string navigator)
        {
            var chain = Open;
            if (chain == null) return false;
            double start = DeadReckoningRules.EndHours(chain);
            if (hours <= start) return false;
            chain.legs.Add(new DeadReckoningLegSaveData
            {
                startHours = start, endHours = hours, point = ((point % DeadReckoningRules.Points) + DeadReckoningRules.Points) % DeadReckoningRules.Points,
                knots = Math.Max(0f, knots), navigator = navigator,
            });
            NoCompassSince = 0;
            Revision++;
            return true;
        }

        /// <summary>
        /// An instrument fix under way. Both coordinates: a new chain from the fix. One: a new chain from the fixed
        /// coordinate and the other as reckoned now, when the open chain is absolute. Ignored while moored (the island is
        /// the anchor). True when a chain was started. <paramref name="errorDegrees"/>: how far the fix may be off
        /// (negative: not known); with one coordinate, the reckoned one's error counts too.
        /// </summary>
        public bool OnFix(double hours, bool hasLatitude, float latitude, bool hasLongitude, float longitude, string vessel,
            float errorDegrees = -1f)
        {
            if (PendingIsland != null || (!hasLatitude && !hasLongitude)) return false;
            bool corrected = !hasLatitude || !hasLongitude;
            if (corrected)
            {
                if (!DeadReckoningRules.TryPosition(Open, out float lat, out float lon)) return false;
                if (errorDegrees >= 0f) errorDegrees = Math.Max(errorDegrees, DeadReckoningRules.ErrorDegrees(Open));
                if (hasLatitude) lat = latitude;
                if (hasLongitude) lon = longitude;
                latitude = lat;
                longitude = lon;
            }
            Start(new DeadReckoningChainSaveData
            {
                vessel = vessel, startHours = hours, anchorAbsolute = true, anchorLatitude = latitude, anchorLongitude = longitude,
                anchorErrorKnown = errorDegrees >= 0f, anchorErrorDegrees = Math.Max(0f, errorDegrees), corrected = corrected,
            });
            return true;
        }

        /// <summary>
        /// A line of position that makes no fix: a new chain from the nearest point on it, when the open chain is absolute.
        /// It says nothing of where along it the ship is, so the reckoning's own error counts too. Ignored while moored.
        /// </summary>
        public bool OnLine(double hours, float latitude, float longitude, string vessel, float errorDegrees)
        {
            if (PendingIsland != null || !DeadReckoningRules.TryPosition(Open, out _, out _)) return false;
            errorDegrees = Math.Max(errorDegrees, DeadReckoningRules.ErrorDegrees(Open));
            Start(new DeadReckoningChainSaveData
            {
                vessel = vessel, startHours = hours, anchorAbsolute = true, anchorLatitude = latitude, anchorLongitude = longitude,
                anchorErrorKnown = true, anchorErrorDegrees = errorDegrees, corrected = true,
            });
            return true;
        }

        /// <summary>
        /// Where the open chain puts the ship, and when that dates from. False with no chain, or one that has no more to
        /// say than the fix or island it starts from.
        /// </summary>
        public bool TryNow(out float latitude, out float longitude, out double hours)
        {
            latitude = longitude = 0f;
            hours = DeadReckoningRules.EndHours(Open);
            return Open != null && (Open.legs.Count > 0 || Open.corrected) && DeadReckoningRules.TryPosition(Open, out latitude, out longitude);
        }

        /// <summary>
        /// Whether that is newer than the last fix. A latitude alone goes in the fix too, at the same hour, but beside a
        /// longitude from before: then the reckoning is the better.
        /// </summary>
        public static bool IsNewer(double reckonedHours, NavigatorFixSaveData fix) =>
            fix == null || !fix.hasLatitude || !fix.hasLongitude || reckonedHours > Math.Max(fix.latitudeHours, fix.longitudeHours)
            || (reckonedHours >= Math.Max(fix.latitudeHours, fix.longitudeHours) && fix.latitudeHours != fix.longitudeHours);

        /// <summary>Moored or anchored at an island: the open chain ends there, and is returned (with its legs) for charting.</summary>
        public DeadReckoningChainSaveData ArriveAt(string islandKey)
        {
            if (string.IsNullOrEmpty(islandKey) || PendingIsland == islandKey) return null;
            var ended = Open;
            if (ended != null) ended.closed = true;
            PendingIsland = islandKey;
            NoCompassSince = 0;
            Revision++;
            return ended;
        }

        /// <summary>
        /// Cast off from the pending island: a chain starts there, absolute when the island's position is charted. False
        /// with no pending island. <paramref name="errorDegrees"/>: how far the charted position may be off (negative: not known).
        /// </summary>
        public bool CastOff(double hours, string vessel, bool islandCharted, float latitude, float longitude, float errorDegrees = -1f)
        {
            if (PendingIsland == null) return false;
            string island = PendingIsland;
            PendingIsland = null;
            Start(new DeadReckoningChainSaveData
            {
                vessel = vessel, startHours = hours, anchorIsland = island, anchorAbsolute = islandCharted,
                anchorLatitude = islandCharted ? latitude : 0f, anchorLongitude = islandCharted ? longitude : 0f,
                anchorErrorKnown = islandCharted && errorDegrees >= 0f, anchorErrorDegrees = islandCharted ? Math.Max(0f, errorDegrees) : 0f,
            });
            return true;
        }

        /// <summary>The open chain ends with no new anchor (a change of vessel). True when one was open.</summary>
        public bool EndChain()
        {
            var open = Open;
            if (open == null) return false;
            open.closed = true;
            NoCompassSince = 0;
            Revision++;
            return true;
        }

        private void Start(DeadReckoningChainSaveData chain)
        {
            var open = Open;
            if (open != null) open.closed = true;
            chain.id = _nextId++;
            _chains.Add(chain);
            NoCompassSince = 0;
            Revision++;
        }

        /// <summary>Forgets closed chains whose reckoning ended more than <paramref name="keepHours"/> before now.</summary>
        public int Prune(double nowHours, double keepHours)
        {
            int removed = _chains.RemoveAll(c => c == null || (c.closed && DeadReckoningRules.EndHours(c) < nowHours - keepHours));
            if (removed > 0) Revision++;
            return removed;
        }

        public DeadReckoningSaveData Snapshot() => new DeadReckoningSaveData
        {
            chains = _chains.ToList(),
            nextId = _nextId,
            pendingIsland = PendingIsland,
            noCompassSince = NoCompassSince,
        };

        public void Restore(DeadReckoningSaveData data)
        {
            _chains.Clear();
            _nextId = 1;
            PendingIsland = null;
            NoCompassSince = 0;
            if (data != null)
            {
                if (data.chains != null)
                    foreach (var c in data.chains)
                        if (c != null)
                        {
                            c.legs = c.legs ?? new List<DeadReckoningLegSaveData>();
                            _chains.Add(c);
                        }
                _chains.Sort((a, b) => a.id.CompareTo(b.id));
                // Only the newest chain can be open.
                for (int i = 0; i < _chains.Count - 1; i++) _chains[i].closed = true;
                _nextId = Math.Max(data.nextId, _chains.Count > 0 ? _chains[_chains.Count - 1].id + 1 : 1);
                PendingIsland = string.IsNullOrEmpty(data.pendingIsland) ? null : data.pendingIsland;
                NoCompassSince = Open != null ? Math.Max(0, data.noCompassSince) : 0;
            }
            Revision++;
        }
    }
}
