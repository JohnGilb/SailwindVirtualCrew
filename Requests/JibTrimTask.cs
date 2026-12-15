using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Trim a two-sheet jib: one deckhand reads the wind, then works whichever sheets <see cref="SailTrimSolver"/> says
    /// need it (easing before hauling, so the sheets never fight), walking between the winches. Each sheet moves at
    /// most <see cref="SailTrimSolver.MaxSheetMove"/>. Claims both sheet winches. Finishing starts the sail's trim
    /// cooldown.
    /// </summary>
    public sealed class JibTrimTask : CrewTask
    {
        public DualSheetSail Sail { get; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public string CommandName => "Jib Auto-Trim";

        /// <summary>The plan the deckhand settled on once at the first sheet (null until then).</summary>
        public SailTrimSolver.TrimPlan Plan { get; private set; }

        public override string Label => "Jib Auto-Trim - " + (Sail?.getSailName() ?? "unknown");
        public override int Priority => TrimTask.PriorityAutoTrim;
        public override IEnumerable<object> Claims =>
            new object[] { Sail?.getPortSheetWinch(), Sail?.getStarboardSheetWinch() }.Where(w => w is GPButtonRopeWinch x && x);
        public override IEnumerable<object> Dimensions =>
            SailDimension.Of(new[] { Sail?.getPortSheetWinch(), Sail?.getStarboardSheetWinch() });
        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        // Whichever sheet is nearer.
        public override double EstimateCost(ICrewMember member)
        {
            if (Sail == null || !(member is Crewman c))
                return float.MaxValue;
            var port = Sail.getPortSheetWinch();
            var starboard = Sail.getStarboardSheetWinch();
            float distance = float.MaxValue;
            if (port)
                distance = Mathf.Min(distance, CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, port));
            if (starboard)
                distance = Mathf.Min(distance, CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, starboard));
            return distance;
        }

        public bool IsRepositioning => repositioning;
        public override string StatusText => repositioning ? "to the other sheet" : null;

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working ? GetProgress() / 100.0
            : (double?)null;

        protected override void OnBegin()
        {
            BeginPositioning(AssignedCrewman);
            // A first look at the sail decides which sheet to walk to; the plan is redone on arrival.
            var preview = SailTrimSolver.PlanDual(Sail);
            currentWinch = FirstStepWinch(preview) ?? Sail.getPortSheetWinch();
            CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, AssignedCrewman, currentWinch);
        }

        protected override void OnTick(double dtSeconds)
        {
            var navCoord = CrewNavigationCoordinator.Instance;
            if (Status == CrewTaskStatus.Working)
            {
                if (stepIndex >= steps.Count)
                {
                    Complete();
                }
                else if (repositioning)
                {
                    var next = steps[stepIndex].Winch;
                    navCoord.TryBeginWinchPositioning((this, 1), AssignedCrewman, next);
                    if (navCoord.IsPositioningComplete((this, 1)) || Time.time >= repositionStart + RepositionTimeout)
                    {
                        navCoord.Complete((this, 1));
                        repositioning = false;
                        currentWinch = next;
                        StartStep(stepIndex);
                    }
                }
                else if (activeTarget == null || WinchTarget.AllSettled(activeTarget))
                {
                    ReleaseActiveTarget();
                    StartStep(stepIndex + 1);
                }
            }
            else if (navCoord.IsPositioningComplete(this) || IsPositioningComplete())
            {
                navCoord.Complete(this);
                Begin();
            }
        }

        protected override void OnFinished()
        {
            ReleaseActiveTarget();
            var nav = CrewNavigationCoordinator.Instance;
            nav.Cancel(this);
            nav.Cancel((this, 1));
            if (Result.HasValue && Result.Value.Outcome == CrewTaskOutcome.Completed)
                VirtualCrewManager.Instance.StartTrimCooldown(Sail);
        }

        private const float RepositionTimeout = 30f;

        private struct Step { public GPButtonRopeWinch Winch; public float Target; }
        private readonly List<Step> steps = new List<Step>();
        private int stepIndex;
        private bool repositioning;
        private float repositionStart;
        private GPButtonRopeWinch currentWinch;
        private WinchTarget activeTarget;

        public float PositioningTimeTotal { get; private set; }
        private float positioningStartTime;

        public JibTrimTask(DualSheetSail sail)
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

        private float GetProgress()
        {
            if (steps.Count == 0) return 100f;
            float within = activeTarget != null && !repositioning ? activeTarget.GetProgress() / 100f : 0f;
            return Mathf.Clamp01((stepIndex + within) / steps.Count) * 100f;
        }

        private void Begin()
        {
            StartWorking();
            Plan = SailTrimSolver.PlanDual(Sail);
            CrewDebugLog.Debug("Trim", "Jib " + Sail.getSailName() + ": " + Plan);
            steps.Clear();
            steps.AddRange(StepsFor(Plan));
            // Start at the sheet already in hand when it is one of the steps.
            int here = steps.FindIndex(s => s.Winch == currentWinch);
            if (here > 0 && !IsEasing(steps[0]))
            {
                var first = steps[here];
                steps.RemoveAt(here);
                steps.Insert(0, first);
            }
            StartStep(0);
        }

        private void StartStep(int index)
        {
            stepIndex = index;
            if (index >= steps.Count)
                return;
            var step = steps[index];
            if (step.Winch != currentWinch)
            {
                repositioning = true;
                repositionStart = Time.time;
                return;
            }
            activeTarget = new WinchTarget(step.Winch, step.Target) { MaxPower = AssignedCrewman.Strength * 5f };
            activeTarget.RecordStart();
            VirtualCrewManager.Instance.crewWinchInstructions[step.Winch] = activeTarget;
        }

        private void ReleaseActiveTarget()
        {
            if (activeTarget == null) return;
            var instructions = VirtualCrewManager.Instance.crewWinchInstructions;
            var winch = activeTarget.Winch;
            if (winch && instructions.TryGetValue(winch, out var held) && held == activeTarget)
                instructions.Remove(winch);
            activeTarget = null;
        }

        private static bool IsEasing(Step s) => s.Winch && s.Winch.rope && s.Target > s.Winch.rope.currentLength;

        // Sheets that need moving, easing first so the hauled sheet never pulls against the other.
        private static List<Step> StepsFor(SailTrimSolver.TrimPlan plan)
        {
            var list = new List<Step>();
            if (plan == null || !plan.Valid) return list;
            for (int i = 0; i < plan.Winches.Length; i++)
                if (Mathf.Abs(plan.Target[i] - plan.Current[i]) > WinchTarget.TargetTolerance)
                    list.Add(new Step { Winch = plan.Winches[i], Target = plan.Target[i] });
            return list.OrderByDescending(IsEasing).ToList();
        }

        private static GPButtonRopeWinch FirstStepWinch(SailTrimSolver.TrimPlan plan) =>
            StepsFor(plan).Select(s => s.Winch).FirstOrDefault();
    }
}
