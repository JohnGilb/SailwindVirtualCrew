namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Goes off once a day as local time passes a set hour (the steward's Rouse). Local time follows the ship's longitude,
    /// so a small step back is drift, not a day gone by, and doesn't set it off again (as <see cref="WatchClock"/>).
    /// </summary>
    public sealed class DailyAlarm
    {
        private float _last = -1f;

        /// <summary>Forget the previous sample (a load, a jump in time): it can't go off until the second sample from now.</summary>
        public void Reset() => _last = -1f;

        /// <summary>Takes a new sample of the local hour; true when <paramref name="alarmHour"/> passed since the last one.</summary>
        public bool Advance(float localHour, float alarmHour)
        {
            bool passed = _last >= 0f && WatchClock.CrossedHour(_last, localHour, alarmHour);
            _last = _last >= 0f ? WatchClock.Settle(_last, localHour) : WatchClock.NormalizeHour(localHour);
            return passed;
        }
    }
}
