using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The first guess at how stiff a vessel is, before <see cref="HeelBudgetEstimator"/> has steady minutes to learn from
    /// (docs/HeelLimitedTrim.md). Her heel lags a change of wind that the predicted moment follows at once, so nothing is
    /// read until the wind has settled; read too soon, she passes for far stiffer than she is. And a pilot who weaves may
    /// give no steady minute for a long time, so while she lies past the limit on the guess alone, <see cref="Softer"/>
    /// corrects it from how she has been heeling, steady course or not.
    /// </summary>
    public sealed class StiffnessSeed
    {
        /// <summary>Steady seconds a first guess needs.</summary>
        public const int Seconds = 10;
        /// <summary>The wind has settled when within this share of its mean over about <see cref="WindSeconds"/>.</summary>
        public const double SettledShare = 0.25, WindSeconds = 20.0;
        /// <summary>A guess is corrected from about this many seconds of heel (waves roll her far in ten), when it is below this share of it.</summary>
        public const double LongSeconds = 30.0, SofterShare = 0.85;

        private double _wind = double.NaN, _at;
        private double _moment, _heel, _longMoment, _longHeel, _longFor;
        private int _count;

        /// <summary>About once a second. <paramref name="heelBySails"/>: degrees to leeward, less her list.</summary>
        public void Sample(double time, double wind, double moment, double heelBySails, bool steady)
        {
            double dt = time - _at;
            _at = time;
            if (double.IsNaN(_wind) || dt < 0) { _wind = wind; Clear(); dt = 0; }
            else _wind += (wind - _wind) * (1 - Math.Exp(-dt / WindSeconds));
            if (Math.Abs(wind - _wind) > SettledShare * _wind) { Clear(); return; }

            double keep = Math.Exp(-dt / LongSeconds);
            _longMoment = _longMoment * keep + moment;
            _longHeel = _longHeel * keep + heelBySails;
            _longFor += dt;

            if (!steady || !(moment > 0)) { ClearShort(); return; }
            _moment += moment;
            _heel += heelBySails;
            _count++;
        }

        /// <summary>The first guess, moment per degree, once there have been enough steady seconds with heel to go by.</summary>
        public double? First =>
            _count >= Seconds && _heel / _count >= HeelBudgetEstimator.MinLearnHeel ? _moment / _heel : (double?)null;

        /// <summary>For a vessel past her limit: what to lower <paramref name="stiffness"/> to, or null to leave it.</summary>
        public double? Softer(double stiffness)
        {
            if (_longFor < LongSeconds || !(_longMoment > 0) || !(_longHeel > 0)) return null;
            double seen = _longMoment / _longHeel;
            return seen < SofterShare * stiffness ? seen : (double?)null;
        }

        public void Clear()
        {
            ClearShort();
            _longMoment = _longHeel = _longFor = 0;
        }

        private void ClearShort()
        {
            _moment = _heel = 0;
            _count = 0;
        }
    }
}
