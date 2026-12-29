using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// A ship's push from her sails by where the apparent wind comes from: newtons (and newton metres about her centre of
    /// mass) for each m/s of it, which is how the game's sails work. One entry every 5°, from dead ahead clockwise.
    /// </summary>
    public sealed class SailPush
    {
        public const int Count = 72;
        public const float Step = 360f / Count;
        /// <summary>Forward, to starboard, and turning her bow to starboard.</summary>
        public readonly float[] Forward = new float[Count], Side = new float[Count], Turn = new float[Count];
        /// <summary>
        /// Heeling her to starboard (N·m), and the forward push times its height over her centre of mass (N·m): heeled, the sails
        /// drive from out to leeward, which turns her bow to windward by that times the sine of the heel.
        /// </summary>
        public readonly float[] Heel = new float[Count], Lean = new float[Count];

        public void Add(SailPush other, float share)
        {
            for (int i = 0; i < Count; i++)
            {
                Forward[i] += other.Forward[i] * share;
                Side[i] += other.Side[i] * share;
                Turn[i] += other.Turn[i] * share;
                Heel[i] += other.Heel[i] * share;
                Lean[i] += other.Lean[i] * share;
            }
        }

        /// <summary>A mix of two: <paramref name="share"/> of <paramref name="b"/>, the rest of <paramref name="a"/>.</summary>
        public static SailPush Blend(SailPush a, SailPush b, float share)
        {
            var mix = new SailPush();
            mix.Add(a, 1f - share);
            mix.Add(b, share);
            return mix;
        }

        /// <summary>The push in an apparent wind of <paramref name="speed"/> m/s from <paramref name="angle"/> degrees off the bow.</summary>
        public void At(float angle, float speed, out float forward, out float side, out float turn)
        {
            float at = angle / Step % Count;
            if (at < 0) at += Count;
            int i = (int)at % Count, j = (i + 1) % Count;
            float k = at - (int)at;
            forward = speed * (Forward[i] + (Forward[j] - Forward[i]) * k);
            side = speed * (Side[i] + (Side[j] - Side[i]) * k);
            turn = speed * (Turn[i] + (Turn[j] - Turn[i]) * k);
        }

        /// <summary>The heeling moment and the leaned drive (<see cref="Heel"/>, <see cref="Lean"/>) in that wind.</summary>
        public void Heeling(float angle, float speed, out float heel, out float lean)
        {
            float at = angle / Step % Count;
            if (at < 0) at += Count;
            int i = (int)at % Count, j = (i + 1) % Count;
            float k = at - (int)at;
            heel = speed * (Heel[i] + (Heel[j] - Heel[i]) * k);
            lean = speed * (Lean[i] + (Lean[j] - Lean[i]) * k);
        }
    }

    /// <summary>
    /// How the game moves a ship, from the numbers on the vessel itself, so it holds for any ship, modded ones too. No waves;
    /// she heels as her sails press her (<see cref="HeelStiffness"/>), which costs her helm. SI units, degrees for angles.
    /// </summary>
    public sealed class ShipModel
    {
        public float Mass = 1f, YawInertia = 1f;
        /// <summary>
        /// The water's drag, as a deceleration for each m/s. Ahead it is <see cref="HullDrag"/> × (2 + v²) (the game's HullDrag),
        /// or <see cref="FixedDrag"/> at any speed on a hull without that part.
        /// </summary>
        public float HullDrag, FixedDrag, SideDrag, BodyDrag, YawDrag;
        /// <summary>The spot the side drag works on, ahead of her centre of mass.</summary>
        public float SideDragAhead;
        /// <summary>Wind on the hull, N for each m/s: from ahead, from abeam, and how far ahead of her centre of mass it works.</summary>
        public float WindFront, WindSide, WindAhead;
        /// <summary>Turning moment for each degree of rudder and m/s, its drag as a share of that, and the most rudder.</summary>
        public float RudderPower, RudderDrag, MostRudder;
        /// <summary>The sails as set now, each trimmed its best; and the little they still catch when furled.</summary>
        public SailPush Sails = new SailPush(), Furled = new SailPush();
        /// <summary>
        /// The same sails as their sheets hold them now, swung to wherever the wind puts them within that: what she has until the
        /// crew trims for the new heading. Null when not read; <see cref="SailsAt"/> then gives <see cref="Sails"/> throughout.
        /// </summary>
        public SailPush AsSheeted;
        /// <summary>Seconds she sails as sheeted, and over how many more she comes to her best trim.</summary>
        public float TrimLag = 12f, TrimOver = 6f;
        /// <summary>The righting moment over the sine of her heel, N·m; 0 keeps her upright.</summary>
        public float HeelStiffness;
        /// <summary>The most heel counted, degrees: past that she spills wind or the crew eases.</summary>
        public const float MostHeel = 35f;

        /// <summary>
        /// She can be reckoned with. The game gives no resistance to turning for a hull it holds from turning, as it does every
        /// ship while the player is in a shipyard.
        /// </summary>
        public bool Sound => Mass > 0f && !float.IsInfinity(Mass) && YawInertia > 0f && !float.IsInfinity(YawInertia);

        private SailPush[] _trimming;

        /// <summary>The game's turning moment for each degree of rudder at no speed at all.</summary>
        private const float RudderAtRest = 3.1f;
        private const float Rad = (float)(Math.PI / 180);

        /// <summary>Her motion: heading (degrees), speed ahead and to starboard (m/s), turning to starboard (rad/s), rudder (degrees, + to starboard).</summary>
        public struct State
        {
            public float X, Z, Heading, Ahead, Aside, Turning, Rudder;
            /// <summary>Metres sailed, and seconds.</summary>
            public float Run, Seconds;
            /// <summary>Her heel at the last step, degrees, + to starboard.</summary>
            public float Heel;
        }

        /// <summary>
        /// Her sails this long after she starts: as sheeted for <see cref="TrimLag"/> seconds, then trimmed bit by bit over
        /// <see cref="TrimOver"/>, then each at its best.
        /// </summary>
        public SailPush SailsAt(float seconds)
        {
            if (AsSheeted == null || seconds >= TrimLag + TrimOver) return Sails;
            if (seconds < TrimLag) return AsSheeted;
            if (_trimming == null)
            {
                var trimming = new SailPush[4];
                for (int i = 0; i < trimming.Length; i++) trimming[i] = SailPush.Blend(AsSheeted, Sails, (i + 1f) / (trimming.Length + 1f));
                _trimming = trimming;
            }
            return _trimming[Math.Min(_trimming.Length - 1, (int)((seconds - TrimLag) / TrimOver * _trimming.Length))];
        }

        /// <summary>The same ship with this share of her rudder's power.</summary>
        public ShipModel WithRudder(float share)
        {
            var other = (ShipModel)MemberwiseClone();
            other.RudderPower *= share;
            return other;
        }

        /// <summary>
        /// The same ship with her sails trimmed from the start: for a plan made before the crew has set and trimmed them. Stowed, they
        /// are sheeted hard in, and that would drive her astern (2026-12-28).
        /// </summary>
        public ShipModel Trimmed()
        {
            var other = (ShipModel)MemberwiseClone();
            other.AsSheeted = null;
            return other;
        }

        private float DragAhead(float speed) => BodyDrag + (HullDrag > 0 ? HullDrag * (2f + speed * speed) : FixedDrag);

        /// <summary>The heel her sails give her, degrees (+ to starboard), and the turning moment that costs (N·m, + to starboard).</summary>
        public float Heeled(SailPush sails, float angle, float wind, out float moment)
        {
            moment = 0f;
            if (HeelStiffness <= 0f) return 0f;
            sails.Heeling(angle, wind, out float heel, out float lean);
            float most = (float)Math.Sin(MostHeel * Rad), sin = Math.Max(-most, Math.Min(most, heel / HeelStiffness));
            // Heeled to starboard, the drive works out to starboard of her centre of mass: it turns her bow to port.
            moment = -lean * sin;
            return (float)Math.Asin(sin) / Rad;
        }

        /// <summary>Accelerations ahead and to starboard and of her turning, in this true wind.</summary>
        private void Push(in State s, float windFrom, float windSpeed, SailPush sails, out float ahead, out float aside, out float turning)
            => Push(s, windFrom, windSpeed, sails, out ahead, out aside, out turning, out _);

        private void Push(in State s, float windFrom, float windSpeed, SailPush sails, out float ahead, out float aside, out float turning, out float heel)
        {
            // The wind over the deck, in her own frame: where it blows to.
            float to = (windFrom + 180f - s.Heading) * Rad;
            float wz = windSpeed * (float)Math.Cos(to) - s.Ahead, wx = windSpeed * (float)Math.Sin(to) - s.Aside;
            float wind = (float)Math.Sqrt(wx * wx + wz * wz), angle = (float)Math.Atan2(-wx, -wz) / Rad;
            float off = Math.Abs(angle), abeam = (off > 90f ? 180f - off : off) / 90f, hull = WindFront + (WindSide - WindFront) * abeam;
            sails.At(angle, wind, out float fz, out float fx, out float m);
            float power = RudderPower * Math.Abs(s.Ahead), speed = (float)Math.Sqrt(s.Ahead * s.Ahead + s.Aside * s.Aside);
            float sideways = -Mass * SideDrag * s.Aside;
            ahead = (fz + hull * wz - Math.Sign(s.Ahead) * RudderDrag * power * Math.Abs(s.Rudder)) / Mass - DragAhead(speed) * s.Ahead;
            aside = (fx + hull * wx + sideways) / Mass - BodyDrag * s.Aside;
            heel = Heeled(sails, angle, wind, out float weatherHelm);
            float moment = m + weatherHelm + hull * wx * WindAhead + sideways * SideDragAhead + (s.Ahead >= 0 ? 1 : -1) * (power + RudderAtRest) * s.Rudder;
            turning = moment / YawInertia - YawDrag * s.Turning;
        }

        /// <summary>One step of <paramref name="dt"/> seconds. With <paramref name="holdHeading"/> she is kept from turning.</summary>
        public void Step(ref State s, float dt, float windFrom, float windSpeed, SailPush sails, bool holdHeading = false)
        {
            Push(s, windFrom, windSpeed, sails, out float ahead, out float aside, out float turning, out float heel);
            s.Heel = heel;
            s.Seconds += dt;
            s.Turning = holdHeading ? 0f : s.Turning + turning * dt;
            s.Ahead += (ahead + s.Turning * s.Aside) * dt;
            s.Aside += (aside - s.Turning * s.Ahead) * dt;
            s.Heading += s.Turning / Rad * dt;
            float h = s.Heading * Rad, sin = (float)Math.Sin(h), cos = (float)Math.Cos(h);
            s.X += (sin * s.Ahead + cos * s.Aside) * dt;
            s.Z += (cos * s.Ahead - sin * s.Aside) * dt;
            s.Run += (float)Math.Sqrt(s.Ahead * s.Ahead + s.Aside * s.Aside) * dt;
        }

        /// <summary>
        /// The crew's pilot at the wheel: full rudder from 10° off the heading, less while she is turning there already. The
        /// rudder follows after a moment.
        /// </summary>
        public void Pilot(ref State s, float heading, float dt)
        {
            float want = DockingHelm.Delta(s.Heading, heading) * 0.1f - s.Turning / Rad * 0.05f;
            want = Math.Max(-1f, Math.Min(1f, want)) * MostRudder;
            s.Rudder += (want - s.Rudder) * Math.Min(1f, dt / 0.4f);
        }

        /// <summary>
        /// The speed she settles at this many degrees off the true wind (+: wind to starboard), and the rudder it takes to hold
        /// her there.
        /// </summary>
        public float Settled(float offWind, float windSpeed, out float rudder)
        {
            var s = new State { Ahead = 1f };
            for (int i = 0; i < 1200; i++)
            {
                // The rudder that balances the rest.
                s.Rudder = 0;
                Push(s, offWind, windSpeed, Sails, out _, out _, out float turning);
                float each = (s.Ahead >= 0 ? 1 : -1) * (RudderPower * Math.Abs(s.Ahead) + RudderAtRest) / YawInertia;
                s.Rudder = Math.Max(-MostRudder, Math.Min(MostRudder, -turning / each));
                float was = s.Ahead;
                Step(ref s, 0.25f, offWind, windSpeed, Sails, true);
                if (i > 40 && Math.Abs(s.Ahead - was) < 0.0002f) break;
            }
            rudder = s.Rudder;
            return Math.Max(0f, s.Ahead);
        }
    }
}
