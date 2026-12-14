using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Compass words for lines: 8 and 16 points, and turns measured in points (11.25 degrees).</summary>
    public static class CompassWords
    {
        public const double PointDegrees = 11.25;

        private static readonly string[] Points16 =
        {
            "north", "north-northeast", "northeast", "east-northeast", "east", "east-southeast", "southeast", "south-southeast",
            "south", "south-southwest", "southwest", "west-southwest", "west", "west-northwest", "northwest", "north-northwest",
        };

        public static double Normalize(double degrees)
        {
            degrees %= 360.0;
            return degrees < 0 ? degrees + 360.0 : degrees;
        }

        /// <summary>The signed change from <paramref name="from"/> to <paramref name="to"/>, -180..180 (positive: clockwise, to starboard).</summary>
        public static double Delta(double from, double to)
        {
            double d = Normalize(to - from);
            return d > 180.0 ? d - 360.0 : d;
        }

        /// <summary>"north-northwest": the nearest of 16 points.</summary>
        public static string Point16(double degrees) => Points16[(int)Math.Round(Normalize(degrees) / 22.5) % 16];

        /// <summary>"northwest": the nearest of 8 points.</summary>
        public static string Point8(double degrees) => Points16[((int)Math.Round(Normalize(degrees) / 45.0) % 8) * 2];

        /// <summary>A turn in points, rounded to the nearest half point (sign kept).</summary>
        public static double Points(double deltaDegrees) => Math.Round(deltaDegrees / PointDegrees * 2.0, MidpointRounding.AwayFromZero) / 2.0;

        /// <summary>"half a point", "a point", "a point and a half", "two points", "two and a half points"…</summary>
        public static string DescribePoints(double points)
        {
            points = Math.Abs(points);
            int whole = (int)Math.Floor(points);
            bool half = points - whole >= 0.25;
            if (whole == 0) return half ? "half a point" : "a hair";
            if (whole == 1) return half ? "a point and a half" : "a point";
            return Number(whole) + (half ? " and a half" : "") + " points";
        }

        /// <summary>"three"; digits past sixteen.</summary>
        internal static string Number(int n)
        {
            string[] words = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve",
                               "thirteen", "fourteen", "fifteen", "sixteen" };
            return n >= 0 && n < words.Length ? words[n] : n.ToString();
        }
    }

    /// <summary>The pilot's words for a new heading (docs/CrewLinesCatalogue.md section 5).</summary>
    public static class HelmTurns
    {
        public const string SmallKey = "bark.helm.small_turn";
        public const string LargeKey = "bark.helm.large_turn";
        public const string RerouteKey = "bark.helm.reroute";
        public const string ArrivedKey = "bark.helm.arrived";

        /// <summary>Turns up to this many points are called in points; bigger ones by the new heading.</summary>
        public const double LargeTurnPoints = 2.0;

        /// <summary>Changes smaller than this aren't worth a word.</summary>
        public const double MinimumDegrees = 3.0;

        /// <summary>The section for a turn from one heading to another, or null when it's too small to mention.</summary>
        public static string Key(double fromHeading, double toHeading)
        {
            double delta = CompassWords.Delta(fromHeading, toHeading);
            if (Math.Abs(delta) < MinimumDegrees) return null;
            return Math.Abs(CompassWords.Points(delta)) <= LargeTurnPoints ? SmallKey : LargeKey;
        }

        /// <summary>
        /// The turn's facts: {points} ("half a point"), {turn} (port/starboard), {heading} (16-point name of the new
        /// heading), and <c>cross</c> = tack or gybe when the bow or the stern passes through the wind.
        /// <paramref name="windFrom"/> is the compass direction the wind blows from, or null when unknown.
        /// </summary>
        public static LineContext Facts(double fromHeading, double toHeading, double? windFrom, LineContext ctx = null)
        {
            ctx = ctx ?? new LineContext();
            double delta = CompassWords.Delta(fromHeading, toHeading);
            ctx.Set("points", CompassWords.DescribePoints(CompassWords.Points(delta)))
               .Set("turn", delta >= 0 ? "starboard" : "port")
               .Set("heading", CompassWords.Point16(toHeading));
            string cross = windFrom.HasValue ? Cross(fromHeading, toHeading, windFrom.Value) : null;
            if (cross != null) ctx.Set("cross", cross);
            return ctx;
        }

        /// <summary>
        /// "tack" when turning the shorter way takes the bow through the wind, "gybe" when it takes the stern
        /// through it, else null.
        /// </summary>
        public static string Cross(double fromHeading, double toHeading, double windFrom)
        {
            double delta = CompassWords.Delta(fromHeading, toHeading);
            // Where the wind comes from relative to the bow, before and during the turn (sweeping the short way).
            double before = CompassWords.Delta(fromHeading, windFrom);
            double after = CompassWords.Delta(toHeading, windFrom);
            if (Math.Sign(before) == Math.Sign(after) || before == 0 || after == 0)
                return null;
            // The bow sweeps from 0 to delta: it crosses the wind if the wind's bearing from the start heading lies between.
            bool bowCrosses = delta > 0 ? before > 0 && before < delta : before < 0 && before > delta;
            return bowCrosses ? "tack" : "gybe";
        }
    }

    /// <summary>
    /// A condition that has to hold for a while before it counts, and stop for a while before it is over: becalmed,
    /// heeling hard, water in the bilge. <see cref="Update"/> returns +1 the moment it switches on, -1 when it switches off.
    /// </summary>
    public sealed class HeldLatch
    {
        private readonly double _onHold, _offHold;
        private double _since = -1;

        public HeldLatch(double onHoldSeconds, double offHoldSeconds = 0)
        {
            _onHold = Math.Max(0, onHoldSeconds);
            _offHold = Math.Max(0, offHoldSeconds);
        }

        public bool On { get; private set; }

        /// <summary>When it last switched on (the clock <see cref="Update"/> is given), or -1.</summary>
        public double OnSince { get; private set; } = -1;

        public int Update(bool condition, double now)
        {
            if (condition == On)
            {
                _since = -1;
                return 0;
            }
            if (_since < 0) _since = now;
            if (now - _since < (condition ? _onHold : _offHold))
                return 0;
            On = condition;
            _since = -1;
            OnSince = On ? now : -1;
            return On ? 1 : -1;
        }

        /// <summary>Switches off without an edge (a new boat, a reload).</summary>
        public void Reset()
        {
            On = false;
            _since = -1;
            OnSince = -1;
        }
    }

    /// <summary>The sale session's totals when it closes (docs/CrewLinesCatalogue.md section 9).</summary>
    public sealed class SaleSummary
    {
        public string Port;
        public int Currency;
        public int Profit;
        public int Sales;
        /// <summary>Each crewman's own share of the profit, by crew id.</summary>
        public readonly Dictionary<string, int> Payouts = new Dictionary<string, int>();

        public string ProfitBand => SaleSession.Band(Profit, 50, 300);
        public string PayoutBand(string crewId) =>
            Payouts.TryGetValue(crewId, out int p) ? SaleSession.Band(p, 10, 50) : "none";
    }

    /// <summary>
    /// A run of sales at one port of goods bought elsewhere: opens on the first such sale, adds up the profit and each
    /// crewman's share, and closes when the ship leaves (unmoor, anchor up) or no sale has come for
    /// <see cref="TimeoutSeconds"/> of real time. Then the crew talk about the money once.
    /// </summary>
    public sealed class SaleSession
    {
        public const double TimeoutSeconds = 300;

        private SaleSummary _current;
        private double _lastSaleAt;

        public bool IsOpen => _current != null;
        public SaleSummary Current => _current;

        /// <summary>"loss" (below 0), "none" (0), "small", "good" (≥ <paramref name="good"/>), "great" (≥ <paramref name="great"/>).</summary>
        public static string Band(int amount, int good, int great) =>
            amount < 0 ? "loss" : amount == 0 ? "none" : amount >= great ? "great" : amount >= good ? "good" : "small";

        /// <summary>
        /// A tracked good sold at <paramref name="soldAt"/>, bought at <paramref name="boughtAt"/> (null when unknown).
        /// A good sold where it was bought doesn't open a session (but adds to one already open). Each crewman's share
        /// is their percentage of a positive profit, rounded up, as the payroll pays it. Returns whether it counted.
        /// </summary>
        public bool Add(string boughtAt, string soldAt, int profit, int currency, IEnumerable<KeyValuePair<string, int>> crewSharePercents, double now)
        {
            bool samePort = !string.IsNullOrEmpty(boughtAt) && string.Equals(boughtAt, soldAt, StringComparison.OrdinalIgnoreCase);
            if (_current == null && samePort)
                return false;
            if (_current != null && (!string.Equals(_current.Port, soldAt, StringComparison.OrdinalIgnoreCase) || _current.Currency != currency))
                return false; // another port or currency while one is open: the caller closes the old one first
            if (_current == null)
                _current = new SaleSummary { Port = soldAt, Currency = currency };

            _current.Profit += profit;
            _current.Sales++;
            if (crewSharePercents != null)
                foreach (var kv in crewSharePercents)
                {
                    int share = profit > 0 ? (int)Math.Ceiling(profit * kv.Value * 0.01f) : 0;
                    _current.Payouts.TryGetValue(kv.Key, out int had);
                    _current.Payouts[kv.Key] = had + share;
                }
            _lastSaleAt = now;
            return true;
        }

        /// <summary>The session should close: open, and quiet for <see cref="TimeoutSeconds"/>.</summary>
        public bool TimedOut(double now) => _current != null && now - _lastSaleAt >= TimeoutSeconds;

        /// <summary>Closes the session, returning its totals (null when none was open).</summary>
        public SaleSummary Close()
        {
            var s = _current;
            _current = null;
            return s;
        }
    }

    /// <summary>Days-at-sea milestones the crew remark on (react.voyage_long).</summary>
    public static class VoyageMilestones
    {
        public static readonly int[] Days = { 7, 14, 30 };

        /// <summary>The milestone crossed going from <paramref name="beforeDays"/> to <paramref name="nowDays"/> at sea, or 0.</summary>
        public static int Crossed(double beforeDays, double nowDays)
        {
            int crossed = 0;
            foreach (int d in Days)
                if (beforeDays < d && nowDays >= d)
                    crossed = d;
            return crossed;
        }
    }
}
