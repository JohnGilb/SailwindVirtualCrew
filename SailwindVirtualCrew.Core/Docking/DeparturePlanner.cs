using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// Where she may begin, with the lines off and sail set: dead in the water as she lay or where a shove leaves her, or on her
    /// way already when a way out is planned anew. Metres from the island, heading in compass degrees.
    /// </summary>
    public struct DepartureStart
    {
        public float X, Z, Heading;
        /// <summary>What it costs to begin here rather than elsewhere, in seconds.</summary>
        public float Cost;
        /// <summary>Her way on ahead and to starboard (m/s), and how fast she turns to starboard (degrees a second).</summary>
        public float Ahead, Aside, Turning;
        /// <summary>The shove that brings her here: degrees she is swung (to starboard), and metres off (0: none).</summary>
        public float Swing, Off;

        /// <summary>This one moved bodily sideways, as Shove Off does: positive to starboard.</summary>
        public DepartureStart Shoved(float toStarboard, float cost = 0f)
        {
            double a = Heading * Math.PI / 180;
            return new DepartureStart { X = X + (float)Math.Cos(a) * toStarboard, Z = Z - (float)Math.Sin(a) * toStarboard, Heading = Heading, Cost = Cost + cost };
        }
    }

    /// <summary>An order to the helm while she gathers way: the heading to steer from this many seconds after the start.</summary>
    public struct DepartureOrder
    {
        public float At, Heading;
    }

    /// <summary>The way out: helm orders from a standing start, then the route's points to open water.</summary>
    public sealed class DepartureRoute
    {
        public DepartureStart Start;
        /// <summary>
        /// What to steer until she has steerage way, by the clock. The points of that stretch are where the model says this takes
        /// her, not a line to be steered along: she hardly answers yet.
        /// </summary>
        public List<DepartureOrder> Opening = new List<DepartureOrder>();
        /// <summary>From the start to open water.</summary>
        public List<RoutePoint> Points = new List<RoutePoint>();
        /// <summary>How many of the points belong to the opening, and how long it lasts.</summary>
        public int OpeningPoints;
        public float OpeningSeconds;
        public float Length, LeastClearance;
        public int Tacks;
        /// <summary>Seconds, with what its dangers count for.</summary>
        public float Cost;
        public DockingWind Wind;
        public DockingShip Ship;
        public DockingHarbour Harbour;
    }

    /// <summary>Why there is no way out; the later, the further the search got.</summary>
    public enum DepartureRefusal
    {
        None,
        /// <summary>She has no room or no water where she would start.</summary>
        NoRoom,
        /// <summary>She points too close to the wind to make sail.</summary>
        HeadToWind,
        /// <summary>She would touch something before she has steerage way.</summary>
        NoOpening,
        /// <summary>She can get moving, but there is no way to open water she can sail in this wind under the Captain's policies.</summary>
        NoRoute,
    }

    /// <summary>
    /// Finds the way from a quay to open water: the reverse of <see cref="DockingPlanner"/>, but searched forward, as everything
    /// hangs on how she gets going. She starts dead in the water, where the rudder bites little and the wind sets her aside, so
    /// turns drawn for a ship with way on don't hold. That first stretch is sailed in the <see cref="ShipModel"/> instead,
    /// helm over at once, later, or not at all, and whatever keeps clear is a beginning for the search. Pure arithmetic: safe on
    /// a worker thread, one search at a time.
    /// </summary>
    public sealed class DeparturePlanner
    {
        private const int Headings = 24;
        private const float StepDegrees = 15f, Rad = (float)(Math.PI / 180), Step = StepDegrees * Rad;

        // ---- getting under way
        private const float Dt = 0.1f;
        /// <summary>With this much way, and on the heading ordered within so many degrees, she can follow a route.</summary>
        public const float Steerage = 1.2f;
        private const float OnHeading = 6f;
        /// <summary>The longest it may take, and how often the order may change meanwhile.</summary>
        private const float LongestOpening = 90f, OrderEvery = 3f;
        /// <summary>Kept clear of everything meanwhile. A ship that starts with less may not come nearer than she was.</summary>
        private const float OpeningMargin = 0.5f;
        /// <summary>Sails still draw a little closer to the wind than she can be sailed; she may fall off from there.</summary>
        private const float StillDraws = 8f;
        private const float Astern = -0.3f;
        /// <summary>
        /// She may answer her helm worse than the model says (against the game it was up to an eighth out), so an opening must
        /// also keep a ship with this share of her rudder clear. Beside a quay there is no room to make it good later.
        /// </summary>
        private const float SluggishRudder = 0.8f;

        // ---- the route
        /// <summary>Kept clear of everything, and by the quay she leaves: the helm cuts corners by some metres.</summary>
        private const float Margin = 5f, QuayMargin = 2.5f, ByTheQuay = 60f;
        /// <summary>Where that leaves no way out, as in a slip hardly wider than she needs.</summary>
        private const float TightQuayMargin = 1f;
        /// <summary>
        /// The last resort: while she gathers way she may rub along the quay, so far into what is charted, as long as she is slower
        /// than this. The game hurts no hull that meets something at under 3 m/s, and never one that slides along it
        /// (BoatImpactSounds.Impact). Once she steers she keeps off again.
        /// </summary>
        private const float Rub = -0.75f, RubbingSpeed = 2f, RubbedQuayMargin = 0.5f;
        /// <summary>Nothing within this distance: open water.</summary>
        public const float OpenWater = 150f;
        private const float SeaRoom = 2500f, TackCost = 20f, WidestTack = 82.5f;
        /// <summary>No tack before she has sailed this far.</summary>
        private const float FirstRun = 130f;
        /// <summary>A turn as tight as she can make it costs this much more.</summary>
        private const float TightCost = 1.3f;
        private const float MostSpeed = 3.9f;
        /// <summary>What an exit with land between it and the destination costs, in seconds; how far off the way on may pass, and how far it is looked along.</summary>
        private const float WrongSide = 900f, PassOff = 50f, LookOut = 3000f;
        private const float DearerForSpare = 1.2f, SlowerForSpare = 120f;

        private readonly DockingHarbour _harbour;
        private readonly DockingShip _ship;
        private readonly ShipModel _model, _sluggish;
        private readonly DockingWind _wind;
        private readonly float _first, _betweenTacks, _bearing, _quayMargin;
        private readonly bool _rub;
        private readonly float[] _offWind = new float[Headings], _speed = new float[Headings];
        private readonly int _tackLeft = -1, _tackRight = -1;

        private struct Node
        {
            /// <summary><see cref="Run"/>: metres sailed to here.</summary>
            public float X, Z, Cost, Run;
            /// <summary>Metres to sail before another tack is allowed.</summary>
            public float Wait;
            /// <summary>How far she may have been set to leeward of here.</summary>
            public float Set;
            /// <summary>The node before this one; -1 at the end of the opening it begins from.</summary>
            public int From, Opening;
            /// <summary>Her heading here, the steps turned to get here, and on what radius.</summary>
            public int Heading, Turn;
            public float Radius;
            /// <summary>Open water: the end of a route.</summary>
            public bool Out;
        }

        /// <summary>A way of getting under way that keeps clear, and where it leaves her.</summary>
        private sealed class Way
        {
            public DepartureStart Start;
            public List<DepartureOrder> Orders;
            public float X, Z, Seconds, Cost, Length;
            public int Heading;
        }

        /// <summary>The ship as modelled, and the one that answers worse, under the same orders.</summary>
        private struct Pair
        {
            public ShipModel.State Ship, Sluggish;
        }

        private struct Reached
        {
            public float Cost, Wait, Set;
        }

        private readonly List<Way> _ways = new List<Way>();
        private readonly List<Node> _nodes = new List<Node>(1 << 14);
        private readonly NodeQueue _queue = new NodeQueue();
        private readonly Dictionary<long, Reached> _reached = new Dictionary<long, Reached>(1 << 14);
        private float _farthest, _fromX, _fromZ;

        public DepartureRefusal Refusal { get; private set; }
        public int Expanded { get; private set; }
        /// <summary>How many ways of getting under way were found.</summary>
        public int Openings => _ways.Count;

        /// <summary>
        /// The best way out from any of the starts. With a <paramref name="bearing"/> to the destination (compass degrees) she comes
        /// out on that side if it pays. As when docking, tacks are the last resort, and a way that nowhere points as close as
        /// she can is worth a little more time. <paramref name="model"/> must have the sails she will set, not those set now.
        /// With <paramref name="mayRub"/> she may touch the quay, slowly, when there is no way out that keeps clear.
        /// </summary>
        public static DepartureRoute Plan(DockingHarbour harbour, DockingShip ship, ShipModel model, DockingWind wind,
            IReadOnlyList<DepartureStart> starts, out DepartureRefusal refusal, float bearing = float.NaN, bool mayRub = false)
        {
            bool tight = false;
            var route = Find(false, 0f, float.PositiveInfinity, out refusal);
            if (route == null && (refusal == DepartureRefusal.NoRoute || mayRub))
            {
                tight = true;
                route = Find(false, 0f, float.PositiveInfinity, out refusal);
            }
            // Turned through the wind by the help, tacking is no risk to her: the quicker way, with tacks or without.
            if (wind.Assisted && wind.MayTack && (route != null || refusal == DepartureRefusal.NoRoute))
            {
                var tacked = Find(true, 0f, route?.Cost ?? float.PositiveInfinity, out var tackRefusal);
                if (tacked != null && (route == null || tacked.Cost < route.Cost))
                {
                    refusal = tackRefusal;
                    return Find(true, DockingPlanner.Spare, tacked.Cost * DearerForSpare + SlowerForSpare, out _) ?? tacked;
                }
            }
            if (route != null)
                return Find(false, DockingPlanner.Spare, route.Cost * DearerForSpare + SlowerForSpare, out _) ?? route;
            return wind.MayTack && refusal == DepartureRefusal.NoRoute ? Find(true, 0f, float.PositiveInfinity, out refusal) : null;

            DepartureRoute Find(bool tack, float spare, float mostCost, out DepartureRefusal why)
            {
                var sailed = wind;
                sailed.MayTack = tack;
                why = DepartureRefusal.None;
                // Beside a quay the way out mostly runs along it, so the steps are laid from how she lies first.
                var firsts = starts.Select(s => DockingPlanner.StepsFrom(s.Heading))
                    .Concat(new[] { 0f, DockingPlanner.StepsFrom(wind.From + wind.Limit + spare), DockingPlanner.StepsFrom(wind.From - wind.Limit - spare) });
                var tried = new List<float>();
                foreach (float first in firsts)
                {
                    if (tried.Any(t => Math.Min(Math.Abs(t - first), StepDegrees - Math.Abs(t - first)) < 1f)) continue;
                    tried.Add(first);
                    var planner = new DeparturePlanner(harbour, ship, model, sailed, first, spare, bearing, tight, tight && mayRub);
                    var found = planner.FindRoute(starts, mostCost);
                    if (found != null)
                    {
                        why = DepartureRefusal.None;
                        return found;
                    }
                    // The search that got furthest tells best what is wrong.
                    if (planner.Refusal > why) why = planner.Refusal;
                }
                return null;
            }
        }

        /// <param name="first">The first of the headings searched, 0 to 15°; the others follow in steps of 15°.</param>
        /// <param name="spare">Degrees kept off the closest she may point.</param>
        /// <param name="tight">She may pass nearer to things while she is still by the quay.</param>
        /// <param name="rub">She may even touch them while she gathers way.</param>
        public DeparturePlanner(DockingHarbour harbour, DockingShip ship, ShipModel model, DockingWind wind, float first = 0f, float spare = 0f, float bearing = float.NaN, bool tight = false, bool rub = false)
        {
            _rub = rub;
            _quayMargin = rub ? RubbedQuayMargin : tight ? TightQuayMargin : QuayMargin;
            _harbour = harbour;
            _ship = ship;
            _model = model;
            _sluggish = model.WithRudder(SluggishRudder);
            _wind = wind;
            _first = first;
            _bearing = bearing;
            _betweenTacks = (float)(3 * 2 * Math.PI * 0.9 * ship.TackRadius);
            float left = WidestTack, right = WidestTack;
            for (int h = 0; h < Headings; h++)
            {
                float signed = DockingHelm.Delta(wind.From, Degrees(h));
                _offWind[h] = Math.Abs(signed);
                _speed[h] = ship.PlanningSpeed(_offWind[h], wind.Limit + spare, wind.Speed, wind.CaptainsLimit);
                if (_speed[h] == 0 || !wind.MayTack) continue;
                if (signed > 0 && signed < right) { right = signed; _tackRight = h; }
                if (signed < 0 && -signed < left) { left = -signed; _tackLeft = h; }
            }
        }

        private float Degrees(float steps) => _first + steps * StepDegrees;
        private static float Sin(float a) => (float)Math.Sin(a);
        private static float Cos(float a) => (float)Math.Cos(a);
        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        // ------------------------------------------------------------------ getting under way

        /// <summary>
        /// Sails her off from each start on every heading worth steering, and from every few seconds of that onto every other:
        /// hard over at once, after some way along the quay, or away from it first and then back.
        /// </summary>
        private void FindOpenings(IReadOnlyList<DepartureStart> starts)
        {
            _ways.Clear();
            Refusal = DepartureRefusal.NoRoom;
            foreach (var start in starts)
            {
                float clear = _harbour.HullClearance(start.X, start.Z, start.Heading * Rad);
                if (clear <= (_rub ? Rub : 0f)) continue;
                if (TooClose(start.Heading))
                {
                    if (Refusal < DepartureRefusal.HeadToWind) Refusal = DepartureRefusal.HeadToWind;
                    continue;
                }
                Refusal = DepartureRefusal.NoOpening;
                float margin = _rub ? Rub : Math.Min(OpeningMargin, clear);
                var lying = new Pair { Ship = Lying(start), Sluggish = Lying(start) };
                // With way on already she answers her helm: one heading, steered at once. Changing the order partway exists to
                // work a ship off the quay from rest; under way it only made S-bends ("steer 125 for 18 s, then 290") that the
                // pilot never finished before the next plan, so she weaved (Fort Aestrin, 2026-12-20).
                bool answers = start.Ahead >= Steerage;
                for (int a = 0; a < Headings; a++)
                {
                    if (_speed[a] == 0f) continue;
                    var turns = new List<Pair>();
                    GetUnderWay(start, lying, a, -1, 0, margin, answers ? null : turns);
                    for (int i = 1; i < turns.Count; i++)
                        for (int b = 0; b < Headings; b++)
                            if (b != a && _speed[b] > 0f)
                                GetUnderWay(start, turns[i], b, a, i * StepsAnOrder, margin, null);
                }
            }
        }

        private static readonly int StepsAnOrder = (int)Math.Round(OrderEvery / Dt), MostSteps = (int)Math.Round(LongestOpening / Dt);

        /// <summary>
        /// Steers for a heading from a state until she has steerage way on it, and keeps that as an opening. Fails when she comes too
        /// near anything, gathers sternway or meets the wind. With <paramref name="every"/>, notes her state whenever the order may change.
        /// </summary>
        private void GetUnderWay(DepartureStart start, Pair s, int heading, int before, int since, float margin, List<Pair> every)
        {
            float order = Degrees(heading), least = float.PositiveInfinity;
            Way way = null;
            for (int i = since; i < MostSteps; i++)
            {
                if (every != null && way == null && i % StepsAnOrder == 0) every.Add(s);
                if (i % 5 == 0)
                {
                    if (!GoesWell(s.Sluggish, _rub ? Rub : 0f, out _, out _, out _)) return;
                    if (way == null)
                    {
                        if (!GoesWell(s.Ship, margin, out float x, out float z, out float clear)) return;
                        least = Math.Min(least, clear);
                        if (UnderWay(s.Ship, order))
                        {
                            var orders = new List<DepartureOrder>();
                            if (before >= 0) orders.Add(new DepartureOrder { At = 0f, Heading = Degrees(before) });
                            orders.Add(new DepartureOrder { At = since * Dt, Heading = order });
                            way = new Way
                            {
                                Start = start, Orders = orders, X = x, Z = z, Heading = heading, Seconds = i * Dt, Length = s.Ship.Run,
                                Cost = start.Cost + i * Dt * DockingPlanner.Dearness(least),
                            };
                        }
                    }
                    // It counts once the sluggish ship has come round too.
                    if (way != null && UnderWay(s.Sluggish, order))
                    {
                        _ways.Add(way);
                        return;
                    }
                }
                if (way == null) Sail(_model, ref s.Ship, order);
                Sail(_sluggish, ref s.Sluggish, order);
            }
        }

        private void Sail(ShipModel model, ref ShipModel.State s, float order)
        {
            model.Pilot(ref s, order, Dt);
            // As her sheets hold the sails at first: the crew trims for the new heading only after some seconds.
            model.Step(ref s, Dt, _wind.From, _wind.Speed, model.SailsAt(s.Seconds));
        }

        private static bool UnderWay(in ShipModel.State s, float order) =>
            s.Ahead >= Steerage && Math.Abs(DockingHelm.Delta(s.Heading, order)) <= OnHeading;

        /// <summary>She keeps this clear, gathers no sternway and stays off the wind.</summary>
        private bool GoesWell(in ShipModel.State s, float margin, out float x, out float z, out float clear)
        {
            Place(s, out x, out z);
            clear = _harbour.HullClearance(x, z, s.Heading * Rad);
            return clear >= (s.Ahead > RubbingSpeed ? Math.Max(0f, margin) : margin) && s.Ahead >= Astern && !TooClose(s.Heading);
        }

        /// <summary>The wind's eye is no place to be without way on. Where the Captain says she sails closer than her figures do, she does.</summary>
        private bool TooClose(float heading) => Math.Abs(DockingHelm.Delta(_wind.From, heading))
            < (_wind.CaptainsLimit ? Math.Min(_ship.CloseHauled, _wind.Limit) : _ship.CloseHauled) - StillDraws;

        // The model goes by her centre of mass, the harbour by her own position, which is this far ahead of it.
        private ShipModel.State Lying(DepartureStart start) => new ShipModel.State
        {
            Heading = start.Heading,
            X = start.X - Sin(start.Heading * Rad) * _model.SideDragAhead,
            Z = start.Z - Cos(start.Heading * Rad) * _model.SideDragAhead,
            Ahead = start.Ahead,
            Aside = start.Aside,
            Turning = start.Turning * Rad,
        };

        private void Place(in ShipModel.State s, out float x, out float z)
        {
            x = s.X + Sin(s.Heading * Rad) * _model.SideDragAhead;
            z = s.Z + Cos(s.Heading * Rad) * _model.SideDragAhead;
        }

        /// <summary>The opening sailed once more, for its track.</summary>
        private List<RoutePoint> Track(Way w)
        {
            var points = new List<RoutePoint>();
            var s = Lying(w.Start);
            int steps = (int)Math.Round(w.Seconds / Dt);
            for (int i = 0, o = 0; i <= steps; i++)
            {
                if (i % 20 == 0 || i == steps)
                {
                    Place(s, out float x, out float z);
                    points.Add(new RoutePoint { X = x, Z = z, Heading = s.Heading });
                }
                while (o + 1 < w.Orders.Count && i >= (int)Math.Round(w.Orders[o + 1].At / Dt)) o++;
                Sail(_model, ref s, w.Orders[o].Heading);
            }
            return points;
        }

        // ------------------------------------------------------------------ the search

        /// <summary>The best way out from any of the starts; null when there is none (<see cref="Refusal"/>).</summary>
        public DepartureRoute FindRoute(IReadOnlyList<DepartureStart> starts, float mostCost = float.PositiveInfinity, int mostExpanded = 2000000)
        {
            _nodes.Clear();
            _queue.Clear();
            _reached.Clear();
            Expanded = 0;
            FindOpenings(starts);
            if (_ways.Count == 0) return null;
            Refusal = DepartureRefusal.NoRoute;
            _fromX = _ways[0].Start.X;
            _fromZ = _ways[0].Start.Z;
            _farthest = Along(_fromX, _fromZ) + SeaRoom;
            for (int i = 0; i < _ways.Count; i++)
                Add(new Node { X = _ways[i].X, Z = _ways[i].Z, Heading = _ways[i].Heading, Cost = _ways[i].Cost, Run = _ways[i].Length, Wait = FirstRun, From = -1, Opening = i });

            while (_queue.TryTake(out int index))
            {
                var n = _nodes[index];
                if (n.Cost > mostCost) continue;
                if (n.Out)
                {
                    Refusal = DepartureRefusal.None;
                    return Route(index);
                }
                float clear = _harbour.HullClearance(n.X, n.Z, Degrees(n.Heading) * Rad);
                if (Beaten(n, clear)) continue;
                if (++Expanded > mostExpanded) return null;
                if (_harbour.Clearance(n.X, n.Z) >= OpenWater)
                {
                    bool wayOn = WayOn(n.X, n.Z);
                    var end = n;
                    end.Out = true;
                    end.From = index;
                    if (!wayOn) end.Cost += WrongSide;
                    Add(end);
                    if (wayOn) continue;
                }
                Straight(n, index, clear);
                for (int turn = -1; turn <= 1; turn += 2)
                {
                    TurnTo(n, index, clear, turn, _ship.TurnRadius, 1f);
                    TurnTo(n, index, clear, turn, _ship.TurnRadius * DockingPlanner.TightTurn, TightCost);
                }
                if (n.Wait > 0f || _tackLeft < 0 || _tackRight < 0) continue;
                if (n.Heading == _tackRight) Tack(n, index, clear, -1);
                else if (n.Heading == _tackLeft) Tack(n, index, clear, 1);
            }
            return null;
        }

        /// <summary>Nothing lies between here and the destination, as far as the soundings tell.</summary>
        private bool WayOn(float x, float z)
        {
            if (float.IsNaN(_bearing)) return true;
            float sin = Sin(_bearing * Rad), cos = Cos(_bearing * Rad);
            for (float d = 0f; d < LookOut;)
            {
                float clear = _harbour.Clearance(x + sin * d, z + cos * d);
                if (clear < PassOff) return false;
                d += Math.Max(10f, clear - PassOff);
            }
            return true;
        }

        private float Along(float x, float z) => float.IsNaN(_bearing) ? 0f : x * Sin(_bearing * Rad) + z * Cos(_bearing * Rad);

        // What is left of the way to the destination is counted as if sailed at her best, so it never misleads the search.
        private void Add(Node n)
        {
            if (Length(n.X - _fromX, n.Z - _fromZ) > SeaRoom) return;
            _nodes.Add(n);
            float left = float.IsNaN(_bearing) ? 0f : (_farthest - Along(n.X, n.Z)) / MostSpeed;
            _queue.Add(_nodes.Count - 1, n.Cost + left);
        }

        // Places close together on the same heading count as one, coarser in open water.
        private bool Beaten(Node n, float clear)
        {
            int level = clear < 12 ? 0 : clear < 50 ? 1 : 2;
            float cell = level == 0 ? 3 : level == 1 ? 12 : 40;
            long key = ((long)level << 58) | ((long)((int)Math.Floor(n.X / cell) + 8192) << 32)
                | ((long)((int)Math.Floor(n.Z / cell) + 8192) << 8) | (long)(byte)n.Heading;
            if (!_reached.TryGetValue(key, out var r))
            {
                _reached[key] = new Reached { Cost = n.Cost, Wait = n.Wait, Set = n.Set };
                return false;
            }
            // A dearer way is worth keeping only if she may tack sooner from it or has been set less to leeward.
            if (n.Cost > r.Cost + 200f || n.Set >= r.Set - 15f && (!_wind.MayTack || n.Wait >= r.Wait - _betweenTacks * 0.08f)) return true;
            r.Wait = Math.Min(r.Wait, n.Wait);
            r.Set = Math.Min(r.Set, n.Set);
            _reached[key] = r;
            return false;
        }

        private float MarginAt(float run) => run < ByTheQuay ? _quayMargin : Margin;

        private void Straight(Node n, int index, float clear)
        {
            float heading = Degrees(n.Heading) * Rad, sin = Sin(heading), cos = Cos(heading), least = clear;
            float length = Math.Max(6f, Math.Min(90f, clear * 0.7f)), margin = MarginAt(n.Run);
            for (float q = 3f; q < length + 2.9f; q += Math.Max(3f, least * 0.5f))
            {
                float u = Math.Min(q, length), c = _harbour.HullClearance(n.X + sin * u, n.Z + cos * u, heading);
                if (c < margin) return;
                least = Math.Min(least, c);
            }
            if (_harbour.HullClearance(n.X + sin * length, n.Z + cos * length, heading) < margin) return;
            Go(n, index, n.X + sin * length, n.Z + cos * length, n.Heading, 0, 0f, length, least, 1f, 0f);
        }

        private void TurnTo(Node n, int index, float clear, int turn, float radius, float dearer)
        {
            int to = (n.Heading + turn + Headings) % Headings;
            // Never through the wind but in a tack.
            if (_speed[to] == 0f || _offWind[n.Heading] + _offWind[to] < StepDegrees + 0.5f) return;
            float least = clear, margin = MarginAt(n.Run), x = n.X, z = n.Z;
            for (int part = 1; part <= 3; part++)
            {
                float share = part / 3f, chord = 2 * radius * Sin(Step * share / 2), along = Degrees(n.Heading + turn * share / 2) * Rad;
                x = n.X + Sin(along) * chord;
                z = n.Z + Cos(along) * chord;
                float c = _harbour.HullClearance(x, z, Degrees(n.Heading + turn * share) * Rad);
                if (c < margin) return;
                least = Math.Min(least, c);
            }
            Go(n, index, x, z, to, turn, radius, radius * Step, least, dearer, 0.15f);
        }

        private void Go(Node n, int index, float x, float z, int heading, int turn, float radius, float length, float least, float dearer, float extra)
        {
            float set = SetAfter(n.Set, x, z, heading, length, out float risk), speed = (_speed[n.Heading] + _speed[heading]) / 2;
            Add(new Node
            {
                X = x, Z = z, Heading = heading, Turn = turn, Radius = radius, From = index, Run = n.Run + length, Set = set,
                Wait = Math.Max(0f, n.Wait - length), Cost = n.Cost + length / speed * dearer * (DockingPlanner.Dearness(least) + extra + risk),
            });
        }

        /// <summary>Close to the wind she may be set to leeward, and can't make it good: it is dear where there is no room for it.</summary>
        private float SetAfter(float set, float x, float z, int heading, float length, out float risk)
        {
            risk = 0f;
            float off = _offWind[heading];
            if (off > 100f) return 0f;
            set = off < _wind.Limit + DockingPlanner.Free ? Math.Min(DockingPlanner.MostLee, set + DockingPlanner.Sag * length)
                : Math.Max(0f, set - DockingPlanner.Regain * length);
            if (set <= 0f) return 0f;
            // Off to the right when the wind comes from the left.
            float course = Degrees(heading) * Rad, side = DockingHelm.Delta(_wind.From, Degrees(heading)) > 0 ? 1f : -1f;
            float dx = side * Cos(course), dz = -side * Sin(course), room = 0f;
            while (room < set)
            {
                float clear = _harbour.HullClearance(x + dx * room, z + dz * room, course) - QuayMargin;
                if (clear <= 0f) break;
                room += Math.Max(3f, clear);
            }
            if (room < set) risk = DockingPlanner.NoLeeCost * Math.Min(1f, (set - room) / DockingPlanner.ShortOfLee);
            return set;
        }

        private void Tack(Node n, int index, float clear, int direction)
        {
            int steps = (_tackRight - _tackLeft + Headings) % Headings;
            float chord = 2 * _ship.TackRadius * Sin(Step / 2), x = n.X, z = n.Z, least = clear;
            for (int q = 0; q < steps; q++)
            {
                float middle = Degrees(n.Heading + direction * (q + 0.5f)) * Rad;
                x += Sin(middle) * chord;
                z += Cos(middle) * chord;
                float c = _harbour.HullClearance(x, z, Degrees(n.Heading + direction * (q + 1)) * Rad);
                if (c < Margin) return;
                least = Math.Min(least, c);
            }
            float length = steps * _ship.TackRadius * Step;
            Add(new Node
            {
                X = x, Z = z, Heading = (n.Heading + direction * steps + Headings) % Headings, Turn = direction * steps, Radius = _ship.TackRadius,
                From = index, Run = n.Run + length, Wait = _betweenTacks, Cost = n.Cost + length / _ship.TackSpeed * DockingPlanner.Dearness(least) + TackCost,
            });
        }

        // ------------------------------------------------------------------ the route

        private DepartureRoute Route(int end)
        {
            // The end is the last node over again.
            var chain = new List<int>();
            for (int i = _nodes[end].From; i >= 0; i = _nodes[i].From) chain.Add(i);
            chain.Reverse();
            var way = _ways[_nodes[chain[0]].Opening];
            var r = new DepartureRoute
            {
                Start = way.Start, Opening = way.Orders, OpeningSeconds = way.Seconds, Wind = _wind, Ship = _ship, Harbour = _harbour, Cost = _nodes[end].Cost,
            };
            foreach (var p in Track(way)) AddPoint(r, p.X, p.Z, p.Heading, false);
            r.OpeningPoints = r.Points.Count;
            for (int i = 1; i < chain.Count; i++)
            {
                Node a = _nodes[chain[i - 1]], b = _nodes[chain[i]];
                if (b.Turn == 0)
                {
                    AddPoint(r, b.X, b.Z, Degrees(b.Heading), false);
                    continue;
                }
                // As in a docking route: the middle and the end of every step, a tack marked on the middles.
                int steps = Math.Abs(b.Turn), direction = Math.Sign(b.Turn);
                bool tack = steps > 1;
                if (tack) r.Tacks++;
                float half = 2 * b.Radius * Sin(Step / 4), whole = 2 * b.Radius * Sin(Step / 2), x = a.X, z = a.Z;
                for (int q = 0; q < steps; q++)
                {
                    float quarter = Degrees(a.Heading + direction * (q + 0.25f)) * Rad, middle = Degrees(a.Heading + direction * (q + 0.5f)) * Rad;
                    AddPoint(r, x + Sin(quarter) * half, z + Cos(quarter) * half, middle / Rad, tack);
                    x += Sin(middle) * whole;
                    z += Cos(middle) * whole;
                    AddPoint(r, x, z, Degrees(a.Heading + direction * (q + 1)), false);
                }
            }
            r.LeastClearance = r.Points.Min(p => _harbour.HullClearance(p.X, p.Z, p.Heading * Rad));
            return r;
        }

        private static void AddPoint(DepartureRoute r, float x, float z, float heading, bool tack)
        {
            if (r.Points.Count > 0)
            {
                var p = r.Points[r.Points.Count - 1];
                r.Length += Length(x - p.X, z - p.Z);
            }
            r.Points.Add(new RoutePoint { X = x, Z = z, Heading = heading, Tack = tack });
        }
    }
}
