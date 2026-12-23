using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Trim a single-sheet sail: the deckhand walks to the sheet, reads the wind, and works the sheet to the length
    /// <see cref="SailTrimSolver"/> predicts gives the most forward drive with margin from the luffing cliff, moving it
    /// at most <see cref="SailTrimSolver.MaxSheetMove"/>. Claims the sheet winch. Finishing starts the sail's trim
    /// cooldown.
    /// </summary>
    public sealed class TrimTask : CrewTask
    {
        internal const int PriorityAutoTrim = 60;

        public SimpleSail Sail { get; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public string CommandName => "Auto-Trim";

        /// <summary>The plan the deckhand settled on once at the sheet (null until then).</summary>
        public SailTrimSolver.TrimPlan Plan { get; private set; }

        public override string Label => "Auto-Trim - " + (Sail?.getSailName() ?? "unknown");
        public override int Priority => PriorityAutoTrim;
        public override IEnumerable<object> Claims => Sail?.getSheetWinch() ? new object[] { Sail.getSheetWinch() } : System.Array.Empty<object>();
        public override IEnumerable<object> Dimensions => SailDimension.Of(Sail?.getSheetWinch());
        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member)
        {
            var winch = Sail?.getSheetWinch();
            return member is Crewman c && winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, winch)
                : float.MaxValue;
        }

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working && activeTarget != null ? activeTarget.GetProgress() / 100.0
            : (double?)null;

        protected override void OnBegin()
        {
            BeginPositioning(AssignedCrewman);
            CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, AssignedCrewman, Sail.getSheetWinch());
        }

        protected override void OnTick(double dtSeconds)
        {
            var navCoord = CrewNavigationCoordinator.Instance;
            if (Status == CrewTaskStatus.Working)
            {
                if (activeTarget == null || activeTarget.IsFinished())
                    Complete();
            }
            else if (navCoord.IsPositioningComplete(this) || IsPositioningComplete())
            {
                navCoord.Complete(this);
                Begin(AssignedCrewman);
            }
        }

        protected override void OnFinished()
        {
            var winch = Sail.getSheetWinch();
            var instructions = VirtualCrewManager.Instance.crewWinchInstructions;
            if (winch && activeTarget != null && instructions.TryGetValue(winch, out var held) && held == activeTarget)
                instructions.Remove(winch);
            CrewNavigationCoordinator.Instance.Cancel(this);
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
                VirtualCrewManager.Instance.StartTrimCooldown(Sail);
        }

        public float PositioningTimeTotal { get; private set; }
        private float positioningStartTime;
        private WinchTarget activeTarget;

        public TrimTask(SimpleSail sail)
        {
            Sail = sail;
        }

        private void BeginPositioning(Crewman crewman)
        {
            PositioningTimeTotal = 7 - crewman.Dexterity;
            positioningStartTime = Time.time;
        }

        private bool IsPositioningComplete() =>
            Time.time >= positioningStartTime + PositioningTimeTotal;

        private float GetPositioningProgress() =>
            PositioningTimeTotal <= 0f ? 0f
                : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / PositioningTimeTotal) * 100f;

        private void Begin(Crewman crewman)
        {
            StartWorking();
            Plan = SailTrimSolver.PlanSimple(Sail);
            CrewDebugLog.Debug("Trim", Sail.getSailName() + ": " + Plan);
            if (!Plan.HasMove)
                return; // already as good as a trim can make it; OnTick completes

            var winch = Sail.getSheetWinch();
            activeTarget = new WinchTarget(winch, Plan.Target[0]) { MaxPower = crewman.Strength * 5f };
            activeTarget.RecordStart();
            VirtualCrewManager.Instance.crewWinchInstructions[winch] = activeTarget;
        }
    }
}
