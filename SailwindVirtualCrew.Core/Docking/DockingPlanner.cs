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
        /// <summary>She lies in the area asked for (<see cref="DockingArea"/>).</summary>
        public bool InArea;
        internal int Grid;
        internal float Penalty;
    }

    /// <summary>The way in: the route's points from open water to the berth.</summary>
    public sealed class DockingRoute
    {
        public DockingBerth Berth;
        public List<RoutePoint> Points = new List<RoutePoint>();
        public float Length, LeastClearance;
        /// <summary>Seconds, with what its dangers count for.</summary>
        internal float Cost;
        public int Tacks;
        public DockingWind Wind;
        public DockingShip Ship;
        /// <summary>The water it was planned in.</summary>
        public DockingHarbour Harbour;

        /// <summary>
        /// Slower than this she creeps in, whatever the sails would give. The last stretch, sails struck, she makes about
        /// <c>Approach</c>, and throwing the lines and heaving her in take a while. Measured at Fort Aestrin and elsewhere
        /// (docs/docking/results/mod, 2026-12-12): about 2 m/s over the last 170 m, heave-in 42-56 s.
        /// </summary>
        private const float Creep = 1f, Approach = 1.6f, LastStretch = 170f, LinesSeconds = 60f;
        /// <summary>Lulls, turns and tacks, over steady sailing.</summary>
        private const float Delays = 1.25f;

        /// <summary>
        /// Seconds until she is tied up, with something to spare: what the tide may do meanwhile depends on it. Too generous
        /// a reckoning plans for a lower tide than she will meet, and turns away berths she could reach in time.
        /// </summary>
        public float SecondsToTieUp()
        {
            float seconds = LinesSeconds, left = Length;
            for (int i = 1; i < Points.Count; i++)
            {
                var p = Points[i];
                float dx = p.X - Points[i - 1].X, dz = p.Z - Points[i - 1].Z, run = (float)Math.Sqrt(dx * dx + dz * dz);
                float off = (p.Heading - Wind.From) % 360f;
                off = Math.Abs(off > 180f ? off - 360f : off < -180f ? off + 360f : off);
                seconds += left < LastStretch ? run / Approach : Delays * run / Math.Max(Creep, Ship.SteadySpeed(off, Wind.Speed));
                left -= run;
            }
            return seconds;
        }

        /// <summary>
        /// Seconds until she is tied up this far off as the crow flies, before there is a route: as soon as she could be, sailing
        /// straight in with the wind abeam. The tide is first planned for over this time; a route that takes longer is planned
        /// again for the tide it will meet. Starting longer would turn away berths she can reach before the tide falls.
        /// </summary>
        public static float SoonestTieUp(float distance, DockingShip ship, DockingWind wind)
        {
            // The best seen: lines fast and hove in within 40 s, the last stretch at 2 m/s.
            const float quickLines = 40f, quickApproach = 2f;
            float open = Math.Max(0f, distance - LastStretch);
            return quickLines + Math.Min(distance, LastStretch) / quickApproach + open / Math.Max(Creep, ship.SteadySpeed(90f, wind.Speed));
        }

        /// <summary>The sea level below which she may touch bottom lying here, on this heading (degrees): by the berth, but hove in closer.</summary>
        public float SeaNeededAt(float x, float z, float heading) => Harbour.SeaNeeded(x, z, heading * (float)(Math.PI / 180), 0f, out _, true);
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
        /// <summary>
        /// The most water left between hull and quay for the sake of depth: as far off as she arrives, where the lines are thrown.
        /// They then bring her in as far as the water lets them.
        /// </summary>
        private const float MostGap = ArriveGap;
        /// <summary>Nothing dry may stand between the quay and a berth further off than this.</summary>
        private const float QuayEdge = 3.5f;
        /// <summary>How far off the quay she arrives.</summary>
        private const float ArriveGap = 8f;
        /// <summary>
        /// Between piers there may not be that much: there she comes in this much nearer at a time, but with no less than this
        /// clear of everything where she stops.
        /// </summary>
        private const float NearerBy = 0.5f, LeastArriveGap = 2f, BetweenPiers = 1.5f;
        /// <summary>Room kept between her ends and a moored vessel's: bowsprits reach past the hulls.</summary>
        private const float EndRoom = 12f;
        /// <summary>
        /// Lying off a moored vessel's line by this much more than the wider half-beam, each bowsprit passes clear of the other
        /// hull: then only <see cref="HullEndRoom"/> is kept between the hull ends (metres).
        /// </summary>
        private const float BowspritClear = 1.5f, HullEndRoom = 3f;
        /// <summary>A berth is moved along the quay, away from a vessel moored there, in steps of this (metres).</summary>
        private const float SlideStep = 0.5f;
        /// <summary>What each metre she stops behind the berth costs: the lines have to haul her the rest.</summary>
        private const float BehindCost = 6f;
        /// <summary>Between piers: the way she may carry past where she should stop until the lines hold her, and what each metre short of it costs.</summary>
        private const float RunOn = 14f, NoRunOnCost = 12f;
        private const float WalkSpeed = 1.4f;

        // ---- what makes a route
        private const float Margin = 2.5f;
        /// <summary>Near the berth she is slow, and may turn and creep where she couldn't sail.</summary>
        private const float NearBerth = 170f, NearSpeed = 1.2f;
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
        private const float Comfort = 18f;
        /// <summary>
        /// Sailing close to the wind she may be set to leeward (a lull, a shift, leeway, a poor helmsman) and can't point higher to
        /// make it good. So such a leg wants this much room to leeward for each metre sailed on it: five degrees. Where she may
        /// point <see cref="Free"/> degrees higher than the course she makes it good again, at <see cref="Regain"/>.
        /// </summary>
        internal const float Sag = 0.087f, Regain = 0.18f, Free = 14f;
        /// <summary>Degrees a way in is kept off the closest she may point, if there is one like that.</summary>
        internal const float Spare = 6f;
        /// <summary>What such a way may cost (seconds, danger counted in) against the best of all: so many times as much, and so much more.</summary>
        private const float DearerForSpare = 1.2f, SlowerForSpare = 120f;
        /// <summary>No more room to leeward than this counts; how dear it is to have none, and the shortage at which it is that dear.</summary>
        internal const float MostLee = 130f, NoLeeCost = 2f, ShortOfLee = 20f;
        /// <summary>The way she should still have on reaching the berth.</summary>
        private const float ArriveWay = 0.8f;
        private const float Unreachable = 9f;

        private readonly DockingHarbour _harbour;
        private readonly DockingShip _ship;
        private readonly DockingWind _wind;
        /// <summary>The most way she can have when sail is struck.</summary>
        private readonly float _mostWay;
        private readonly float[] _offWind = new float[Headings], _speed = new float[Headings];
        /// <summary>The headings too close to the wind to plan on, but for the last stretch.</summary>
        private readonly bool[] _pinched = new bool[Headings];
        /// <summary>The first of the headings, 0 to 15°: the steps need not start at north.</summary>
        private readonly float _first, _spare;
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
        /// (compass degrees) a way that starts off near it is preferred. A berth in the <paramref name="area"/>, if one is given,
        /// goes before any other that can be reached; with <paramref name="areaOnly"/> no other will do.
        /// </summary>
        public static DockingRoute Plan(DockingHarbour harbour, DockingShip ship, DockingWind wind, float fromX, float fromZ,
            float goalX, float goalZ, out DockingRefusal refusal, out string note, float heading = float.NaN, DockingArea area = null, bool areaOnly = false)
        {
            if (area != null)
            {
                var inside = Best(area, out refusal, out note);
                if (inside != null || areaOnly) return inside;
                string missed = "; none in the area: " + refusal + " (" + note + ")";
                var outside = Best(null, out refusal, out note);
                note += missed;
                return outside;
            }
            return Best(null, out refusal, out note);

            DockingRoute Best(DockingArea within, out DockingRefusal refused, out string told)
            {
                var route = Find(false, 0f, float.PositiveInfinity, within, out refused, out told);
                // Tacking is no risk to her: the quicker way, with tacks or without.
                bool tacks = false;
                if (wind.Assisted && wind.MayTack && refused != DockingRefusal.NoBerth)
                {
                    var tacked = Find(true, 0f, route?.Cost ?? float.PositiveInfinity, within, out var tackRefused, out string tackTold);
                    if (tacked != null && (route == null || tacked.Cost < route.Cost))
                    {
                        route = tacked;
                        tacks = true;
                        refused = tackRefused;
                        told = tackTold;
                    }
                    else if (route == null)
                        return null;
                }
                if (route == null)
                {
                    if (!wind.MayTack || refused == DockingRefusal.NoBerth) return null;
                    return Find(true, 0f, float.PositiveInfinity, within, out refused, out told);
                }
                // A way that points nowhere as close as she can is better: the next lull or shift would set her off it. But not at any price.
                return Find(tacks, Spare, route.Cost * DearerForSpare + SlowerForSpare, within, out _, out _) ?? route;
            }

            DockingRoute Find(bool tack, float spare, float mostCost, DockingArea within, out DockingRefusal why, out string berths)
            {
                why = DockingRefusal.NoRoute;
                berths = null;
                var sailed = wind;
                sailed.MayTack = tack;
                // In steps of 15° from north her closest course can fall just short of the wind limit, which costs her up to 15°.
                // So the steps are also laid from the closest course on either tack, and the best way of them all counts: near her
                // limit those few degrees are most of what she makes to windward (Firefly Grotto: 20 km of beating against 8).
                var firsts = new List<float> { 0f, StepsFrom(wind.From + wind.Limit + spare), StepsFrom(wind.From - wind.Limit - spare) };
                // Between piers she has to come in along them, so there the steps are laid from the quays first.
                if (within != null) firsts.InsertRange(0, QuaySteps(harbour, ship, sailed, within));
                DockingRoute best = null;
                foreach (float first in firsts)
                {
                    var planner = new DockingPlanner(harbour, ship, sailed, first, spare);
                    planner.FindBerths(goalX, goalZ, MostExtraWalk, within);
                    // Only a better way than the best so far is looked for, which cuts the later searches short.
                    var found = planner.FindRoute(fromX, fromZ, heading, best?.Cost ?? mostCost);
                    if (best != null && (found == null || found.Cost >= best.Cost)) continue;
                    // What is said about a failure is said of the plain steps.
                    if (found != null || berths == null)
                    {
                        why = planner.Refusal;
                        berths = planner.BerthNote;
                    }
                    if (found == null && planner.Refusal == DockingRefusal.NoBerth && first == 0f && within == null) return null;
                    best = found;
                }
                return best;
            }
        }

        /// <summary>The steps that run along the quays in the area, each once; those a degree or two apart count as one.</summary>
        private static List<float> QuaySteps(DockingHarbour harbour, DockingShip ship, DockingWind wind, DockingArea within)
        {
            var planner = new DockingPlanner(harbour, ship, wind);
            planner.FindBerths(within.X, within.Z, float.PositiveInfinity, within);
            var steps = new List<float>();
            foreach (float along in planner.Berths.Select(b => b.LieHeading).Concat(planner._spots.Select(s => s.Along / Rad)))
            {
                float first = StepsFrom(along);
                if (steps.All(s => Math.Min(Math.Abs(s - first), StepDegrees - Math.Abs(s - first)) > 2f)) steps.Add(first);
            }
            return steps;
        }

        internal static float StepsFrom(float heading)
        {
            float first = heading % StepDegrees;
            return first < 0 ? first + StepDegrees : first;
        }

        /// <param name="first">The first of the headings searched, 0 to 15°; the others follow in steps of 15°.</param>
        /// <param name="spare">Degrees kept off the closest she may point, until near the berth.</param>
        public DockingPlanner(DockingHarbour harbour, DockingShip ship, DockingWind wind, float first = 0f, float spare = 0f)
        {
            _harbour = harbour;
            _ship = ship;
            _wind = wind;
            _first = first;
            _spare = spare;
            BetweenTacks = (float)(3 * 2 * Math.PI * 0.9 * ship.TackRadius);
            float left = WidestTack, right = WidestTack;
            for (int h = 0; h < Headings; h++)
            {
                float signed = SignedOffWind(Degrees(h));
                _offWind[h] = Math.Abs(signed);
                _speed[h] = ship.PlanningSpeed(_offWind[h], wind.Limit, wind.Speed, wind.CaptainsLimit);
                _pinched[h] = _offWind[h] < wind.Limit + spare - 0.01f;
                if (_speed[h] == 0 || !wind.MayTack) continue;
                if (signed > 0 && signed < right) { right = signed; _tackRight = h; }
                if (signed < 0 && -signed < left) { left = -signed; _tackLeft = h; }
            }
            _mostWay = 0.9f * ship.SteadySpeed(Math.Max(60f, wind.Limit), wind.Speed);
        }

        /// <summary>The heading this many steps from the first, in degrees and in radians.</summary>
        private float Degrees(float steps) => _first + steps * StepDegrees;
        private float Course(float steps) => Degrees(steps) * Rad;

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
        /// <paramref name="extraWalk"/>, only those at most that much further off than the nearest; with <paramref name="within"/>,
        /// only those where she lies in that area.
        /// </summary>
        public void FindBerths(float goalX, float goalZ, float extraWalk = float.PositiveInfinity, DockingArea within = null)
        {
            Berths = new List<DockingBerth>();
            _spots.Clear();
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
                        if (within != null && !within.Holds(_ship, mx + nx * _ship.HalfBeam, mz + nz * _ship.HalfBeam, along / Rad)
                            && !within.Holds(_ship, mx + nx * _ship.HalfBeam, mz + nz * _ship.HalfBeam, along / Rad + 180f)) continue;
                        if (!QuayBehind(mx, mz, ux, uz, nx, nz, span)) { noQuay++; continue; }
                        var spot = new Spot { X = mx, Z = mz, Ux = ux, Uz = uz, Nx = nx, Nz = nz, Along = along };
                        bool blocked = false, deep = false, dryBetween = false;
                        // Each way she may lie this far off, moved along the quay clear of a vessel moored there, if need be.
                        bool Lie(float off, bool hereClear)
                        {
                            float x = mx + nx * (_ship.HalfBeam + off), z = mz + nz * (_ship.HalfBeam + off);
                            bool found = false;
                            for (int end = 0; end < 2; end++)
                            {
                                float slide = Slide(x, z, ux, uz, nx, nz, off, span, end, along, hereClear);
                                if (float.IsNaN(slide)) { blocked = true; continue; }
                                float sx = x + ux * slide, sz = z + uz * slide;
                                found |= AddArrivals(sx, sz, along, nx, nz, off, span, Length(sx - goalX, sz - goalZ), within, end);
                            }
                            return found;
                        }

                        // As near the quay as she floats off the middle of the pair.
                        float gap = 0f;
                        while (gap <= MostGap && _harbour.HullClearance(mx + nx * (_ship.HalfBeam + gap), mz + nz * (_ship.HalfBeam + gap), along) < 0.3f)
                            gap += 0.5f;
                        if (gap <= MostGap)
                        {
                            if (DryBetween(spot, gap, span)) { noQuay++; continue; }
                            deep = true;
                            if (Lie(gap, true)) continue;
                        }
                        // Else as near as she floats anywhere along it: a vessel across the middle hides the water either side of it
                        // (Siren Song), and so would a hump in the seabed there.
                        bool any = false;
                        for (float off = 0f; off <= MostGap && !any; off += 0.5f)
                        {
                            if (!DeepAlong(mx + nx * (_ship.HalfBeam + off), mz + nz * (_ship.HalfBeam + off), ux, uz, span, along)) continue;
                            if (DryBetween(spot, off, span)) { dryBetween = true; break; }
                            deep = true;
                            any = Lie(off, false);
                        }
                        if (any) continue;
                        // Why not: the water (other vessels aside), land between, other vessels in the way, or no way to come in.
                        if (!deep) { if (dryBetween) noQuay++; else { shallow++; _spots.Add(spot); } }
                        else { if (blocked) taken++; else noRoom++; _spots.Add(spot); }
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

        /// <summary>
        /// Quay under the line of bollards, and none out where she would lie. The quay may be dry ground rather than the town:
        /// at Firefly Grotto it is cut from the cavern's rock, which the survey keeps as the island's.
        /// </summary>
        private bool QuayBehind(float mx, float mz, float ux, float uz, float nx, float nz, float span)
        {
            int samples = 0, quay = 0, open = 0;
            float off = _ship.HalfBeam + 3.5f;
            for (float o = -span / 2; o <= span / 2 + 0.01f; o += span / 8)
            {
                samples++;
                for (float e = -1.5f; e <= 1.5f; e += 0.5f)
                    if (_harbour.Dry(mx + ux * o + nx * e, mz + uz * o + nz * e)) { quay++; break; }
                if (_harbour.Survey.TownAt(mx + ux * o + nx * off, mz + uz * o + nz * off) == 0) open++;
            }
            return quay >= samples * 0.7f && open == samples;
        }

        /// <summary>Land or another quay between the line of bollards and a berth this far off it.</summary>
        private bool DryBetween(Spot s, float gap, float span)
        {
            for (float off = QuayEdge; off <= gap; off += 0.5f)
                for (float o = -span / 2; o <= span / 2 + 0.01f; o += span / 8)
                    if (_harbour.Dry(s.X + s.Ux * o + s.Nx * off, s.Z + s.Uz * o + s.Nz * off)) return true;
            return false;
        }

        /// <summary>A quay side that was turned down: the middle of its line of bollards, along it and out to the water.</summary>
        private struct Spot
        {
            public float X, Z, Ux, Uz, Nx, Nz, Along;
        }

        private readonly List<Spot> _spots = new List<Spot>();

        /// <summary>
        /// What <see cref="FindBerths"/> found wrong with the quays, when it found no berth: the least of the troubles there. Looks
        /// only under the places she would lie.
        /// </summary>
        public DockingTrouble WhyNoBerth()
        {
            bool noRoom = false, taken = false, dry = false, dryTaken = false, shallow = false;
            foreach (var s in _spots)
                for (float gap = 0f; gap <= MostGap; gap += 0.5f)
                {
                    float off = _ship.HalfBeam + gap, x = s.X + s.Nx * off, z = s.Z + s.Nz * off;
                    float sea = _harbour.SeaNeeded(x, z, s.Along, 0.3f, out bool vessel);
                    if (float.IsPositiveInfinity(sea)) continue;
                    vessel |= !Clear(x, z, s.Ux, s.Uz, s.Nx, s.Nz, gap, 1f) && !Clear(x, z, s.Ux, s.Uz, s.Nx, s.Nz, gap, -1f);
                    if (sea <= _harbour.SeaLevel) { if (vessel) taken = true; else noRoom = true; }
                    else if (sea <= _harbour.HighWater) { if (vessel) dryTaken = true; else dry = true; }
                    else shallow = true;
                }
            return taken ? DockingTrouble.BerthsTaken : noRoom ? DockingTrouble.NoRoom : dry ? DockingTrouble.BerthsDry
                : dryTaken ? DockingTrouble.BerthsDryAndTaken : shallow ? DockingTrouble.BerthsShallow : DockingTrouble.NoQuay;
        }

        /// <summary>
        /// The least sea level at which she would float at one of the quays <see cref="FindBerths"/> turned down, where it is only
        /// the water that is wanting; infinite when there is none.
        /// </summary>
        public float SeaForBerth()
        {
            float least = float.PositiveInfinity;
            foreach (var s in _spots)
                for (float gap = 0f; gap <= MostGap; gap += 0.5f)
                {
                    float off = _ship.HalfBeam + gap, x = s.X + s.Nx * off, z = s.Z + s.Nz * off;
                    float sea = _harbour.SeaNeeded(x, z, s.Along, 0.3f, out bool vessel);
                    if (vessel || sea <= _harbour.SeaLevel || sea >= least) continue;
                    if (Clear(x, z, s.Ux, s.Uz, s.Nx, s.Nz, gap, 1f) || Clear(x, z, s.Ux, s.Uz, s.Nx, s.Nz, gap, -1f)) least = sea;
                }
            return least;
        }

        /// <summary>Another vessel lies where she would. One across the quay, beyond the line of bollards, is in nobody's way.</summary>
        /// <summary>
        /// How far along the quay (metres, + toward the bollards' direction) she lies from the middle of the pair so as to keep
        /// <see cref="EndRoom"/> between her end and each vessel moored there, lying <paramref name="end"/> 0 bow that way and 1
        /// the other; the end that faces each vessel is the one measured. The least move that will do, no further than the
        /// bollards, with the hull clear there; NaN when none will.
        /// </summary>
        /// <param name="hereClear">The caller found the hull clear at x, z itself.</param>
        internal float Slide(float x, float z, float ux, float uz, float nx, float nz, float gap, float span, int end, float along, bool hereClear = false)
        {
            float bow = end == 0 ? 1f : -1f, lie = end == 0 ? along : along + (float)Math.PI;
            for (float step = 0f; step <= span / 2 + 0.01f; step += SlideStep)
                for (int way = 1; way >= -1; way -= 2)
                {
                    float slide = way * step;
                    if (step == 0f && way < 0) continue;
                    if (Clear(x + ux * slide, z + uz * slide, ux, uz, nx, nz, gap, bow)
                        && (step == 0f && hereClear || _harbour.HullClearance(x + ux * slide, z + uz * slide, lie) >= 0.3f))
                        return slide;
                }
            return float.NaN;
        }

        /// <summary>
        /// Water enough for her somewhere she could lie from x, z along the quay, as <see cref="Slide"/> moves her, other vessels
        /// aside: whether it is the water or the vessels that keep her off.
        /// </summary>
        private bool DeepAlong(float x, float z, float ux, float uz, float span, float along)
        {
            for (float slide = -span / 2; slide <= span / 2 + 0.01f; slide += SlideStep)
                if (_harbour.SeaNeeded(x + ux * slide, z + uz * slide, along, 0.3f, out _) <= _harbour.SeaLevel) return true;
            return false;
        }

        // No vessel moored within EndRoom of her ends, lying here with her bow toward bow × (ux, uz).
        private bool Clear(float x, float z, float ux, float uz, float nx, float nz, float gap, float bow)
        {
            foreach (var v in _harbour.Vessels)
            {
                float dx = v.X - x, dz = v.Z - z;
                if (dx * nx + dz * nz < -_ship.HalfBeam - gap) continue;
                float s = dx * ux + dz * uz, across = Math.Abs(dx * uz - dz * ux);
                float facing = s * bow > 0 ? _ship.Bow : _ship.Stern;
                // Bowsprits stick out along the middle line: beside each other's they reach past the hulls.
                float room = across >= Math.Max(_ship.HalfBeam, v.HalfWidth) + BowspritClear ? HullEndRoom : EndRoom;
                if (Math.Abs(s) < facing + v.HalfLength + room && across < 15f)
                    return false;
            }
            return true;
        }

        // The ways to come in to a berth: either end first, up to 90° off the quay, the steeper the dearer.
        private bool AddArrivals(float x, float z, float along, float nx, float nz, float gap, float span, float walk, DockingArea within, int onlyEnd = -1)
        {
            bool any = false;
            for (int end = 0; end < 2; end++)
            {
                if (onlyEnd >= 0 && end != onlyEnd) continue;
                float lie = end == 0 ? along : along + (float)Math.PI;
                bool inArea = within != null && within.Holds(_ship, x, z, lie / Rad);
                if (within != null && !inArea) continue;
                // Turning this way brings the bow to the quay.
                int turn = Cos(lie) * -nx - Sin(lie) * -nz > 0 ? 1 : -1;
                for (int h = 0; h < Headings; h++)
                {
                    float d = turn * (Course(h) - lie);
                    d = (float)Math.Atan2(Math.Sin(d), Math.Cos(d));
                    float degrees = d / Rad;
                    if (degrees < -7.6f || degrees > 90.1f) continue;
                    float arriveGap = Math.Max(ArriveGap - gap, 0.5f);
                    bool alongside = Math.Abs(degrees) <= 7.6f;
                    float middle = _ship.HalfBeam * (Cos(d) - 1) + (d > 0 ? _ship.Bow * Sin(d) : -_ship.Stern * Sin(d)) + 8 * Math.Max(0, Sin(d));
                    float penalty = degrees <= 7.6f ? 0
                        : degrees <= 30 ? 60 + (degrees - 15) * 4
                        : degrees <= 45 ? 120 + (degrees - 30) * 5.3f
                        : 200 + (degrees - 45) * 18;
                    for (int back = -10; back <= 20; back += 10)
                    {
                        // Between piers she may stop short of it, to have room ahead if she carries her way.
                        if (alongside && back != 0 && !(inArea && back > 0)) continue;
                        float bx = x - Sin(lie) * back, bz = z - Cos(lie) * back, centre = middle;
                        // There she comes in along them, as far off as there is room for.
                        centre += inArea && alongside ? RoomToArrive(bx, bz, nx, nz, middle, arriveGap, gap, Course(h)) : arriveGap;
                        float ax = x + nx * centre - Sin(lie) * back, az = z + nz * centre - Cos(lie) * back;
                        if (!SwingsIn(ax, az, Course(h), x, z, -d * turn)) continue;
                        any = true;
                        Berths.Add(new DockingBerth
                        {
                            LieX = x, LieZ = z, LieHeading = lie / Rad,
                            ArriveX = ax, ArriveZ = az, ArriveHeading = Degrees(h), Grid = h,
                            Starboard = (x - ax) * Cos(lie) - (z - az) * Sin(lie) > 0,
                            Angle = (int)Math.Round(degrees), Span = span, Walk = walk, InArea = inArea,
                            Penalty = penalty + gap * 10 + (span < 15 ? (15 - span) * 4 : 0) + Math.Max(0, back) * BehindCost
                                + (inArea ? (RunOn - RoomAhead(ax, az, Course(h))) * NoRunOnCost : 0),
                        });
                    }
                }
            }
            return any;
        }

        /// <summary>The furthest off, up to <paramref name="most"/>, that leaves her clear on both sides; else <paramref name="most"/>.</summary>
        private float RoomToArrive(float x, float z, float nx, float nz, float centre, float most, float gap, float heading)
        {
            float best = most, clearest = BetweenPiers;
            for (float off = most; off >= LeastArriveGap - gap && off > 0f; off -= NearerBy)
            {
                float clear = _harbour.HullClearance(x + nx * (centre + off), z + nz * (centre + off), heading);
                // Room enough for the way in: no need to go nearer.
                if (clear >= Margin) return off;
                if (clear <= clearest) continue;
                clearest = clear;
                best = off;
            }
            return best;
        }

        /// <summary>Metres she can carry on past where she should stop before she touches, up to <see cref="RunOn"/>.</summary>
        private float RoomAhead(float x, float z, float heading)
        {
            float ahead = 0f;
            while (ahead < RunOn && _harbour.HullClearance(x + Sin(heading) * (ahead + 1f), z + Cos(heading) * (ahead + 1f), heading) > 0f) ahead++;
            return ahead;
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
            /// <summary>
            /// How far to leeward of here she may be and still get in by this way; below 0 it takes better pointing than she can
            /// be counted on for.
            /// </summary>
            public float Lee;
            /// <summary>She is there: the route starts with this opening (an index into <see cref="_openings"/>) and then this node. 0: not yet.</summary>
            public int Opening;
            /// <summary>At a start: she sails straight from where the opening leaves her to here (<see cref="Joins(Node, Opening, out float)"/>).</summary>
            public bool Joins;
        }

        /// <summary>The turn from the heading she is on now to the route's first: where it brings her, and what it costs.</summary>
        private struct Opening
        {
            public float X, Z, Cost, Radius;
            /// <summary>Degrees, positive to the right; 0 when it is too little to count.</summary>
            public float Turn;
        }

        private struct Reached
        {
            public float Cost, Wait, Need, Lee;
        }

        private readonly List<Node> _nodes = new List<Node>(1 << 16);
        private readonly NodeQueue _queue = new NodeQueue();
        private readonly Dictionary<long, Reached> _reached = new Dictionary<long, Reached>(1 << 16);
        /// <summary>The openings, by the heading they end on; the first is none at all.</summary>
        private readonly List<Opening> _openings = new List<Opening>();
        private readonly List<int>[] _opensOnto = new List<int>[Headings];
        private float _fromX, _fromZ, _fromHeading, _midX, _midZ, _reach;

        /// <summary>The best way from x, z to any of the berths; null when there is none (<see cref="Refusal"/>).</summary>
        public DockingRoute FindRoute(float fromX, float fromZ, float fromHeading = float.NaN, float mostCost = float.PositiveInfinity, int mostExpanded = 3000000)
        {
            if (Berths.Count == 0) return null;
            Refusal = DockingRefusal.None;
            BoundSpeeds();
            _nodes.Clear();
            _queue.Clear();
            _reached.Clear();
            _fromX = fromX;
            _fromZ = fromZ;
            _fromHeading = fromHeading;
            Expanded = 0;
            FindOpenings();
            // Standing off further than this gains her nothing; without a bound, a search with no way in would roam the sea.
            _midX = (fromX + Berths[0].ArriveX) / 2;
            _midZ = (fromZ + Berths[0].ArriveZ) / 2;
            _reach = Length(fromX - Berths[0].ArriveX, fromZ - Berths[0].ArriveZ) / 2 + SeaRoom;
            foreach (var b in Berths)
                Add(new Node
                {
                    X = b.ArriveX, Z = b.ArriveZ, Heading = (sbyte)b.Grid, Cost = b.Walk / WalkSpeed + b.Penalty,
                    Wait = FinalRun, Need = ArriveWay, Next = -1, Lee = MostLee,
                });

            while (_queue.TryTake(out int index))
            {
                var n = _nodes[index];
                if (n.Opening > 0) return Route(index);
                if (n.Cost + LeastTime(n.X - fromX, n.Z - fromZ) > mostCost) break;
                float clear = _harbour.HullClearance(n.X, n.Z, Course(n.Heading));
                if (Beaten(n, clear)) continue;
                if (++Expanded > mostExpanded) break;
                float distance = Length(n.X - fromX, n.Z - fromZ);
                if (float.IsNaN(fromHeading))
                {
                    if (distance < StartWithin) return Route(index);
                }
                else if (n.Next >= 0)
                {
                    distance = float.PositiveInfinity;
                    foreach (int o in _opensOnto[n.Heading])
                    {
                        var opening = _openings[o];
                        float off = Length(n.X - opening.X, n.Z - opening.Z);
                        distance = Math.Min(distance, off);
                        float join = 0f;
                        bool joins = off >= StartWithin || !Fetches(n, opening);
                        if (joins && !Joins(n, opening, out join)) continue;
                        // She could start here, once round on this heading; the search goes on while another start may be better.
                        var start = n;
                        start.Opening = o;
                        start.Joins = joins;
                        start.Cost += opening.Cost + join;
                        _nodes.Add(start);
                        _queue.Add(_nodes.Count - 1, start.Cost);
                    }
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

        /// <summary>A route may start this near to where she is, or to where her opening turn brings her: the helm takes up the rest.</summary>
        private const float StartWithin = 25f;
        /// <summary>
        /// She can get onto the route here from where her opening turn brings her: it doesn't lie further to windward than she may
        /// be to leeward of it.
        /// </summary>
        private bool Fetches(Node n, Opening opening)
        {
            if (_offWind[n.Heading] > 100f || Near(n.X, n.Z)) return true;
            float course = Course(n.Heading), side = SignedOffWind(Degrees(n.Heading)) > 0 ? 1f : -1f;
            float leeward = side * ((opening.X - n.X) * Cos(course) - (opening.Z - n.Z) * Sin(course));
            return leeward <= Math.Max(Onto, n.Lee);
        }

        /// <summary>
        /// She can sail straight from where her opening turn leaves her to here, on a course within half a step of this heading,
        /// and then on along the route: in open water the search's places are too coarse to pass within <see cref="StartWithin"/>
        /// of her, and without this it roams the sea for a way that happens to. <paramref name="cost"/>: what that leg costs.
        /// </summary>
        private bool Joins(Node n, Opening opening, out float cost)
        {
            cost = 0f;
            if (_speed[n.Heading] <= 0f || _pinched[n.Heading] || Near(n.X, n.Z)) return false;
            float dx = n.X - opening.X, dz = n.Z - opening.Z, length = Length(dx, dz);
            if (length < 1f) return false;
            float bearing = (float)(Math.Atan2(dx, dz) / Rad), apart = (bearing - Degrees(n.Heading)) % 360f;
            if (apart > 180f) apart -= 360f;
            if (apart < -180f) apart += 360f;
            // No closer to the wind than the headings the search may take (it keeps a little off her limit where it can).
            if (Math.Abs(apart) > JoinAngle || Math.Abs(SignedOffWind(bearing)) < _wind.Limit + _spare) return false;
            float course = bearing * Rad, sin = Sin(course), cos = Cos(course), least = float.PositiveInfinity;
            for (float q = 0; q < length + 3.9f; q += Math.Max(4f, least * 0.5f))
            {
                float u = Math.Min(q, length), c = _harbour.HullClearance(opening.X + sin * u, opening.Z + cos * u, course);
                if (c < Margin) return false;
                least = Math.Min(least, c);
            }
            // Costed as a stretch of the route is: at what she makes on this bearing, dearer for what she may sag to leeward.
            float off = Math.Abs(SignedOffWind(bearing)), speed = _ship.PlanningSpeed(off, _wind.Limit, _wind.Speed, _wind.CaptainsLimit), risk = 0f;
            if (speed <= 0f) return false;
            if (off < _wind.Limit + Free)
            {
                float lee = n.Lee - Sag * length;
                if (lee < 0f) risk = NoLeeCost * Math.Min(1f, -lee / ShortOfLee);
            }
            cost = length / speed * (Dearness(least) + risk);
            return true;
        }

        /// <summary>
        /// The most a joining leg may lie off the heading it joins: a step, so that a bearing she can sail has a heading to join
        /// even when the one on its other side is too close to the wind to plan on.
        /// </summary>
        private const float JoinAngle = StepDegrees - 0.5f;
        /// <summary>A joining leg is drawn in pieces no longer than this, like the rest of the route.</summary>
        private const float JoinPiece = 60f;

        /// <summary>So far to leeward of the route's start she counts as on it.</summary>
        private const float Onto = 4f;
        /// <summary>A first heading this near to hers needs no turn.</summary>
        private const float NoTurn = 20f;
        /// <summary>With no room for a turn as wide as the route's, this share of it: about as tight as she really turns.</summary>
        internal const float TightTurn = 0.6f;

        /// <summary>
        /// Works out the turns from the heading she is on onto each the route may start on, either way round but never through the
        /// wind, and clear of everything. She can't spin on the spot: going about takes her hundreds of metres, and the route
        /// has to start where that leaves her.
        /// </summary>
        private void FindOpenings()
        {
            _openings.Clear();
            _openings.Add(new Opening());
            for (int h = 0; h < Headings; h++)
            {
                _opensOnto[h] = new List<int>();
                if (float.IsNaN(_fromHeading)) continue;
                float right = Degrees(h) - _fromHeading;
                right -= 360f * (float)Math.Floor(right / 360f);
                if (right <= NoTurn || right >= 360f - NoTurn)
                {
                    _opensOnto[h].Add(_openings.Count);
                    _openings.Add(new Opening { X = _fromX, Z = _fromZ });
                    continue;
                }
                float wind = _wind.From - _fromHeading;
                wind -= 360f * (float)Math.Floor(wind / 360f);
                // Turning right she meets the wind's eye after "wind" degrees, turning left after the rest of the circle.
                if (wind > right) TryOpening(h, right);
                if (wind < right) TryOpening(h, right - 360f);
            }
        }

        private void TryOpening(int h, float turn)
        {
            foreach (float radius in new[] { _ship.TurnRadius, _ship.TurnRadius * TightTurn })
            {
                var o = new Opening { X = _fromX, Z = _fromZ, Radius = radius, Turn = turn };
                int steps = TurnSteps(turn);
                float least = float.PositiveInfinity;
                for (int q = 0; q < steps && least >= Margin; q++)
                {
                    TurnOn(ref o.X, ref o.Z, radius, _fromHeading, turn, q, steps);
                    least = Math.Min(least, _harbour.HullClearance(o.X, o.Z, (_fromHeading + turn * (q + 1) / steps) * Rad));
                }
                if (least < Margin) continue;
                float arc = Math.Abs(turn) * Rad * radius;
                o.Cost = arc / Math.Max(1f, _speed[h]) * (Dearness(least) + 0.15f);
                _opensOnto[h].Add(_openings.Count);
                _openings.Add(o);
                return;
            }
        }

        private static int TurnSteps(float turn) => Math.Max(1, (int)Math.Ceiling(Math.Abs(turn) / 10f));

        /// <summary>One step of a turn cut into so many: along its chord.</summary>
        private static void TurnOn(ref float x, ref float z, float radius, float from, float turn, int step, int steps)
        {
            float part = turn / steps, middle = (from + part * (step + 0.5f)) * Rad, chord = 2 * radius * Sin(Math.Abs(part) * Rad / 2);
            x += Sin(middle) * chord;
            z += Cos(middle) * chord;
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
                _reached[key] = new Reached { Cost = n.Cost, Wait = n.Wait, Need = n.Need, Lee = n.Lee };
                return false;
            }
            // A dearer way is worth keeping only if she may tack sooner from it, needs less speed or has more room to leeward.
            if ((n.Lee <= r.Lee + 15f || n.Cost > r.Cost + 200f) && (n.Wait >= r.Wait - BetweenTacks * 0.08f || n.Cost > r.Cost + 200f) && (level == 2 || n.Need >= r.Need * 0.85f))
                return true;
            r.Wait = Math.Min(r.Wait, n.Wait);
            r.Need = Math.Min(r.Need, n.Need);
            r.Lee = Math.Max(r.Lee, n.Lee);
            _reached[key] = r;
            return false;
        }

        private void Straight(Node n, int index, float clear, float distance, bool near)
        {
            float heading = Course(n.Heading), sin = Sin(heading), cos = Cos(heading), sails = _speed[n.Heading];
            float length = Math.Max(8f, Math.Min(90f, clear * 0.7f));
            if (distance > 25) length = Math.Min(length, Math.Max(20, distance));
            float px = n.X - sin * length, pz = n.Z - cos * length;
            near = near && Near(px, pz);
            if (_pinched[n.Heading] && !near) return;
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
            float lee = LeeBefore(n.Lee, px, pz, n.Heading, length, near, out float risk);
            Add(new Node
            {
                X = px, Z = pz, Heading = n.Heading, Cost = n.Cost + length / speed * (Dearness(least) + risk),
                Wait = Math.Max(0, n.Wait - length), Need = need, Next = index, Lee = lee,
            });
        }

        private void TurnInto(Node n, int index, float clear, bool near, int turn)
        {
            int before = (n.Heading - turn + Headings) % Headings;
            float s0 = _speed[n.Heading], s1 = _speed[before];
            float middle = Course(n.Heading - turn * 0.5f), chord = 2 * _ship.TurnRadius * Sin(Step / 2), arc = _ship.TurnRadius * Step;
            float px = n.X - Sin(middle) * chord, pz = n.Z - Cos(middle) * chord;
            near = near && Near(px, pz);
            bool coasting = s0 == 0 || s1 == 0;
            if ((_pinched[before] || _pinched[n.Heading]) && !near || !_wind.MayTack && ThroughTheWind(before, n.Heading)) return;
            float speed = coasting ? 1f : near ? Math.Min(NearSpeed, (s0 + s1) / 2) : (s0 + s1) / 2;
            float least = Math.Min(_harbour.HullClearance(px, pz, Course(before)), _harbour.HullClearance((px + n.X) / 2, (pz + n.Z) / 2, middle));
            if (least < Margin) return;
            float need = Coast(n.Need, arc, StepDegrees, SignedOffWind(Degrees(n.Heading - turn * 0.5f)));
            if (coasting && need > _mostWay) return;
            float lee = LeeBefore(n.Lee, px, pz, before, arc, near, out float risk);
            Add(new Node
            {
                X = px, Z = pz, Heading = (sbyte)before, Turn = (sbyte)turn,
                Cost = n.Cost + arc / speed * (Dearness(Math.Min(least, clear)) + 0.15f + risk),
                Wait = Math.Max(0, n.Wait - arc), Need = need, Next = index, Lee = lee,
            });
        }

        /// <summary>
        /// How far to leeward she may be at x, z, this many metres before a place where it was <paramref name="after"/>.
        /// <paramref name="risk"/>: how much dearer that makes the stretch, for what she can't make good to windward.
        /// </summary>
        private float LeeBefore(float after, float x, float z, int heading, float length, bool near, out float risk)
        {
            risk = 0f;
            float off = _offWind[heading];
            // Running free she can go where she likes, and near the berth she creeps or coasts.
            if (off > 100f || near) return MostLee;
            float lee = off < _wind.Limit + Free ? after - Sag * length : Math.Min(MostLee, Math.Max(0f, after) + Regain * length);
            if (lee < 0f) risk = NoLeeCost * Math.Min(1f, -lee / ShortOfLee);
            return Math.Min(lee, RoomToLeeward(x, z, heading));
        }

        /// <summary>Metres she could lie further to leeward here before she touched anything.</summary>
        private float RoomToLeeward(float x, float z, int heading)
        {
            float course = Course(heading);
            // Off to the right when the wind comes from the left.
            float side = SignedOffWind(Degrees(heading)) > 0 ? 1f : -1f, dx = side * Cos(course), dz = -side * Sin(course), room = 0f;
            while (room < MostLee)
            {
                float clear = _harbour.HullClearance(x + dx * room, z + dz * room, course) - Margin;
                if (clear <= 0f) return room;
                room += Math.Max(3f, clear);
            }
            return MostLee;
        }

        /// <summary>Turning between these neighbouring headings, her bow meets or crosses the wind.</summary>
        private bool ThroughTheWind(int a, int b) => _offWind[a] + _offWind[b] < StepDegrees + 0.5f;

        private void Tack(Node n, int index, float clear, int direction)
        {
            int steps = (_tackRight - _tackLeft + Headings) % Headings;
            float chord = 2 * _ship.TackRadius * Sin(Step / 2), x = n.X, z = n.Z, least = clear;
            for (int q = 0; q < steps; q++)
            {
                float middle = Course(n.Heading - direction * (q + 0.5f));
                x -= Sin(middle) * chord;
                z -= Cos(middle) * chord;
                float c = _harbour.HullClearance(x, z, Course(n.Heading - direction * (q + 1)));
                if (c < Margin) return;
                least = Math.Min(least, c);
            }
            Add(new Node
            {
                X = x, Z = z, Heading = (sbyte)(((n.Heading - direction * steps) % Headings + Headings) % Headings), Turn = (sbyte)(direction * steps),
                Cost = n.Cost + steps * _ship.TackRadius * Step / _ship.TackSpeed * Dearness(least) + TackCost,
                Wait = BetweenTacks, Need = Unreachable, Next = index, Lee = MostLee,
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

        internal static float Dearness(float clear) => clear < Comfort ? 1 + (Comfort - clear) * (Comfort - clear) / Comfort : 1;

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
                if (_speed[h] > 0) made.Add(new[] { Sin(Course(h)) * _speed[h], Cos(Course(h)) * _speed[h] });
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
            var r = new DockingRoute { Berth = Berths[last], Wind = _wind, Ship = _ship, Harbour = _harbour, Cost = _nodes[start].Cost };
            AddOpening(r, _nodes[start]);
            AddPoint(r, _nodes[start].X, _nodes[start].Z, Course(_nodes[start].Heading), false);
            for (int i = start; _nodes[i].Next >= 0; i = _nodes[i].Next)
            {
                var a = _nodes[i];
                if (a.Turn == 0)
                {
                    var b = _nodes[a.Next];
                    AddPoint(r, b.X, b.Z, Course(b.Heading), false);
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
                    float quarter = Course(a.Heading + direction * (q + 0.25f)), middle = Course(a.Heading + direction * (q + 0.5f));
                    AddPoint(r, x + Sin(quarter) * half, z + Cos(quarter) * half, middle, tack);
                    x += Sin(middle) * whole;
                    z += Cos(middle) * whole;
                    AddPoint(r, x, z, Course(a.Heading + direction * (q + 1)), false);
                }
            }
            r.LeastClearance = r.Points.Min(p => _harbour.HullClearance(p.X, p.Z, p.Heading * Rad));
            return r;
        }

        /// <summary>The turn from the heading she is on, pulled over a little on its way round so that it ends where the rest begins.</summary>
        private void AddOpening(DockingRoute r, Node first)
        {
            var o = _openings[first.Opening];
            float offX = first.Joins ? 0f : first.X - o.X, offZ = first.Joins ? 0f : first.Z - o.Z;
            if (o.Turn != 0f)
            {
                int steps = TurnSteps(o.Turn);
                float x = _fromX, z = _fromZ;
                AddPoint(r, x, z, _fromHeading * Rad, false);
                for (int q = 0; q < steps - 1; q++)
                {
                    TurnOn(ref x, ref z, o.Radius, _fromHeading, o.Turn, q, steps);
                    float share = (q + 1f) / steps;
                    AddPoint(r, x + offX * share, z + offZ * share, (_fromHeading + o.Turn * share) * Rad, false);
                }
            }
            if (!first.Joins) return;
            // Straight from the end of the turn onto the route.
            float dx = first.X - o.X, dz = first.Z - o.Z, course = (float)Math.Atan2(dx, dz);
            int pieces = Math.Max(1, (int)Math.Ceiling(Length(dx, dz) / JoinPiece));
            for (int q = 0; q < pieces; q++)
                AddPoint(r, o.X + dx * q / pieces, o.Z + dz * q / pieces, course, false);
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
    }
}
