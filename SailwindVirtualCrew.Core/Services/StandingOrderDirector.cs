using System;
using System.Collections.Generic;
using System.Globalization;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// When the first officer issues standing orders (architecture step 6), from one reading a second:
    /// <list type="bullet">
    /// <item>Special triggers (heel above 40, 30 and 20 degrees, water above 30%) fire once their reading has stayed
    /// above the threshold for three readings, and re-arm only once it drops a margin below. When a heel trigger
    /// fires, the gentler ones count as fired too, so their orders don't follow and fight it.</item>
    /// <item>Wind-state orders are issued when the apparent wind settles into a new state; going back to the state
    /// before waits an hour of game time, so a wind wavering on a boundary doesn't flip the sails back and forth.</item>
    /// </list>
    /// <item>Mods' triggers (docs/CrewApi.md, First officer: triggers) fire once their condition has held for the
    /// trigger's readings, and re-arm once it stops holding; one that fires counts those it supersedes as fired.</item>
    /// Triggers come first, the built-in ones then mods', so their (usually safety) orders claim the winches before a
    /// wind change's in the same tick.
    /// A reefed sail takes no orders that don't set it, so one that starts to deploy is given its heading's orders then
    /// (<see cref="TickDeploys"/>).
    /// </summary>
    public sealed class StandingOrderDirector
    {
        public const int TriggerSustainReadings = 3;
        public const float HeelRearmMarginDegrees = 5f;
        public const float WaterRearmMarginPercent = 5f;
        public const float ReturnDelayHours = 1f;

        private readonly Dictionary<StandingOrderWindState, int> _sustain = new Dictionary<StandingOrderWindState, int>();
        private readonly HashSet<StandingOrderWindState> _fired = new HashSet<StandingOrderWindState>();
        private StandingOrderWindState _lastIssued, _previousIssued, _pendingReturn, _lastObserved;
        private float _returnStartedHours = -1f;
        // Whether each sail was reefed at the last reading, and those set on a heading other than the last one issued.
        private Dictionary<object, bool> _reefed = new Dictionary<object, bool>();
        private readonly HashSet<object> _deployedOffIssued = new HashSet<object>();

        private readonly List<StandingOrderWindState> _superseded = new List<StandingOrderWindState>();

        /// <summary>
        /// Gentler heel triggers the last <see cref="Tick"/> counted as fired because a steeper one fired first. Their orders
        /// are not issued, but their heel has been passed.
        /// </summary>
        public IReadOnlyList<StandingOrderWindState> Superseded => _superseded;

        /// <summary>Diagnostic lines (wind changes, triggers, delays).</summary>
        public event Action<string> Log;

        public StandingOrderWindState LastIssued => _lastIssued;

        /// <summary>Forgets everything: standing orders switched off, a load, a reset.</summary>
        public void Reset()
        {
            _lastIssued = _previousIssued = _pendingReturn = _lastObserved = StandingOrderWindState.None;
            _returnStartedHours = -1f;
            _sustain.Clear();
            _fired.Clear();
            _superseded.Clear();
            _reefed.Clear();
            _deployedOffIssued.Clear();
        }

        /// <summary>
        /// One reading of how far each sail is set (0-1), after <see cref="Tick"/>. Returns the sails to give a wind
        /// state's orders now: those that started to deploy since the last reading get the heading she is on (the last
        /// issued one when dead ahead). If that was a heading still waiting out its return delay and the wind goes back
        /// instead, the sail is given the issued heading's orders, like the others have. A sail's first reading only
        /// sets its baseline.
        /// </summary>
        public List<KeyValuePair<object, StandingOrderWindState>> TickDeploys(IEnumerable<KeyValuePair<object, float>> unrolls)
        {
            var issue = new List<KeyValuePair<object, StandingOrderWindState>>();
            var heading = _lastObserved != StandingOrderWindState.None ? _lastObserved : _lastIssued;
            var readings = new Dictionary<object, bool>();
            foreach (var reading in unrolls)
            {
                var sail = reading.Key;
                bool reefed = StandingOrderTargets.IsReefed(reading.Value);
                readings[sail] = reefed;
                if (reefed)
                {
                    _deployedOffIssued.Remove(sail);
                    continue;
                }

                bool deployed = _reefed.TryGetValue(sail, out bool wasReefed) && wasReefed;
                if (deployed && heading != _lastIssued)
                    _deployedOffIssued.Add(sail);
                else if (!deployed && (heading != _lastIssued || !_deployedOffIssued.Remove(sail)))
                    continue;
                if (heading != StandingOrderWindState.None)
                    issue.Add(new KeyValuePair<object, StandingOrderWindState>(sail, heading));
            }
            _reefed = readings;
            return issue;
        }

        /// <summary>
        /// One reading. <paramref name="apparentWindAngle"/>, <paramref name="heelDegrees"/> and
        /// <paramref name="waterPercent"/> are null when they could not be read. Returns the states whose orders to
        /// issue now, in order. With <paramref name="holdWind"/> (she is changing tack) only the triggers are issued; the
        /// wind is still noted, and <see cref="Settle"/> takes up from there.
        /// </summary>
        public List<StandingOrderWindState> Tick(float gameHours, float? apparentWindAngle, float? heelDegrees, float? waterPercent,
                                                 bool holdWind = false, StandingOrderTriggers mods = null)
        {
            var issue = new List<StandingOrderWindState>();
            _superseded.Clear();

            if (heelDegrees.HasValue)
            {
                if (TickTrigger(StandingOrderWindState.HeelAbove40, heelDegrees.Value, 40f, HeelRearmMarginDegrees, issue))
                {
                    Supersede(StandingOrderWindState.HeelAbove30);
                    Supersede(StandingOrderWindState.HeelAbove20);
                }
                if (TickTrigger(StandingOrderWindState.HeelAbove30, heelDegrees.Value, 30f, HeelRearmMarginDegrees, issue))
                    Supersede(StandingOrderWindState.HeelAbove20);
                TickTrigger(StandingOrderWindState.HeelAbove20, heelDegrees.Value, 20f, HeelRearmMarginDegrees, issue);
            }
            if (waterPercent.HasValue)
                TickTrigger(StandingOrderWindState.WaterAbove30, waterPercent.Value, 30f, WaterRearmMarginPercent, issue);
            if (mods != null)
                TickModTriggers(mods, issue);

            if (!apparentWindAngle.HasValue)
                return issue;

            var state = StandingOrderStates.Classify(apparentWindAngle.Value);
            if (state != _lastObserved)
            {
                Log?.Invoke("Wind changed from " + StandingOrderStates.Label(_lastObserved) + " to " + StandingOrderStates.Label(state)
                    + " angle=" + apparentWindAngle.Value.ToString("0.0", CultureInfo.InvariantCulture)
                    + " lastIssued=" + StandingOrderStates.Label(_lastIssued));
                _lastObserved = state;
            }

            if (holdWind || state == StandingOrderWindState.None)
                return issue;

            if (_lastIssued == StandingOrderWindState.None)
            {
                Issue(state, issue);
                return issue;
            }

            if (state == _lastIssued)
            {
                _pendingReturn = StandingOrderWindState.None;
                _returnStartedHours = -1f;
                return issue;
            }

            if (state == _previousIssued)
            {
                if (_pendingReturn != state)
                {
                    _pendingReturn = state;
                    _returnStartedHours = gameHours;
                    Log?.Invoke("Delaying return to " + StandingOrderStates.Label(state) + " for "
                        + ReturnDelayHours.ToString("0.00", CultureInfo.InvariantCulture) + " game hours.");
                    return issue;
                }
                if (gameHours - _returnStartedHours < ReturnDelayHours)
                    return issue;
            }

            Issue(state, issue);
            return issue;
        }

        /// <summary>
        /// Counts <paramref name="state"/>'s orders as issued: a tack is over and the caller issues them now, even if they were
        /// the last ones issued, or her sails are struck and they aren't wanted at all. The state before is forgotten, so tacking back doesn't wait out <see cref="ReturnDelayHours"/>.
        /// </summary>
        public void Settle(StandingOrderWindState state)
        {
            if (state == StandingOrderWindState.None)
                return;
            _lastIssued = _lastObserved = state;
            _previousIssued = _pendingReturn = StandingOrderWindState.None;
            _returnStartedHours = -1f;
            _deployedOffIssued.Clear(); // every set sail gets these
        }

        private void Issue(StandingOrderWindState state, List<StandingOrderWindState> issue)
        {
            issue.Add(state);
            _previousIssued = _lastIssued;
            _lastIssued = state;
            _deployedOffIssued.Clear(); // every set sail gets these
            _pendingReturn = StandingOrderWindState.None;
            _returnStartedHours = -1f;
        }

        private void TickModTriggers(StandingOrderTriggers mods, List<StandingOrderWindState> issue)
        {
            var firing = new List<StandingOrderWindState>();
            foreach (var state in mods.RegisteredStates)
            {
                bool holds = mods.Holds(state);
                if (_fired.Contains(state))
                {
                    if (!holds)
                    {
                        _fired.Remove(state);
                        Log?.Invoke(mods.Label(state) + " re-armed.");
                    }
                    continue;
                }
                if (!holds)
                {
                    _sustain[state] = 0;
                    continue;
                }
                _sustain.TryGetValue(state, out int readings);
                _sustain[state] = ++readings;
                if (readings >= Math.Max(1, mods.DefinitionOf(state).SustainReadings))
                    firing.Add(state);
            }

            // What a firing trigger stands in for counts as fired if it holds, whether it was due now or not: it re-arms
            // once it stops holding, like any trigger.
            var superseded = new HashSet<StandingOrderWindState>();
            foreach (var state in firing)
                foreach (var id in mods.DefinitionOf(state).Supersedes ?? new string[0])
                {
                    var other = mods.StateFor(id);
                    if (other != state && mods.DefinitionOf(other) != null && mods.Holds(other))
                        superseded.Add(other);
                }
            foreach (var state in firing)
            {
                if (superseded.Contains(state))
                    continue;
                _sustain[state] = 0;
                _fired.Add(state);
                Log?.Invoke(mods.Label(state) + " triggered.");
                issue.Add(state);
            }
            foreach (var other in superseded)
            {
                _fired.Add(other);
                _sustain[other] = 0;
            }
        }

        private void Supersede(StandingOrderWindState gentler)
        {
            if (_fired.Add(gentler))
                _superseded.Add(gentler);
            _sustain[gentler] = 0;
        }

        private bool TickTrigger(StandingOrderWindState trigger, float value, float threshold, float rearmMargin,
                                 List<StandingOrderWindState> issue)
        {
            if (_fired.Contains(trigger))
            {
                if (value < threshold - rearmMargin)
                {
                    _fired.Remove(trigger);
                    Log?.Invoke(StandingOrderStates.Label(trigger) + " re-armed at " + value.ToString("0.0", CultureInfo.InvariantCulture) + ".");
                }
                return false;
            }

            if (value <= threshold)
            {
                _sustain[trigger] = 0;
                return false;
            }

            _sustain.TryGetValue(trigger, out int readings);
            readings++;
            _sustain[trigger] = readings;
            if (readings < TriggerSustainReadings)
                return false;

            _sustain[trigger] = 0;
            _fired.Add(trigger);
            Log?.Invoke(StandingOrderStates.Label(trigger) + " triggered at " + value.ToString("0.0", CultureInfo.InvariantCulture) + ".");
            issue.Add(trigger);
            return true;
        }
    }
}
