namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// When the sleep recorder runs: from the moment the player falls asleep (the game speeds up about 3 s later) until
    /// <see cref="Tail"/> seconds of game time after waking, so the lead-in and the aftermath are both on record.
    /// </summary>
    public sealed class SleepWindow
    {
        public const float Tail = 5f;

        public enum Change { None, Opened, Woke, Closed }

        private bool _asleep;
        private float _wokeAt;

        public bool Open { get; private set; }

        /// <summary>Call once a frame with the game's clock (which sleep speeds up).</summary>
        public Change Step(bool asleep, float gameSeconds)
        {
            if (asleep)
            {
                _asleep = true;
                if (Open)
                    return Change.None;
                Open = true;
                return Change.Opened;
            }
            if (!Open)
                return Change.None;
            if (_asleep)
            {
                _asleep = false;
                _wokeAt = gameSeconds;
                return Change.Woke;
            }
            if (gameSeconds - _wokeAt < Tail)
                return Change.None;
            Open = false;
            return Change.Closed;
        }

        /// <summary>Stops at once: the boat is gone, or recording is switched off.</summary>
        public void Close()
        {
            Open = false;
            _asleep = false;
        }
    }
}
