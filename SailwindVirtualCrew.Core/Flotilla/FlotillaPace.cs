using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A ship following the flagship, as the pace sees her.</summary>
    public struct PaceFollower
    {
        /// <summary>Who she is, so her gap can be watched from one call to the next; null: her place in the list.</summary>
        public string Key;
        /// <summary>Metres short of her station (negative: ahead of it).</summary>
        public float Behind;
        /// <summary>Her speed now, m/s.</summary>
        public float Speed;
        /// <summary>
        /// Her sails are eased to keep the speed she is after: she could go faster, so her speed answers the flagship's and is
        /// no measure of what she can make. False when she carries all she can.
        /// </summary>
        public bool Spare;
        /// <summary>She is keeping station (on the track, cutting across, joining or in the wedge): not lying to, docking or lost.</summary>
        public bool Following;
    }

    /// <summary>
    /// The First Officer's Followers policy (docs/Flotilla.md, Keeping together): the speed the flagship holds so her followers
    /// can come up to their stations. A follower that can keep up closes the gap herself, faster than this asks (she makes up
    /// <see cref="FollowRules.MostCorrection"/> over <see cref="FollowRules.CatchUpSeconds"/>), so the flagship only slows
    /// for one that is losing ground at all the sail she has, and to her speed less a little: it never drags the flotilla down.
    /// <para>
    /// The follower's speed answers the flagship's (she wants the flagship's speed and a little more, and her sails are left
    /// be within a band of it), so the two must not chase each other down. The flagship only slows for a follower under all
    /// the sail she can carry; one with sail eased is going as she chooses. And she never slows further while the gap closes
    /// as fast as she asks: once a follower is gaining, the pace may only rise, and slowly.
    /// </para>
    /// </summary>
    public sealed class FlotillaPace
    {
        /// <summary>A follower this far short of her station starts the wait; all within the second ends it (metres).</summary>
        public const float StartBehind = 80f, StopBehind = 40f;
        /// <summary>Farther behind than this she is out of reach and not waited for (metres).</summary>
        public const float FarBehind = 2000f;
        /// <summary>The flagship gives a lagging follower this share of her lag a second, within these speeds (m/s).</summary>
        public const float CatchUpSeconds = 120f, LeastClosing = 0.3f, MostClosing = 1f;
        /// <summary>The flagship never slows below this (m/s), nor waits for a follower slower than the second: she is stuck.</summary>
        public const float LeastSpeed = 1.5f, StuckSpeed = 1f;
        /// <summary>The wanted speed eases toward a new value over about this long (seconds).</summary>
        public const float Smoothing = 20f;
        /// <summary>Her rate of gaining is smoothed over about this long (seconds); a gap moving faster than the second (m/s)
        /// jumped (a new station, cutting across) and her watch starts again.</summary>
        public const float GainSeconds = 15f, GapJump = 10f;
        /// <summary>The fastest the wanted speed rises (m/s each second); and it rises to no more than this over the flagship's
        /// speed (m/s), so the hold lets her out a little at a time, nor past a follower still short of her station.</summary>
        public const float RiseRate = 0.02f, RiseAbove = 0.5f;

        private sealed class Watch
        {
            public float Behind, Gaining, Seen;
            public bool Known;
        }

        private readonly Dictionary<string, Watch> _watch = new Dictionary<string, Watch>();

        /// <summary>The speed the flagship holds (m/s); null when nobody is waited for.</summary>
        public float? Wanted { get; private set; }
        /// <summary>Index of the follower waited for most, or -1.</summary>
        public int WaitingFor { get; private set; } = -1;
        public bool Waiting => Wanted.HasValue;

        public void Reset()
        {
            Wanted = null;
            WaitingFor = -1;
        }

        /// <summary>How fast the flagship lets a follower this far behind come up to her (m/s).</summary>
        public static float Closing(float behind) => Math.Max(LeastClosing, Math.Min(MostClosing, behind / CatchUpSeconds));

        /// <summary>Once a second or so; <paramref name="dt"/> since the last.</summary>
        /// <param name="flagship">The flagship's speed now (m/s); the wanted speed rises no more than a little above it.</param>
        public float? Update(IList<PaceFollower> followers, float dt, float flagship = float.PositiveInfinity)
        {
            float least = float.PositiveInfinity, worst = float.NegativeInfinity, slowest = float.PositiveInfinity;
            int which = -1, behindMost = -1;
            bool start = false;
            var seen = new HashSet<string>();
            for (int i = 0; i < followers.Count; i++)
            {
                var f = followers[i];
                string key = f.Key ?? "#" + i;
                seen.Add(key);
                float gaining = Gaining(key, f.Behind, dt, out bool known);
                if (!f.Following || f.Behind > FarBehind || f.Speed < StuckSpeed || f.Behind < StopBehind)
                    continue;
                // Still short of her station: the wait goes on for her, whether or not she holds the flagship back.
                if (f.Behind > worst)
                {
                    worst = f.Behind;
                    behindMost = i;
                }
                slowest = Math.Min(slowest, f.Speed);
                if (f.Spare)
                    continue;
                start |= f.Behind >= StartBehind;
                float closing = Closing(f.Behind), speed = f.Speed - closing;
                // Coming up as fast as asked: the flagship slows no further for her.
                if (known && gaining >= closing && Wanted.HasValue)
                    speed = Math.Max(speed, Wanted.Value);
                if (speed < least)
                {
                    least = speed;
                    which = i;
                }
            }
            Forget(seen);

            if (behindMost < 0 || !Waiting && !start)
            {
                Reset();
                return null;
            }
            if (!Waiting)
            {
                Wanted = Math.Max(LeastSpeed, least);
                WaitingFor = which;
                return Wanted;
            }

            float now = Wanted.Value, target = Math.Max(LeastSpeed, least), next;
            if (target < now)
                next = now + (target - now) * Math.Min(1f, dt / Smoothing);
            else
            {
                // Up at most RiseRate, and never far above what the flagship makes: she is let out a little at a time.
                float eased = float.IsInfinity(target) ? float.PositiveInfinity : (target - now) * Math.Min(1f, dt / Smoothing);
                // Nor above what the ships still short of their stations make: rising past them only opens the gap again.
                // A bound on the rise only, so her speed can't pull the flagship down through it.
                float rise = Math.Min(RiseRate * dt, eased);
                next = Math.Max(now, Math.Min(Math.Min(flagship + RiseAbove, slowest - LeastClosing), now + rise));
            }
            Wanted = next;
            WaitingFor = which >= 0 ? which : behindMost;
            return Wanted;
        }

        // How fast she comes up to her station (m/s, smoothed); unknown on her first sight or after her gap jumps.
        private float Gaining(string key, float behind, float dt, out bool known)
        {
            if (!_watch.TryGetValue(key, out var w))
                _watch[key] = w = new Watch();
            known = false;
            if (w.Seen > 0f && dt > 0f)
            {
                float rate = (w.Behind - behind) / dt;
                if (Math.Abs(rate) > GapJump)
                {
                    w.Known = false;
                    w.Seen = 0f;
                }
                else
                {
                    w.Gaining = w.Known ? w.Gaining + (rate - w.Gaining) * Math.Min(1f, dt / GainSeconds) : rate;
                    w.Known = true;
                    known = w.Seen >= GainSeconds / 3f;
                }
            }
            w.Behind = behind;
            w.Seen += dt;
            return w.Gaining;
        }

        private void Forget(HashSet<string> seen)
        {
            if (_watch.Count == seen.Count)
                return;
            var gone = new List<string>();
            foreach (var k in _watch.Keys)
                if (!seen.Contains(k))
                    gone.Add(k);
            foreach (var k in gone)
                _watch.Remove(k);
        }
    }
}
