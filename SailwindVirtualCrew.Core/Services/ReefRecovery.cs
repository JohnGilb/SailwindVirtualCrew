using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// When sail the First Officer took in for the heel limit is worth looking at again between trim rounds
    /// (docs/HeelLimitedTrim.md, Shaking out reefs). It follows the strain on her: the wind over the heel she has room for,
    /// so both an easing wind and a tack that puts her list to windward lower it. Reefs are looked at again once the strain
    /// is well below what it was when they were taken in, or when they last had to stay.
    /// </summary>
    public sealed class ReefRecovery
    {
        /// <summary>The strain has eased below this share of the mark.</summary>
        public const double EasedShare = 0.85;
        /// <summary>The strain is smoothed over about this long (seconds): a lull is not an easing wind.</summary>
        public const double SmoothSeconds = 60.0;

        private double _mean = double.NaN, _now, _at, _mark = double.NaN;

        /// <summary>Sail was set since the watch was opened (or last kept open).</summary>
        public bool Raised { get; private set; }

        /// <summary>The strain now: <paramref name="wind"/> over the share of the limit left to her sails.</summary>
        public void Sample(double time, double wind, double limit, double room)
        {
            if (!(limit > 0) || !(room > 0) || double.IsNaN(wind)) return;
            _now = wind * limit / room;
            double dt = time - _at;
            _mean = double.IsNaN(_mean) || dt < 0 ? _now : _mean + (_now - _mean) * (1 - Math.Exp(-dt / SmoothSeconds));
            _at = time;
            // Reefed before a load: from how it blows now.
            if (double.IsNaN(_mark)) _mark = _mean;
        }

        /// <summary>Sail was taken in now.</summary>
        public void Reefed() { if (!double.IsNaN(_mean)) _mark = Math.Max(_mean, _now); }

        /// <summary>The reefs were looked at and had to stay: not again until it eases further.</summary>
        public void HeldBack()
        {
            Raised = false;
            if (!double.IsNaN(_mean)) _mark = _mean;
        }

        public void SailSet() => Raised = true;

        /// <summary>A watch opens, or is kept open: what was set before no longer counts.</summary>
        public void WatchOpened() => Raised = false;

        public bool Eased => _mean < _mark * EasedShare;
    }
}
