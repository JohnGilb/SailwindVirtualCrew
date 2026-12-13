namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How long the First Officer minds the heel limit after each auto-trim round. A round with no heel limit is a
    /// single look at the sails and needs no watch. When the watch runs out auto-trim stays on: the next round opens
    /// another.
    /// </summary>
    public sealed class HeelWatch
    {
        private float _left;

        public bool IsOpen { get; private set; }

        /// <summary>Seconds left; null when closed or with no time limit.</summary>
        public float? SecondsLeft => IsOpen && _left > 0f ? _left : (float?)null;

        /// <summary>Starts a watch of this many seconds; 0 or less has no time limit.</summary>
        public void Open(float seconds)
        {
            IsOpen = true;
            _left = seconds > 0f ? seconds : 0f;
        }

        public void Close()
        {
            IsOpen = false;
            _left = 0f;
        }

        /// <summary>Counts <paramref name="seconds"/> off the watch; true when that ends it.</summary>
        public bool Tick(float seconds)
        {
            if (!IsOpen || _left <= 0f)
                return false;
            _left -= seconds;
            if (_left > 0f)
                return false;
            Close();
            return true;
        }
    }
}
