using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One crewman goes to bed until fully rested. Started at once for that crewman (TaskBoard.AssignNow), who is
    /// off duty from then on: waiting for a free bed (the manager hands beds out), walking to it, then asleep. Not
    /// preemptible: the shift schedule, the navigator's watch and All Hands wake crew, not other work. A sleep the
    /// player ordered (<see cref="OrderedByPlayer"/>) is not cut short by the watch change.
    /// A board task (architecture step 4); replaces SleepRequest.
    /// </summary>
    public sealed class SleepTask : CrewTask
    {
        private const float PositioningGraceSeconds = 6f;

        private readonly Crewman crewman;
        private float positioningStartTime;
        private float positioningTimeTotal;
        // The bed's, when it moves by itself: told who sleeps in it.
        private Api.CrewRestFrame _frame;

        public SleepTask(Crewman crewman, bool orderedByPlayer = false)
        {
            this.crewman = crewman;
            OrderedByPlayer = orderedByPlayer;
        }

        public Crewman AssignedCrewman => crewman;
        /// <summary>The player sent them to bed (the roster's Sleep, the Work Requests' Send to Sleep).</summary>
        public bool OrderedByPlayer { get; }
        public Component AssignedBed { get; private set; }
        public bool WaitingForBed => Status == CrewTaskStatus.Positioning && AssignedBed == null;
        public bool Asleep => Status == CrewTaskStatus.Working;

        public override string Label => "Sleep";
        public override bool Preemptible => false;
        public override bool IsRest => true;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, crewman);
        public override IEnumerable<object> Claims => AssignedBed ? new object[] { AssignedBed } : System.Array.Empty<object>();
        public override string StatusText => WaitingForBed ? "waiting for a bed" : Status == CrewTaskStatus.Positioning ? "going to bed" : null;

        // 0 = exhausted, 1 = fully rested.
        public override double? Progress => Asleep && crewman.MaxStamina > 0 ? crewman.CurrentStamina / crewman.MaxStamina : (double?)null;

        // Full rest in 8 in-game hours (480 in-game minutes), regardless of MaxStamina.
        private float RestoreRatePerMinute => crewman.MaxStamina / 480f;

        protected override void OnBegin() { } // waits for a bed (BeginPositioning)

        /// <summary>The manager found a free bed and started the walk there.</summary>
        internal void BeginPositioning(Component bed)
        {
            AssignedBed = bed;
            positioningTimeTotal = Mathf.Max(0f, 7f - crewman.Dexterity);
            positioningStartTime = Time.time;
        }

        protected override void OnTick(double dtSeconds)
        {
            var navCoord = CrewNavigationCoordinator.Instance;
            if (AssignedBed != null && !LocatorUtils.IsBedStillOnBoat(AssignedBed))
            {
                // E.g. unloaded onto the dock. Auto/shift sleep will re-queue them if another bed is free.
                CrewDebugLog.Debug("Sleep", "Bed no longer on board; waking crew='" + crewman.Name + "'");
                Finish(CrewTaskResult.Abandoned("the bed left the boat"));
                return;
            }

            if (Status == CrewTaskStatus.Positioning)
            {
                if (AssignedBed != null
                    && (navCoord.IsPositioningComplete(this) || Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds))
                {
                    // Out of time (e.g. blocked by a crewmate at the bedside of a stacked hammock): lie down anyway,
                    // or Complete drops the lying pose and leaves them standing all night.
                    if (!navCoord.IsPositioningComplete(this))
                        navCoord.ForceArrival(this);
                    navCoord.Complete(this);
                    StartWorking();
                    _frame = Api.CrewRestFrame.Of(AssignedBed);
                    if (_frame)
                        _frame.Enter(crewman.Id);
                }
                return;
            }

            crewman.RestoreStamina(RestoreRatePerMinute * VirtualCrewManager.Instance.LastTickGameMinutes);
            if (crewman.CurrentStamina >= crewman.MaxStamina)
                Complete();
        }

        protected override void OnFinished()
        {
            if (_frame)
                _frame.Leave(crewman.Id);
            _frame = null;
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
            {
                crewman.SetShiftSleepPending(false);
                CrewNavigationCoordinator.Instance.OnSleepCompleted(crewman);
            }
            else
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
            }
        }
    }
}
