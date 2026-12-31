using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A stretch of a voyage: sail to the place, within so many metres either side of the line.</summary>
    public struct RouteLeg
    {
        public SeaPoint To;
        public double HalfWidth;
    }

    /// <summary>Where a harbour ends for a ship leaving it, and how far that is by the way out (metres).</summary>
    public struct HarbourExit
    {
        public SeaPoint At;
        public double Metres;
    }

    /// <summary>
    /// The way for a ship over any distance (docs/Flotilla.md, Go to): straight where she can, else by the corners of what lies
    /// between, and out of and into bays cell by cell. The wind isn't asked: it will have changed by then.
    /// </summary>
    public static class SeaRoute
    {
        /// <summary>Metres kept off the land, the first that gives a way.</summary>
        private static readonly double[] Berths = { 350, 120 };
        /// <summary>Clear of the land by this much, and outside its outline, she is at sea.</summary>
        private const double AtSea = 120;
        /// <summary>The narrowest way she takes keeps this much on either side.</summary>
        public const double Narrowest = 35;
        private const double OpenWater = 1500, Step = 25;
        /// <summary>She may lie nearer the land than she would ever sail, this far from where she starts (metres).</summary>
        private const double CloseIn = 150;
        /// <summary>The longest harbour a ship nobody sees is reckoned out of.</summary>
        private const double LongestHarbour = 1000;
        private const int MostCells = 400000;

        /// <summary>The legs to sail, the last ending at the goal; null when there is no way.</summary>
        public static List<RouteLeg> Find(ShoalMap map, SeaPoint from, SeaPoint to)
        {
            var outward = ToSea(map, from, to);
            var inward = ToSea(map, to, from);
            if (outward == null || inward == null)
                return null;
            SeaPoint a = outward[outward.Count - 1], b = inward[inward.Count - 1];
            foreach (double berth in Berths)
            {
                var between = Between(map, a, b, berth);
                if (between == null)
                    continue;
                var way = new List<SeaPoint>(outward);
                way.AddRange(between);
                inward.Reverse();
                way.AddRange(inward.Skip(1));
                return Legs(map, from, Straighten(map, from, way, berth));
            }
            return null;
        }

        /// <summary>
        /// Where a ship lying among land and shoals first has the room she keeps at sea, and from where there is a way on. The survey is
        /// too coarse for the channels of a harbour, which it may show as solid land (Sage Hills, 2026-12-30): what lies between isn't
        /// asked, only kept short. Null: she has that room already, or there is no open sea near enough.
        /// </summary>
        public static HarbourExit? WayOut(ShoalMap map, SeaPoint from, SeaPoint bound)
        {
            if (map.Clear(from.X, from.Z) >= Narrowest)
                return null;
            var way = ToSea(map, from, bound, LongestHarbour);
            if (way == null)
                return null;
            int last = way.FindLastIndex(p => map.Clear(p.X, p.Z) < Narrowest);
            var exit = new HarbourExit { At = way[last + 1] };
            for (int i = 0; i <= last; i++)
                exit.Metres += way[i].To(way[i + 1]);
            return exit;
        }

        // Cell by cell from a place to the open sea, on the side of where she is bound. The place itself when it is there already.
        private static List<SeaPoint> ToSea(ShoalMap map, SeaPoint start, SeaPoint bound, double closeIn = CloseIn)
        {
            bool Sea(double x, double z, double clear) => clear >= AtSea && !map.Among(x, z, 100);
            if (Sea(start.X, start.Z, map.Clear(start.X, start.Z)))
                return new List<SeaPoint> { start };
            const int Side = 1 << 15;
            long Key(int i, int j) => (long)(i + Side) << 17 | (uint)(j + Side);
            var index = new Dictionary<long, int>();
            var cells = new List<int[]>();
            var cost = new List<double>();
            var from = new List<int>();
            var done = new List<bool>();
            var queue = new NodeQueue();
            int Node(int i, int j)
            {
                long key = Key(i, j);
                if (index.TryGetValue(key, out int n))
                    return n;
                index[key] = n = cells.Count;
                cells.Add(new[] { i, j });
                cost.Add(double.MaxValue);
                from.Add(-1);
                done.Add(false);
                return n;
            }
            SeaPoint Place(int n) => new SeaPoint(start.X + cells[n][0] * Step, start.Z + cells[n][1] * Step);
            cost[Node(0, 0)] = 0;
            queue.Add(0, 0f);
            while (queue.TryTake(out int at) && cells.Count < MostCells)
            {
                if (done[at])
                    continue;
                done[at] = true;
                var p = Place(at);
                if (Sea(p.X, p.Z, map.Clear(p.X, p.Z)))
                {
                    var way = new List<SeaPoint>();
                    for (int n = at; n >= 0; n = from[n])
                        way.Add(Place(n));
                    way.Reverse();
                    return way;
                }
                int i = cells[at][0], j = cells[at][1];
                for (int di = -1; di <= 1; di++)
                    for (int dj = -1; dj <= 1; dj++)
                    {
                        if (di == 0 && dj == 0)
                            continue;
                        int to = Node(i + di, j + dj);
                        if (done[to])
                            continue;
                        var q = Place(to);
                        double clear = map.Clear(q.X, q.Z), length = Step * Math.Sqrt(di * di + dj * dj), dear = 1 + 3 * Math.Max(0, 1 - clear / 150);
                        // She may lie nearer the land than she would ever sail: then the sooner off it the better.
                        if (clear < Narrowest)
                        {
                            if (start.To(q) > closeIn)
                                continue;
                            dear = 40;
                        }
                        double c = cost[at] + length * dear;
                        if (c >= cost[to])
                            continue;
                        cost[to] = c;
                        from[to] = at;
                        queue.Add(to, (float)(c + q.To(bound)));
                    }
            }
            return null;
        }

        // Straight lines from corner to corner. A line is only looked at when it is the best left.
        private static List<SeaPoint> Between(ShoalMap map, SeaPoint a, SeaPoint b, double berth)
        {
            var at = new List<SeaPoint> { a, b };
            map.Corners(berth * 1.1 + 15, at);
            for (int i = at.Count - 1; i >= 2; i--)
                if (map.Clear(at[i].X, at[i].Z) < berth)
                    at.RemoveAt(i);
            int n = at.Count;
            var cost = new double[n];
            var from = new int[n];
            var done = new bool[n];
            for (int i = 1; i < n; i++)
                cost[i] = double.MaxValue;
            var queue = new NodeQueue();
            queue.Add(0, 0f);
            while (queue.TryTake(out int entry))
            {
                int to = entry % n, by = entry / n;
                if (done[to])
                    continue;
                // Nearer at her own two ends than she keeps at sea.
                if (to != 0 && map.LineClear(at[by], at[to], t =>
                    {
                        double length = at[by].To(at[to]), end = Math.Min(by == 0 ? t : double.MaxValue, to == 1 ? length - t : double.MaxValue);
                        return Math.Min(berth, 0.7 * AtSea + 0.2 * end);
                    }) <= 0)
                    continue;
                done[to] = true;
                from[to] = by;
                cost[to] = to == 0 ? 0 : cost[by] + at[by].To(at[to]);
                if (to == 1)
                {
                    var way = new List<SeaPoint>();
                    for (int k = 1; k != 0; k = from[k])
                        way.Add(at[k]);
                    way.Reverse();
                    return way;
                }
                for (int next = 1; next < n; next++)
                    if (!done[next])
                        queue.Add(to * n + next, (float)(cost[to] + at[to].To(at[next]) + at[next].To(b)));
            }
            return null;
        }

        // Fewer corners, where the line between is as clear as the way round was.
        private static List<SeaPoint> Straighten(ShoalMap map, SeaPoint from, List<SeaPoint> way, double berth)
        {
            const int Furthest = 120;
            var clear = way.Select(p => map.Clear(p.X, p.Z)).ToList();
            var kept = new List<SeaPoint>();
            var at = from;
            for (int i = 0; i < way.Count;)
            {
                int best = i;
                for (int j = Math.Min(way.Count - 1, i + Furthest); j > i; j--)
                {
                    double least = Math.Min(berth, map.Clear(at.X, at.Z));
                    for (int k = i; k <= j; k++)
                        least = Math.Min(least, clear[k]);
                    least *= 0.85;
                    if (map.LineClear(at, way[j], t => least) <= 0)
                        continue;
                    best = j;
                    break;
                }
                at = way[best];
                kept.Add(at);
                i = best + 1;
            }
            return kept;
        }

        private static List<RouteLeg> Legs(ShoalMap map, SeaPoint from, List<SeaPoint> way)
        {
            var legs = new List<RouteLeg>();
            foreach (var to in way)
            {
                if (from.To(to) < 1 && legs.Count + 1 < way.Count)
                    continue;
                double clear = map.LineClear(from, to, t => 0);
                legs.Add(new RouteLeg { To = to, HalfWidth = clear >= ShoalMap.Reach - 25 ? OpenWater : Math.Max(Narrowest, clear * 0.8) });
                from = to;
            }
            return legs;
        }
    }

    /// <summary>
    /// Where she is on her route: which corner is next, and when she has strayed far enough from the line to come about. The same
    /// whether the game sails her or she is reckoned.
    /// </summary>
    public sealed class RouteFollower
    {
        /// <summary>A corner is passed this near (metres), or nearer where the way is narrow.</summary>
        private const double Pass = 150;
        /// <summary>A leg narrower than this is no place to beat: the quiet help takes her through.</summary>
        public const double RoomToBeat = 150;
        private const double Inside = 0.8;

        private SeaPoint _from;
        private int _turnedAt;

        public RouteFollower(List<RouteLeg> legs, SeaPoint from)
        {
            Legs = legs;
            _from = from;
        }

        public List<RouteLeg> Legs { get; }
        public int Leg { get; private set; }
        public SeaPoint Goal => Legs[Legs.Count - 1].To;
        /// <summary>The compass bearing of the next corner.</summary>
        public float Steer { get; private set; }
        /// <summary>The compass bearing of the line she is to keep to.</summary>
        public float Along { get; private set; }
        /// <summary>Metres still to go, by the corners.</summary>
        public double Left { get; private set; }
        /// <summary>Metres right (+) or left (-) of the line.</summary>
        public double Off { get; private set; }
        public bool Narrow => Legs[Leg].HalfWidth < RoomToBeat;
        /// <summary>The way back to the line when she has come to its edge: 1 to the right of it, -1 to the left; else 0.</summary>
        public int TurnBack { get; private set; }
        /// <summary>She is so far off the line that it is no longer the way.</summary>
        public bool Strayed => Math.Abs(Off) > Math.Max(1000, 2 * Legs[Leg].HalfWidth);

        public void Update(double x, double z)
        {
            var at = new SeaPoint(x, z);
            while (Leg < Legs.Count - 1 && Passed(at))
            {
                _from = Legs[Leg].To;
                _turnedAt = 0;
                Leg++;
            }
            var to = Legs[Leg].To;
            Steer = SeaRules.Bearing((float)(to.X - x), (float)(to.Z - z));
            Left = at.To(to);
            for (int i = Leg + 1; i < Legs.Count; i++)
                Left += Legs[i - 1].To.To(Legs[i].To);
            double lx = to.X - _from.X, lz = to.Z - _from.Z, l = Math.Sqrt(lx * lx + lz * lz);
            Along = l < 1 ? Steer : SeaRules.Bearing((float)lx, (float)lz);
            Off = l < 1 ? 0 : ((x - _from.X) * lz - (z - _from.Z) * lx) / l;
            double half = Legs[Leg].HalfWidth;
            int side = Off > 0 ? 1 : -1;
            if (Math.Abs(Off) < half * Inside)
                _turnedAt = 0;
            TurnBack = 0;
            if (Math.Abs(Off) >= half && _turnedAt != side)
            {
                _turnedAt = side;
                TurnBack = -side;
            }
        }

        private bool Passed(SeaPoint at)
        {
            var to = Legs[Leg].To;
            var next = Legs[Leg + 1];
            double near = Math.Min(Pass, Math.Max(20, Math.Min(Legs[Leg].HalfWidth, next.HalfWidth) * 0.5)), off = at.To(to);
            if (off <= near)
                return true;
            // Over the line that halves the turn, and not far from the corner.
            double nx = Unit(to.X - _from.X, to.Z - _from.Z) + Unit(next.To.X - to.X, next.To.Z - to.Z);
            double nz = Unit(to.Z - _from.Z, to.X - _from.X) + Unit(next.To.Z - to.Z, next.To.X - to.X);
            return nx * nx + nz * nz > 0.01 && (at.X - to.X) * nx + (at.Z - to.Z) * nz > 0 && off <= Math.Min(Legs[Leg].HalfWidth, next.HalfWidth);
        }

        private static double Unit(double along, double across)
        {
            double l = Math.Sqrt(along * along + across * across);
            return l < 1e-6 ? 0 : along / l;
        }
    }
}
