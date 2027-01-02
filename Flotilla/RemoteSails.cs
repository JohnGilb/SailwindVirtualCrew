using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The sails of a remote vessel (docs/Flotilla.md, Setting sail): her own standing orders where they speak, and the sail
    /// planner for the rest. The planner weighs every sail at full hoist, furled or not, and sets each straight to whatever
    /// drives her ahead most: one that can't drive her ahead however it is trimmed is taken in. Heel is no concern of it, as
    /// the hull is never let roll past <see cref="AssistRules.HeelClamp"/>: with so little awareness of what is about her, she
    /// needs the edge to keep up with the Captain.
    /// </summary>
    internal sealed class RemoteSails
    {
        private const float HeelSmoothing = 4f;
        private const float PlanSeconds = 20f, PlanSecondsKeeping = 10f;
        /// <summary>Drive this far off what her speed needs is left be, as a share of it.</summary>
        private const double KeepingBand = 0.25;
        /// <summary>But not when her speed shows it: this far off (m/s), the same way as the drive, and only this much is let be.</summary>
        private const float SpeedBand = 0.4f;
        private const double KeepingBandOff = 0.08;
        private const float TooFast = 1f;
        /// <summary>A heel trigger's orders keep the sails they set for this long.</summary>
        private const float TriggerHoldSeconds = 300f;
        /// <summary>A rope or yard nearer its target than this is left alone.</summary>
        private const float Notice = 0.03f;
        /// <summary>How she heels is still learned, for when the Captain comes aboard (the flagship's heel limit uses it).</summary>
        private const float LearnForHeel = 20f;

        private readonly List<ICommonSailActions> _sails;
        private readonly Func<VesselSaveData> _record;
        private readonly StandingOrderBook _book;
        private readonly StandingOrderDirector _director = new StandingOrderDirector();
        private readonly HeelBudgetEstimator _stiffness = new HeelBudgetEstimator();
        private readonly Dictionary<string, KeyValuePair<StandingOrderTargets, float>> _held = new Dictionary<string, KeyValuePair<StandingOrderTargets, float>>();
        private readonly List<RemoteSailJob> _jobs = new List<RemoteSailJob>();

        private SailPlanBuilder _builder;
        // Built, and being solved on another thread: a big rig takes tens of milliseconds.
        private SailPlanBuilder _posed;
        private Task<SailPlan> _solving;
        private List<StandingOrderTargets> _posedOrders;
        private float _posedWind;
        private SailPlanBuilder _built;
        private float _builtAt, _windAtBuild, _nextPlanAt, _heel = float.NaN;
        private readonly StiffnessSeed _seed = new StiffnessSeed();
        private int _savedWindows;
        private StandingOrderWindState _windOrders, _tackOrders;
        private bool _steady;
        private readonly SpeedKeeper _keeper;
        private float? _speedWanted;
        private float _speed, _acceleration, _helped, _plannedAt, _plannedFor = float.PositiveInfinity;

        internal RemoteSails(ShipRig rig, SpeedKeeper keeper, Func<VesselSaveData> record)
        {
            _keeper = keeper;
            _sails = rig.Sails.Where(s => s.getRealSail() != null && (s is SimpleSail || s is DualSheetSail)).ToList();
            _record = record;
            _book = new StandingOrderBook(() =>
            {
                var r = _record();
                return r.standingOrders ?? (r.standingOrders = new List<StandingOrderConditionSaveData>());
            }, Groups, () => _sails.Select(StandingOrderSails.Of));
            var saved = _record();
            HeelList.Restore(_stiffness, saved);
            _stiffness.TargetHeel = LearnForHeel;
            _savedWindows = _stiffness.Windows;
        }

        // Her sail groups, read again when her record gets new ones (the Captain was aboard).
        private IEnumerable<IStandingOrderGroup> Groups()
        {
            var saved = _record().sailGroups;
            if (_groups == null || !ReferenceEquals(saved, _groupsSaved))
            {
                _groupsSaved = saved;
                _groups = VesselRecords.GroupsOf(saved);
            }
            return _groups;
        }

        private List<SailGroupSaveData> _groupsSaved;
        private List<SailGroup> _groups;

        /// <summary>Everything is to come in (Stop).</summary>
        internal bool Struck { get; private set; }
        /// <summary>Whether the last plan found a sail that drives her; null: none made on this course yet.</summary>
        internal bool? Draws { get; private set; }
        internal int PlansMade { get; private set; }
        internal int JobsLeft => _jobs.Count;
        internal bool Planning => _builder != null || _solving != null;
        /// <summary>The last plan, for the harness.</summary>
        internal string LastPlan { get; private set; } = "";
        internal IEnumerable<ICommonSailActions> All => _sails;
        internal StandingOrderBook Orders => _book;
        /// <summary>The hands have nothing left to do.</summary>
        internal bool AtRest => _jobs.Count == 0 && !_speedWanted.HasValue;
        internal int SailsSet => _sails.Count(IsSet);
        /// <summary>
        /// The last plan held sail back to keep the speed asked: she could go faster, so her speed is her choice and not her
        /// best (the flotilla's pace doesn't slow for her). False under all the sail she can carry.
        /// </summary>
        internal bool Spare { get; private set; }

        private static bool IsSet(ICommonSailActions s) => s.getRealSail() && s.getRealSail().currentUnroll > SailPlanBuilder.FurledUnroll;

        /// <summary>
        /// The speed she is to keep (m/s), null for all she can carry, and how she goes now. She slows by taking in sail, even
        /// sail her standing orders set.
        /// </summary>
        /// <param name="helped">The quiet help's push ahead (m/s²), which is not the sails'.</param>
        internal void Keep(float? wanted, float speed, float acceleration, float helped)
        {
            if (_keeper == null)
                wanted = null;
            if (wanted.HasValue != _speedWanted.HasValue)
                _nextPlanAt = Mathf.Min(_nextPlanAt, _plannedAt + PlanSecondsKeeping);
            _speedWanted = wanted;
            _speed = speed;
            _acceleration = acceleration;
            _helped = helped;
            // The ship ahead is stopping: trimming can wait, sail has to come off.
            if (wanted.HasValue && !Struck && speed > wanted + TooFast && _plannedFor > wanted + TooFast)
            {
                CallOff();
                _plannedFor = wanted.Value;
                _nextPlanAt = 0f;
            }
        }

        /// <summary>A new order or course: look the sails over at once.</summary>
        internal void PlanNow()
        {
            _nextPlanAt = 0f;
            Draws = null;
        }

        internal void SetStruck(bool struck)
        {
            if (struck == Struck)
                return;
            Struck = struck;
            CallOff();
            _held.Clear();
            _director.Reset();
            _windOrders = _tackOrders = StandingOrderWindState.None;
            PlanNow();
        }

        /// <summary>Once a second. <paramref name="tack"/>: the tack orders that apply now, while she changes tack; else None.</summary>
        /// <param name="heel">+ to port.</param>
        /// <param name="starboardList">Her list from her loading, + to starboard.</param>
        internal void Second(float apparentAngle, float heel, bool turning, bool changingTack, StandingOrderWindState tack, float starboardList = 0f)
        {
            // The wind from starboard (+) heels her to port.
            float lee = apparentAngle >= 0f ? 1f : -1f, leeward = heel * lee, list = -starboardList * lee;
            heel = Mathf.Abs(heel);
            _heel = float.IsNaN(_heel) ? heel : _heel + (heel - _heel) / HeelSmoothing;
            if (Struck)
            {
                if (_jobs.Count == 0)
                    foreach (var sail in _sails.Where(IsSet))
                        Hoist(sail, 0f);
                return;
            }
            Learn(leeward, list, turning);

            foreach (var state in _director.Tick((float)CrewReactions.GameHoursNow, apparentAngle, heel, null, holdWind: changingTack))
            {
                if (StandingOrderStates.IsHeelTrigger(state))
                    HoldFor(state);
                else if (!StandingOrderStates.IsSpecialTrigger(state))
                {
                    _windOrders = state;
                    _nextPlanAt = 0f;
                }
            }
            if (tack != _tackOrders)
            {
                _tackOrders = tack;
                foreach (var sail in _sails)
                    if (_book.TryGet(tack, StandingOrderSails.Of(sail), out var targets))
                        Carry(sail, targets);
                _nextPlanAt = 0f;
            }

            if (Planning || _jobs.Count > 0 || Time.time < _nextPlanAt || changingTack || DipFirst())
                return;
            _builder = new SailPlanBuilder(_sails, _ => false);
            _nextPlanAt = Time.time + (_speedWanted.HasValue ? PlanSecondsKeeping : PlanSeconds);
            _plannedAt = Time.time;
            _plannedFor = _speedWanted ?? float.PositiveInfinity;
            _steady = !turning;
        }

        /// <summary>Every frame: the hands at work, and a little of the plan when <paramref name="mayPlan"/>.</summary>
        internal void Frame(int hands, float power, bool mayPlan)
        {
            for (int i = _jobs.Count - 1; i >= 0; i--)
                if (_jobs[i].UnderWay && _jobs[i].Frame())
                    _jobs.RemoveAt(i);
            int busy = _jobs.Count(j => j.UnderWay);
            for (int i = 0; i < _jobs.Count && busy < hands; i++)
            {
                var job = _jobs[i];
                // In the order given: a halyard's reef comes before whatever else is wanted of it.
                if (job.UnderWay || _jobs.Any(o => o.UnderWay && o.Winches.Intersect(job.Winches).Any())
                    || _jobs.Take(i).Any(o => o.Winches.Intersect(job.Winches).Any()))
                    continue;
                job.Give(power);
                busy++;
            }
            if (_solving != null)
            {
                if (_solving.IsCompleted)
                    Solved();
                return;
            }
            if (_builder == null || !mayPlan || !_builder.Step(HeelTrimDirector.BuildBudgetMs))
                return;
            var built = _builder;
            _builder = null;
            if (built.Error != null)
                CrewDebugLog.Debug("Flotilla", "Her sails can't be planned: " + built.Error);
            else if (!Struck)
                Pose(built);
        }

        /// <summary>Everything in hand is dropped and every winch let go.</summary>
        internal void CallOff()
        {
            foreach (var job in _jobs)
                if (job.UnderWay)
                    job.End();
            _jobs.Clear();
            _builder = null;
            _solving = null;
        }

        // ------------------------------------------------------------------ standing orders

        private void HoldFor(StandingOrderWindState trigger)
        {
            foreach (var sail in _sails)
            {
                string id = sail.getDefaultIdentifier();
                if (!_book.TryGet(trigger, StandingOrderSails.Of(sail), out var targets))
                    continue;
                // Nothing else in hand matters as much.
                if (_held.Count == 0)
                    CallOff();
                _held[id] = new KeyValuePair<StandingOrderTargets, float>(targets, Time.time + TriggerHoldSeconds);
                Carry(sail, targets);
                // A plan under way was made without it.
                _builder = null;
                _solving = null;
                _nextPlanAt = 0f;
            }
        }

        // What the standing orders say of a sail now: a heel trigger's, then the wind's. Null: nothing.
        private StandingOrderTargets OrdersFor(ICommonSailActions sail)
        {
            string id = sail.getDefaultIdentifier();
            if (_held.TryGetValue(id, out var held))
            {
                if (Time.time < held.Value)
                    return held.Key;
                _held.Remove(id);
            }
            return _book.TryGet(_windOrders, StandingOrderSails.Of(sail), out var targets) ? targets : null;
        }

        private void Carry(ICommonSailActions sail, StandingOrderTargets order)
        {
            if (order.HasHalyard)
                Hoist(sail, order.Halyard);
            Trim(sail, null, order);
        }

        // ------------------------------------------------------------------ the plan

        // Yards on the bad tack first: a plan only weighs trims on the side the yard is on.
        private bool DipFirst()
        {
            foreach (var sail in _sails.OfType<SimpleSail>().Where(IsSet))
            {
                var trim = BreathingLateens.Get(sail.getRealSail());
                if (trim != null && trim.OnBadTack && sail.getHalyardWinch() && sail.getHalyardWinch().rope)
                    Add(new RemoteDipJob(sail, trim));
            }
            return _jobs.Count > 0;
        }

        private void Pose(SailPlanBuilder built)
        {
            var p = built.Problem;
            var orders = built.Sails.Select(OrdersFor).ToList();
            // Any hoist at once, for the most drive ahead: no heel budget.
            for (int i = 0; i < p.Sails.Count; i++)
            {
                var ps = p.Sails[i];
                if (ps.Options.Count == 0)
                    continue;
                if (orders[i] != null && orders[i].HasHalyard)
                    ps.MinStep = ps.MaxStep = Mathf.RoundToInt(orders[i].Halyard * SailPlanner.Steps);
                else
                    ps.MaxStep = SailPlanner.Steps;
                ps.MinStep = Math.Min(ps.MinStep, ps.MaxStep);
            }
            _posed = built;
            _posedOrders = orders;
            _posedWind = Wind.currentWind.magnitude;
            _solving = Task.Run(() => SailPlanner.Solve(p));
        }

        private void Solved()
        {
            var solving = _solving;
            _solving = null;
            if (solving.IsFaulted)
            {
                CrewDebugLog.Warn("Flotilla", "Planning her sails failed: " + solving.Exception?.GetBaseException());
                return;
            }
            if (!Struck)
                Plan(_posed, _posedOrders, solving.Result);
        }

        private void Plan(SailPlanBuilder built, List<StandingOrderTargets> orders, SailPlan plan)
        {
            _built = built;
            _builtAt = Time.time;
            _windAtBuild = _posedWind;
            var p = built.Problem;
            var present = SailPlanner.Present(p);
            PlansMade++;
            Draws = plan.Forward > 0;
            if (_steady)
                _keeper?.Learn(present.Forward, _speed, _acceleration, _helped);
            double? drive = _speedWanted.HasValue ? _keeper.DriveFor(_speedWanted.Value, _speed) : null;
            bool easing = drive.HasValue && plan.Forward > drive.Value;
            Spare = easing;
            if (easing)
                plan = SailPlanner.Ease(p, plan, drive.Value, keepOne: true);
            float fast = easing ? _speed - _speedWanted.Value : 0f;
            bool shows = Math.Abs(fast) > SpeedBand && Math.Sign(fast) == Math.Sign(present.Forward - plan.Forward);
            bool change = present.Forward <= 0
                || (easing ? Math.Abs(present.Forward - plan.Forward) > (shows ? KeepingBandOff : KeepingBand) * Math.Max(plan.Forward, present.Forward)
                    : SailPlanner.ShouldReplace(p, present, plan));
            LastPlan = plan.Describe(p) + string.Format(CultureInfo.InvariantCulture, " (heel {0:F0}, now {1:F0} ahead{2})",
                _heel, present.Forward, change ? "" : "; kept")
                + (_speedWanted.HasValue ? string.Format(CultureInfo.InvariantCulture, " (for {0:F1} m/s, makes {1:F1}, drive {2:F0})", _speedWanted.Value, _speed, drive ?? -1) : "");
            CrewDebugLog.Debug("Flotilla", "Sail plan: " + LastPlan);

            // Sail in first, with the trims, then out.
            foreach (bool raising in new[] { false, true })
                for (int i = 0; i < p.Sails.Count; i++)
                {
                    var ps = p.Sails[i];
                    var sail = built.Sails[i];
                    float now = sail.getRealSail().currentUnroll;
                    int step = change ? plan.Steps[i] : ps.CurrentStep;
                    bool ordered = orders[i] != null && orders[i].HasHalyard && !(easing && step < ps.MinStep);
                    float hoist = ordered ? orders[i].Halyard : step / (float)SailPlanner.Steps;
                    if ((ordered ? Mathf.Abs(hoist - now) > Notice : step != ps.CurrentStep) && hoist > now == raising)
                        Hoist(sail, hoist);
                    if (raising || hoist <= 0f)
                        continue;
                    int option = change ? plan.Options[i] : -1;
                    Trim(sail, option >= 0 && option < ps.Options.Count ? ps.Options[option].Tag as SailPlanTrim : null, orders[i]);
                }
        }

        // The plan's trim, with the standing orders' over it.
        private void Trim(ICommonSailActions sail, SailPlanTrim plan, StandingOrderTargets order)
        {
            bool dual = sail is DualSheetSail;
            var sheets = new float?[dual ? 2 : 1];
            float? pitch = null, ease = null;
            if (plan != null && !plan.Present)
            {
                if (plan.Lateen.HasValue)
                {
                    sheets[0] = plan.Lateen.Value.Sheet;
                    pitch = plan.Lateen.Value.Pitch;
                    ease = plan.Lateen.Value.Ease;
                }
                else if (plan.Sheets != null)
                    for (int k = 0; k < sheets.Length && k < plan.Sheets.Length; k++)
                        sheets[k] = plan.Sheets[k];
            }
            if (order != null)
            {
                if (!dual && order.HasSimpleSheet) sheets[0] = order.SimpleSheet;
                if (sail is DualSheetSail braced)
                {
                    SquareBrace.Fit(braced, order.PortSheet, order.StarboardSheet, out float port, out float starboard);
                    if (order.HasPortSheet) sheets[0] = port;
                    if (order.HasStarboardSheet) sheets[1] = starboard;
                }
                if (order.HasPitch) pitch = order.Pitch;
                if (order.HasEase) ease = order.Ease;
            }
            Sheets(sail, sheets);
            Yard(sail, pitch, ease);
        }

        // ------------------------------------------------------------------ the work

        // The last word on a winch is the one that counts.
        private void Add(RemoteSailJob job)
        {
            _jobs.RemoveAll(o => !o.UnderWay && o.Winches.Intersect(job.Winches).Any() && !(job is RemoteYardJob) && !(o is RemoteYardJob));
            _jobs.Add(job);
        }

        private void Hoist(ICommonSailActions sail, float hoist)
        {
            var winch = sail.getHalyardWinch();
            if (winch && winch.rope)
                Add(new RemoteRopeJob(new WinchTarget(winch, hoist)));
        }

        private void Sheets(ICommonSailActions sail, float?[] lengths)
        {
            var winches = sail is SimpleSail s ? new[] { s.getSheetWinch() }
                : sail is DualSheetSail d ? new[] { d.getPortSheetWinch(), d.getStarboardSheetWinch() } : new GPButtonRopeWinch[0];
            var targets = new List<WinchTarget>();
            bool moves = false;
            for (int k = 0; k < winches.Length && k < lengths.Length; k++)
            {
                if (!lengths[k].HasValue || !winches[k] || !winches[k].rope)
                    continue;
                targets.Add(new WinchTarget(winches[k], lengths[k].Value));
                moves |= Mathf.Abs(winches[k].rope.currentLength - lengths[k].Value) > Notice;
            }
            if (moves)
                Add(new RemoteRopeJob(targets.ToArray()));
        }

        private void Yard(ICommonSailActions sail, float? pitch, float? ease)
        {
            var trim = sail is SimpleSail ? BreathingLateens.Get(sail.getRealSail()) : null;
            if (trim == null || !sail.getHalyardWinch())
                return;
            if (pitch.HasValue && Mathf.Abs(trim.YardPitch - pitch.Value) <= Notice) pitch = null;
            if (ease.HasValue && Mathf.Abs(trim.SheetEase - ease.Value) <= Notice) ease = null;
            if (pitch.HasValue || ease.HasValue)
                Add(new RemoteYardJob((SimpleSail)sail, trim, pitch, ease));
        }

        // ------------------------------------------------------------------ how she heels

        // Learned as HeelTrimDirector learns it on the flagship, and kept in the same place.
        private void Learn(float heel, float list, bool turning)
        {
            if (_built == null || Time.time - _builtAt > 4f * PlanSeconds)
                return;
            var p = _built.Problem;
            for (int i = 0; i < p.Sails.Count; i++)
            {
                var real = _built.Sails[i].getRealSail();
                if (real)
                    p.Sails[i].CurrentStep = Mathf.Clamp(Mathf.RoundToInt(real.currentUnroll * SailPlanner.Steps), 0, SailPlanner.Steps);
            }
            float wind = Wind.currentWind.magnitude;
            double moment = SailPlanner.Present(p).Heel * (_windAtBuild > 0.1f ? wind / _windAtBuild : 1f);
            // Held up by the help, she tells nothing of her own stiffness.
            bool steady = !turning && _jobs.Count == 0 && Mathf.Abs(heel) < AssistRules.HeelResistedFrom;
            _stiffness.Sample(Time.time, wind, moment, heel, steady, _heel > LearnForHeel, list);
            if (_stiffness.Windows <= 1)
            {
                if (Mathf.Abs(heel) < AssistRules.HeelResistedFrom)
                    _seed.Sample(Time.time, wind, moment, heel - list, steady);
                else
                    _seed.Clear();
                double? guess = _stiffness.Windows == 0 ? _seed.First : _heel > LearnForHeel ? _seed.Softer(_stiffness.Stiffness) : null;
                if (guess.HasValue)
                {
                    _stiffness.Restore(guess.Value, 1);
                    _savedWindows = -1;
                }
            }
            if (_stiffness.Windows == _savedWindows)
                return;
            _savedWindows = _stiffness.Windows;
            HeelList.Save(_stiffness, _record());
        }
    }
}
