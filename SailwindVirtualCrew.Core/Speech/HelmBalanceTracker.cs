using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The pilot's feel for the ship's helm balance (look.pilot.helm): a moving average, over the last game hour, of
    /// how far the rudder is held to bear away from the wind. It only counts once the ordered heading has stayed
    /// within <see cref="HeadingTolerance"/> degrees for a whole hour: any larger change of course, a gap in the
    /// samples (the pilot let go, the game was loaded) or time running backwards starts it over.
    /// <para>
    /// The sample is in rudder degrees, positive when the rudder turns the bow away from the wind. A ship that keeps
    /// wanting to round up has the rudder held to bear away all the time: weather helm. Negative is lee helm.
    /// </para>
    /// </summary>
    public sealed class HelmBalanceTracker
    {
        /// <summary>The steady stretch needed, and the span averaged, in game hours.</summary>
        public const double WindowHours = 1.0;
        /// <summary>How far the ordered heading may wander and still count as the same course, in degrees.</summary>
        public const float HeadingTolerance = 5f;
        /// <summary>A longer gap between samples than this (game hours) starts the average over.</summary>
        public const double MaxGapHours = 0.25;
        private const double BucketHours = 1.0 / 60.0;

        private sealed class Bucket
        {
            public double Start;
            public double Sum;
            public double Hours;
        }

        private readonly Queue<Bucket> _buckets = new Queue<Bucket>();
        private Bucket _current;
        private double _sum;
        private double _hours;
        private double? _last;
        private double _steadySince;
        private float _anchorHeading;

        /// <summary>The course has been held for a whole hour, so <see cref="Average"/> has something to say.</summary>
        public bool Ready => _last.HasValue && _last.Value - _steadySince >= WindowHours && _hours > 0.0;

        /// <summary>The mean bear-away rudder over the last hour, in degrees; null until <see cref="Ready"/>.</summary>
        public float? Average => Ready ? (float)(_sum / _hours) : (float?)null;

        /// <summary>Game hours the current course has been held (for the diagnostic log).</summary>
        public double SteadyHours => _last.HasValue ? _last.Value - _steadySince : 0.0;

        /// <summary>
        /// One frame of steering at <paramref name="gameHours"/>, for the ordered <paramref name="heading"/> (degrees),
        /// with the rudder <paramref name="bearAwayDegrees"/> toward bearing away. The time since the last sample is
        /// credited to this rudder angle.
        /// </summary>
        public void Sample(double gameHours, float heading, float bearAwayDegrees)
        {
            if (!_last.HasValue)
            {
                Start(gameHours, heading);
                return;
            }
            double dt = gameHours - _last.Value;
            if (dt < 0.0 || dt > MaxGapHours || Math.Abs(DeltaAngle(_anchorHeading, heading)) > HeadingTolerance)
            {
                Start(gameHours, heading);
                return;
            }
            _last = gameHours;
            if (dt <= 0.0)
                return;

            if (_current == null || gameHours - _current.Start >= BucketHours)
            {
                _current = new Bucket { Start = gameHours };
                _buckets.Enqueue(_current);
            }
            _current.Sum += bearAwayDegrees * dt;
            _current.Hours += dt;
            _sum += bearAwayDegrees * dt;
            _hours += dt;

            // Drop whole buckets that have slid out of the window.
            while (_buckets.Count > 1 && _buckets.Peek().Start + BucketHours <= gameHours - WindowHours)
            {
                var old = _buckets.Dequeue();
                _sum -= old.Sum;
                _hours -= old.Hours;
            }
        }

        /// <summary>Forgets everything: the pilot let go of the wheel, or it's a different ship.</summary>
        public void Reset()
        {
            _buckets.Clear();
            _current = null;
            _sum = 0.0;
            _hours = 0.0;
            _last = null;
        }

        private void Start(double gameHours, float heading)
        {
            Reset();
            _last = gameHours;
            _steadySince = gameHours;
            _anchorHeading = heading;
        }

        private static float DeltaAngle(float from, float to)
        {
            float d = (to - from) % 360f;
            if (d > 180f) d -= 360f;
            if (d < -180f) d += 360f;
            return d;
        }
    }
}
