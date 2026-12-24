namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// When a recorder is due its next record. Intervals are in real seconds at normal speed; when the game runs faster
    /// (sleep is 16x, the steward's wait 8x) they shrink to match, so a record covers the same stretch of game time however
    /// fast it passes. Slow motion and the pause menu keep the real-time pace. At most one record a call (a frame).
    /// </summary>
    public sealed class RecorderPace
    {
        private float _since;

        /// <summary>How far this frame moves a recorder on.</summary>
        public static float Advance(float realSeconds, float timeScale) => realSeconds * (timeScale > 1f ? timeScale : 1f);

        /// <summary>Call once a frame: true when a record is due, and the wait for the next starts.</summary>
        public bool Due(float realSeconds, float timeScale, float every)
        {
            _since += Advance(realSeconds, timeScale);
            if (_since < every)
                return false;
            _since = 0f;
            return true;
        }

        public void Reset() => _since = 0f;
    }
}
