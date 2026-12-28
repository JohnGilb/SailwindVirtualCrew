using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>How a run in to the berth went wrong.</summary>
    public enum DockingFailure
    {
        None,
        /// <summary>Lost all her way before the berth: a stalled tack, or too little way to coast in.</summary>
        StoppedShort,
        /// <summary>Under sail, but making no headway along the route.</summary>
        NoHeadway,
        OffRoute,
        NeverReachedRoute,
        /// <summary>Fast on the ground, or against something.</summary>
        Aground,
        /// <summary>Past the berth without the lines ordered.</summary>
        Overshot,
    }

    /// <summary>
    /// The docking rules (docs/AutoDocking.md): what to steer, when to strike sail, when to order the lines, when to give up.
    /// Step it with her place and speed; it answers with orders, and the caller carries them out. Positions are metres from
    /// the island, headings compass degrees.
    /// </summary>
    public sealed class DockingHelm
    {
        /// <summary>She coasts in only over the last of the route; the prediction isn't asked before this.</summary>
        private const float StrikeWithin = 320f, CoastWithin = 200f;
        /// <summary>The lines are ordered this far before the spot where she should stop: the crew need a moment.</summary>
        private const float LinesAhead = 8f;
        private const float MostOffRoute = 40f, JoinedWithin = 15f;
        /// <summary>She isn't on the route while she heads elsewhere: crossing it, or still coming about for it.</summary>
        private const float JoinedHeading = 45f;
        /// <summary>On the route, she is looked for no further ahead than this: it may cross itself.</summary>
        private const float LookFor = 100f;

        private readonly RoutePoint[] _p;
        private readonly float[] _along;          // metres along the route at each point
        private readonly float[] _path;           // her heading every 2 m as she will really sail it: she cuts across small wiggles
        private readonly float _ax, _az, _ah, _fx, _fz, _arriveSpeed;
        private readonly DockingShip _ship;
        private readonly DockingHarbour _harbour;
        /// <summary>Bound out to sea, not in to a berth: no sail to strike, no lines to order.</summary>
        private readonly bool _outward;
        private DockingWind _wind;

        private float _tackHeading = float.NaN, _stuck, _at, _best, _bestAt, _lost, _aground, _lastTime;
        private int _tackEnd;
        private bool _gather, _joined;

        // ---- orders, read after each Step
        /// <summary>The heading to steer.</summary>
        public float Order { get; private set; }
        /// <summary>Strike all sail now (true for one step).</summary>
        public bool StrikeNow { get; private set; }
        /// <summary>Order the lines now; repeated until <see cref="LinesOrdered"/>.</summary>
        public bool LinesNow { get; private set; }

        // ---- how it goes
        public DockingFailure Failure { get; private set; }
        public bool Struck { get; private set; }
        public bool Ordered { get; private set; }
        public bool Joined => _joined;
        /// <summary>She is on the route, or heads along it: not still coming about for it. Only then does being off it mean anything.</summary>
        public bool Following { get; private set; }
        public bool Tacking => !float.IsNaN(_tackHeading);
        public int Tacks { get; private set; }
        /// <summary>Metres to where the helm goes over for the next tack of the route; infinite when there is none to come.</summary>
        public float ToTack { get; private set; } = float.PositiveInfinity;
        /// <summary>The side the wind will be on after the next tack: +1 starboard, -1 port.</summary>
        public int TackSide { get; private set; }
        /// <summary>The route point she has reached.</summary>
        public int Index { get; private set; }
        public float Total { get; }
        public float Remaining { get; private set; }
        public float OffRoute { get; private set; }
        public float MostOff { get; private set; }
        /// <summary>The same with its side: metres she lies to the right of the route (negative: left), and the way it goes there.</summary>
        public float Side { get; private set; }
        public float LegHeading { get; private set; }
        /// <summary>Metres past the arrival spot along the arrival heading (negative: still to go), and to its right.</summary>
        public float Along { get; private set; }
        public float OffLine { get; private set; }
        /// <summary>Her speed when the lines were ordered; -1 before.</summary>
        public float SpeedAtLines { get; private set; } = -1f;
        public float StruckAt { get; private set; }
        /// <summary>What was ordered and when, for the log and the report.</summary>
        public List<string> Log { get; } = new List<string>();

        public DockingHelm(DockingRoute route, float arriveSpeed = 1f)
            : this(route.Points.ToArray(), route.Ship, route.Harbour, route.Wind, route.Berth.ArriveX, route.Berth.ArriveZ, route.Berth.ArriveHeading)
        {
            _arriveSpeed = arriveSpeed;
        }

        /// <summary>For the way out of harbour, from where she has steerage way: the same rules along the route, with no berth at its end.</summary>
        internal DockingHelm(DepartureRoute route)
            : this(Sailed(route), route.Ship, route.Harbour, route.Wind, route.Points[route.Points.Count - 1].X,
                route.Points[route.Points.Count - 1].Z, route.Points[route.Points.Count - 1].Heading)
        {
            _outward = true;
        }

        /// <summary>
        /// For a ship that is helped along (docs/Flotilla.md): she steers from the first moment, so the opening is followed as the
        /// line it makes rather than by the clock.
        /// </summary>
        public static DockingHelm Outward(DepartureRoute route) => new DockingHelm(new DepartureRoute
        {
            Start = route.Start, Opening = route.Opening, Points = route.Points, Length = route.Length, Wind = route.Wind, Ship = route.Ship, Harbour = route.Harbour,
        });

        // The route from where the opening leaves her; there are always two points to it.
        private static RoutePoint[] Sailed(DepartureRoute route)
        {
            var points = route.Points.Skip(Math.Max(0, route.OpeningPoints - 1)).ToList();
            if (points.Count == 1)
            {
                var p = points[0];
                p.X += Sin(p.Heading) * 20f;
                p.Z += Cos(p.Heading) * 20f;
                points.Add(p);
            }
            return points.ToArray();
        }

        private DockingHelm(RoutePoint[] points, DockingShip ship, DockingHarbour harbour, DockingWind wind, float endX, float endZ, float endHeading)
        {
            _p = points;
            _ship = ship;
            _harbour = harbour;
            _wind = wind;
            _along = new float[_p.Length];
            for (int i = 1; i < _p.Length; i++)
                _along[i] = _along[i - 1] + Length(_p[i].X - _p[i - 1].X, _p[i].Z - _p[i - 1].Z);
            Total = Remaining = _along[_p.Length - 1];
            _ax = endX;
            _az = endZ;
            _ah = endHeading;
            _fx = Sin(_ah);
            _fz = Cos(_ah);
            _path = new float[(int)(Total / 2) + 2];
            for (int i = 0; i < _path.Length; i++)
            {
                PointAt(i * 2f - 15, out float x0, out float z0);
                PointAt(i * 2f + 15, out float x1, out float z1);
                _path[i] = Bearing(x1 - x0, z1 - z0);
            }
            Order = _p[0].Heading;
        }

        /// <summary>Off the route and standing on to something she would hit.</summary>
        private const float Astray = 15f, DangerAhead = 160f, DangerBeside = 240f;

        /// <summary>
        /// She is off the route, mostly set to leeward of it, and would run into something before long, standing on as she heads or
        /// keeping as far off the route as she is now. The route can't be trusted to take her clear any more. (She may be off a
        /// route she has never been on: one planned a little to windward of her.)
        /// </summary>
        public bool StandsIntoDanger(float x, float z, float yaw) => StandsIntoDanger(x, z, yaw, float.PositiveInfinity);

        /// <summary>The same for a ship at this speed.</summary>
        /// <param name="speed">
        /// For a ship that is helped along: the slower she goes, the less far on it counts, and it counts that she is being brought
        /// onto the route. At rest off its start, Brigador was stopped for rocks 104 m on that the route led clear of (2026-12-27).
        /// </param>
        public bool StandsIntoDanger(float x, float z, float yaw, float speed)
        {
            DangerNote = null;
            if (!MayStray) return false;
            if (HeadsForDanger(x, z, yaw, speed)) return true;
            if (!Following) return false;
            PointAt(_at, out float x0, out float z0);
            float limit = Limit(x, z, yaw);
            float ahead = Reach(DangerBeside, speed), dx = x - x0, dz = z - z0;
            for (float d = 0; d <= ahead; d += 8f)
            {
                float still = float.IsInfinity(speed) ? 1f : Math.Max(0f, 1f - _nearing * d / Math.Max(0.3f, speed) / Math.Max(1f, OffRoute));
                PointAt(_at + d, out float x1, out float z1);
                x1 += dx * still;
                z1 += dz * still;
                int u = Index;
                while (u < _p.Length - 1 && _along[u] < _at + d) u++;
                float clear = _harbour.HullClearance(x1, z1, _p[u].Heading * (float)(Math.PI / 180));
                if (clear < limit)
                {
                    DangerNote = "keeping " + OffRoute.ToString("F0") + " m off the route, " + d.ToString("F0") + " m on at " + x1.ToString("F0") + ", "
                        + z1.ToString("F0") + " heading " + _p[u].Heading.ToString("F0") + " (" + clear.ToString("F1") + " m clear)";
                    return true;
                }
            }
            return false;
        }

        /// <summary>What <see cref="StandsIntoDanger"/> last found, for the log; null when nothing.</summary>
        public string DangerNote { get; private set; }

        /// <summary>She is off the route, and on the heading she is on she would run into something before long.</summary>
        public bool HeadsForDanger(float x, float z, float yaw) => HeadsForDanger(x, z, yaw, float.PositiveInfinity);

        private bool HeadsForDanger(float x, float z, float yaw, float speed)
        {
            if (!MayStray) return false;
            float limit = Limit(x, z, yaw), ahead = Reach(DangerAhead, speed);
            for (float d = 8f; d <= ahead; d += 8f)
            {
                float clear = _harbour.HullClearance(x + Sin(yaw) * d, z + Cos(yaw) * d, yaw * (float)(Math.PI / 180));
                if (clear < limit)
                {
                    DangerNote = "heading " + yaw.ToString("F0") + ", " + OffRoute.ToString("F0") + " m off the route, " + d.ToString("F0") + " m ahead at "
                        + (x + Sin(yaw) * d).ToString("F0") + ", " + (z + Cos(yaw) * d).ToString("F0") + " (" + clear.ToString("F1") + " m clear)";
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Less clear than this is danger: 1 m, or 0.5 m less than she has where she is, should she be nearer than that already. The
        /// reading of the harbour is for low water: she may float where it has her aground, as Brigador lay at anchor at Eastwind
        /// (2026-12-21), and was stopped for it whenever she got under way.
        /// </summary>
        /// Wholly over it by the reading (her middle line on it: as little clear as it ever reads), nothing ahead counts.
        private float Limit(float x, float z, float yaw) => Math.Min(1f, _harbour.HullClearance(x, z, yaw * (float)(Math.PI / 180)) - 0.5f);

        // How far on danger counts at this speed: what she covers in the time it takes to bring her round, and her own length or so.
        private static float Reach(float most, float speed) => Math.Min(most, 24f + 45f * Math.Max(0f, speed));

        // How fast she gets nearer the route, m/s (0 when she doesn't), measured over a couple of seconds.
        private const float NearingOver = 2f;
        private float _nearing, _nearingFrom, _nearingAt = float.NaN;

        private void WatchNearing(float time)
        {
            if (float.IsNaN(_nearingAt) || time - _nearingAt >= NearingOver)
            {
                if (!float.IsNaN(_nearingAt)) _nearing = Math.Max(0f, (_nearingFrom - OffRoute) / (time - _nearingAt));
                _nearingFrom = OffRoute;
                _nearingAt = time;
            }
        }

        private bool MayStray => _harbour != null && !Struck && !Tacking && OffRoute >= Astray && (_outward || Remaining >= DangerAhead);

        /// <summary>The wind as it is now. The route stays; only the prediction and the closest course follow it.</summary>
        public void SetWind(DockingWind wind) => _wind = wind;

        private static float Sin(float d) => (float)Math.Sin(d * Math.PI / 180);
        private static float Cos(float d) => (float)Math.Cos(d * Math.PI / 180);
        private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);
        private static float Bearing(float x, float z) => (float)(Math.Atan2(x, z) * 180 / Math.PI);
        private static float Sign(float v) => v >= 0 ? 1 : -1;
        private static string F(float v, string f) => v.ToString(f, CultureInfo.InvariantCulture);

        /// <summary>The way from one heading to another, -180 to 180.</summary>
        public static float Delta(float from, float to)
        {
            float d = (to - from) % 360f;
            if (d < 0) d += 360f;
            return d > 180f ? d - 360f : d;
        }

        /// <summary>The point this far along the route; beyond its ends, straight on.</summary>
        internal void PointAt(float s, out float x, out float z)
        {
            int n = _p.Length;
            if (s >= Total)
            {
                x = _p[n - 1].X + _fx * (s - Total);
                z = _p[n - 1].Z + _fz * (s - Total);
                return;
            }
            if (s <= 0)
            {
                x = _p[0].X + Sin(_p[0].Heading) * s;
                z = _p[0].Z + Cos(_p[0].Heading) * s;
                return;
            }
            int u = 0;
            while (u < n - 2 && _along[u + 1] < s) u++;
            float k = (s - _along[u]) / Math.Max(0.01f, _along[u + 1] - _along[u]);
            x = _p[u].X + (_p[u + 1].X - _p[u].X) * k;
            z = _p[u].Z + (_p[u + 1].Z - _p[u].Z) * k;
        }

        /// <summary>Her speed on arrival if sail is struck now, <paramref name="at"/> metres along the route.</summary>
        public float Carry(float at, float speed, float yaw)
        {
            int i = Math.Max(0, Math.Min(_path.Length - 1, (int)(at / 2)));
            float v = speed * (float)Math.Exp(-_ship.TurnDrag * Math.Abs(Delta(yaw, _path[i])));
            float t = 0, wind = _ship.WindDrag * _wind.Speed * _wind.Speed / 64f;
            for (; i < _path.Length - 1; i++)
            {
                float k = _ship.Drag + _ship.TurnDrag * Math.Abs(Delta(_path[i], _path[i + 1])) / 2f + wind * Cos(Delta(_path[i], _wind.From)) / (v * v);
                // The sails still draw while the crew furl them.
                if (t < 3.5f) k = 0;
                else if (t < 7f) k *= 0.5f;
                v *= (float)Math.Exp(-k * 2f);
                if (v < 0.15f) return 0;
                t += 2f / v;
            }
            return v;
        }

        /// <summary>The route is about to point closer to the wind than she can sail, with no tack to come: she has to coast it.</summary>
        private bool MustCoast(float at, float speed)
        {
            if (Remaining > CoastWithin) return false;
            for (int u = Index; u < _p.Length && _along[u] < at + 2f * speed; u++)
                if (Math.Abs(Delta(_p[u].Heading, _wind.From)) < _wind.Limit - 2f) return true;
            return false;
        }

        /// <summary>One step, <paramref name="time"/> seconds since the start.</summary>
        public void Step(float time, float x, float z, float yaw, float speed)
        {
            StrikeNow = LinesNow = false;
            if (Failure != DockingFailure.None) return;
            float dt = time - _lastTime;
            _lastTime = time;

            // Where she is on the route: the nearest point, never going back.
            float off = 1e9f, at = 0;
            int nearest = Index;
            float furthest = _joined ? Math.Max(_at, _along[Index]) + LookFor : float.PositiveInfinity;
            for (int u = Index; u < Math.Min(_p.Length - 1, Index + 25) && (u == Index || _along[u] < furthest); u++)
            {
                float dx = _p[u + 1].X - _p[u].X, dz = _p[u + 1].Z - _p[u].Z, l = dx * dx + dz * dz;
                float k = l < 1e-6f ? 0 : Math.Max(0, Math.Min(1, ((x - _p[u].X) * dx + (z - _p[u].Z) * dz) / l));
                float d = Length(_p[u].X + dx * k - x, _p[u].Z + dz * k - z);
                if (d >= off - 0.01f) continue;
                off = d;
                nearest = u;
                at = _along[u] + (float)Math.Sqrt(l) * k;
                if (l < 1e-6f) continue;
                Side = ((x - _p[u].X) * dz - (z - _p[u].Z) * dx) / (float)Math.Sqrt(l);
                LegHeading = Bearing(dx, dz);
            }
            Index = nearest;
            _at = at;
            OffRoute = off;
            WatchNearing(time);
            Remaining = Total - at;
            Along = (x - _ax) * _fx + (z - _az) * _fz;
            OffLine = (x - _ax) * _fz - (z - _az) * _fx;
            if (!_joined && off < JoinedWithin && Math.Abs(Delta(yaw, _p[nearest].Heading)) < JoinedHeading)
            {
                _joined = true;
                _best = at;
                _bestAt = time;
            }
            if (_joined && !Ordered) MostOff = Math.Max(MostOff, off);

            Steer(at, x, z, yaw, speed);
            LookForTack(at, yaw, speed);

            // Strike sail where the way she carries brings her in at the wanted speed.
            if (!_outward && !Struck && !Tacking && Remaining < StrikeWithin && (Carry(at, speed, yaw) >= _arriveSpeed || MustCoast(at, speed)))
            {
                Struck = StrikeNow = true;
                StruckAt = Remaining;
                Log.Add("struck sail " + F(Remaining, "0") + " m out at " + F(speed, "0.00") + " m/s");
            }
            if (!_outward && !Ordered && Along > -LinesAhead && Remaining < 30) LinesNow = true;

            // Give up as soon as it is plain she won't make it.
            _stuck = speed < 0.15f && !Ordered ? _stuck + dt : 0;
            // Standing nearly still with no water under her, she won't get off by herself.
            _aground = speed < 0.4f && !Ordered && _harbour != null && (_outward || Remaining > 60) && _harbour.HullClearance(x, z, yaw * (float)(Math.PI / 180)) < 1.5f
                ? _aground + dt : 0;
            Following = _joined || Math.Abs(Delta(yaw, _p[nearest].Heading)) < JoinedHeading;
            _lost = _joined && !Ordered && off > MostOffRoute ? _lost + dt : 0;
            if (at > _best + 10)
            {
                _best = at;
                _bestAt = time;
            }
            if (!_outward && Along > 45 && Remaining < 30) Fail(DockingFailure.Overshot);
            else if (_aground > 8) Fail(DockingFailure.Aground);
            else if (_stuck > 25) Fail(DockingFailure.StoppedShort);
            else if (!_joined && time > 240) Fail(DockingFailure.NeverReachedRoute);
            else if (_lost > 20) Fail(DockingFailure.OffRoute);
            else if (_joined && !Ordered && !Struck && time - _bestAt > 120) Fail(DockingFailure.NoHeadway);
        }

        private void Fail(DockingFailure why)
        {
            Failure = why;
            Log.Add("gave up: " + why + ", " + F(Remaining, "0") + " m to go");
        }

        /// <summary>The crew have taken the order to moor.</summary>
        public void LinesOrdered(float yaw, float speed)
        {
            Ordered = true;
            SpeedAtLines = speed;
            Log.Add("lines ordered at " + F(Along, "0.0") + " m, speed " + F(speed, "0.00") + ", yaw " + F(yaw, "0") + " (wanted " + F(_ah, "0")
                + "), off line " + F(OffLine, "0.0") + " m");
        }

        private void Steer(float at, float x, float z, float yaw, float speed)
        {
            int n = _p.Length;
            if (Tacking)
            {
                Order = _tackHeading;
                if (Math.Abs(Delta(yaw, _tackHeading)) < 12)
                {
                    _tackHeading = float.NaN;
                    _gather = true;
                    Index = Math.Max(Index, Math.Min(n - 2, _tackEnd));
                }
                return;
            }

            // A tack coming up is ordered whole.
            int tack = -1;
            for (int u = Index; _joined && u < n && _along[u] < at + TackAhead(speed); u++)
                if (_p[u].Tack) { tack = u; break; }
            if (tack >= 0)
            {
                int end = TackEnd(tack, out float onto);
                if (Math.Abs(Delta(yaw, onto)) > 40)
                {
                    _tackHeading = Order = onto;
                    _tackEnd = end;
                    Tacks++;
                    Log.Add("tack " + Tacks + " to " + F(onto, "0") + " begun at " + F(speed, "0.00") + " m/s, " + F(Remaining, "0") + " m to go");
                    return;
                }
            }

            // Otherwise steer for a point ahead on the route, but never past the start of the next tack.
            float look = Remaining < 80 ? Math.Max(18f, speed * 7f) : Math.Max(25f, speed * 9f);
            float aim = at + look, legHeading = 0;
            bool capped = false;
            for (int u = Index + 1; u < n && _along[u] < aim + 1; u++)
                if (_p[u].Tack)
                {
                    capped = true;
                    legHeading = _p[u - 1].Heading;
                    aim = _along[u - 1];
                    break;
                }
            PointAt(aim, out float tx, out float tz);
            Order = capped && aim - at < 20f ? legHeading : Bearing(tx - x, tz - z);

            if (!Struck && (_outward || Remaining > 60)) KeepOffTheWind(yaw, speed);
            if (_outward) return;
            if (Remaining < 10 || Along > -10 && Remaining < 40) Order = _ah;
        }

        /// <summary>The helm goes over this far before the route turns.</summary>
        private static float TackAhead(float speed) => 4f + speed * 1.5f;

        /// <summary>The last point of the tack that starts at a point, and the heading it comes out on.</summary>
        private int TackEnd(int tack, out float onto)
        {
            int n = _p.Length, end = tack;
            while (end + 1 < n && _p[end + 1].Tack || end + 2 < n && _p[end + 2].Tack) end++;
            onto = _p[Math.Min(n - 1, end + 1)].Heading;
            return end;
        }

        /// <summary>Looks ahead for the next tack, for the crew to have the sails ready.</summary>
        private void LookForTack(float at, float yaw, float speed)
        {
            ToTack = float.PositiveInfinity;
            if (!_joined || Tacking || Struck) return;
            for (int u = Index; u < _p.Length; u++)
            {
                if (!_p[u].Tack) continue;
                int end = TackEnd(u, out float onto);
                // The tail of the one she has just made is no new tack.
                if (Math.Abs(Delta(yaw, onto)) > 40)
                {
                    ToTack = Math.Max(0f, _along[u] - at - TackAhead(speed));
                    TackSide = Delta(onto, _wind.From) >= 0 ? 1 : -1;
                    return;
                }
                u = end;
            }
        }

        /// <summary>Under sail: stay on the leg's side of the wind and don't pinch; after a tack, gather speed first.</summary>
        private void KeepOffTheWind(float yaw, float speed)
        {
            // Angles here are from a heading to the wind's eye.
            float wind = _wind.From, limit = _wind.Limit + (_gather ? 8f : 0f), widest = Math.Max(110f, limit + 30f);
            if (speed > 2.8f) _gather = false;
            float leg = Delta(_p[Index].Heading, wind), now = Delta(yaw, wind), ordered = Delta(Order, wind);
            float side = Math.Abs(leg) < 100 ? Sign(leg) : Sign(now);
            if (Math.Abs(leg) < _wind.Limit + 25f && (side * ordered < limit || side * ordered > widest))
                Order = wind - side * (side * ordered < limit ? limit : widest);
            else if (Math.Abs(ordered) < limit)
                Order = wind - side * limit;

            // Where she mustn't tack, a turn whose short way leads through the wind goes the long way round.
            ordered = Delta(Order, wind);
            if (!_wind.MayTack && Sign(now) != Sign(ordered) && Math.Abs(now) + Math.Abs(ordered) < 180f)
                Order = yaw - Sign(now) * 90f;
        }
    }
}
