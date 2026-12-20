using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The sails of a remote vessel (docs/Flotilla.md, Setting sail): her own standing orders where they speak, and the sail
    /// planner for the rest. The planner weighs every sail at full hoist, furled or not, so one that can't drive her
    /// ahead however it is trimmed is taken in, and sail comes off as her heel passes <see cref="MaxHeel"/>.
    /// </summary>
    internal sealed class RemoteSails
    {
        /// <summary>The heel the sails are planned for, degrees. The hull itself is held under 30 (<see cref="AssistRules"/>).</summary>
        internal const float MaxHeel = 20f;
        private const float OverHeel = MaxHeel + 2f, OverHeelSeconds = 3f, HeelSmoothing = 4f;
        private const float PlanSeconds = 20f, PlanSecondsOver = 8f, PlanSecondsKeeping = 10f;
        /// <summary>Drive this far off what her speed needs is left be, as a share of it.</summary>
        private const double KeepingBand = 0.25;
        /// <summary>But not when her speed shows it: this far off (m/s), the same way as the drive, and only this much is let be.</summary>
        private const float SpeedBand = 0.4f;
        private const double KeepingBandOff = 0.08;
        private const float TooFast = 1f;
        /// <summary>Over the limit, each further plan that hasn't stood her up allows this share of the last one's heel.</summary>
        private const double Squeeze = 0.75;
        /// <summary>What stood her up is the most she carries for this long.</summary>
        private const float SqueezeHoldSeconds = 300f;
        /// <summary>A heel trigger's orders keep the sails they set for this long.</summary>
        private const float TriggerHoldSeconds = 300f;
        /// <summary>A rope or yard nearer its target than this is left alone.</summary>
        private const float Notice = 0.03f;
        /// <summary>Until it is known how she heels, no more sail once she heels this far.</summary>
        private const float CautiousHeel = 12f;

        private readonly List<ICommonSailActions> _sails;
        private readonly Func<VesselSaveData> _record;
        private readonly StandingOrderBook _book;
        private readonly StandingOrderDirector _director = new StandingOrderDirector();
        private readonly HeelBudgetEstimator _stiffness = new HeelBudgetEstimator();
        private readonly Dictionary<string, KeyValuePair<StandingOrderTargets, float>> _held = new Dictionary<string, KeyValuePair<StandingOrderTargets, float>>();
        private readonly List<RemoteSailJob> _jobs = new List<RemoteSailJob>();

        private SailPlanBuilder _builder;
        private SailPlanBuilder _built;
        private float _builtAt, _windAtBuild, _nextPlanAt, _heel = float.NaN, _overSince = -1f;
        private double _seedMoment, _seedHeel;
        private int _seedCount, _savedWindows;
        private StandingOrderWindState _windOrders, _tackOrders;
        private bool _over, _steady;
        private double? _squeezed;
        private float _squeezedUntil;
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
            });
            var saved = _record();
            _stiffness.Restore(saved.heelStiffness, saved.heelStiffnessWindows);
            _stiffness.TargetHeel = MaxHeel;
            _savedWindows = _stiffness.Windows;
        }

        /// <summary>Everything is to come in (Stop).</summary>
        internal bool Struck { get; private set; }
        /// <summary>Whether the last plan found a sail that drives her; null: none made on this course yet.</summary>
        internal bool? Draws { get; private set; }
        internal int PlansMade { get; private set; }
        internal int JobsLeft => _jobs.Count;
        internal bool Planning => _builder != null;
        /// <summary>The last plan, for the harness.</summary>
        internal string LastPlan { get; private set; } = "";
        internal IEnumerable<ICommonSailActions> All => _sails;
        internal StandingOrderBook Orders => _book;
        /// <summary>The hands have nothing left to do.</summary>
        internal bool AtRest => _jobs.Count == 0 && !_speedWanted.HasValue;
        internal int SailsSet => _sails.Count(IsSet);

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
        internal void Second(float apparentAngle, float heel, bool turning, bool changingTack, StandingOrderWindState tack)
        {
            heel = Mathf.Abs(heel);
            _heel = float.IsNaN(_heel) ? heel : _heel + (heel - _heel) / HeelSmoothing;
            if (Struck)
            {
                if (_jobs.Count == 0)
                    foreach (var sail in _sails.Where(IsSet))
                        Hoist(sail, 0f);
                return;
            }
            Learn(heel, turning);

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
                    if (_book.TryGet(tack, sail.getDefaultIdentifier(), out var targets))
                        Carry(sail, targets);
                _nextPlanAt = 0f;
            }

            if (_heel > OverHeel)
            {
                if (_overSince < 0f)
                    _overSince = Time.time;
                // Whatever the hands are at waits: sail comes off first.
                if (!_over && Time.time - _overSince >= OverHeelSeconds)
                {
                    _over = true;
                    CallOff();
                    _nextPlanAt = 0f;
                }
            }
            else
            {
                _overSince = -1f;
                if (_heel < MaxHeel)
                    _over = false;
            }

            if (_builder != null || _jobs.Count > 0 || Time.time < _nextPlanAt || changingTack && !_over || DipFirst())
                return;
            _builder = new SailPlanBuilder(_sails, _ => false);
            _nextPlanAt = Time.time + (_over ? PlanSecondsOver : _speedWanted.HasValue ? PlanSecondsKeeping : PlanSeconds);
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
            if (_builder == null || !mayPlan || !_builder.Step(HeelTrimDirector.BuildBudgetMs))
                return;
            var built = _builder;
            _builder = null;
            if (built.Error != null)
                CrewDebugLog.Debug("Flotilla", "Her sails can't be planned: " + built.Error);
            else if (!Struck)
                Plan(built);
        }

        /// <summary>Everything in hand is dropped and every winch let go.</summary>
        internal void CallOff()
        {
            foreach (var job in _jobs)
                if (job.UnderWay)
                    job.End();
            _jobs.Clear();
            _builder = null;
        }

        // ------------------------------------------------------------------ standing orders

        private void HoldFor(StandingOrderWindState trigger)
        {
            foreach (var sail in _sails)
            {
                string id = sail.getDefaultIdentifier();
                if (!_book.TryGet(trigger, id, out var targets))
                    continue;
                // Nothing else in hand matters as much.
                if (_held.Count == 0)
                    CallOff();
                _held[id] = new KeyValuePair<StandingOrderTargets, float>(targets, Time.time + TriggerHoldSeconds);
                Carry(sail, targets);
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
            return _book.TryGet(_windOrders, id, out var targets) ? targets : null;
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
            if (_over)
                return false;
            foreach (var sail in _sails.OfType<SimpleSail>().Where(IsSet))
            {
                var trim = BreathingLateens.Get(sail.getRealSail());
                if (trim != null && trim.OnBadTack && sail.getHalyardWinch() && sail.getHalyardWinch().rope)
                    Add(new RemoteDipJob(sail, trim));
            }
            return _jobs.Count > 0;
        }

        private void Plan(SailPlanBuilder built)
        {
            _built = built;
            _builtAt = Time.time;
            _windAtBuild = Wind.currentWind.magnitude;
            var p = built.Problem;
            var orders = built.Sails.Select(OrdersFor).ToList();
            bool known = _stiffness.Windows > 0;
            for (int i = 0; i < p.Sails.Count; i++)
            {
                var ps = p.Sails[i];
                if (ps.Options.Count == 0)
                    continue;
                if (orders[i] != null && orders[i].HasHalyard)
                    ps.MinStep = ps.MaxStep = Mathf.RoundToInt(orders[i].Halyard * SailPlanner.Steps);
                else if (_over || !known && _heel > CautiousHeel)
                    ps.MaxStep = ps.CurrentStep;
                else
                    // A little at a time: the heel builds, and is measured, in between.
                    ps.MaxStep = Math.Min(SailPlanner.Steps, ps.CurrentStep + (known ? 2 : 1));
                ps.MinStep = Math.Min(ps.MinStep, ps.MaxStep);
            }

            var present = SailPlanner.Present(p);
            double? budget = _stiffness.Budget(MaxHeel);
            // Over the limit, the heel she has tells more than what was learned, and less than all of it: the hull is held
            // up by then. So what she may carry goes down with every plan until she stands up.
            if (_over)
            {
                _squeezed = _squeezed * Squeeze ?? Math.Abs(present.Heel) * Squeeze * MaxHeel / Math.Max(_heel, MaxHeel);
                _squeezedUntil = Time.time + SqueezeHoldSeconds;
            }
            else if (Time.time > _squeezedUntil)
                _squeezed = null;
            if (_squeezed.HasValue)
                budget = Math.Min(budget ?? double.PositiveInfinity, _squeezed.Value);
            SailPlan plan;
            if (budget == null)
                plan = SailPlanner.Solve(p);
            else
            {
                plan = HeelTrimDirector.Constrain(p, budget.Value);
                if (Math.Abs(plan.Heel) > budget.Value)
                    plan = SailPlanner.Solve(p);
            }
            PlansMade++;
            Draws = plan.Forward > 0;
            if (_steady)
                _keeper?.Learn(present.Forward, _speed, _acceleration, _helped);
            double? drive = _speedWanted.HasValue ? _keeper.DriveFor(_speedWanted.Value, _speed) : null;
            bool easing = drive.HasValue && plan.Forward > drive.Value;
            if (easing)
                plan = SailPlanner.Ease(p, plan, drive.Value, keepOne: true);
            float fast = easing ? _speed - _speedWanted.Value : 0f;
            bool shows = Math.Abs(fast) > SpeedBand && Math.Sign(fast) == Math.Sign(present.Forward - plan.Forward);
            bool change = _over || present.Forward <= 0
                || (easing ? Math.Abs(present.Forward - plan.Forward) > (shows ? KeepingBandOff : KeepingBand) * Math.Max(plan.Forward, present.Forward)
                    : SailPlanner.ShouldReplace(p, present, plan));
            LastPlan = plan.Describe(p) + string.Format(CultureInfo.InvariantCulture, " (heel {0:F0}, budget {1:F0}, now {2:F0} ahead{3})",
                _heel, budget ?? -1, present.Forward, change ? "" : "; kept")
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
                if (dual && order.HasPortSheet) sheets[0] = order.PortSheet;
                if (dual && order.HasStarboardSheet) sheets[1] = order.StarboardSheet;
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
        private void Learn(float heel, bool turning)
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
            double moment = Math.Abs(SailPlanner.Present(p).Heel) * (_windAtBuild > 0.1f ? wind / _windAtBuild : 1f);
            // Held up by the help, she tells nothing of her own stiffness.
            bool steady = !turning && _jobs.Count == 0 && heel < AssistRules.HeelResistedFrom;
            _stiffness.Sample(Time.time, wind, moment, heel, steady, _heel > MaxHeel);
            if (!steady)
            {
                _seedCount = 0;
                _seedMoment = _seedHeel = 0;
            }
            else if (_stiffness.Windows == 0 && heel >= HeelBudgetEstimator.MinLearnHeel && moment > 0)
            {
                _seedMoment += moment;
                _seedHeel += heel;
                if (++_seedCount >= HeelTrimDirector.SeedSamples)
                    _stiffness.Restore(_seedMoment / _seedHeel, 1);
            }
            if (_stiffness.Windows == _savedWindows)
                return;
            _savedWindows = _stiffness.Windows;
            var record = _record();
            record.heelStiffness = _stiffness.Stiffness;
            record.heelStiffnessWindows = _stiffness.Windows;
        }
    }
}
