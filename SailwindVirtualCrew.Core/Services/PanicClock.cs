using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// "All hands on deck" (architecture step 6): five minutes of real time, then it wears off once. What a panic
    /// does to the crew (stamina, the bell, the adrenaline crash) is the caller's.
    /// </summary>
    public sealed class PanicClock
    {
        public const float DurationSeconds = 300f;

        private readonly Func<float> _realtime;
        private float _end = -1f;

        /// <param name="realtime">Seconds of real time (unaffected by the game's time scale).</param>
        public PanicClock(Func<float> realtime)
        {
            _realtime = realtime ?? throw new ArgumentNullException(nameof(realtime));
        }

        public bool IsActive => _end >= 0f;

        public float RemainingSeconds => IsActive ? Math.Max(0f, _end - _realtime()) : 0f;

        /// <summary>Starts a panic; false (and nothing changes) when one is already on.</summary>
        public bool Activate()
        {
            if (IsActive)
                return false;
            _end = _realtime() + DurationSeconds;
            return true;
        }

        /// <summary>True exactly once, on the first check after the panic's time is up; it is then over.</summary>
        public bool Expire()
        {
            if (!IsActive || _realtime() < _end)
                return false;
            _end = -1f;
            return true;
        }

        /// <summary>From a save: the time that was left, or no panic.</summary>
        public void Restore(float remainingSeconds) => _end = remainingSeconds > 0f ? _realtime() + remainingSeconds : -1f;
    }
}
