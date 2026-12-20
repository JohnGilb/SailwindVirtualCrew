using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Land the crew have charted, placed relative to the ship: metres east (x) and north (y) of her.</summary>
    public sealed class ChartedLand
    {
        public string Name;
        /// <summary>Closed outlines, x0, y0, x1, y1, ...; null or empty when only the position is known.</summary>
        public List<double[]> Outlines;
        /// <summary>Where it is charted, and how far it is taken to reach, when it has no outline.</summary>
        public double East, North, Radius;
        /// <summary>How far off its charted place it may lie, metres: added to the widest berth.</summary>
        public double Uncertainty;
        /// <summary>The land she is bound for: given its own, closer berth (metres). 0 for any other land.</summary>
        public double ApproachBerth;

        /// <summary>Metres from the ship to it; 0 when the chart puts her on it.</summary>
        internal double FromShip;
    }

    /// <summary>The wind's say in a course round land: compass bearings and degrees.</summary>
    public struct AvoidanceWind
    {
        /// <summary>False with no wind to judge by: any course will do.</summary>
        public bool Known;
        /// <summary>Where the true wind blows from, and the ship's own heading.</summary>
        public double From, ShipHeading;
        /// <summary>The close-hauled limit (true wind), and how much further off a course on the other tack must lie.</summary>
        public double Limit, Hysteresis;
        /// <summary>Only courses with the wind on this side (1 starboard, -1 port): a change of tack is being seen through. 0: either.</summary>
        public int OnlySide;
    }

    /// <summary>
    /// Keeps a ship bound for a destination off land on the chart: projects her course and, when it fouls land, finds the
    /// course nearest the destination's bearing that passes clear and that she can sail.
    /// <para>
    /// The widest berth is tried first, then closer ones, so a strait too narrow for the first is still sailed. Land she is
    /// already nearer than the berth (leaving port) only asks that she gets no nearer, and land the chart puts her on (the
    /// reckoning is off) is left out: it can say nothing useful.
    /// </para>
    /// </summary>
    public static class LandAvoidance
    {
        /// <summary>Berths, metres: the widest first. The land's uncertainty is added to the first only.</summary>
        private static readonly double[] Berths = { 500, 300, 120 };
        /// <summary>Berths for the land she is bound for.</summary>
        private static readonly double[] ApproachBerths = { 200, 100 };
        private const double Step = 5;
        /// <summary>
        /// How far off the destination's bearing (upwind, or off close-hauled) she is taken, and down to which berth, in the order tried: a strait sailed
        /// at 300 m comes before a long way round, and the closest berth only before turning back.
        /// </summary>
        private static readonly double[] WidestTurns = { 60, 100, 180 };
        private static readonly int[] TiersTried = { 2, 3, 3 };
        /// <summary>Degrees a course must save to change the side she passes on, or her tack.</summary>
        private const double OtherSideCost = 90, TackCost = 15;
        /// <summary>What a windward course costs for each degree it points off the destination: of two, the one towards it.</summary>
        private const double OffGoalCost = 0.25;
        /// <summary>A way round must be clear for this far past where the straight way fouls.</summary>
        private const double PastBlock = 4000;
        /// <summary>And for at least this far, or close to the destination every way out of a cove looks clear.</summary>
        private const double LeastWay = 1500;

        /// <summary>
        /// Whether the planned course fouls land, and if so the course to steer instead.
        /// </summary>
        /// <param name="lands">Charted land near her.</param>
        /// <param name="goalBearing">The destination's bearing.</param>
        /// <param name="plannedBearing">The course she would steer: the goal's bearing, or close-hauled when beating.</param>
        /// <param name="range">How far ahead to look, metres.</param>
        /// <param name="lastSide">The side of the goal's bearing she was last turned to (1 right, -1 left), 0 for none.</param>
        /// <param name="bearing">The course to steer: the planned one when this returns false.</param>
        /// <param name="land">The land the planned course fouls.</param>
        public static bool TryAvoid(IList<ChartedLand> lands, double goalBearing, double plannedBearing, double range,
            AvoidanceWind wind, int lastSide, out double bearing, out ChartedLand land)
        {
            bearing = plannedBearing;
            land = null;
            if (lands == null || lands.Count == 0 || range <= 0)
                return false;
            foreach (var l in lands)
                l.FromShip = Distance(l, 0, 0, 0, 0);

            double foul = FirstFoul(lands, plannedBearing, range, 0, out land);
            if (land == null)
                return false;

            double wayRange = Math.Max(LeastWay, Math.Min(range, foul + PastBlock));
            var ways = Ways(goalBearing, wind, lastSide);
            for (int round = 0; round < WidestTurns.Length; round++)
                for (int tier = 0; tier < TiersTried[round]; tier++)
                {
                    // A closer berth may let the planned course through (a strait).
                    if (tier > 0 && IsClear(lands, plannedBearing, range, tier))
                        return false;
                    foreach (var way in ways)
                        if (way.Turn <= WidestTurns[round] && IsClear(lands, goalBearing + way.Offset, wayRange, tier))
                        {
                            bearing = Normalize(goalBearing + way.Offset);
                            return true;
                        }
                }

            // Hemmed in: the way that stays clear the longest, if any beats standing on.
            int last = Berths.Length - 1;
            double best = FirstFoul(lands, plannedBearing, wayRange, last, out _);
            bool found = false;
            foreach (var way in ways)
            {
                double run = FirstFoul(lands, goalBearing + way.Offset, wayRange, last, out _);
                if (run <= best + 1)
                    continue;
                best = run;
                bearing = Normalize(goalBearing + way.Offset);
                found = true;
            }
            return found;
        }

        /// <summary>
        /// The berth to give the land she is bound for, or 0 when its shore closes the destination off at
        /// <paramref name="arrival"/> metres all round (its middle, on a big island). With a way in from any direction,
        /// going round the land is sure to open it.
        /// </summary>
        /// <param name="east">The destination, metres from the ship.</param>
        public static double ApproachBerth(ChartedLand land, double east, double north, double arrival)
        {
            double reach = arrival;
            foreach (var o in land.Outlines)
                for (int i = 0; i + 1 < o.Length; i += 2)
                    reach = Math.Max(reach, Math.Sqrt(Sq(o[i] - east) + Sq(o[i + 1] - north)));
            foreach (double berth in ApproachBerths)
                for (int b = 0; b < 360; b += 10)
                {
                    double x = Math.Sin(b * Math.PI / 180), y = Math.Cos(b * Math.PI / 180);
                    double far = reach + berth + 1;
                    if (Distance(land, east + x * arrival, north + y * arrival, east + x * far, north + y * far) >= berth)
                        return berth;
                }
            return 0;
        }

        /// <summary>Metres from the ship to the land; 0 when the chart puts her on it.</summary>
        public static double DistanceFromShip(ChartedLand land) => Distance(land, 0, 0, 0, 0);

        // ------------------------------------------------------------------ the ways she could go

        private struct Way
        {
            /// <summary>Off the destination's bearing, positive to the right.</summary>
            public double Offset;
            /// <summary>What it loses: degrees off the destination's bearing or, with it upwind, off close-hauled if that is less.</summary>
            public double Turn;
            public double Cost;
        }

        // Every course she can sail, the one that loses least first.
        private static List<Way> Ways(double goal, AvoidanceWind wind, int lastSide)
        {
            var offsets = new List<double>();
            for (double o = 0; o <= 180; o += Step)
            {
                offsets.Add(o);
                if (o > 0 && o < 180) offsets.Add(-o);
            }
            if (wind.Known)
                // Close-hauled on either tack, just clear of the limits.
                foreach (int side in new[] { 1, -1 })
                    foreach (double off in new[] { wind.Limit + 0.1, wind.Limit + wind.Hysteresis + 0.1 })
                        offsets.Add(Delta(goal, wind.From - side * off));

            var ways = new List<Way>();
            double ship = Delta(wind.ShipHeading, wind.From);
            // Bound upwind, close-hauled on either tack gains on the destination however far off its bearing it points, and
            // running off to keep near the bearing would give the ground up again.
            bool upwind = wind.Known && Math.Abs(Delta(goal, wind.From)) < 90;
            foreach (double offset in offsets)
            {
                double turn = Math.Abs(offset), cost = turn;
                if (upwind)
                {
                    turn = Math.Min(turn, Math.Abs(Delta(goal + offset, wind.From)) - wind.Limit);
                    cost = turn + Math.Abs(offset) * OffGoalCost;
                }
                if (lastSide != 0 && offset * lastSide < 0)
                    cost += OtherSideCost;
                if (wind.Known)
                {
                    double angle = Delta(goal + offset, wind.From); // the wind off the bow, positive to starboard
                    bool across = angle * ship < 0;
                    if (Math.Abs(angle) < wind.Limit + (across ? wind.Hysteresis : 0))
                        continue;
                    if (wind.OnlySide != 0 && angle * wind.OnlySide < 0)
                        continue;
                    if (across && Math.Abs(angle) + Math.Abs(ship) < 180)
                        cost += TackCost;
                }
                ways.Add(new Way { Offset = offset, Turn = turn, Cost = cost });
            }
            ways.Sort((a, b) => a.Cost != b.Cost ? a.Cost.CompareTo(b.Cost) : b.Offset.CompareTo(a.Offset));
            return ways;
        }

        // ------------------------------------------------------------------ geometry

        private static double BerthOf(ChartedLand land, int tier)
        {
            double berth = land.ApproachBerth > 0 ? Math.Min(land.ApproachBerth, Berths[tier])
                : Berths[tier] + (tier == 0 ? land.Uncertainty : 0);
            // Already nearer than that: only no nearer.
            return Math.Min(berth, land.FromShip - 0.5);
        }

        private static bool Fouls(ChartedLand land, double bearing, double range, int tier)
        {
            double berth = BerthOf(land, tier);
            if (berth <= 0)
                return false;
            double a = bearing * Math.PI / 180;
            return land.FromShip < range + berth
                && Distance(land, 0, 0, Math.Sin(a) * range, Math.Cos(a) * range, berth) < berth;
        }

        private static bool IsClear(IList<ChartedLand> lands, double bearing, double range, int tier)
        {
            foreach (var land in lands)
                if (Fouls(land, bearing, range, tier))
                    return false;
            return true;
        }

        // How far she can go on this course before she is inside a berth, to 10 m; range, and no land, when it is clear.
        private static double FirstFoul(IList<ChartedLand> lands, double bearing, double range, int tier, out ChartedLand first)
        {
            first = null;
            double nearest = range;
            foreach (var land in lands)
            {
                if (!Fouls(land, bearing, nearest, tier))
                    continue;
                double clear = 0, foul = nearest;
                while (foul - clear > 10)
                {
                    double mid = (clear + foul) / 2;
                    if (Fouls(land, bearing, mid, tier)) foul = mid;
                    else clear = mid;
                }
                first = land;
                nearest = clear;
            }
            return nearest;
        }

        // From a stretch of water to the land, 0 when it crosses it. Stops looking at anything nearer than `enough`.
        private static double Distance(ChartedLand land, double ax, double ay, double bx, double by, double enough = 0)
        {
            if (land.Outlines == null || land.Outlines.Count == 0)
                return Math.Max(0, PointToSegment(land.East, land.North, ax, ay, bx, by) - land.Radius);
            double best = double.PositiveInfinity;
            foreach (var o in land.Outlines)
            {
                if (Inside(o, ax, ay))
                    return 0;
                int n = o.Length / 2;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    best = Math.Min(best, SegmentToSegment(ax, ay, bx, by, o[2 * j], o[2 * j + 1], o[2 * i], o[2 * i + 1]));
                    if (best < enough || best <= 0)
                        return best;
                }
            }
            return best;
        }

        private static bool Inside(double[] o, double x, double y)
        {
            bool inside = false;
            int n = o.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = o[2 * i], yi = o[2 * i + 1], xj = o[2 * j], yj = o[2 * j + 1];
                if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
            return inside;
        }

        private static double SegmentToSegment(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double d1 = Cross(ax, ay, bx, by, cx, cy), d2 = Cross(ax, ay, bx, by, dx, dy);
            double d3 = Cross(cx, cy, dx, dy, ax, ay), d4 = Cross(cx, cy, dx, dy, bx, by);
            if (d1 * d2 < 0 && d3 * d4 < 0)
                return 0;
            return Math.Min(
                Math.Min(PointToSegment(ax, ay, cx, cy, dx, dy), PointToSegment(bx, by, cx, cy, dx, dy)),
                Math.Min(PointToSegment(cx, cy, ax, ay, bx, by), PointToSegment(dx, dy, ax, ay, bx, by)));
        }

        private static double Cross(double ax, double ay, double bx, double by, double px, double py) =>
            (bx - ax) * (py - ay) - (by - ay) * (px - ax);

        private static double PointToSegment(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            double len = dx * dx + dy * dy;
            double t = len > 0 ? Math.Max(0, Math.Min(1, ((px - ax) * dx + (py - ay) * dy) / len)) : 0;
            return Math.Sqrt(Sq(px - ax - t * dx) + Sq(py - ay - t * dy));
        }

        private static double Sq(double v) => v * v;

        private static double Normalize(double degrees) => (degrees % 360 + 360) % 360;

        /// <summary>The turn from one bearing to another, -180 to 180, positive to the right.</summary>
        internal static double Delta(double from, double to)
        {
            double d = Normalize(to - from);
            return d > 180 ? d - 360 : d;
        }
    }
}
