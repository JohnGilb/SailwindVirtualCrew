using System;
using System.Collections.Generic;
using System.Globalization;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Turns a Max heel in degrees into a heeling-moment budget for <see cref="SailPlanner"/> (docs/HeelLimitedTrim.md):
    /// <list type="bullet">
    /// <item>Stiffness: the boat's heeling moment per degree of heel, learned on board from windows of steady sailing
    /// (mean predicted moment over the heel her sails give her: mean measured heel less her list), averaged in log space so one odd window cannot swing it far.
    /// Saved per boat (<see cref="Stiffness"/>, <see cref="Windows"/>).</item>
    /// <item>Feedback: while the heel limit binds, a slow correction on (limit − mean heel), so a wrong stiffness or a
    /// hull that does not heel in proportion still settles on the limit.</item>
    /// <item>Gusts: force is linear in the apparent wind, so the budget is divided by the recent gust factor (90th
    /// percentile of the wind over the median of the half minute around it, so a lasting change of wind, up or down, is
    /// not taken for gusts).</item>
    /// </list>
    /// Feed it one <see cref="Sample"/> a second. Times are seconds of game play (any steady clock).
    /// </summary>
    public sealed class HeelBudgetEstimator
    {
        /// <summary>
        /// What a saved stiffness was learned with; older ones are not used. 1: heel to leeward, less the list (before, the
        /// list was taken for the sails' doing: too soft on one tack, too stiff on the other).
        /// </summary>
        public const int Model = 1;
        /// <summary>However she lists to leeward, her sails are left this share of the limit.</summary>
        public const double LeastRoom = 0.2;
        /// <summary>Length of a stiffness window, and of the heel mean the feedback uses (seconds).</summary>
        public const double WindowSeconds = 60.0;
        /// <summary>Span the gust factor looks back over (seconds).</summary>
        public const double GustSeconds = 120.0;
        /// <summary>
        /// Gusts are measured against the median wind of this span centred on each reading (seconds): longer than a gust,
        /// so a lasting change has the median on its side; the newest half span waits for its median.
        /// </summary>
        public const double GustMeanSeconds = 30.0;
        /// <summary>Windows with less mean heel than this say little about stiffness (waves dominate).</summary>
        public const double MinLearnHeel = 2.0;
        /// <summary>Weight of a new window in the stiffness average (after the first few, which average equally).</summary>
        public const double LearnWeight = 0.25;
        /// <summary>Feedback gain per window, on the relative heel error.</summary>
        public const double FeedbackGain = 0.35;
        public const double MinCorrection = 0.5, MaxCorrection = 1.5;
        public const double MaxGustFactor = 1.5;
        /// <summary>Feedback only acts on errors bigger than this (degrees).</summary>
        public const double FeedbackDeadband = 1.0;

        private double _logK;
        private int _windows;
        private double _correction = 1.0;

        private double _winStart = double.NaN;
        private double _sumMoment, _sumHeel, _sumList;
        private int _count;
        private bool _winSteady = true, _winBinding = true;
        private double _lastHeelMean = double.NaN;
        // Wind readings (time, m/s), for the gust factor.
        private readonly List<KeyValuePair<double, double>> _wind = new List<KeyValuePair<double, double>>();

        /// <summary>Learned heeling moment per degree, or 0 when nothing is learned yet.</summary>
        public double Stiffness => _windows > 0 ? Math.Exp(_logK) : 0.0;
        /// <summary>Steady windows learned from (saved with the stiffness).</summary>
        public int Windows => _windows;
        /// <summary>The feedback factor on the budget now.</summary>
        public double Correction => _correction;
        /// <summary>Mean heel of the last completed window (degrees), NaN before one completes.</summary>
        public double LastHeelMean => _lastHeelMean;

        /// <summary>Diagnostic lines (learned windows, feedback).</summary>
        public event Action<string> Log;

        /// <summary>Restore a saved stiffness (a different boat, or a load). windows ≤ 0 forgets it.</summary>
        public void Restore(double stiffness, int windows)
        {
            if (windows > 0 && stiffness > 0 && !double.IsNaN(stiffness) && !double.IsInfinity(stiffness))
            {
                _logK = Math.Log(stiffness);
                _windows = windows;
            }
            else
            {
                _logK = 0;
                _windows = 0;
            }
            _correction = 1.0;
            ResetWindow();
            _wind.Clear();
        }

        /// <summary>
        /// One reading. <paramref name="predictedMoment"/>: the sail plan's heeling moment in the present wind (as the
        /// planner computes it). <paramref name="heelDegrees"/>: measured heel, + to leeward; <paramref name="list"/>: the part of
        /// it that is her loading and not her sails, + to leeward. <paramref name="steady"/>:
        /// course held and no sail work in hand, so the window may teach stiffness. <paramref name="limitBinding"/>:
        /// the heel limit is what the plan was cut to, so feedback applies.
        /// </summary>
        public void Sample(double time, double windSpeed, double predictedMoment, double heelDegrees, bool steady, bool limitBinding, double list = 0)
        {
            if (!double.IsNaN(windSpeed) && windSpeed >= 0)
            {
                if (_wind.Count > 0 && time < _wind[_wind.Count - 1].Key)
                    _wind.Clear();   // the clock went back (a load)
                _wind.Add(new KeyValuePair<double, double>(time, windSpeed));
                double keep = time - GustSeconds - GustMeanSeconds;
                int old = 0;
                while (old < _wind.Count && _wind[old].Key < keep) old++;
                if (old > 0) _wind.RemoveRange(0, old);
            }

            // An unsteady reading spoils the window so far: start a fresh one at once rather than run the spoiled one
            // out (a single wave or trim would otherwise cost the rest of a minute).
            if (double.IsNaN(_winStart) || time < _winStart || !steady)
                StartWindow(time);
            if (!steady) return;
            _sumMoment += predictedMoment;
            _sumHeel += heelDegrees;
            _sumList += list;
            _count++;
            _winBinding &= limitBinding;

            if (time - _winStart >= WindowSeconds)
            {
                CloseWindow();
                StartWindow(time);
            }
        }

        /// <summary>
        /// The heeling-moment budget for <paramref name="maxHeelDegrees"/>, or null while the stiffness is unknown.
        /// A <paramref name="list"/> (+ to leeward) uses up some of the limit; one to windward leaves more.
        /// </summary>
        public double? Budget(double maxHeelDegrees, double list = 0)
        {
            if (_windows <= 0 || maxHeelDegrees <= 0) return null;
            return Stiffness * Room(maxHeelDegrees, list) * _correction / GustFactor;
        }

        /// <summary>The heel left to her sails under the limit, degrees.</summary>
        public static double Room(double maxHeelDegrees, double list) => Math.Max(LeastRoom * maxHeelDegrees, maxHeelDegrees - list);

        /// <summary>
        /// Recent 90th percentile of the wind over the median of the <see cref="GustMeanSeconds"/> centred on each reading,
        /// 1..<see cref="MaxGustFactor"/>. Readings newer than half that span are not judged yet.
        /// </summary>
        public double GustFactor
        {
            get
            {
                if (_wind.Count < 5) return 1.0;
                double half = GustMeanSeconds / 2, newest = _wind[_wind.Count - 1].Key;
                var ratios = new List<double>(_wind.Count);
                var around = new List<double>();
                int lo = 0, hi = 0;
                for (int i = 0; i < _wind.Count; i++)
                {
                    double t = _wind[i].Key;
                    if (t > newest - half) break;
                    if (t < newest - half - GustSeconds) continue;
                    while (lo < _wind.Count && _wind[lo].Key < t - half) lo++;
                    while (hi < _wind.Count && _wind[hi].Key <= t + half) hi++;
                    around.Clear();
                    for (int j = lo; j < hi; j++) around.Add(_wind[j].Value);
                    around.Sort();
                    double median = around[around.Count / 2];
                    ratios.Add(median > 0.1 ? _wind[i].Value / median : 1.0);
                }
                if (ratios.Count < 5) return 1.0;
                ratios.Sort();
                double p90 = ratios[Math.Min(ratios.Count - 1, (int)Math.Ceiling(0.9 * ratios.Count) - 1)];
                return Math.Max(1.0, Math.Min(MaxGustFactor, p90));
            }
        }

        /// <summary>Feedback starts over (the limit changed, or it stopped binding for a while).</summary>
        public void ResetFeedback() => _correction = 1.0;

        /// <summary>A sail plan changed: the window under way mixes two plans, so it is dropped.</summary>
        public void ResetWindow() => _winStart = double.NaN;

        /// <summary>Seconds of steady readings in the learning window now open (0 when none is).</summary>
        public double WindowElapsed(double time) => double.IsNaN(_winStart) ? 0.0 : Math.Max(0.0, time - _winStart);

        /// <summary>The limit the feedback steers toward (degrees); set by the caller with the Max heel policy.</summary>
        public double TargetHeel { get; set; }

        private void StartWindow(double time)
        {
            _winStart = time;
            _sumMoment = _sumHeel = _sumList = 0;
            _count = 0;
            _winSteady = _winBinding = true;
        }

        private void CloseWindow()
        {
            if (_count == 0) return;
            double moment = _sumMoment / _count;
            double heel = _sumHeel / _count;
            double bySails = heel - _sumList / _count;
            _lastHeelMean = heel;

            if (_winSteady && bySails >= MinLearnHeel && moment > 0)
            {
                double logK = Math.Log(moment / bySails);
                double w = Math.Max(LearnWeight, 1.0 / (_windows + 1));
                _logK = _windows == 0 ? logK : _logK + w * (logK - _logK);
                _windows++;
                Log?.Invoke(string.Format(CultureInfo.InvariantCulture,
                    "stiffness window: moment {0:F0} heel {1:F1} (list {5:F1}) -> {2:F0}/deg; learned {3:F0}/deg over {4} windows",
                    moment, heel, moment / bySails, Stiffness, _windows, heel - bySails));
            }

            if (_winSteady && _winBinding && TargetHeel > 0)
            {
                double err = TargetHeel - heel;
                if (Math.Abs(err) > FeedbackDeadband)
                {
                    double step = FeedbackGain * (err - Math.Sign(err) * FeedbackDeadband) / TargetHeel;
                    _correction = Math.Max(MinCorrection, Math.Min(MaxCorrection, _correction * Math.Exp(step)));
                    Log?.Invoke(string.Format(CultureInfo.InvariantCulture,
                        "heel feedback: mean {0:F1} target {1:F1} -> correction {2:F2}", heel, TargetHeel, _correction));
                }
            }
        }
    }
}
