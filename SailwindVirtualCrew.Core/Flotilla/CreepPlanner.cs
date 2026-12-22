// No Unity types. x east, z north, metres from the island; headings in degrees unless said otherwise.
using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core.Docking
{
    public struct CreepPoint
    {
        public float X, Z, Heading;
    }

    /// <summary>
    /// The way for a ship moved by the assist alone (docs/Flotilla.md, Docking by assist): 3 knots bow first, 1 knot sideways and
    /// astern, and turning on the spot. She goes bow first; sideways and astern only close to where she starts or ends at a quay,
    /// as that is what looks wrong.
    /// </summary>
    public sealed class CreepPlanner
    {
        public const float Step = 3f, TurnStep = 15f;
        /// <summary>Kept clear of everything, and close to the quay.</summary>
        public const float Margin = 2.5f, MarginAtQuay = 0.3f;
        /// <summary>This near the quay end of the path she may go sideways or astern.</summary>
        public const float WorkingClose = 25f;
        public const float OpenWater = 150f;
        /// <summary>
        /// Leaving a berth she lies too tight in to find a way out at <see cref="MarginAtQuay"/>, near it she need only be no closer to
        /// anything than she lies, less this for the 1 m grid: a hull sliding along a pier reads up to about 0.4 m nearer or further
        /// from one metre to the next.
        /// </summary>
        public const float StartSlack = 0.5f;

        private const float Rad = (float)(Math.PI / 180), Speed = 0.514f, TurnRate = 5f;
        // The help makes 1 knot any way; ahead is only a little better. Dearer, she would turn her bow to the quay to get near it.
        private const float SidewaysCost = 1.2f, AsternCost = 1.5f, SettleSeconds = 2f;
        private const int Headings = 24;

        private struct Node
        {
            public float X, Z, Cost;
            public int Heading, From;
        }

        private readonly DockingHarbour _harbour;
        private readonly List<Node> _nodes = new List<Node>();
        private readonly NodeQueue _queue = new NodeQueue();
        private readonly Dictionary<long, float> _best = new Dictionary<long, float>();
        private float _first, _quayX, _quayZ, _open = OpenWater, _atQuay = MarginAtQuay, _startX, _startZ, _atStart = Margin;

        public CreepPlanner(DockingHarbour harbour) => _harbour = harbour;

        /// <summary>Berths that came to nothing: no room to slide in, and no way to where she would begin it. For the log.</summary>
        public int NoRoom { get; private set; }
        public int NoWay { get; private set; }

        /// <summary>Where she stops before sliding in: straight off the berth, parallel to it.</summary>
        public static CreepPoint Off(DockingBerth b, float metres)
        {
            // Starboard of a heading h is (cos h, -sin h); she stands off on the other side from the quay.
            float h = b.LieHeading * Rad, side = b.Starboard ? -1f : 1f;
            return new CreepPoint
            {
                X = b.LieX + (float)Math.Cos(h) * side * metres,
                Z = b.LieZ - (float)Math.Sin(h) * side * metres,
                Heading = b.LieHeading,
            };
        }

        /// <summary>From where she lies to just off a berth; null when there is no way, or the slide itself isn't clear.</summary>
        public List<CreepPoint> FindIn(CreepPoint from, DockingBerth berth, float off = 8f, int most = 400000)
        {
            for (; off >= 2f; off -= 1f)
            {
                var stop = Off(berth, off);
                if (SlideClear(berth, off) && Clear(stop.X, stop.Z, stop.Heading) >= MarginAtQuay)
                {
                    var way = Search(from, berth.LieHeading, berth.LieX, berth.LieZ, stop, most);
                    NoWay += way == null ? 1 : 0;
                    return way;
                }
            }
            NoRoom++;
            return null;
        }

        /// <summary>
        /// From where she lies to a spot in open water, ending on its heading (an anchorage: bow over the anchor, head to wind);
        /// null when there is no way. Near the spot she may go sideways or astern, as at a quay.
        /// </summary>
        public List<CreepPoint> FindTo(CreepPoint from, CreepPoint goal, int most = 400000)
        {
            if (Clear(goal.X, goal.Z, goal.Heading) < MarginAtQuay)
            {
                NoRoom++;
                return null;
            }
            var way = Search(from, goal.Heading, goal.X, goal.Z, goal, most);
            NoWay += way == null ? 1 : 0;
            return way;
        }

        /// <summary>From a berth to the nearest water with so many metres clear round her.</summary>
        public List<CreepPoint> FindOut(CreepPoint from, float open = OpenWater, int most = 400000)
        {
            _open = open;
            _atQuay = MarginAtQuay;
            var way = Search(from, from.Heading, from.X, from.Z, null, most);
            // Lying tighter in than she would be let go (a pier at her side, a shoal under her stern), no first move may be clear
            // enough: then near the berth she need only get no closer to anything than she lies.
            float lies = Clear(from.X, from.Z, from.Heading);
            if (way != null || lies - StartSlack >= MarginAtQuay)
                return way;
            _atQuay = lies - StartSlack;
            way = Search(from, from.Heading, from.X, from.Z, null, most);
            _atQuay = MarginAtQuay;
            return way;
        }

        /// <summary>The length of a path, metres.</summary>
        public static float Length(IList<CreepPoint> path)
        {
            float sum = 0f;
            for (int i = 1; i < path.Count; i++) sum += Length(path[i].X - path[i - 1].X, path[i].Z - path[i - 1].Z);
            return sum;
        }

        /// <summary>The point so many metres further along the path than x, z, on the way to its corner <paramref name="leg"/>.</summary>
        public static CreepPoint Along(IList<CreepPoint> path, int leg, float x, float z, float metres)
        {
            for (int i = Math.Max(1, leg); i < path.Count; i++)
            {
                var p = path[i];
                float far = Length(p.X - x, p.Z - z);
                if (far > metres)
                    return new CreepPoint { X = x + (p.X - x) * metres / far, Z = z + (p.Z - z) * metres / far, Heading = p.Heading };
                metres -= far;
                x = p.X;
                z = p.Z;
            }
            return path[path.Count - 1];
        }

        public bool SlideClear(DockingBerth berth, float off)
        {
            for (float d = off; d >= 0.5f; d -= 0.5f)
            {
                var p = Off(berth, d);
                if (Clear(p.X, p.Z, p.Heading) < 0f) return false;
            }
            return true;
        }

        /// <summary>Is the path still clear over the next metres, with the harbour as it is now?</summary>
        public static bool StillClear(DockingHarbour now, IList<CreepPoint> path, int leg, float x, float z, float metres)
        {
            for (int i = Math.Max(1, leg); i < path.Count && metres > 0f; i++)
            {
                var p = path[i];
                float far = Length(p.X - x, p.Z - z);
                for (float d = 0f; d <= Math.Min(far, metres); d += 1f)
                {
                    float f = far < 0.01f ? 1f : d / far;
                    if (now.HullClearance(x + (p.X - x) * f, z + (p.Z - z) * f, p.Heading * Rad) < 0f) return false;
                }
                metres -= far;
                x = p.X;
                z = p.Z;
            }
            return true;
        }

        // ---- the search

        private List<CreepPoint> Search(CreepPoint from, float gridHeading, float quayX, float quayZ, CreepPoint? goal, int most)
        {
            // Lying tighter than the margin (at anchor with her bow on a shoal), she first backs off it along her own line, or
            // sidles, the least way that clears; turning there would only grind her bow round on the ground.
            if (goal.HasValue && Clear(from.X, from.Z, from.Heading) < Margin && BackOff(from) is CreepPoint off)
            {
                var rest = Search(off, gridHeading, quayX, quayZ, goal, most);
                if (rest != null)
                {
                    rest.Insert(0, from);
                    return rest;
                }
            }
            _nodes.Clear();
            _queue.Clear();
            _best.Clear();
            _first = gridHeading; // her heading alongside is one of the 24, so she ends exactly parallel
            _quayX = quayX;
            _quayZ = quayZ;
            // Lying tighter than the margin (at anchor with her bow over a shoal), no first move would be clear enough: near where
            // she starts she need only get no closer to anything than she lies.
            _startX = from.X;
            _startZ = from.Z;
            _atStart = Math.Min(Margin, Clear(from.X, from.Z, from.Heading) - StartSlack);
            if (goal.HasValue && !Flood(goal.Value, from)) return null;
            int h = (int)Math.Round((from.Heading - _first) / TurnStep);
            Add(new Node { X = from.X, Z = from.Z, Heading = Wrap(h), From = -1 }, goal);
            while (_queue.TryTake(out int index) && most-- > 0)
            {
                var n = _nodes[index];
                if (_best[Key(n)] < n.Cost) continue;
                if (goal == null ? _harbour.Clearance(n.X, n.Z) >= _open
                    : n.Heading == 0 && Length(n.X - goal.Value.X, n.Z - goal.Value.Z) < Step * 0.75f)
                    return Path(index, from, goal);
                Turn(n, index, 1, goal);
                Turn(n, index, -1, goal);
                Move(n, index, 0f, 1f, goal);
                if (Length(n.X - _quayX, n.Z - _quayZ) > WorkingClose) continue;
                Move(n, index, 90f, SidewaysCost, goal);
                Move(n, index, -90f, SidewaysCost, goal);
                Move(n, index, 180f, AsternCost, goal);
            }
            return null;
        }

        /// <summary>The most she backs off or sidles in a straight line to get clear before her way begins.</summary>
        public const float MostBackOff = 30f;

        /// <summary>
        /// The nearest pose, on her own heading and straight astern, abeam or ahead of her, with the margin clear round her; null
        /// when none is within <see cref="MostBackOff"/>. Astern and abeam cost more, as she creeps slower that way.
        /// </summary>
        public CreepPoint? BackOff(CreepPoint from)
        {
            CreepPoint? best = null;
            float least = float.MaxValue;
            float[] ways = { 180f, 90f, -90f, 0f }, costs = { AsternCost, SidewaysCost, SidewaysCost, 1f };
            for (int k = 0; k < ways.Length; k++)
            {
                float relative = ways[k], dearer = costs[k];
                float course = (from.Heading + relative) * Rad, dx = (float)Math.Sin(course), dz = (float)Math.Cos(course);
                for (float d = 1f; d <= MostBackOff && d * dearer < least; d += 1f)
                {
                    float x = from.X + dx * d, z = from.Z + dz * d;
                    if (Clear(x, z, from.Heading) < Margin) continue;
                    least = d * dearer;
                    best = new CreepPoint { X = x, Z = z, Heading = from.Heading };
                    break;
                }
            }
            return best;
        }

        // ---- how far it is by water, whichever way she heads: it leads the search round moles and shoals

        private const float Cell = 3f, RoundAbout = 400f;
        private readonly NodeQueue _flood = new NodeQueue();
        private float[] _left;
        private float _leftX, _leftZ, _farthest;
        private int _across, _up;

        // Outward from the goal until it comes to her. False: no water joins them that she could pass.
        private bool Flood(CreepPoint goal, CreepPoint from)
        {
            _flood.Clear();
            _leftX = Math.Min(goal.X, from.X) - RoundAbout;
            _leftZ = Math.Min(goal.Z, from.Z) - RoundAbout;
            _across = (int)((Math.Max(goal.X, from.X) + RoundAbout - _leftX) / Cell) + 1;
            _up = (int)((Math.Max(goal.Z, from.Z) + RoundAbout - _leftZ) / Cell) + 1;
            _left = new float[_across * _up];
            for (int k = 0; k < _left.Length; k++) _left[k] = float.PositiveInfinity;
            _farthest = 0f;
            int there = CellAt(from.X, from.Z), first = CellAt(goal.X, goal.Z);
            _left[first] = 0f;
            _flood.Add(first, 0f);
            var done = new bool[_left.Length];
            while (_flood.TryTake(out int k))
            {
                if (done[k]) continue;
                done[k] = true;
                _farthest = _left[k];
                if (k == there) return true;
                int i = k % _across, j = k / _across;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int ni = i + di, nj = j + dj, to = nj * _across + ni;
                        if (di == 0 && dj == 0 || ni < 0 || nj < 0 || ni >= _across || nj >= _up || done[to]) continue;
                        float x = _leftX + ni * Cell, z = _leftZ + nj * Cell, far = _left[k] + (di != 0 && dj != 0 ? Cell * 1.4142f : Cell);
                        // Generous by what a cell may be out.
                        if (far >= _left[to] || to != there && _harbour.Clearance(x, z) < _harbour.HalfBeam + Need(x, z) - 2.5f) continue;
                        _left[to] = far;
                        _flood.Add(to, far);
                    }
            }
            return false;
        }

        private int CellAt(float x, float z) => (int)Math.Round((z - _leftZ) / Cell) * _across + (int)Math.Round((x - _leftX) / Cell);

        private float Left(float x, float z, CreepPoint goal)
        {
            float straight = Length(x - goal.X, z - goal.Z);
            if (x < _leftX || z < _leftZ || x > _leftX + (_across - 1) * Cell || z > _leftZ + (_up - 1) * Cell) return Math.Max(straight, _farthest);
            float far = _left[CellAt(x, z)];
            return Math.Max(straight, float.IsPositiveInfinity(far) ? _farthest : far - Cell);
        }

        private void Turn(Node n, int index, int way, CreepPoint? goal)
        {
            float middle = Degrees(n.Heading) + way * TurnStep / 2, need = Need(n.X, n.Z);
            if (Clear(n.X, n.Z, middle) < need || Clear(n.X, n.Z, middle + way * TurnStep / 2) < need) return;
            bool turning = n.From >= 0 && _nodes[n.From].Heading != n.Heading;
            n.Cost += TurnStep / TurnRate + (turning ? 0f : SettleSeconds);
            n.Heading = Wrap(n.Heading + way);
            n.From = index;
            Add(n, goal);
        }

        private void Move(Node n, int index, float relative, float dearer, CreepPoint? goal)
        {
            float course = (Degrees(n.Heading) + relative) * Rad, dx = (float)Math.Sin(course), dz = (float)Math.Cos(course);
            for (float d = 1f; d <= Step; d += 1f)
                if (Clear(n.X + dx * d, n.Z + dz * d, Degrees(n.Heading)) < Need(n.X + dx * d, n.Z + dz * d)) return;
            n.X += dx * Step;
            n.Z += dz * Step;
            n.Cost += Step / Speed * dearer;
            n.From = index;
            Add(n, goal);
        }

        private void Add(Node n, CreepPoint? goal)
        {
            long key = Key(n);
            if (_best.TryGetValue(key, out float had) && had <= n.Cost) return;
            _best[key] = n.Cost;
            _nodes.Add(n);
            float left = goal == null ? 0f : Left(n.X, n.Z, goal.Value) / Speed;
            _queue.Add(_nodes.Count - 1, n.Cost + left);
        }

        // Corners only: where she turns, or changes between ahead, astern and sideways.
        private List<CreepPoint> Path(int index, CreepPoint from, CreepPoint? goal)
        {
            var all = new List<CreepPoint>();
            for (int i = index; i >= 0; i = _nodes[i].From)
                all.Add(new CreepPoint { X = _nodes[i].X, Z = _nodes[i].Z, Heading = Degrees(_nodes[i].Heading) });
            all.Reverse();
            var path = new List<CreepPoint> { all[0] };
            for (int i = 1; i < all.Count - 1; i++)
                if (all[i].Heading != all[i + 1].Heading && all[i].Heading == all[i - 1].Heading || Bends(all[i - 1], all[i], all[i + 1])) path.Add(all[i]);
            if (goal.HasValue) path.Add(goal.Value); // at most 2 m from the last one found
            else if (all.Count > 1) path.Add(all[all.Count - 1]);
            return path;
        }

        private static bool Bends(CreepPoint a, CreepPoint b, CreepPoint c) =>
            Math.Abs((b.X - a.X) * (c.Z - b.Z) - (b.Z - a.Z) * (c.X - b.X)) > 0.1f || (b.X - a.X) * (c.X - b.X) + (b.Z - a.Z) * (c.Z - b.Z) < -0.1f;

        private float Need(float x, float z) => Length(x - _quayX, z - _quayZ) <= WorkingClose ? _atQuay
            : Length(x - _startX, z - _startZ) <= WorkingClose ? _atStart : Margin;
        private float Clear(float x, float z, float degrees) => _harbour.HullClearance(x, z, degrees * Rad);
        private float Degrees(int heading) => _first + heading * TurnStep;
        private static int Wrap(int h) => ((h % Headings) + Headings) % Headings;
        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);
        // 1.5 m cells: half a step, so that slanting moves don't fall into one another's.
        private static long Key(Node n) =>
            (((long)Math.Round(n.X / 1.5f) + 100000) << 32) | (((long)Math.Round(n.Z / 1.5f) + 100000) << 8) | (uint)n.Heading;
    }

    /// <summary>What the assist is to do this moment: a speed over the ground, and a heading.</summary>
    public struct CreepWish
    {
        public float SpeedX, SpeedZ, Heading;
        public bool Arrived, Lost;
    }

    /// <summary>Takes her along a creep path, one corner at a time: she turns first, then goes.</summary>
    public sealed class CreepHelm
    {
        public const float LostBeyond = 5f;
        private const float TurnedWithin = 4f, TurnAgainBeyond = 12f, ThereWithin = 0.75f;

        private readonly IList<CreepPoint> _path;
        private bool _turning = true;

        public CreepHelm(IList<CreepPoint> path) => _path = path;

        /// <summary>The corner she is making for.</summary>
        public int Leg { get; private set; } = 1;

        public CreepWish Step(float x, float z, float heading)
        {
            if (Leg >= _path.Count) return new CreepWish { Heading = _path[_path.Count - 1].Heading, Arrived = true };
            CreepPoint a = _path[Leg - 1], b = _path[Leg];
            float dx = b.X - a.X, dz = b.Z - a.Z, length = (float)Math.Sqrt(dx * dx + dz * dz);
            float off = Math.Abs(RemoteCourse.Delta(heading, b.Heading));
            _turning = off > (_turning ? TurnedWithin : TurnAgainBeyond);
            var wish = new CreepWish { Heading = b.Heading };
            float left, across = 0f, ux = 0f, uz = 0f;
            if (length < 0.01f)
                left = 0f;
            else
            {
                ux = dx / length;
                uz = dz / length;
                left = (b.X - x) * ux + (b.Z - z) * uz;
                across = (x - a.X) * uz - (z - a.Z) * ux; // to the right of the leg
            }
            wish.Lost = Math.Abs(across) > LostBeyond;
            if (!_turning && left < ThereWithin)
            {
                Leg++;
                _turning = true;
                wish.Arrived = Leg >= _path.Count;
                return wish;
            }
            // Turning on the spot, she is only kept on the line. Bow first she creeps at 3 knots, sideways or astern at 1.
            bool bowFirst = length >= 0.01f && Math.Abs(RemoteCourse.Delta(b.Heading, (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI))) < 45f;
            float most = bowFirst ? AssistRules.CreepSpeed : AssistRules.Speed;
            float ahead = _turning ? 0f : Math.Min(most, 0.05f + 0.15f * left), back = AssistRules.SpeedToward(-across);
            wish.SpeedX = ux * ahead + uz * back;
            wish.SpeedZ = uz * ahead - ux * back;
            return wish;
        }
    }
}
