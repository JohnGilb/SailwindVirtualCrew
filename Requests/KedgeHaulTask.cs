using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A deckhand at the anchor winch, hauling the ship to her kedge. <see cref="KedgeOperation"/> does the hauling and
    /// decides when it is over; the task puts a hand on the winch and sets the pace by their strength. Not a Raise Anchor
    /// order: that one counts as leaving port. Ranks just below mooring, and never gives up by itself.
    /// </summary>
    public sealed class KedgeHaulTask : CrewTask
    {
        internal const int PriorityHaul = 35;
        // Walking the length of a ship, at the slowest.
        private const float LongestWalkSeconds = 30f;

        private readonly KedgeOperation _operation;
        private bool _concretePositioning;
        private float _positioningStart, _positioningTime;

        internal KedgeHaulTask(KedgeOperation operation)
        {
            _operation = operation;
        }

        public Crewman AssignedCrewman => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        private GPButtonRopeWinch Winch => _operation.Survey.Winch;

        public override string Label => "Haul to the Kedge";
        public override int Priority => PriorityHaul;
        public override IEnumerable<object> Claims => Winch ? new object[] { Winch } : base.Claims;
        /// <summary>The anchor rope, as a Raise or Drop Anchor order's: one given by the Captain replaces the haul.</summary>
        public override IEnumerable<object> Dimensions => SailDimension.Of(Winch);
        public override bool AlreadyDone => _operation.Over;
        public override string StatusText => Status == CrewTaskStatus.Working ? _operation.HaulText : null;
        public override double? Progress => Status == CrewTaskStatus.Working ? _operation.HaulProgress : (double?)null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && Winch ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, Winch) : float.MaxValue;

        protected override void OnBegin()
        {
            _positioningStart = Time.time;
            _positioningTime = Mathf.Max(0f, 7f - AssignedCrewman.Dexterity);
            _concretePositioning = CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, AssignedCrewman, Winch);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (_operation.Over)
            {
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, _operation.Outcome));
                return;
            }
            if (Status != CrewTaskStatus.Positioning)
                return;
            float waited = Time.time - _positioningStart;
            bool arrived = _concretePositioning
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this) || waited >= LongestWalkSeconds
                : waited >= _positioningTime;
            if (!arrived)
                return;
            StartWorking();
            _operation.Man(this);
        }

        /// <summary>Leaves the winch for a while, the rope held as it is: the mooring lines want this hand.</summary>
        internal void StandAside() => Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "standing aside for the lines"));

        protected override void OnFinished()
        {
            _operation.Unman(this);
            CrewNavigationCoordinator.Instance.Cancel(this);
            _concretePositioning = false;
        }
    }
}
