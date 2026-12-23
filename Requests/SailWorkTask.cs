using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public class WinchTarget
    {
        public GPButtonRopeWinch Winch { get; }
        public float TargetLength { get; set; }  // 0.0–1.0
        public float StartLength { get; private set; }

        /// <summary>Close enough that the rope isn't worth sending anyone to (a share of the rope).</summary>
        public const float TargetTolerance = 0.015f;
        /// <summary>How near the target a deckhand already at the winch brings the rope before leaving it.</summary>
        public const float FinishTolerance = 0.0005f;
        public float MaxPower { get; set; } = 25f;  // set to Strength*5 when crewman is assigned

        public WinchTarget(GPButtonRopeWinch winch, float targetLength)
        {
            Winch        = winch;
            TargetLength = Mathf.Clamp01(targetLength);

            // Check for reverse reefing
            if (winch.rope is RopeControllerSailReef)
            {
                var controller = (RopeControllerSailReef)winch.rope;

                if (controller.reverseReefing) 
                {
                    TargetLength = 1 - targetLength;
                }
            }
        }

        /// <summary>
        /// Set for a relative order (harden up, ease out): the change in rope length, worked out from wherever the rope
        /// is when the deckhand starts (<see cref="RecordStart"/>). Null once resolved, and for absolute targets.
        /// </summary>
        public float? RelativeDelta { get; private set; }

        private WinchTarget(GPButtonRopeWinch winch)
        {
            Winch = winch;
        }

        /// <summary>A change in rope length from wherever it is when the work starts (rope length, not fraction set).</summary>
        public static WinchTarget Relative(GPButtonRopeWinch winch, float delta) =>
            new WinchTarget(winch) { RelativeDelta = delta, TargetLength = winch.rope != null ? winch.rope.currentLength : 0f };

        /// <summary>
        /// This relative order follows <paramref name="earlier"/> on the same rope, which it replaces: an unresolved
        /// earlier delta adds to this one; otherwise this becomes the earlier target moved by the delta.
        /// </summary>
        public void FoldOnto(WinchTarget earlier)
        {
            if (!RelativeDelta.HasValue || earlier == null)
                return;
            if (earlier.RelativeDelta.HasValue)
                RelativeDelta = earlier.RelativeDelta.Value + RelativeDelta.Value;
            else
            {
                TargetLength = Mathf.Clamp01(earlier.TargetLength + RelativeDelta.Value);
                RelativeDelta = null;
            }
        }

        public void RecordStart()
        {
            StartLength = Winch.rope.currentLength;
            if (RelativeDelta.HasValue)
            {
                TargetLength = Mathf.Clamp01(StartLength + RelativeDelta.Value);
                RelativeDelta = null;
            }
        }

        /// <summary>Rope still to haul in (positive) or let out (negative).</summary>
        public float Error => Winch.rope.currentLength - TargetLength;

        // Negative output lets the rope out; positive pulls it in. The winch patch cuts the last step short to land on
        // the target (WinchSteps.Land).
        public float GetPower() => WinchSteps.Power(Error, MaxPower);

        /// <summary>Near enough that no work need be ordered. Work under way goes on until <see cref="IsFinished"/>.</summary>
        public bool IsAtTarget() => IsWithin(TargetTolerance);

        /// <summary>
        /// The rope is where it was ordered. An anchor's rope is let off with <see cref="TargetTolerance"/>: the game can
        /// refuse to haul it further, which would keep the deckhand there for good.
        /// </summary>
        public bool IsFinished() => IsWithin(Winch.rope is RopeControllerAnchor ? TargetTolerance : FinishTolerance);

        private bool IsWithin(float tolerance) =>
            Mathf.Abs(RelativeDelta ?? Error) <= tolerance;

        /// <summary>
        /// A sheet that cannot be hauled any shorter because the sail's other sheet is taut (<see cref="OpposedSheets"/>).
        /// </summary>
        public bool IsHeldByOtherSheet() =>
            (Winch.rope is RopeControllerSailAngleSquare || Winch.rope is RopeControllerSailAngleJib)
            && GetPower() > 0f && !Winch.rope.CanPull();

        /// <summary>
        /// Nothing more to do on ropes worked together: each is at its target or held by the other sheet. While one is
        /// still easing, the sheet it holds is not done: it can be hauled as the other goes out.
        /// </summary>
        public static bool AllSettled(params WinchTarget[] targets) =>
            targets.All(t => t.IsFinished() || t.IsHeldByOtherSheet());

        // 0 = rope at task-start length, 100 = rope at target length.
        public float GetProgress()
        {
            float range = TargetLength - StartLength;
            if (Mathf.Abs(range) < 0.001f) return 100f;
            return Mathf.Clamp01((Winch.rope.currentLength - StartLength) / range) * 100f;
        }
    }

    /// <summary>
    /// Work one or two winches to target lengths (raise, reef, sheet, anchor): deckhands walk to the winches, then
    /// the winch patch drives each rope to its target through the crew instructions. A heavy halyard needs two
    /// deckhands, one per winch. Claims its winches. A board task (architecture step 4); replaces SailWorkTask.
    /// </summary>
    public sealed class SailWorkTask : CrewTask
    {
        /// <summary>
        /// Every ordered piece of sail work (halyard, sheet, anchor, a Breathing Lateens pitch, ease or dip): one level,
        /// so no order preempts another; they are taken in the order given (<see cref="CrewTask.TakenInOrder"/>).
        /// Above auto-trim, which they still preempt, and below a rescue line.
        /// </summary>
        internal const int PrioritySailWork = 90;

        public ICommonSailActions Sail            { get; }
        public string             CommandName     { get; }
        public WinchTarget[]      Targets         { get; }
        public bool               RequiresTwoDeckhands { get; set; }
        public Crewman            AssignedCrewman  => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        public Crewman            AssignedCrewman2 => Assigned.Count > 1 ? Assigned[1] as Crewman : null;

        public override string Label => DisplayLabel;
        public override int CrewNeeded => RequiresTwoDeckhands ? 2 : 1;
        public override IEnumerable<object> Claims => Targets.Where(x => x?.Winch != null).Select(x => (object)x.Winch);
        /// <summary>The ropes it sets (docs/SailOrderDimensions.md).</summary>
        public override IEnumerable<object> Dimensions => SailDimension.Of(Targets.Where(x => x?.Winch != null).Select(x => x.Winch));
        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        /// <summary><see cref="PrioritySailWork"/>; auto-trim's hand-off orders run at auto-trim priority.</summary>
        public int PriorityLevel { get; set; } = PrioritySailWork;
        public override int Priority => PriorityLevel;

        /// <summary>Waiting for a winch another order is working: says which, for the work list.</summary>
        public override string StatusText =>
            Status == CrewTaskStatus.Open ? VirtualCrewManager.Instance?.DescribeWinchWait(this, Targets.Select(t => t?.Winch)) : null;
        public override bool TakenInOrder => true;

        public override double EstimateCost(ICrewMember member) => EstimateCost(member, 0);

        // The lead goes to the first winch, a partner to the second.
        public override double EstimateCost(ICrewMember member, int slot)
        {
            var winch = Targets != null && Targets.Length > slot ? Targets[slot].Winch : Targets?.FirstOrDefault()?.Winch;
            return member is Crewman c && winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, winch)
                : float.MaxValue;
        }

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working ? GetProgress() / 100.0
            : (double?)null;

        protected override void OnBegin() => BeginPositioning(AssignedCrewman, AssignedCrewman2);

        protected override void OnTick(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Working)
            {
                if (IsComplete())
                    Complete();
                return;
            }

            if (!IsPositioningComplete())
                return;
            var instructions = VirtualCrewManager.Instance.crewWinchInstructions;
            for (int i = 0; i < Targets.Length; i++)
            {
                var target = Targets[i];
                var targetCrew = RequiresTwoDeckhands && i == 1 && AssignedCrewman2 != null ? AssignedCrewman2 : AssignedCrewman;
                if (targetCrew == null)
                    continue;
                target.MaxPower = targetCrew.Strength * 5f;
                instructions[target.Winch] = target;
            }
            Begin();
        }

        // However it ended, the winches stop being driven by the crew.
        protected override void OnFinished()
        {
            CancelPositioning();
            var instructions = VirtualCrewManager.Instance.crewWinchInstructions;
            foreach (var target in Targets)
                if (target?.Winch != null && instructions.TryGetValue(target.Winch, out var held) && held == target)
                    instructions.Remove(target.Winch);
        }

        public float PositioningTimeTotal { get; private set; }
        private float positioningStartTime;
        private bool concretePositioning;
        private bool concretePositioning2;

        public SailWorkTask(ICommonSailActions sail, string commandName, params WinchTarget[] targets)
        {
            Sail        = sail;
            CommandName = commandName;
            Targets     = targets;
        }

        private void BeginPositioning(Crewman crewman, Crewman crewman2)
        {
            PositioningTimeTotal = 7 - crewman.Dexterity;
            if (RequiresTwoDeckhands && crewman2 != null)
                PositioningTimeTotal = Mathf.Max(PositioningTimeTotal, 7 - crewman2.Dexterity);
            positioningStartTime = Time.time;
            concretePositioning = Targets.Length > 0
                && CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, crewman, Targets[0].Winch,
                    CrewNavigationCoordinator.GetHalyardLookTarget(Sail, Targets[0].Winch));
            concretePositioning2 = RequiresTwoDeckhands
                && crewman2 != null
                && Targets.Length > 1
                && CrewNavigationCoordinator.Instance.TryBeginWinchPositioning((this, 1), crewman2, Targets[1].Winch,
                    CrewNavigationCoordinator.GetHalyardLookTarget(Sail, Targets[1].Winch));
        }

        private bool IsPositioningComplete()
        {
            if (concretePositioning && !CrewNavigationCoordinator.Instance.IsTracking(this))
                concretePositioning = false;
            if (concretePositioning2 && !CrewNavigationCoordinator.Instance.IsTracking((this, 1)))
                concretePositioning2 = false;

            bool firstComplete = concretePositioning
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                : Time.time >= positioningStartTime + PositioningTimeTotal;

            if (!RequiresTwoDeckhands)
                return firstComplete;

            bool secondComplete = concretePositioning2
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete((this, 1))
                : Time.time >= positioningStartTime + PositioningTimeTotal;

            return firstComplete && secondComplete;
        }

        // 100 = just started (full bar), 0 = arrived (empty bar) — drains continuously.
        private float GetPositioningProgress() =>
            RequiresTwoDeckhands
                ? (GetSinglePositioningProgress(this, concretePositioning)
                   + GetSinglePositioningProgress((this, 1), concretePositioning2)) * 0.5f
                : GetSinglePositioningProgress(this, concretePositioning);

        private void Begin()
        {
            if (concretePositioning)
            {
                CrewNavigationCoordinator.Instance.Complete(this);
                concretePositioning = false;
            }
            if (concretePositioning2)
            {
                CrewNavigationCoordinator.Instance.Complete((this, 1));
                concretePositioning2 = false;
            }

            foreach (var t in Targets)
                t.RecordStart();
            StartWorking();
        }

        private void CancelPositioning()
        {
            if (!concretePositioning)
            {
                if (!concretePositioning2)
                    return;
            }
            else
            {
                CrewNavigationCoordinator.Instance.Cancel(this);
                concretePositioning = false;
            }

            if (concretePositioning2)
            {
                CrewNavigationCoordinator.Instance.Cancel((this, 1));
                concretePositioning2 = false;
            }
        }

        private float GetSinglePositioningProgress(object owner, bool concrete)
        {
            return concrete
                ? CrewNavigationCoordinator.Instance.GetPositioningProgress(owner)
                : PositioningTimeTotal <= 0f ? 0f
                    : Mathf.Clamp01(1f - (Time.time - positioningStartTime) / PositioningTimeTotal) * 100f;
        }

        public string DisplayLabel => Sail != null ? $"{CommandName} — {Sail.getSailName()}" : CommandName;

        public bool IsComplete() => WinchTarget.AllSettled(Targets);

        // Average fraction across all targets, expressed as 0–100.
        private float GetProgress()
        {
            if (Targets.Length == 0) return 100f;
            return Targets.Average(t => t.GetProgress());
        }
    }
}
