namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Turns a burst of changes into one moment to act: due once nothing has changed for a while, or once the first
    /// change is old enough, so that something changing without end can't put it off for good. Costs one test when idle.
    /// </summary>
    public sealed class SettleTimer
    {
        private readonly float quiet, longest;
        private float first, last;

        public SettleTimer(float quietSeconds, float longestSeconds)
        {
            quiet = quietSeconds;
            longest = longestSeconds;
        }

        public bool Pending { get; private set; }

        public void Changed(float now)
        {
            if (!Pending) first = now;
            Pending = true;
            last = now;
        }

        public bool Due(float now) => Pending && (now - last >= quiet || now - first >= longest);

        public void Clear() => Pending = false;
    }
}
