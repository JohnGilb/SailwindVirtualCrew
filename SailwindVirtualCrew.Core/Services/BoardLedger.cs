using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    using SailwindVirtualCrew;

    /// <summary>
    /// The navigator's board book (docs/ScrambledSeasCharting.md 5.1): one entry per origin and destination port,
    /// replaced when copied again. Pure code, no Unity.
    /// </summary>
    public sealed class BoardLedger
    {
        /// <summary>Metres in a degree of latitude, and chart miles in a degree (game units).</summary>
        public const double MetresPerDegree = 9000, ChartMilesPerDegree = 140;

        public const string LookoutSource = "Lookout";
        /// <summary>An island reached by dead reckoning from another (docs/DeadReckoning.md 6): a distance and a bearing.</summary>
        public const string ReckoningSource = "Reckoning";

        private readonly Dictionary<string, BoardSightingSaveData> _entries = new Dictionary<string, BoardSightingSaveData>();

        /// <summary>Changes whenever an entry is added, or replaced by one that says something else (a later day alone doesn't count).</summary>
        public int Revision { get; private set; }

        public IEnumerable<BoardSightingSaveData> Entries => _entries.Values;
        public int Count => _entries.Count;
        /// <summary>Entries the crew made themselves (lookout bearings, reckoning), which stand without Scrambled Seas.</summary>
        public int LookoutCount { get; private set; }

        public static bool IsLookout(BoardSightingSaveData e) => e != null && e.source == LookoutSource;

        public static bool IsReckoning(BoardSightingSaveData e) => e != null && e.source == ReckoningSource;

        /// <summary>The crew's own entries: keyed by island (either end may have no port), and used with or without Scrambled Seas.</summary>
        public static bool IsOwn(BoardSightingSaveData e) => IsLookout(e) || IsReckoning(e);

        /// <summary>
        /// One entry per origin and destination: ports for board entries, islands for lookout bearings (kept apart from
        /// a board's entry for the same pair, since both hold).
        /// </summary>
        private static string Key(BoardSightingSaveData e) => IsLookout(e)
            ? "L|" + e.originIsland + "|" + e.destinationIsland
            : IsReckoning(e) ? "R|" + e.originIsland + "|" + e.destinationIsland
            : "P|" + e.originPort + "|" + e.destinationPort;

        private static bool Valid(BoardSightingSaveData e) => e != null && (IsOwn(e)
            ? !string.IsNullOrEmpty(e.originIsland) && !string.IsNullOrEmpty(e.destinationIsland) && e.originIsland != e.destinationIsland
            : e.originPort != e.destinationPort);

        public void Record(BoardSightingSaveData e)
        {
            if (!Valid(e)) return;
            string key = Key(e);
            bool same = _entries.TryGetValue(key, out var held) && SameButDay(held, e);
            _entries[key] = e;
            if (!same) Recount();
        }

        /// <summary>The two entries say the same, whatever day each was noted (a missing text and an empty one are alike).</summary>
        private static bool SameButDay(BoardSightingSaveData a, BoardSightingSaveData b) =>
            a.originPort == b.originPort && a.destinationPort == b.destinationPort
            && Same(a.originName, b.originName) && Same(a.destinationName, b.destinationName)
            && Same(a.originIsland, b.originIsland) && Same(a.destinationIsland, b.destinationIsland)
            && Same(a.source, b.source) && Same(a.observer, b.observer) && Same(a.hint, b.hint)
            && a.maxMiles == b.maxMiles && a.miles == b.miles && a.metresPerMile == b.metresPerMile
            && a.sector == b.sector && a.sectors == b.sectors
            && a.latitude == b.latitude && a.longitude == b.longitude && a.decimals == b.decimals;

        private static bool Same(string a, string b) => (a ?? "") == (b ?? "");

        /// <summary>The entry already held for the same origin and destination as <paramref name="e"/>, or null.</summary>
        public BoardSightingSaveData Find(BoardSightingSaveData e) =>
            Valid(e) && _entries.TryGetValue(Key(e), out var found) ? found : null;

        private void Recount()
        {
            LookoutCount = _entries.Values.Count(IsOwn);
            Revision++;
        }

        /// <summary>The day the origin's board was last copied by the navigator, or null.</summary>
        public int? LastCopied(int originPort)
        {
            int? best = null;
            foreach (var e in _entries.Values)
                if (e.originPort == originPort && e.source == "Board" && (best == null || e.day > best)) best = e.day;
            return best;
        }

        /// <summary>The navigator copied the origin's board less than <paramref name="refreshDays"/> days ago.</summary>
        public bool IsFresh(int originPort, int day, int refreshDays) =>
            LastCopied(originPort) is int last && day - last < refreshDays;

        /// <summary>
        /// What to copy of a board just read: all of it when the last copy is stale, else only the destinations the book
        /// lacks, whether the navigator or the Captain noted them.
        /// </summary>
        public List<BoardSightingSaveData> ToCopy(IEnumerable<BoardSightingSaveData> board, int originPort, int day, int refreshDays)
        {
            bool fresh = IsFresh(originPort, day, refreshDays);
            return board.Where(e => Valid(e) && (!fresh || Find(e) == null)).ToList();
        }

        public List<BoardSightingSaveData> Snapshot() => _entries.Values.ToList();

        public void Restore(IEnumerable<BoardSightingSaveData> saved)
        {
            _entries.Clear();
            if (saved != null)
                foreach (var e in saved) if (Valid(e)) _entries[Key(e)] = e;
            Recount();
        }

        public void Clear()
        {
            _entries.Clear();
            Recount();
        }

        /// <summary>The island key of an entry's origin: its own (lookout bearings), else the port's from <paramref name="keyOf"/>.</summary>
        public static string FromKey(BoardSightingSaveData e, Func<int, string> keyOf) =>
            !string.IsNullOrEmpty(e.originIsland) ? e.originIsland : keyOf(e.originPort);

        public static string ToKey(BoardSightingSaveData e, Func<int, string> keyOf) =>
            !string.IsNullOrEmpty(e.destinationIsland) ? e.destinationIsland : keyOf(e.destinationPort);

        private const string SightedPrefix = "sighted:";

        /// <summary>
        /// As <see cref="ToKey(BoardSightingSaveData, Func{int, string})"/>, but land a lookout saw that nobody aboard
        /// can put a name to (<paramref name="identified"/>, by island key) goes by a key of its own: the crew can't
        /// tell that the land on that bearing is the port a board lists, so nothing may join the two.
        /// </summary>
        public static string ToKey(BoardSightingSaveData e, Func<int, string> keyOf, Func<string, bool> identified)
        {
            string key = ToKey(e, keyOf);
            return key != null && IsLookout(e) && identified != null && !identified(key) ? SightedPrefix + key : key;
        }

        /// <summary>The key stands for land seen but not identified.</summary>
        public static bool IsSightedKey(string key) => key != null && key.StartsWith(SightedPrefix, StringComparison.Ordinal);

        /// <summary>The island a key stands for, seen but not identified or not.</summary>
        public static string IslandOf(string key) => IsSightedKey(key) ? key.Substring(SightedPrefix.Length) : key;

        /// <summary>
        /// The islands the ship has lain at by the book itself, by key: where boards were copied and bearings called,
        /// and both ends of a reckoned run.
        /// </summary>
        public HashSet<string> LainAt(Func<int, string> keyOf)
        {
            var keys = new HashSet<string>();
            foreach (var e in _entries.Values)
            {
                string from = FromKey(e, keyOf);
                if (from != null) keys.Add(from);
                if (IsReckoning(e)) keys.Add(e.destinationIsland);
            }
            return keys;
        }

        /// <summary>A displayed mile in chart miles (140 to a degree).</summary>
        public static double ChartMiles(BoardSightingSaveData e) =>
            e.miles * (e.metresPerMile > 0 ? e.metresPerMile : MetresPerDegree / ChartMilesPerDegree) / (MetresPerDegree / ChartMilesPerDegree);

        /// <summary>
        /// The ports' constraints for the solver: distances (±half a displayed mile), heading sectors and coordinate
        /// boxes. Positions are islands' keys from <paramref name="keyOf"/> (port index to key); boxes are relative
        /// to <paramref name="lat0"/>, <paramref name="lon0"/>. Only entries <paramref name="include"/> passes, when given.
        /// Land seen but not <paramref name="identified"/> is kept apart from the ports (all is identified when null).
        /// </summary>
        public void AddTo(ChartSolverInput input, Func<int, string> keyOf, double lat0, double lon0, Func<BoardSightingSaveData, bool> include = null,
            Func<string, bool> identified = null)
        {
            foreach (var e in _entries.Values)
            {
                if (include != null && !include(e)) continue;
                string a = FromKey(e, keyOf), b = ToKey(e, keyOf, identified);
                if (a == null || b == null || a == b) continue;
                bool heading = e.hint == "Heading" && e.sectors > 0;
                if (e.miles >= 0 || heading)
                    input.Links.Add(new SolverLink
                    {
                        From = a, To = b,
                        Miles = e.miles >= 0 ? ChartMiles(e) : (double?)null,
                        DisplayMiles = e.miles >= 0 ? e.miles : (double?)null,
                        MaxMiles = e.maxMiles > 0 ? e.maxMiles : (double?)null,
                        Tolerance = e.miles < 0 ? 0
                            : IsReckoning(e) ? ReckoningToleranceMiles(e.miles)
                            : ChartMiles(new BoardSightingSaveData { miles = 1, metresPerMile = e.metresPerMile }) * 0.5,
                        Sector = heading ? e.sector : (int?)null, Sectors = heading ? e.sectors : 16,
                    });
                if (e.hint == "Coords")
                {
                    double half = 0.5 * Math.Pow(10, -Math.Max(0, e.decimals));
                    input.Boxes[b] = new SolverBox
                    {
                        X0 = (e.longitude - half - lon0) * ChartMilesPerDegree, X1 = (e.longitude + half - lon0) * ChartMilesPerDegree,
                        Y0 = (e.latitude - half - lat0) * ChartMilesPerDegree, Y1 = (e.latitude + half - lat0) * ChartMilesPerDegree,
                    };
                }
            }
        }

        /// <summary>How far off a reckoned distance may be: a quarter of it, and a few miles besides.</summary>
        public static double ReckoningToleranceMiles(double miles) => 3.0 + 0.25 * Math.Abs(miles);

        /// <summary>The sector Scrambled Seas names for a heading: Round(degrees / (360 / sectors)) mod sectors.</summary>
        public static int SectorOf(double degrees, int sectors)
        {
            if (sectors <= 0) return 0;
            return (int)Math.Round(degrees / (360.0 / sectors)) % sectors;
        }
    }
}
