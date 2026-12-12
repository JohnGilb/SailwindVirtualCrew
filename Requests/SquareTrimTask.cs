using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Trim a square sail: two deckhands, one at each sheet, brace the yard together to the sheet lengths
    /// <see cref="SailTrimSolver"/> picks (each sheet moves at most <see cref="SailTrimSolver.MaxSheetMove"/>).
    /// Claims both sheet winches. Finishing starts the sail's trim cooldown.
    /// </summary>
    public sealed class SquareTrimTask : CrewTask
    {
        public DualSheetSail Sail { get; }
        public Crewman AssignedCrewman  => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        public Crewman AssignedCrewman2 => Assigned.Count > 1 ? Assigned[1] as Crewman : null;
        public string CommandName => "Square Auto-Trim";

        public override string Label => "Square Auto-Trim - " + (Sail?.getSailName() ?? "unknown");
        public override int Priority => TrimTask.PriorityAutoTrim;
        public override int CrewNeeded => 2;
        public override IEnumerable<object> Claims =>
            new object[] { Sail?.getPortSheetWinch(), Sail?.getStarboardSheetWinch() }.Where(w => w is GPButtonRopeWinch x && x);
        public override IEnumerable<object> Dimensions =>
            SailDimension.Of(new[] { Sail?.getPortSheetWinch(), Sail?.getStarboardSheetWinch() });

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member) => EstimateCost(member, 0);

        // The lead takes the port sheet, the partner the starboard one.
        public override double EstimateCost(ICrewMember member, int slot)
        {
            var winch = slot == 0 ? Sail?.getPortSheetWinch() : Sail?.getStarboardSheetWinch();
            return member is Crewman c && winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, winch)
                : float.MaxValue;
        }

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working ? GetProgress() / 100.0
            : (double?)null;

        protected override void OnBegin()
        {
            BeginPositioning();
            CrewNavigationCoordinator.Instance.TryBeginWinchPositioning((this, 0), AssignedCrewman, Sail.getPortSheetWinch());
            CrewNavigationCoordinator.Instance.TryBeginWinchPositioning((this, 1), AssignedCrewman2, Sail.getStarboardSheetWinch());
        }

        protected override void OnTick(double dtSeconds)
        {
            var navCoord = CrewNavigationCoordinator.Instance;
            if (Status == CrewTaskStatus.Working)
            {
                if (IsComplete())
                    Complete();
                return;
            }

            bool c1 = navCoord.IsPositioningComplete((this, 0)) || IsPositioningComplete();
            bool c2 = navCoord.IsPositioningComplete((this, 1)) || IsPositioningComplete();
            if (c1 && c2)
            {
                navCoord.Complete((this, 0));
                navCoord.Complete((this, 1));
                Begin();
            }
        }

        protected override void OnFinished()
        {
            var instructions = VirtualCrewManager.Instance.crewWinchInstructions;
            var port = Sail.getPortSheetWinch();
            var starboard = Sail.getStarboardSheetWinch();
            if (port && portWT != null && instructions.TryGetValue(port, out var p) && p == portWT)
                instructions.Remove(port);
            if (starboard && starbWT != null && instructions.TryGetValue(starboard, out var st) && st == starbWT)
                instructions.Remove(starboard);
            var nav = CrewNavigationCoordinator.Instance;
            nav.Cancel((this, 0));
            nav.Cancel((this, 1));
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
                VirtualCrewManager.Instance.StartTrimCooldown(Sail);
        }

        /// <summary>The plan the team settled on once at the sheets (null until then).</summary>
        public SailTrimSolver.TrimPlan Plan { get; private set; }

        public float PositioningTimeTotal { get; private set; }
        private float positioningStartTime;

        private WinchTarget portWT;
        private WinchTarget starbWT;

        public SquareTrimTask(DualSheetSail sail)
        {
            Sail   = sail;
        }

        // Called after both crewmen are assigned.
        private void BeginPositioning()
        {
            PositioningTimeTotal = Mathf.Max(
                7 - AssignedCrewman.Dexterity,
                7 - AssignedCrewman2.Dexterity);
            positioningStartTime = Time.time;
        }

        private bool IsPositioningComplete() =>
            Time.time >= positioningStartTime + PositioningTimeTotal;

        private float GetPositioningProgress() =>
            PositioningTimeTotal <= 0f ? 0f
                : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / PositioningTimeTotal) * 100f;

        private void Begin()
        {
            StartWorking();
            Plan = SailTrimSolver.PlanDual(Sail);
            CrewDebugLog.Debug("Trim", "Square " + Sail.getSailName() + ": " + Plan);
            if (!Plan.HasMove)
                return; // OnTick completes

            // Shared power is the bottleneck of the two crew strengths.
            float sharedMaxPower = Mathf.Min(AssignedCrewman.Strength, AssignedCrewman2.Strength) * 5f;
            var mgr = VirtualCrewManager.Instance;
            portWT = new WinchTarget(Plan.Winches[0], Plan.Target[0]) { MaxPower = sharedMaxPower };
            portWT.RecordStart();
            starbWT = new WinchTarget(Plan.Winches[1], Plan.Target[1]) { MaxPower = sharedMaxPower };
            starbWT.RecordStart();
            mgr.crewWinchInstructions[Plan.Winches[0]] = portWT;
            mgr.crewWinchInstructions[Plan.Winches[1]] = starbWT;
        }

        private bool IsComplete() =>
            portWT == null || (portWT.IsAtTarget() && starbWT.IsAtTarget());

        private float GetProgress() =>
            portWT == null ? 100f : (portWT.GetProgress() + starbWT.GetProgress()) / 2f;
    }
}
