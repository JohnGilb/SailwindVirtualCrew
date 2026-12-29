using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One deckhand hauling one mooring line during a Heave In: walks to the line's fairlead and hauls while the
    /// <see cref="HeaveInOperation"/> says that end of the hull still has a way to come. The operation does the hauling
    /// (it weighs every line together); the task puts a hand on the line, sets the pace by their strength, and ends
    /// when the operation is done with the line. On a held or eased line (a spring, a crossed line) the hand stands by
    /// it while the operation pays it out: that task ranks below all other work, so it only takes a deckhand nobody
    /// else needs, and a hauled line still waiting for a hand takes them off it.
    /// </summary>
    public sealed class HeaveInTask : CrewTask
    {
        private const float PositioningGraceSeconds = 6f;
        /// <summary>Standing by a held or eased line: below every other deckhand duty, so it never preempts one.</summary>
        internal const int PriorityStandBy = 0;

        private readonly HeaveInOperation _operation;
        private readonly HeaveLine _line;
        private readonly string _name;
        private bool _concretePositioning;
        private float _positioningStart;
        private float _positioningTime;

        internal HeaveInTask(HeaveInOperation operation, HeaveLine line)
        {
            _operation = operation;
            _line = line;
            _name = MooringLocator.SpokenName(line.Rope);
        }

        public PickupableBoatMooringRope TargetRope => _line.Rope;
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => "Heave In (" + _name + ")";
        public override int Priority => _line.Hauled ? MooringTask.PriorityMooring : PriorityStandBy;
        public override IEnumerable<object> Claims => _line.Rope ? new object[] { _line.Rope } : base.Claims;
        public override bool AlreadyDone => _line.Done;
        public override string StatusText => Status == CrewTaskStatus.Working ? _line.Activity : null;

        public override double? Progress =>
            Status == CrewTaskStatus.Working ? _operation.ProgressOf(_line.Half) : (double?)null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member)
        {
            if (!(member is Crewman c) || !TryGetFairleadLocal(out var local))
                return float.MaxValue;
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(c, local);
        }

        private bool TryGetFairleadLocal(out Vector3 local)
        {
            local = Vector3.zero;
            if (!_line.Rope || !MooringLocator.TryFindRope(_line.Rope, out var info))
                return false;
            local = info.AnchorLocal;
            return true;
        }

        protected override void OnBegin()
        {
            if (_line.Done || !TryGetFairleadLocal(out var local))
            {
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, _line.DoneReason ?? "nothing left to do"));
                return;
            }

            var crewman = AssignedCrewman;
            _positioningTime = Mathf.Max(0f, 7f - crewman.Dexterity);
            _positioningStart = Time.time;
            _concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                this, crewman, local, FacingCleat(local), "heaving in the " + _name);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (_line.SwapRequested && Status == CrewTaskStatus.Working)
            {
                // Over to a line nobody is on; this one is called back to in a while.
                CrewDebugLog.Debug("HeaveIn", Label + ": " + (AssignedCrewman != null ? AssignedCrewman.Name : "nobody")
                    + " hands off to another line");
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "handed off"));
                return;
            }

            if (_line.Done)
            {
                _line.Manned = false;
                CrewDebugLog.Debug("HeaveIn", Label + " done: " + _line.DoneReason
                    + " (" + (AssignedCrewman != null ? AssignedCrewman.Name : "nobody") + ")");
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, _line.DoneReason));
                return;
            }

            if (Status == CrewTaskStatus.Positioning && (PositionReached() || Time.time >= _positioningStart + _positioningTime + PositioningGraceSeconds))
            {
                StartWorking();
                var crewman = AssignedCrewman;
                _line.HaulRate = MooringHeaveRules.HaulRate(crewman != null ? crewman.Strength : 3);
                _line.Manned = true;
            }
        }

        private bool PositionReached()
        {
            return _concretePositioning
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                : Time.time >= _positioningStart + _positioningTime;
        }

        private Quaternion FacingCleat(Vector3 fairleadLocal)
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context != null && _line.Rope)
            {
                Vector3 dir = context.WorldBoat.InverseTransformPoint(HeaveInSurvey.CleatWorld(_line.Rope)) - fairleadLocal;
                dir.y = 0f;
                if (dir.sqrMagnitude > 0.001f)
                    return Quaternion.LookRotation(dir.normalized, Vector3.up);
            }
            return Quaternion.identity;
        }

        // A hand taken off the line (preempted, fired, the order withdrawn) leaves it where it is.
        protected override void OnCancel(CrewTaskResult why)
        {
            _line.Manned = false;
            Finish(why);
        }

        protected override void OnFinished()
        {
            _line.Manned = false;
            if (!_line.Done && Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Cancelled)
            {
                // A hauled line stops coming in; a held or eased line is still paid out, just with nobody at it.
                if (_line.Hauled)
                    _line.Finish("stood down");
                else
                    _line.Unattended = true;
            }
            CrewNavigationCoordinator.Instance.Complete(this);
            _concretePositioning = false;
        }
    }
}
