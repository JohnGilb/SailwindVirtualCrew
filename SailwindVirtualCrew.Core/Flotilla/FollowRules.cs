using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The water the flagship has sailed, oldest first.</summary>
    public sealed class FollowTrack
    {
        /// <summary>Metres between two points of it, and the length kept.</summary>
        public const float Step = 5f, Keep = 3000f;

        private struct Point { public float X, Z, Sailed; }

        private readonly List<Point> _points = new List<Point>();

        private float _madeUpTo = float.NegativeInfinity;

        public int Count => _points.Count;
        public float Sailed => _points.Count == 0 ? 0f : _points[_points.Count - 1].Sailed;

        public void Clear()
        {
            _points.Clear();
            _madeUpTo = float.NegativeInfinity;
        }

        /// <summary>
        /// A new flagship with no track yet: a made-up stretch astern of her, against her heading, so that her followers'
        /// stations aren't all at the one point where she was first seen (docs/Formations.md, section 5).
        /// </summary>
        public void Seed(float x, float z, float heading, float length)
        {
            Clear();
            float sin = SeaRules.Sin(heading), cos = SeaRules.Cos(heading);
            for (float back = length; back > 0f; back -= Step)
                Add(x - back * sin, z - back * cos);
            Add(x, z);
            _madeUpTo = Sailed;
        }

        /// <summary>That far along (metres sailed), the track is water the flagship has really sailed.</summary>
        public bool IsSailed(float sailed) => sailed >= _madeUpTo;

        /// <summary>As it is now, whatever is added to this one later.</summary>
        public FollowTrack Copy()
        {
            var copy = new FollowTrack();
            copy._points.AddRange(_points);
            copy._madeUpTo = _madeUpTo;
            return copy;
        }

        public void Add(float x, float z)
        {
            float sailed = 0f;
            if (_points.Count > 0)
            {
                var last = _points[_points.Count - 1];
                float d = SeaRules.Far(x - last.X, z - last.Z);
                if (d < Step)
                    return;
                // Nobody looked for a while: straight on, without a hole for those who follow it step by step.
                int steps = Math.Min((int)(d / Step), (int)(Keep / Step));
                for (int i = 1; i < steps; i++)
                {
                    float part = (float)i / steps;
                    _points.Add(new Point { X = last.X + (x - last.X) * part, Z = last.Z + (z - last.Z) * part, Sailed = last.Sailed + d * part });
                }
                sailed = last.Sailed + d;
            }
            _points.Add(new Point { X = x, Z = z, Sailed = sailed });
            while (sailed - _points[0].Sailed > Keep)
                _points.RemoveAt(0);
        }

        /// <summary>The place on the track nearest to her, between two lengths of it (metres sailed), and how far off it she is.</summary>
        public float Nearest(float x, float z, float from, float to, out float off)
        {
            off = float.MaxValue;
            float at = Sailed;
            foreach (var p in _points)
            {
                if (p.Sailed < from || p.Sailed > to)
                    continue;
                float d = SeaRules.Far(p.X - x, p.Z - z);
                if (d >= off)
                    continue;
                off = d;
                at = p.Sailed;
            }
            return at;
        }

        /// <summary>The last time it came this near to a place; -1: never.</summary>
        public float Latest(float x, float z, float within)
        {
            for (int i = _points.Count - 1; i >= 0; i--)
                if (SeaRules.Far(_points[i].X - x, _points[i].Z - z) <= within)
                    return _points[i].Sailed;
            return -1f;
        }

        /// <summary>The place so far along; past the end, straight on along <paramref name="course"/>; before the start, the start.</summary>
        public void At(float sailed, float course, out float x, out float z)
        {
            int i = _points.Count - 1;
            float past = sailed - _points[i].Sailed;
            while (i > 0 && _points[i].Sailed > sailed)
                i--;
            x = _points[i].X;
            z = _points[i].Z;
            if (past <= 0f)
                return;
            x += past * SeaRules.Sin(course);
            z += past * SeaRules.Cos(course);
        }

        /// <summary>Which way the flagship went there; <paramref name="unknown"/> when the track is too short to tell.</summary>
        public float CourseAt(float sailed, float unknown)
        {
            At(Math.Min(sailed, Sailed) - 3 * Step, 0f, out float ax, out float az);
            At(Math.Min(sailed, Sailed), 0f, out float bx, out float bz);
            return SeaRules.Far(bx - ax, bz - az) < 1f ? unknown : SeaRules.Bearing(bx - ax, bz - az);
        }
    }

    public enum FollowState
    {
        /// <summary>Away from the flagship's track: making for the station.</summary>
        Join,
        /// <summary>On the track, at the speed that keeps the station.</summary>
        Track,
        /// <summary>Behind, where a straight line to the station is much shorter than the track.</summary>
        Cut,
        /// <summary>Forward of her station: she goes the flagship's way, slower, and never turns back for it.</summary>
        Ahead,
        /// <summary>The flagship is coming back at her: out of the way, to the side it isn't turning to.</summary>
        Sheer,
        /// <summary>The flagship lies still: abeam of her, across the wind.</summary>
        Stopped,
        /// <summary>At or near her place in the wedge: the flagship's course, corrected for where her place is.</summary>
        Station,
    }

    /// <summary>Keeping station astern of the flagship, on her track (docs/Flotilla.md, Follow me). Once a second.</summary>
    public sealed class FollowRules
    {
        public const float LeastSpacing = 100f, LengthsApart = 4f, SecondsApart = 30f;
        /// <summary>A gap too long or short is closed over this long, by this much speed at most: she is slow to answer.</summary>
        public const float CatchUpSeconds = 80f, MostCorrection = 1.5f;
        public const float OnTrack = 50f, OffTrack = 250f;
        /// <summary>Two speeds, so she doesn't waver between lying to and following.</summary>
        public const float StoppedSpeed = 0.5f, UnderWaySpeed = 0.8f, StoppedSeconds = 15f, UnderWaySeconds = 5f;
        public const float StopOff = 100f;
        private const float TurnBack = 110f, SheerAngle = 50f, SheerSpeed = 2.5f, NearStation = 60f;

        private float _at = -1f, _still, _moving, _sheerCourse;
        private bool _joined, _stopped;
        private int _side, _sheer;

        public FollowState State { get; private set; }
        /// <summary>The compass heading wanted, whatever the wind.</summary>
        public float Steer { get; private set; }
        /// <summary>m/s; infinite: all the sail she can carry.</summary>
        public float Speed { get; private set; }
        /// <summary>Where she is to lie (Stopped), else her station.</summary>
        public float StationX { get; private set; }
        public float StationZ { get; private set; }
        /// <summary>How far along the flagship's track she is, metres sailed; null when she isn't on it.</summary>
        public float? Along => _joined && _at >= 0f ? _at : (float?)null;
        /// <summary>Metres from her to her station, as she would go there.</summary>
        public float Behind { get; private set; }

        public void Reset()
        {
            _flagshipHeading = _flagshipLeeway = null;
            _flagshipTurn = 0f;
            _at = -1f;
            _still = _moving = 0f;
            _joined = _stopped = false;
            _side = _sheer = 0;
        }

        /// <summary>Metres between two ships of the line, from middle to middle.</summary>
        public static float Spacing(float flagshipSpeed, float longestLength) =>
            Math.Max(LeastSpacing, Math.Max(LengthsApart * longestLength, SecondsApart * flagshipSpeed));

        /// <param name="flagshipSpeed">Smoothed.</param>
        /// <param name="track">With at least one point in it.</param>
        /// <param name="place">1 for the first ship in the line.</param>
        /// <param name="spacing">See <see cref="Spacing"/>, with the line's longest ship.</param>
        /// <param name="heldFast">The flagship is moored or anchored.</param>
        /// <param name="windFrom">Where the true wind comes from.</param>
        /// <param name="open">Whether the water at a place is deep enough for her; null: all of it.</param>
        /// <param name="straight">Whether she can go straight to a place; null: always.</param>
        /// <param name="slowing">The most she slows under the flagship's speed to drop back (m/s).</param>
        public void Update(SeaShip me, SeaShip flagship, float flagshipSpeed, FollowTrack track, int place, float spacing,
            bool heldFast, float windFrom, float dt, Func<float, float, bool> open = null, Func<float, float, bool> straight = null,
            float slowing = MostCorrection)
        {
            if (Stops(me, flagship, flagshipSpeed, place, heldFast, windFrom, dt, open))
                return;
            _side = 0;
            _slowing = slowing;

            float behind = place * spacing, station = track.Sailed - behind;
            bool known = _joined && _at >= 0f;
            float at = track.Nearest(me.X, me.Z, known ? _at - 20f : 0f, known ? _at + 40f : float.MaxValue, out float off);
            float gap = track.Sailed - at;
            _joined = off < (_joined ? OffTrack : OnTrack) && gap > 0.3f * behind;
            _at = at;
            track.At(station, flagship.Heading, out float sx, out float sz);
            StationX = sx;
            StationZ = sz;
            float direct = SeaRules.Far(sx - me.X, sz - me.Z);

            if (_joined && Sheer(me, flagship, track, at, spacing, flagshipSpeed))
                return;
            if (_joined)
            {
                State = FollowState.Track;
                Behind = gap - behind;
                track.At(at + Math.Max(40f, 10f * me.Speed), flagship.Heading, out float ax, out float az);
                Steer = SeaRules.Bearing(ax - me.X, az - me.Z);
                Speed = gap > 2f * behind ? float.PositiveInfinity : Wanted(flagshipSpeed, Behind);
                if (Behind > 20f && direct < 0.9f * Behind && (straight == null || straight(sx, sz)))
                {
                    State = FollowState.Cut;
                    Behind = direct;
                    Steer = SeaRules.Bearing(sx - me.X, sz - me.Z);
                    if (direct < NearStation)
                    {
                        // All but there: on the way the flagship went, and never back for it.
                        float went = track.CourseAt(station, flagship.Heading);
                        Behind = (sx - me.X) * SeaRules.Sin(went) + (sz - me.Z) * SeaRules.Cos(went);
                        track.At(station + Math.Max(60f, 10f * me.Speed), flagship.Heading, out ax, out az);
                        Steer = SeaRules.Bearing(ax - me.X, az - me.Z);
                    }
                    Speed = direct > behind ? float.PositiveInfinity : Wanted(flagshipSpeed, Behind);
                }
                return;
            }

            _sheer = 0;
            Behind = direct;
            float dx = sx - me.X, dz = sz - me.Z, course = flagship.Heading;
            if (dx * SeaRules.Sin(course) + dz * SeaRules.Cos(course) < 0f && direct < 300f)
            {
                State = FollowState.Ahead;
                Steer = course;
                Speed = Math.Max(0f, flagshipSpeed - 1f);
                return;
            }
            State = FollowState.Join;
            float lead = flagshipSpeed * Math.Min(60f, direct / Math.Max(1f, me.Speed));
            Steer = SeaRules.Bearing(dx + lead * SeaRules.Sin(course), dz + lead * SeaRules.Cos(course));
            Speed = direct > 150f ? float.PositiveInfinity : Wanted(flagshipSpeed, direct);
        }

        private float _slowing = MostCorrection;

        private float Wanted(float flagship, float behind) =>
            Math.Max(0f, flagship + Math.Max(-_slowing, Math.Min(MostCorrection, behind / CatchUpSeconds)));

        // The flagship lies still or is held fast: she lies to near her. Two speeds, so she doesn't waver.
        private bool Stops(SeaShip me, SeaShip flagship, float flagshipSpeed, int place, bool heldFast, float windFrom, float dt,
            Func<float, float, bool> open)
        {
            _still = flagshipSpeed < StoppedSpeed ? _still + dt : 0f;
            _moving = flagshipSpeed > UnderWaySpeed ? _moving + dt : 0f;
            if (heldFast || _still >= StoppedSeconds)
                _stopped = true;
            else if (_moving >= UnderWaySeconds)
                _stopped = false;
            if (_stopped)
                LieTo(me, flagship, place, windFrom, open);
            return _stopped;
        }

        // ------------------------------------------------------------------ the wedge

        /// <summary>The most she steers off the flagship's course to come to her place sideways (degrees).</summary>
        public const float MostAcross = 25f;
        /// <summary>Further than this from her place (metres, at the least) she makes straight for it.</summary>
        public const float JoinBeyond = 150f;
        /// <summary>
        /// Out of the flagship's way in the wedge: across her path and dropping back (degrees off her course). Further round
        /// than the line's, as a wing ship in the way is usually one the flagship has turned towards, close by.
        /// </summary>
        private const float WedgeSheerAngle = 110f;
        /// <summary>Nearer the wind than this, a heading is taken to need a tack.</summary>
        private const float SheerClearOfWind = 45f;
        /// <summary>How far ahead the flagship's turn is foreseen (seconds), and how much of it at most (degrees).</summary>
        private const float ForeseenSeconds = 40f, ForeseenTurn = 120f;
        /// <summary>What a change of tack is reckoned to cost, in metres of room: it takes long, and swings her bow through the wind.</summary>
        private const float TackCost = 40f;

        /// <summary>Metres between the two at the closest in the next <see cref="ForeseenSeconds"/>: she straight on, the flagship going on round.</summary>
        public static float Passing(float x, float z, float heading, float speed, float flagshipX, float flagshipZ, float course, float flagshipSpeed, float turnRate)
        {
            // Where they are now doesn't count: all headings share it.
            float least = float.MaxValue, sin = SeaRules.Sin(heading), cos = SeaRules.Cos(heading);
            float fx = flagshipX, fz = flagshipZ;
            const float step = 2f;
            for (float t = step; t <= ForeseenSeconds; t += step)
            {
                float turned = Math.Max(-ForeseenTurn, Math.Min(ForeseenTurn, turnRate * t));
                fx += flagshipSpeed * step * SeaRules.Sin(course + turned);
                fz += flagshipSpeed * step * SeaRules.Cos(course + turned);
                least = Math.Min(least, SeaRules.Far(x + speed * t * sin - fx, z + speed * t * cos - fz));
            }
            return least;
        }

        // The sailable heading that keeps her clearest of the flagship, a change of tack counted against it.
        private static float WayOut(float heading, float speed, float windFrom, Func<float, float, float> clear)
        {
            float now = RemoteCourse.Delta(heading, windFrom), best = heading, bestRoom = float.MinValue;
            for (int i = 0; i < 36; i++)
            {
                float h = i * 10f, off = RemoteCourse.Delta(h, windFrom);
                if (Math.Abs(off) < SheerClearOfWind)
                    continue;
                float room = clear(h, speed) - (off * now < 0f ? TackCost : 0f) - Math.Abs(RemoteCourse.Delta(heading, h)) * 0.1f;
                if (room > bestRoom)
                {
                    bestRoom = room;
                    best = h;
                }
            }
            return best;
        }

        /// <summary>The flagship is turning, degrees a second.</summary>
        private const float TurningRate = 1f;
        /// <summary>The swell throws her sideways every few seconds: how far her course lies off her heading is averaged over this long.</summary>
        private const float LeewaySeconds = 15f;
        private float? _flagshipHeading, _flagshipLeeway;
        private float _flagshipTurn;

        /// <summary>
        /// Keeping her place in the wedge (docs/Formations.md, section 3): laid out from where the flagship is, along
        /// <paramref name="axis"/>, not along her track. Once a second, as <see cref="Update"/>.
        /// </summary>
        /// <param name="flagship">As she was when <paramref name="me"/> was, for a ship whose time is made up.</param>
        public void UpdateWedge(SeaShip me, SeaShip flagship, float flagshipSpeed, float axis, int place, float spacing,
            bool heldFast, float windFrom, float dt, Func<float, float, bool> open = null)
        {
            _joined = false;
            _at = -1f;
            if (Stops(me, flagship, flagshipSpeed, place, heldFast, windFrom, dt, open))
            {
                _sheer = 0;
                return;
            }
            _side = 0;
            _slowing = FormationRules.FoldSlowing;

            FormationRules.Station(flagship.X, flagship.Z, axis, place, spacing, out float sx, out float sz);
            StationX = sx;
            StationZ = sz;
            // Her course without the swell in it: at 4 m/s a wave swings it by 20 degrees while her bow stays where it is. Taken for
            // a turn, that has the whole wedge get out of the way of a flagship sailing straight on.
            if (flagship.Speed > FormationAxis.Moving)
            {
                float leeway = RemoteCourse.Delta(flagship.Heading, SeaRules.Bearing(flagship.VelocityX, flagship.VelocityZ));
                _flagshipLeeway = _flagshipLeeway.HasValue
                    ? RemoteCourse.Delta(0f, _flagshipLeeway.Value + RemoteCourse.Delta(_flagshipLeeway.Value, leeway) * (1f - (float)Math.Exp(-dt / LeewaySeconds)))
                    : leeway;
            }
            else
                _flagshipLeeway = null;
            float course = RemoteCourse.Compass(flagship.Heading + (_flagshipLeeway ?? 0f));
            // Which way she is turning, degrees a second, by her bow, smoothed: a ship ahead keeps out of the turn.
            if (_flagshipHeading.HasValue && dt > 0f)
                _flagshipTurn += (RemoteCourse.Delta(_flagshipHeading.Value, flagship.Heading) / dt - _flagshipTurn) * Math.Min(1f, dt / 5f);
            _flagshipHeading = flagship.Heading;
            float sin = SeaRules.Sin(course), cos = SeaRules.Cos(course);
            float dx = sx - me.X, dz = sz - me.Z, direct = SeaRules.Far(dx, dz);
            float along = dx * sin + dz * cos, across = dx * cos - dz * sin;
            Behind = along;

            // In the flagship's way, as she turns now: the heading that keeps her clearest, kept while it does.
            float lane = me.HalfLength + flagship.HalfLength + SeaRules.ActUnder;
            float flagshipX = flagship.X, flagshipZ = flagship.Z, flagshipGoes = Math.Max(flagshipSpeed, 1f);
            // Whether the flagship goes on round or straightens up isn't known: the worse of the two.
            float Clear(float h, float v) => Math.Min(Passing(me.X, me.Z, h, v, flagshipX, flagshipZ, course, flagshipGoes, _flagshipTurn),
                Passing(me.X, me.Z, h, v, flagshipX, flagshipZ, course, flagshipGoes, 0f));
            float mySpeed = Math.Max(me.Speed, SheerSpeed);
            bool near = SeaRules.Far(me.X - flagship.X, me.Z - flagship.Z) < 3f * spacing;
            // Two lanes, so that she doesn't waver between sheering and keeping her place.
            if (near && Clear(_sheer != 0 ? _sheerCourse : me.Heading, mySpeed) < lane + 20f)
            {
                float way = WayOut(me.Heading, mySpeed, windFrom, Clear);
                // Another way only if it is clearly better: changing her mind turns her about.
                if (_sheer == 0 || Clear(way, mySpeed) > Clear(_sheerCourse, mySpeed) + 20f)
                    _sheerCourse = way;
                _sheer = 1;
            }
            else if (_sheer != 0 && (!near || Clear(_sheerCourse, mySpeed) >= lane + 30f && Clear(me.Heading, mySpeed) >= lane + 30f))
                _sheer = 0;
            if (_sheer != 0)
            {
                State = FollowState.Sheer;
                Steer = _sheerCourse;
                Speed = float.PositiveInfinity;
                return;
            }

            float lead = Math.Max(80f, 15f * Math.Max(me.Speed, flagshipSpeed));
            float toward = (float)(Math.Atan2(across, lead) * 180 / Math.PI);
            if (along < 0f)
            {
                // Past her place: the flagship's way, slower, and never back for it. Twice as keen as catching up: forward of
                // her place she is nearer the flagship's beam, where the flagship turns into her.
                State = FollowState.Ahead;
                Steer = RemoteCourse.Compass(course + Math.Max(-MostAcross, Math.Min(MostAcross, toward)));
                Speed = Wanted(flagshipSpeed, 2f * along);
                return;
            }
            if (direct > Math.Max(JoinBeyond, spacing))
            {
                State = FollowState.Join;
                float ahead = flagshipSpeed * Math.Min(60f, direct / Math.Max(1f, me.Speed));
                Steer = SeaRules.Bearing(dx + ahead * sin, dz + ahead * cos);
                Speed = float.PositiveInfinity;
                return;
            }
            State = FollowState.Station;
            Steer = RemoteCourse.Compass(course + Math.Max(-MostAcross, Math.Min(MostAcross, toward)));
            Speed = Wanted(flagshipSpeed, along);
        }

        // The flagship is coming back at her: out to the side away from the turn, and keep her way on.
        private bool Sheer(SeaShip me, SeaShip flagship, FollowTrack track, float at, float spacing, float flagshipSpeed)
        {
            float course = _sheer != 0 ? _sheerCourse : track.CourseAt(at + 2 * FollowTrack.Step, flagship.Heading);
            float turned = RemoteCourse.Delta(course, flagship.Heading);
            float dx = me.X - flagship.X, dz = me.Z - flagship.Z;
            bool coming = Math.Abs(turned) > TurnBack && SeaRules.Far(dx, dz) < 2f * spacing
                && Math.Abs(RemoteCourse.Delta(flagship.Heading, SeaRules.Bearing(dx, dz))) < 120f;
            if (!coming)
            {
                _sheer = 0;
                return false;
            }
            if (_sheer == 0)
            {
                _sheer = turned > 0f ? -1 : 1;
                _sheerCourse = course;
            }
            State = FollowState.Sheer;
            Steer = RemoteCourse.Compass(_sheerCourse + _sheer * SheerAngle);
            Speed = Math.Max(SheerSpeed, flagshipSpeed);
            return true;
        }

        private void LieTo(SeaShip me, SeaShip flagship, int place, float windFrom, Func<float, float, bool> open)
        {
            State = FollowState.Stopped;
            float x = SeaRules.Sin(windFrom + 90f), z = SeaRules.Cos(windFrom + 90f);
            float across = (me.X - flagship.X) * x + (me.Z - flagship.Z) * z;
            if (_side == 0 || across * _side < -30f)
                _side = across >= 0f ? 1 : -1;
            float off = StopOff * place + me.HalfLength + flagship.HalfLength;
            StationX = flagship.X + _side * off * x;
            StationZ = flagship.Z + _side * off * z;
            if (open != null && !open(StationX, StationZ))
            {
                float ox = flagship.X - _side * off * x, oz = flagship.Z - _side * off * z;
                bool other = open(ox, oz);
                // Neither side will do: where she is.
                StationX = other ? ox : me.X;
                StationZ = other ? oz : me.Z;
            }
            float dx = StationX - me.X, dz = StationZ - me.Z;
            Behind = SeaRules.Far(dx, dz);
            Steer = Behind < 1f ? me.Heading : SeaRules.Bearing(dx, dz);
            Speed = Math.Max(0f, Math.Min(4f, (Behind - 60f) / 60f));
        }
    }
}
