using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>One point of a docking route: metres from the island, her heading there, and whether it is part of a tack.</summary>
    public struct RoutePoint
    {
        public float X, Z, Heading;
        public bool Tack;
    }

    /// <summary>A place alongside, between two bollards, and the spot from which the lines stop her.</summary>
    public sealed class DockingBerth
    {
        /// <summary>Where and how she lies in the end.</summary>
        public float LieX, LieZ, LieHeading;
        /// <summary>Where she arrives, and on which heading.</summary>
        public float ArriveX, ArriveZ, ArriveHeading;
        /// <summary>The quay is on her starboard side.</summary>
        public bool Starboard;
        /// <summary>Degrees between arriving and lying alongside.</summary>
        public int Angle;
        /// <summary>Metres between the bollards, and from the berth to where the Captain wants to go ashore.</summary>
        public float Span, Walk;
        internal int Grid;
        internal float Penalty;
    }

    /// <summary>The way in: the route's points from open water to the berth.</summary>
    public sealed class DockingRoute
    {
        public DockingBerth Berth;
        public List<RoutePoint> Points = new List<RoutePoint>();
        public float Length, LeastClearance;
        public int Tacks;
        public DockingWind Wind;
        public DockingShip Ship;
    }

    /// <summary>Why there is no route.</summary>
    public enum DockingRefusal
    {
        None,
        /// <summary>Nowhere to lie alongside: no bollards in reach with a quay behind them and water enough, or all taken.</summary>
        NoBerth,
        /// <summary>No way in that she can sail in this wind under the Captain's policies.</summary>
        NoRoute,
    }

    /// <summary>
    /// Finds the way from open water to a berth (docs/AutoDocking.md). It searches outward from every berth at once, over
    /// position and heading in 15° steps, until it meets the ship. Coming from the berth lets it keep count of the speed she
    /// needs at each point to coast the rest, so she is only sent closer to the wind than she can sail where she can coast it.
    /// Pure arithmetic: safe on a worker thread, one search at a time.
    /// </summary>
    public sealed class DockingPlanner
    {
        private const int Headings = 24;
        private const float Step = (float)(Math.PI / 12);
        private const float StepDegrees = 15f;
        private const float Rad = (float)(Math.PI / 180);

        // ---- what makes a berth
        private const float LeastSpan = 8f, MostSpan = 45f;
        /// <summary>The most water left between hull and quay for the sake of depth.</summary>
        private const float MostGap = 3f;
        /// <summary>How far off the quay she arrives.</summary>
        private const float ArriveGap = 8f;
        /// <summary>Room kept between her ends and a moored vessel's: bowsprits reach past the hulls.</summary>
        private const float EndRoom = 12f;
        /// <summary>What each metre she stops behind the berth costs: the lines have to haul her the rest.</summary>
        private const float BehindCost = 6f;
        private const float WalkSpeed = 1.4f;

        // ---- what makes a route
        private const float Margin = 2.5f;
        /// <summary>Near the berth she is slow, and may turn and creep where she couldn't sail.</summary>
        private const float NearBerth = 150f, NearSpeed = 1.2f;
        /// <summary>No tack within this distance of the berth.</summary>
        private const float FinalRun = 250f;
        /// <summary>Sea room between tacks: three times the way round one.</summary>
        private readonly float BetweenTacks;
        /// <summary>How far beyond the stretch between her and the berth she may stand off to find a way in.</summary>
        private const float SeaRoom = 2500f;
        private const float TackCost = 20f;
        /// <summary>The furthest off the wind a tack is worth making from.</summary>
        private const float WidestTack = 82.5f;
        /// <summary>Clearance below which water gets dear.</summary>
        private const float Comfort = 12f;
        /// <summary>The way she should still have on reaching the berth.</summary>
        private const float ArriveWay = 0.8f;
        private const float Unreachable = 9f;

        private readonly DockingHarbour _harbour;
        private readonly DockingShip _ship;
        private readonly DockingWind _wind;
        /// <summary>The most way she can have when sail is struck.</summary>
        private readonly float _mostWay;
        private readonly float[] _offWind = new float[Headings], _speed = new float[Headings];
        /// <summary>The closest headings she can hold either side of the wind: a tack runs between them. -1: none.</summary>
        private readonly int _tackLeft = -1, _tackRight = -1;
        /// <summary>The fastest she can make good in any direction, as half-planes.</summary>
        private List<float[]> _bounds;

        public List<DockingBerth> Berths { get; private set; } = new List<DockingBerth>();
        public DockingRefusal Refusal { get; private set; }
        /// <summary>Why pairs of bollards were turned down, for the log.</summary>
        public string BerthNote { get; private set; }
        public int Expanded { get; private set; }

        /// <summary>How much further than the nearest berth to where the Captain is bound another may lie.</summary>
        public const float MostExtraWalk = 80f;

        /// <summary>
        /// The way from a place to a berth near the goal. Tacks are what fails most, and wearing costs only sea room, so a way
        /// without them is looked for first; she tacks only where the Captain allows it and there is no other way. Null when there
        /// is no way at all: <paramref name="refusal"/> and <paramref name="note"/> say why. With her <paramref name="heading"/>
        /// (compass degrees) a way that starts off near it is preferred.
        /// </summary>
        public static DockingRoute Plan(DockingHarbour harbour, DockingShip ship, DockingWind wind, float fromX, float fromZ,
            float goalX, float goalZ, out DockingRefusal refusal, out string note, float heading = float.NaN)
        {
            DockingPlanner planner = null;
            foreach (bool tack in wind.MayTack ? new[] { false, true } : new[] { false })
            {
                var sailed = wind;
                sailed.MayTack = tack;
                planner = new DockingPlanner(harbour, ship, sailed);
                planner.FindBerths(goalX, goalZ, MostExtraWalk);
                var route = planner.FindRoute(fromX, fromZ, heading);
                if (route == null && planner.Refusal != DockingRefusal.NoBerth) continue;
                refusal = planner.Refusal;
                note = planner.BerthNote;
                return route;
            }
            refusal = planner.Refusal;
            note = planner.BerthNote;
            return null;
        }

        public DockingPlanner(DockingHarbour harbour, DockingShip ship, DockingWind wind)
        {
            _harbour = harbour;
            _ship = ship;
            _wind = wind;
            BetweenTacks = (float)(3 * 2 * Math.PI * 0.9 * ship.TackRadius);
            float left = WidestTack, right = WidestTack;
            for (int h = 0; h < Headings; h++)
            {
                float signed = SignedOffWind(h * StepDegrees);
                _offWind[h] = Math.Abs(signed);
                _speed[h] = ship.PlanningSpeed(_offWind[h], wind.Limit, wind.Speed);
                if (_speed[h] == 0 || !wind.MayTack) continue;
                if (signed > 0 && signed < right) { right = signed; _tackRight = h; }
                if (signed < 0 && -signed < left) { left = -signed; _tackLeft = h; }
            }
            _mostWay = 0.9f * ship.SteadySpeed(Math.Max(60f, wind.Limit), wind.Speed);
        }

        /// <summary>How far this heading lies clockwise of the wind's eye, -180 to 180.</summary>
        private float SignedOffWind(float heading)
        {
            float d = (heading - _wind.From) % 360f;
            if (d <= -180f) d += 360f;
            return d > 180f ? d - 360f : d;
        }

        private static float Sin(float a) => (float)Math.Sin(a);
        private static float Cos(float a) => (float)Math.Cos(a);
        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        // ------------------------------------------------------------------ berths

        /// <summary>
        /// Finds the berths between pairs of bollards, for a Captain bound for x, z. With
        /// <paramref name="extraWalk"/>, only those at most that much further off than the nearest.
        /// </summary>
        public void FindBerths(float goalX, float goalZ, float extraWalk = float.PositiveInfinity)
        {
            Berths = new List<DockingBerth>();
            var bollards = _harbour.Bollards;
            int pairs = 0, noQuay = 0, shallow = 0, taken = 0, noRoom = 0;
            for (int i = 0; i < bollards.Count; i++)
                for (int j = i + 1; j < bollards.Count; j++)
                {
                    float ax = bollards[i][0], az = bollards[i][1], dx = bollards[j][0] - ax, dz = bollards[j][1] - az;
                    float span = Length(dx, dz);
                    if (span < LeastSpan || span > MostSpan) continue;
                    pairs++;
                    float ux = dx / span, uz = dz / span, mx = ax + dx / 2, mz = az + dz / 2;
                    float along = (float)Math.Atan2(ux, uz);
                    for (int side = -1; side <= 1; side += 2)
                    {
                        // The water lies on this side of the line of bollards.
                        float nx = side * uz, nz = -side * ux;
                        if (!QuayBehind(mx, mz, ux, uz, nx, nz, span)) { noQuay++; continue; }
                        float gap = 0f;
                        while (gap <= MostGap && _harbour.HullClearance(mx + nx * (_ship.HalfBeam + gap), mz + nz * (_ship.HalfBeam + gap), along) < 0.3f)
                            gap += 0.5f;
                        if (gap > MostGap) { shallow++; continue; }
                        float x = mx + nx * (_ship.HalfBeam + gap), z = mz + nz * (_ship.HalfBeam + gap);
                        if (Taken(x, z, ux, uz)) { taken++; continue; }
                        float walk = Length(x - goalX, z - goalZ);
                        if (!AddArrivals(x, z, along, nx, nz, gap, span, walk)) noRoom++;
                    }
                }
            if (Berths.Count > 0 && !float.IsInfinity(extraWalk))
            {
                float nearest = Berths.Min(b => b.Walk);
                Berths.RemoveAll(b => b.Walk > nearest + extraWalk);
            }
            Refusal = Berths.Count == 0 ? DockingRefusal.NoBerth : DockingRefusal.None;
            BerthNote = bollards.Count + " bollards, " + pairs + " pairs: no quay " + noQuay + ", too shallow " + shallow + ", taken " + taken
                + ", no room to arrive " + noRoom + "; " + Berths.Select(b => new { b.LieX, b.LieZ }).Distinct().Count() + " berths";
        }

        /// <summary>Quay under the line of bollards, and none out where she would lie.</summary>
        private bool QuayBehind(float mx, float mz, float ux, float uz, float nx, float nz, float span)
        {
            int samples = 0, quay = 0, open = 0;
            float off = _ship.HalfBeam + 3.5f;
            for (float o = -span / 2; o <= span / 2 + 0.01f; o += span / 8)
            {
                samples++;
                for (float e = -1.5f; e <= 1.5f; e += 0.5f)
                    if (_harbour.Survey.TownAt(mx + ux * o + nx * e, mz + uz * o + nz * e) != 0) { quay++; break; }
                if (_harbour.Survey.TownAt(mx + ux * o + nx * off, mz + uz * o + nz * off) == 0) open++;
            }
            return quay >= samples * 0.7f && open == samples;
        }

        private bool Taken(float x, float z, float ux, float uz)
        {
            foreach (var v in _harbour.Vessels)
            {
                float dx = v.X - x, dz = v.Z - z;
                if (Math.Abs(dx * ux + dz * uz) < _ship.Stern + v.HalfLength + EndRoom && Math.Abs(dx * uz - dz * ux) < 15f)
                    return true;
            }
            return false;
        }

        // The ways to come in to a berth: either end first, up to 90° off the quay, the steeper the dearer.
        private bool AddArrivals(float x, float z, float along, float nx, float nz, float gap, float span, float walk)
        {
            bool any = false;
            for (int end = 0; end < 2; end++)
            {
                float lie = end == 0 ? along : along + (float)Math.PI;
                // Turning this way brings the bow to the quay.
                int turn = Cos(lie) * -nx - Sin(lie) * -nz > 0 ? 1 : -1;
                for (int h = 0; h < Headings; h++)
                {
                    float d = turn * (h * Step - lie);
                    d = (float)Math.Atan2(Math.Sin(d), Math.Cos(d));
                    float degrees = d / Rad;
                    if (degrees < -7.6f || degrees > 90.1f) continue;
                    float off = Math.Max(ArriveGap - gap, 0.5f) + 8 * Math.Max(0, Sin(d));
                    float centre = _ship.HalfBeam * (Cos(d) - 1) + (d > 0 ? _ship.Bow * Sin(d) : -_ship.Stern * Sin(d)) + off;
                    float penalty = degrees <= 7.6f ? 0
                        : degrees <= 30 ? 60 + (degrees - 15) * 4
                        : degrees <= 45 ? 120 + (degrees - 30) * 5.3f
                        : 200 + (degrees - 45) * 18;
                    for (int back = -10; back <= 20; back += 10)
                    {
                        if (degrees <= 7.6f && back != 0) continue;
                        float ax = x + nx * centre - Sin(lie) * back, az = z + nz * centre - Cos(lie) * back;
                        if (!SwingsIn(ax, az, h * Step, x, z, -d * turn)) continue;
                        any = true;
                        Berths.Add(new DockingBerth
                        {
                            LieX = x, LieZ = z, LieHeading = lie / Rad,
                            ArriveX = ax, ArriveZ = az, ArriveHeading = h * StepDegrees, Grid = h,
                            Starboard = (x - ax) * Cos(lie) - (z - az) * Sin(lie) > 0,
                            Angle = (int)Math.Round(degrees), Span = span, Walk = walk,
                            Penalty = penalty + gap * 10 + (span < 15 ? (15 - span) * 4 : 0) + Math.Max(0, back) * BehindCost,
                        });
                    }
                }
            }
            return any;
        }

        /// <summary>The lines can bring her from arriving to lying alongside without touching.</summary>
        private bool SwingsIn(float ax, float az, float heading, float x, float z, float turn)
        {
            for (int e = 0; e <= 8; e++)
            {
                float f = e / 8f;
                if (_harbour.HullClearance(ax + (x - ax) * f, az + (z - az) * f, heading + turn * f) < 0.3f) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ the search

        /// <summary>A place and heading from which the berth can be reached.</summary>
        private struct Node
        {
            public float X, Z, Cost;
            /// <summary>Metres to sail before another tack is allowed.</summary>
            public float Wait;
            /// <summary>The speed she needs here to coast the rest of the way.</summary>
            public float Need;
            /// <summary>The node after this one on the way in; -1 at a berth.</summary>
            public int Next;
            /// <summary>Her heading here, and how many steps she turns from here to the next node.</summary>
            public sbyte Heading, Turn;
            /// <summary>She is there: the route starts with this node.</summary>
            public bool Start;
        }

        private struct Reached
        {
            public float Cost, Wait, Need;
        }

        private readonly List<Node> _nodes = new List<Node>(1 << 16);
        private readonly NodeQueue _queue = new NodeQueue();
        private readonly Dictionary<long, Reached> _reached = new Dictionary<long, Reached>(1 << 16);
        private float _fromX, _fromZ, _midX, _midZ, _reach;

        /// <summary>The best way from x, z to any of the berths; null when there is none (<see cref="Refusal"/>).</summary>
        public DockingRoute FindRoute(float fromX, float fromZ, float fromHeading = float.NaN, int mostExpanded = 3000000)
        {
            if (Berths.Count == 0) return null;
            Refusal = DockingRefusal.None;
            BoundSpeeds();
            _nodes.Clear();
            _queue.Clear();
            _reached.Clear();
            _fromX = fromX;
            _fromZ = fromZ;
            Expanded = 0;
            // Standing off further than this gains her nothing; without a bound, a search with no way in would roam the sea.
            _midX = (fromX + Berths[0].ArriveX) / 2;
            _midZ = (fromZ + Berths[0].ArriveZ) / 2;
            _reach = Length(fromX - Berths[0].ArriveX, fromZ - Berths[0].ArriveZ) / 2 + SeaRoom;
            foreach (var b in Berths)
                Add(new Node
                {
                    X = b.ArriveX, Z = b.ArriveZ, Heading = (sbyte)b.Grid, Cost = b.Walk / WalkSpeed + b.Penalty,
                    Wait = FinalRun, Need = ArriveWay, Next = -1,
                });

            while (_queue.TryTake(out int index))
            {
                var n = _nodes[index];
                if (n.Start) return Route(index);
                float clear = _harbour.HullClearance(n.X, n.Z, n.Heading * Step);
                if (Beaten(n, clear)) continue;
                if (++Expanded > mostExpanded) break;
                float distance = Length(n.X - fromX, n.Z - fromZ);
                if (distance < 25f)
                {
                    if (float.IsNaN(fromHeading)) return Route(index);
                    // She could start here, once round on this heading; the search goes on while another start may be better.
                    var start = n;
                    start.Start = true;
                    start.Cost += TurnRound(fromHeading, n.Heading * StepDegrees);
                    _nodes.Add(start);
                    _queue.Add(_nodes.Count - 1, start.Cost);
                }
                bool near = Near(n.X, n.Z);
                TurnInto(n, index, clear, near, -1);
                Straight(n, index, clear, distance, near);
                TurnInto(n, index, clear, near, 1);
                if (n.Wait <= 0 && _tackLeft >= 0 && _tackRight >= 0)
                {
                    if (n.Heading == _tackRight) Tack(n, index, clear, 1);
                    else if (n.Heading == _tackLeft) Tack(n, index, clear, -1);
                }
            }
            Refusal = DockingRefusal.NoRoute;
            return null;
        }

        /// <summary>
        /// What turning from her heading onto the route's first costs, in seconds: nothing for the little the helm takes up, and
        /// more than a turn on the route, which is kept clear of the shore.
        /// </summary>
        private static float TurnRound(float from, float to)
        {
            float turn = Math.Abs(DockingHelm.Delta(from, to));
            return turn <= 20f ? 0f : turn * 1.5f;
        }

        private void Add(Node n)
        {
            if (Length(n.X - _midX, n.Z - _midZ) > _reach) return;
            _nodes.Add(n);
            _queue.Add(_nodes.Count - 1, n.Cost + LeastTime(n.X - _fromX, n.Z - _fromZ));
        }

        // Places close together on the same heading count as one, coarser in open water.
        private bool Beaten(Node n, float clear)
        {
            int level = clear < 12 ? 0 : clear < 50 ? 1 : 2;
            float cell = level == 0 ? 4 : level == 1 ? 12 : 40;
            long key = ((long)level << 58) | ((long)((int)Math.Floor(n.X / cell) + 8192) << 32)
                | ((long)((int)Math.Floor(n.Z / cell) + 8192) << 8) | (long)(byte)n.Heading;
            if (!_reached.TryGetValue(key, out var r))
            {
                _reached[key] = new Reached { Cost = n.Cost, Wait = n.Wait, Need = n.Need };
                return false;
            }
            // A dearer way is worth keeping only if she may tack sooner from it or needs less speed.
            if ((n.Wait >= r.Wait - BetweenTacks * 0.08f || n.Cost > r.Cost + 200f) && (level == 2 || n.Need >= r.Need * 0.85f))
                return true;
            r.Wait = Math.Min(r.Wait, n.Wait);
            r.Need = Math.Min(r.Need, n.Need);
            _reached[key] = r;
            return false;
        }

        private void Straight(Node n, int index, float clear, float distance, bool near)
        {
            float heading = n.Heading * Step, sin = Sin(heading), cos = Cos(heading), sails = _speed[n.Heading];
            float length = Math.Max(8f, Math.Min(90f, clear * 0.7f));
            if (distance > 25) length = Math.Min(length, Math.Max(20, distance));
            float px = n.X - sin * length, pz = n.Z - cos * length;
            near = near && Near(px, pz);
            if (sails == 0 && !near) return;
            float speed = !near ? sails : sails == 0 ? 1f : Math.Min(NearSpeed, sails);
            float least = clear;
            for (float q = 4; q < length + 3.9f; q += Math.Max(4, least * 0.5f))
            {
                float u = Math.Min(q, length), c = _harbour.HullClearance(n.X - sin * u, n.Z - cos * u, heading);
                if (c < Margin) return;
                least = Math.Min(least, c);
            }
            if (_harbour.HullClearance(px, pz, heading) < Margin) return;
            float need = Coast(n.Need, length, 0, _offWind[n.Heading]);
            if (sails == 0 && need > _mostWay) return;
            Add(new Node
            {
                X = px, Z = pz, Heading = n.Heading, Cost = n.Cost + length / speed * Dearness(least),
                Wait = Math.Max(0, n.Wait - length), Need = need, Next = index,
            });
        }

        private void TurnInto(Node n, int index, float clear, bool near, int turn)
        {
            int before = (n.Heading - turn + Headings) % Headings;
            float s0 = _speed[n.Heading], s1 = _speed[before];
            float middle = (n.Heading - turn * 0.5f) * Step, chord = 2 * _ship.TurnRadius * Sin(Step / 2), arc = _ship.TurnRadius * Step;
            float px = n.X - Sin(middle) * chord, pz = n.Z - Cos(middle) * chord;
            near = near && Near(px, pz);
            bool coasting = s0 == 0 || s1 == 0;
            if (coasting && !near || !_wind.MayTack && ThroughTheWind(before, n.Heading)) return;
            float speed = coasting ? 1f : near ? Math.Min(NearSpeed, (s0 + s1) / 2) : (s0 + s1) / 2;
            float least = Math.Min(_harbour.HullClearance(px, pz, before * Step), _harbour.HullClearance((px + n.X) / 2, (pz + n.Z) / 2, middle));
            if (least < Margin) return;
            float need = Coast(n.Need, arc, StepDegrees, SignedOffWind((n.Heading - turn * 0.5f) * StepDegrees));
            if (coasting && need > _mostWay) return;
            Add(new Node
            {
                X = px, Z = pz, Heading = (sbyte)before, Turn = (sbyte)turn,
                Cost = n.Cost + arc / speed * (Dearness(Math.Min(least, clear)) + 0.15f),
                Wait = Math.Max(0, n.Wait - arc), Need = need, Next = index,
            });
        }

        /// <summary>Turning between these neighbouring headings, her bow meets or crosses the wind.</summary>
        private bool ThroughTheWind(int a, int b) => _offWind[a] + _offWind[b] < StepDegrees + 0.5f;

        private void Tack(Node n, int index, float clear, int direction)
        {
            int steps = (_tackRight - _tackLeft + Headings) % Headings;
            float chord = 2 * _ship.TackRadius * Sin(Step / 2), x = n.X, z = n.Z, least = clear;
            for (int q = 0; q < steps; q++)
            {
                float middle = (n.Heading - direction * (q + 0.5f)) * Step;
                x -= Sin(middle) * chord;
                z -= Cos(middle) * chord;
                float c = _harbour.HullClearance(x, z, (n.Heading - direction * (q + 1)) * Step);
                if (c < Margin) return;
                least = Math.Min(least, c);
            }
            Add(new Node
            {
                X = x, Z = z, Heading = (sbyte)(((n.Heading - direction * steps) % Headings + Headings) % Headings), Turn = (sbyte)(direction * steps),
                Cost = n.Cost + steps * _ship.TackRadius * Step / _ship.TackSpeed * Dearness(least) + TackCost,
                Wait = BetweenTacks, Need = Unreachable, Next = index,
            });
        }

        /// <summary>The speed she needs at the start of a stretch to have <paramref name="need"/> at its end, sails struck.</summary>
        private float Coast(float need, float length, float turn, float offWind)
        {
            int parts = Math.Max(1, (int)Math.Ceiling(length / 5));
            float d = length / parts;
            for (int i = 0; i < parts && need < Unreachable; i++)
            {
                float k = _ship.Drag + _ship.TurnDrag * turn / length + _ship.WindDrag * _wind.Speed * _wind.Speed / 64 * Cos(offWind * Rad) / (need * need);
                need = Math.Max(0.5f, need * (float)Math.Exp(k * d));
            }
            return Math.Min(need, Unreachable);
        }

        private static float Dearness(float clear) => clear < Comfort ? 1 + (Comfort - clear) * (Comfort - clear) / Comfort : 1;

        private bool Near(float x, float z)
        {
            foreach (var b in Berths)
            {
                float dx = x - b.ArriveX, dz = z - b.ArriveZ;
                if (dx * dx + dz * dz <= NearBerth * NearBerth) return true;
            }
            return false;
        }

        // ---- the least time to anywhere: no mix of headings beats the hull of what she makes on each

        private void BoundSpeeds()
        {
            var made = new List<float[]>();
            for (int h = 0; h < Headings; h++)
                if (_speed[h] > 0) made.Add(new[] { Sin(h * Step) * _speed[h], Cos(h * Step) * _speed[h] });
            _bounds = new List<float[]>();
            foreach (var a in made)
                foreach (var b in made)
                {
                    if (ReferenceEquals(a, b)) continue;
                    float nx = b[1] - a[1], nz = a[0] - b[0], c = nx * a[0] + nz * a[1];
                    if (c > 1e-4f && made.All(q => nx * q[0] + nz * q[1] <= c + 1e-3f))
                        _bounds.Add(new[] { nx / c, nz / c });
                }
        }

        private float LeastTime(float dx, float dz)
        {
            float most = 0;
            foreach (var b in _bounds) most = Math.Max(most, b[0] * dx + b[1] * dz);
            return most;
        }

        // ------------------------------------------------------------------ the route

        private DockingRoute Route(int start)
        {
            int last = start;
            while (_nodes[last].Next >= 0) last = _nodes[last].Next;
            var r = new DockingRoute { Berth = Berths[last], Wind = _wind, Ship = _ship };
            AddPoint(r, _nodes[start].X, _nodes[start].Z, _nodes[start].Heading * Step, false);
            for (int i = start; _nodes[i].Next >= 0; i = _nodes[i].Next)
            {
                var a = _nodes[i];
                if (a.Turn == 0)
                {
                    var b = _nodes[a.Next];
                    AddPoint(r, b.X, b.Z, b.Heading * Step, false);
                    continue;
                }
                // Every step of a turn gets its middle and its end; more than one step is a tack, marked on the middles.
                int steps = Math.Abs((int)a.Turn), direction = Math.Sign(a.Turn);
                bool tack = steps > 1;
                if (tack) r.Tacks++;
                float radius = tack ? _ship.TackRadius : _ship.TurnRadius, half = 2 * radius * Sin(Step / 4), whole = 2 * radius * Sin(Step / 2);
                float x = a.X, z = a.Z;
                for (int q = 0; q < steps; q++)
                {
                    float quarter = (a.Heading + direction * (q + 0.25f)) * Step, middle = (a.Heading + direction * (q + 0.5f)) * Step;
                    AddPoint(r, x + Sin(quarter) * half, z + Cos(quarter) * half, middle, tack);
                    x += Sin(middle) * whole;
                    z += Cos(middle) * whole;
                    AddPoint(r, x, z, (a.Heading + direction * (q + 1)) * Step, false);
                }
            }
            r.LeastClearance = r.Points.Min(p => _harbour.HullClearance(p.X, p.Z, p.Heading * Rad));
            return r;
        }

        private static void AddPoint(DockingRoute r, float x, float z, float heading, bool tack)
        {
            if (r.Points.Count > 0)
            {
                var p = r.Points[r.Points.Count - 1];
                r.Length += Length(x - p.X, z - p.Z);
            }
            r.Points.Add(new RoutePoint { X = x, Z = z, Heading = heading / Rad, Tack = tack });
        }

        /// <summary>A smallest-first queue. Four children to a node: more is added to it than taken.</summary>
        private sealed class NodeQueue
        {
            private struct Entry
            {
                public int Index;
                public float Order;
            }

            private Entry[] _items = new Entry[1 << 12];
            private int _count;

            public void Clear() => _count = 0;

            public void Add(int index, float order)
            {
                if (_count == _items.Length) Array.Resize(ref _items, _count * 2);
                int at = _count++;
                while (at > 0)
                {
                    int parent = (at - 1) >> 2;
                    if (order >= _items[parent].Order) break;
                    _items[at] = _items[parent];
                    at = parent;
                }
                _items[at] = new Entry { Index = index, Order = order };
            }

            public bool TryTake(out int index)
            {
                index = -1;
                if (_count == 0) return false;
                index = _items[0].Index;
                var last = _items[--_count];
                int at = 0;
                while (true)
                {
                    int first = (at << 2) + 1;
                    if (first >= _count) break;
                    int least = first, end = Math.Min(first + 4, _count);
                    for (int c = first + 1; c < end; c++)
                        if (_items[c].Order < _items[least].Order) least = c;
                    if (last.Order <= _items[least].Order) break;
                    _items[at] = _items[least];
                    at = least;
                }
                if (_count > 0) _items[at] = last;
                return true;
            }
        }
    }
}
