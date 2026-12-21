using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A ship following the flagship, as the pace sees her.</summary>
    public struct PaceFollower
    {
        /// <summary>Metres short of her station (negative: ahead of it).</summary>
        public float Behind;
        /// <summary>Her speed now, m/s.</summary>
        public float Speed;
        /// <summary>She is keeping station (on the track, cutting across, joining or in the wedge): not lying to, docking or lost.</summary>
        public bool Following;
    }

    /// <summary>
    /// The First Officer's Followers policy (docs/Flotilla.md, Keeping together): the speed the flagship holds so her followers
    /// can come up to their stations. A follower that can keep up closes the gap herself, faster than this asks (she makes up
    /// <see cref="FollowRules.MostCorrection"/> over <see cref="FollowRules.CatchUpSeconds"/>), so the flagship only slows
    /// for one that is losing ground at all the sail she has, and to her speed less a little: it never drags the flotilla down.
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
        public float? Update(IList<PaceFollower> followers, float dt)
        {
            float least = float.PositiveInfinity, worst = 0f;
            int which = -1;
            bool start = false;
            for (int i = 0; i < followers.Count; i++)
            {
                var f = followers[i];
                if (!f.Following || f.Behind > FarBehind || f.Speed < StuckSpeed || f.Behind < StopBehind)
                    continue;
                worst = Math.Max(worst, f.Behind);
                start |= f.Behind >= StartBehind;
                float speed = f.Speed - Closing(f.Behind);
                if (speed < least)
                {
                    least = speed;
                    which = i;
                }
            }
            if (which < 0 || !Waiting && !start)
            {
                Reset();
                return null;
            }
            float target = Math.Max(LeastSpeed, least);
            Wanted = Wanted.HasValue ? Wanted.Value + (target - Wanted.Value) * Math.Min(1f, dt / Smoothing) : target;
            WaitingFor = which;
            return Wanted;
        }
    }
}
