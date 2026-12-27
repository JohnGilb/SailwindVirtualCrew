using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Work on a Breathing Lateens lateen as a list of steps, each at one of its two winches:
    /// <list type="bullet">
    /// <item>at the sheet winch: the sheet length (the winch itself) and the sheet ease (Breathing Lateens' Alt-mode on
    /// that winch);</item>
    /// <item>at the reef winch (the lateen's halyard): the reef (the winch itself), the yard pitch (Alt-mode on it),
    /// and the dip of the yard across the mast.</item>
    /// </list>
    /// One deckhand works the steps in order, walking between the winches. Winch steps drive the rope through the crew
    /// winch instructions; pitch and ease are cranked a little every frame at the deckhand's strength. Claims both
    /// winches, and the pitch and ease worked at them.
    /// </summary>
    public abstract class LateenWorkTask : CrewTask
    {
        public SimpleSail Sail { get; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        public abstract string CommandName { get; }

        /// <summary>The yard was dipped across the mast during this task.</summary>
        public bool Dipped { get; private set; }

        public override IEnumerable<object> Claims =>
            WinchClaim(Sail?.getSheetWinch()).Concat(WinchClaim(Sail?.getHalyardWinch()))
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Pitch))
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Ease));

        /// <summary>A winch as a claim, which is its rope: pitch and ease are claimed apart from it.</summary>
        protected static IEnumerable<object> WinchClaim(GPButtonRopeWinch winch) =>
            winch ? new object[] { winch } : Enumerable.Empty<object>();

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member)
        {
            var winch = FirstWinch;
            return member is Crewman c && winch
                ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, winch)
                : float.MaxValue;
        }

        public override string StatusText =>
            Status == CrewTaskStatus.Open ? VirtualCrewManager.Instance?.DescribeWinchWait(this, Claims.OfType<GPButtonRopeWinch>())
            : repositioning && stepIndex < steps.Count ? "to the " + WinchName(steps[stepIndex].Winch)
            : WaitingText != null ? WaitingText
            : Status == CrewTaskStatus.Working && stepIndex < steps.Count ? steps[stepIndex].Describe()
            : null;

        public override double? Progress =>
            Status == CrewTaskStatus.Positioning ? GetPositioningProgress() / 100.0
            : Status == CrewTaskStatus.Working ? GetProgress() / 100.0
            : (double?)null;

        protected LateenWorkTask(SimpleSail sail)
        {
            Sail = sail;
        }

        // ------------------------------------------------------------------ for subclasses

        /// <summary>The winch the deckhand goes to first.</summary>
        protected abstract GPButtonRopeWinch FirstWinch { get; }

        /// <summary>Non-null while the task waits before (or between) its steps; shown as the status.</summary>
        protected virtual string WaitingText => null;

        /// <summary>The deckhand has arrived at the first winch.</summary>
        protected abstract void OnArrived();

        /// <summary>Once a second while <see cref="WaitingText"/> is set.</summary>
        protected virtual void OnWaitingTick() { }

        /// <summary>Every step is done (or skipped). Default: complete.</summary>
        protected virtual void OnStepsDone() => Complete();

        /// <summary>After the winches and navigation are released.</summary>
        protected virtual void OnLateenFinished() { }

        private protected LateenTrim Trim =>BreathingLateens.Get(Sail?.getRealSail());

        protected enum Kind { Sheet, Ease, Pitch, Reef, AlignForDip, Dip }

        protected sealed class Step
        {
            public Kind Kind;
            public GPButtonRopeWinch Winch;
            public float Target;
            /// <summary>Puts back what an earlier step changed; reached even when a dip is given up.</summary>
            public bool Restore;
            public bool Started;
            public float StartedAt;

            public string Describe()
            {
                switch (Kind)
                {
                    case Kind.Sheet: return "sheet to " + Pct(Target);
                    case Kind.Ease: return "sheet ease to " + Pct(Target);
                    case Kind.Pitch: return (Restore ? "yard pitch back to " : "yard pitch to ") + Pct(Target);
                    case Kind.Reef: return (Restore ? "sail back to " : "reef to ") + Pct(Target);
                    case Kind.AlignForDip: return "lining the yard up with the mast";
                    case Kind.Dip: return "dipping the yard";
                }
                return null;
            }
        }

        protected static string Pct(float v) => Mathf.RoundToInt(Mathf.Clamp01(v) * 100f) + "%";

        /// <summary>Reef target (fraction set) before a dip; Breathing Lateens dips only at 50% or less.</summary>
        internal const float DipReef = 0.40f;
        private const float RepositionTimeout = 30f;
        private const float StepTimeout = 45f;

        private readonly List<Step> steps = new List<Step>();
        private int stepIndex;
        private bool repositioning;
        private float repositionStart;
        private GPButtonRopeWinch currentWinch;
        private WinchTarget activeTarget;
        private bool arrived;

        public float PositioningTimeTotal { get; private set; }
        private float positioningStartTime;

        protected GPButtonRopeWinch CurrentWinch => currentWinch;

        /// <summary>Replace the steps and start the first (the ones at the winch in hand go first when reorder).</summary>
        protected void SetSteps(IEnumerable<Step> newSteps, bool hereFirst)
        {
            ReleaseActiveTarget();
            steps.Clear();
            steps.AddRange(newSteps);
            if (hereFirst)
            {
                var here = steps.Where(s => s.Winch == currentWinch).ToList();
                if (here.Count > 0 && here.Count < steps.Count)
                {
                    steps.RemoveAll(s => s.Winch == currentWinch);
                    steps.InsertRange(0, here);
                }
            }
            StartStep(0);
        }

        /// <summary>
        /// The dip, all at the reef winch: reef to under half (only if needed), line the yard up with the mast, dip,
        /// then put the pitch and the reef back as they were. Empty when there is no reef winch or no lateen state.
        /// </summary>
        protected List<Step> DipSteps()
        {
            var list = new List<Step>();
            var reef = Sail.getHalyardWinch();
            var trim = Trim;
            if (reef == null || reef.rope == null || trim == null)
                return list;

            var reefRope = reef.rope as RopeControllerSailReef;
            bool reverse = reefRope != null && reefRope.reverseReefing;
            // WinchTarget takes the fraction set (it flips reverse-reefing ropes itself).
            float setNow = reverse ? 1f - reef.rope.currentLength : reef.rope.currentLength;
            float pitchNow = trim.YardPitch;
            bool reefFirst = Sail.getRealSail().currentUnroll > 0.5f;

            if (reefFirst)
                list.Add(new Step { Kind = Kind.Reef, Winch = reef, Target = DipReef });
            list.Add(new Step { Kind = Kind.AlignForDip, Winch = reef, Target = trim.PitchToAlignWithMast() });
            list.Add(new Step { Kind = Kind.Dip, Winch = reef });
            list.Add(new Step { Kind = Kind.Pitch, Winch = reef, Target = pitchNow, Restore = true });
            if (reefFirst)
                list.Add(new Step { Kind = Kind.Reef, Winch = reef, Target = setNow, Restore = true });
            return list;
        }

        private string WinchName(GPButtonRopeWinch w) => w == Sail.getHalyardWinch() ? "reef winch" : "sheet";

        // ------------------------------------------------------------------ engine

        protected override void OnBegin()
        {
            BeginPositioning(AssignedCrewman);
            currentWinch = FirstWinch;
            CrewNavigationCoordinator.Instance.TryBeginWinchPositioning(this, AssignedCrewman, currentWinch);
        }

        protected override void OnTick(double dtSeconds)
        {
            var navCoord = CrewNavigationCoordinator.Instance;
            if (Status != CrewTaskStatus.Working)
            {
                if (navCoord.IsPositioningComplete(this) || IsPositioningComplete())
                {
                    navCoord.Complete(this);
                    StartWorking();
                }
                return;
            }

            if (Trim == null)
            {
                Fail("sail is no longer a Breathing Lateens lateen");
                return;
            }

            if (!arrived)
            {
                arrived = true;
                OnArrived();
                if (Status != CrewTaskStatus.Working) return;
            }

            if (WaitingText != null)
            {
                OnWaitingTick();
                return;
            }

            if (stepIndex >= steps.Count)
            {
                OnStepsDone();
                return;
            }

            if (repositioning)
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
                return;
            }

            var step = steps[stepIndex];
            if (StepDone(step))
            {
                ReleaseActiveTarget();
                StartStep(stepIndex + 1);
            }
            else if (Time.time - step.StartedAt > StepTimeout)
            {
                CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": gave up on " + step.Describe());
                ReleaseActiveTarget();
                if (!step.Restore && (step.Kind == Kind.AlignForDip || step.Kind == Kind.Reef && steps.Any(s => s.Kind == Kind.Dip)))
                    AbandonDip();
                else
                    StartStep(stepIndex + 1);
            }
        }

        /// <summary>Pitch and ease are worked a little every frame, at the deckhand's strength.</summary>
        protected override void OnFrame(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Working || WaitingText != null || repositioning || stepIndex >= steps.Count)
                return;
            var step = steps[stepIndex];
            var trim = Trim;
            if (trim == null)
                return;
            float rate = FieldRate(AssignedCrewman) * (float)dtSeconds;
            switch (step.Kind)
            {
                case Kind.Ease:
                    trim.SheetEase = Mathf.MoveTowards(trim.SheetEase, step.Target, rate);
                    break;
                case Kind.Pitch:
                case Kind.AlignForDip:
                    if (!trim.IsDipping)
                        trim.YardPitch = Mathf.MoveTowards(trim.YardPitch, step.Target, rate);
                    break;
            }
        }

        /// <summary>Pitch/ease change per second: a strong hand cranks Breathing Lateens' alt-mode faster.</summary>
        private static float FieldRate(Crewman c) => 0.03f + 0.012f * Mathf.Max(1, c != null ? c.Strength : 1);

        private bool StepDone(Step step)
        {
            var trim = Trim;
            switch (step.Kind)
            {
                case Kind.Sheet:
                case Kind.Reef:
                    return activeTarget == null || activeTarget.IsFinished()
                        || (step.Kind == Kind.Reef && !step.Restore && Sail.getRealSail().currentUnroll <= 0.5f
                            && steps.Any(s => s.Kind == Kind.Dip));
                case Kind.Ease:
                    return Mathf.Abs(trim.SheetEase - step.Target) <= 1e-4f;
                case Kind.Pitch:
                    return Mathf.Abs(trim.YardPitch - step.Target) <= 1e-4f;
                case Kind.AlignForDip:
                    if (trim.CanDipNow(out _))
                        return true;
                    if (Mathf.Abs(trim.YardPitch - step.Target) <= 1e-4f)
                        step.Target = trim.PitchToAlignWithMast(); // re-aim once there, in case the estimate was off
                    return false;
                case Kind.Dip:
                    if (!step.Started)
                    {
                        if (trim.IsDipping)
                            return false; // someone else's dip: let it finish
                        if (!trim.TryStartDip(out string reason))
                        {
                            CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": dip refused: " + reason);
                            return true;
                        }
                        step.Started = true;
                        Dipped = true;
                        CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": dipping the yard to side " + trim.DipSide);
                        return false;
                    }
                    return !trim.IsDipping;
            }
            return true;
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
            step.StartedAt = Time.time;
            if (step.Kind == Kind.Sheet || step.Kind == Kind.Reef)
            {
                activeTarget = new WinchTarget(step.Winch, step.Target) { MaxPower = AssignedCrewman.Strength * 5f };
                activeTarget.RecordStart();
                VirtualCrewManager.Instance.crewWinchInstructions[step.Winch] = activeTarget;
            }
        }

        // Could not reef or line the yard up for the dip: skip to putting things back.
        private void AbandonDip()
        {
            int restore = steps.FindIndex(stepIndex, s => s.Restore);
            StartStep(restore < 0 ? steps.Count : restore);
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

        protected sealed override void OnFinished()
        {
            ReleaseActiveTarget();
            var nav = CrewNavigationCoordinator.Instance;
            nav.Cancel(this);
            nav.Cancel((this, 1));
            OnLateenFinished();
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
            if (WaitingText != null) return 0f;
            if (steps.Count == 0) return 100f;
            float within = !repositioning && activeTarget != null ? activeTarget.GetProgress() / 100f : 0f;
            return Mathf.Clamp01((stepIndex + within) / steps.Count) * 100f;
        }
    }

    /// <summary>
    /// Trim a Breathing Lateens lateen: the deckhand goes to the sheet and reads the wind while
    /// <see cref="LateenTrimSolver"/> plans (a second or so). When the yard is on the bad tack (as Breathing Lateens
    /// shows it), the deckhand dips it to the good tack first (as <see cref="LateenDipTask"/>) and then plans afresh. The
    /// moves themselves (sheet length and ease, yard pitch, each by at most <see cref="SailTrimSolver.MaxSheetMove"/>
    /// toward the best trim there is, so a sail far off takes a few trims)
    /// are handed off as one order per dimension once the task completes, so deckhands work them like any other order
    /// and newer orders replace them (docs/SailOrderDimensions.md). Completing starts the sail's trim cooldown.
    /// Holds every lateen dimension while it plans (replaceable) and while it dips (not replaceable).
    /// </summary>
    public sealed class LateenTrimTask : LateenWorkTask
    {
        public override string CommandName => "Lateen Auto-Trim";
        public override string Label => "Lateen Auto-Trim - " + (Sail?.getSailName() ?? "unknown");
        public override int Priority => TrimTask.PriorityAutoTrim;

        public override IEnumerable<object> Dimensions =>
            SailDimension.Of(new[] { Sail?.getSheetWinch(), Sail?.getHalyardWinch() })
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Pitch))
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Ease))
                .Concat(SailDimension.Of(Sail, SailDimensionKind.Dip));

        /// <summary>A yard half way through a dip is not left there: newer orders wait for it.</summary>
        public override bool Replaceable => !dipping;

        /// <summary>The plan made (null until made).</summary>
        public LateenTrimPlan Plan { get; private set; }

        private const float PlanTimeout = 60f; // a whole search takes about 10 s, and two lateens may wait their turn
        private LateenTrimSolver.Job job;
        private float planRequestedAt;
        private bool waitingForPlan;
        private bool replanAfterSteps;
        private bool dipAttempted;
        private bool dipping;
        /// <summary>The final plan, handed off as orders once the task completes.</summary>
        private LateenTrimPlan handOff;

        public LateenTrimTask(SimpleSail sail) : base(sail) { }

        protected override GPButtonRopeWinch FirstWinch => Sail?.getSheetWinch();
        protected override string WaitingText => waitingForPlan ? "reading the wind" : null;

        protected override void OnBegin()
        {
            base.OnBegin();
            RequestPlan(); // plans while the deckhand walks
        }

        protected override void OnArrived() { }

        private void RequestPlan()
        {
            job?.Cancel("replaced");
            job = LateenTrimPlanner.Request(Sail, SailTrimSolver.MaxSheetMove);
            planRequestedAt = Time.time;
            waitingForPlan = true;
        }

        protected override void OnWaitingTick()
        {
            if (job != null && job.Done)
            {
                waitingForPlan = false;
                OnPlan(job.Plan);
            }
            else if (Time.time - planRequestedAt > PlanTimeout)
            {
                job?.Cancel("timed out");
                waitingForPlan = false;
                CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": plan timed out");
                Complete();
            }
        }

        private void OnPlan(LateenTrimPlan plan)
        {
            Plan = plan;
            CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": " + plan);
            if (plan == null || !plan.Valid)
            {
                SetSteps(Enumerable.Empty<Step>(), false); // OnStepsDone completes
                return;
            }

            if (plan.DipRecommended && !dipAttempted)
            {
                var dip = DipSteps();
                if (dip.Count > 0)
                {
                    dipAttempted = true;
                    replanAfterSteps = true;
                    dipping = true;
                    SetSteps(dip, false);
                    return;
                }
            }

            // The moves go to the board as orders of their own once this completes (it holds their dimensions).
            handOff = plan;
            Complete();
        }

        protected override void OnStepsDone()
        {
            if (replanAfterSteps)
            {
                replanAfterSteps = false;
                dipping = false;
                RequestPlan();
                return;
            }
            Complete();
        }

        protected override void OnLateenFinished()
        {
            job?.Cancel("task finished");
            if (!Result.HasValue || Result.Value.Outcome != CrewTaskOutcome.Completed)
                return;
            VirtualCrewManager.Instance.StartTrimCooldown(Sail);
            if (handOff != null)
                VirtualCrewManager.Instance.HandOffLateenTrim(Sail, handOff, Issuer);
        }
    }

    /// <summary>
    /// Set one Breathing Lateens control on the player's order: the yard pitch (worked at the reef winch, 0 horizontal
    /// to 1 vertical) or the sheet ease (worked at the sheet winch, 0 flat to 1 scooped). Claims only that setting, not
    /// the winch: another deckhand can work the winch's rope meanwhile (docs/SailOrderDimensions.md).
    /// </summary>
    public sealed class LateenSetTask : LateenWorkTask
    {
        public enum Control { Pitch, Ease }

        public Control What { get; }
        public float Target { get; }
        /// <summary>The order in the crew window's words ("Vertical", "1/4", "Scooped").</summary>
        public string SettingName { get; }

        /// <summary>Who gave it, in the label: "Standing Order ", "Auto-Trim " (empty for the Captain's own).</summary>
        public string CommandPrefix { get; set; } = "";
        public override string CommandName => CommandPrefix + (What == Control.Pitch ? "Yard Pitch " : "Sheet Ease ") + SettingName;
        public override string Label => CommandName + " - " + (Sail?.getSailName() ?? "unknown");
        /// <summary><see cref="SailWorkTask.PrioritySailWork"/>; auto-trim's hand-off orders run at auto-trim priority.</summary>
        public int PriorityLevel { get; set; } = SailWorkTask.PrioritySailWork;
        public override int Priority => PriorityLevel;
        public override bool TakenInOrder => true;

        /// <summary>The winch the control is worked at.</summary>
        public GPButtonRopeWinch Winch => What == Control.Pitch ? Sail?.getHalyardWinch() : Sail?.getSheetWinch();

        public override IEnumerable<object> Claims => Dimensions;
        public override IEnumerable<object> Dimensions =>
            SailDimension.Of(Sail, What == Control.Pitch ? SailDimensionKind.Pitch : SailDimensionKind.Ease);

        public LateenSetTask(SimpleSail sail, Control what, float target, string settingName) : base(sail)
        {
            What = what;
            Target = Mathf.Clamp01(target);
            SettingName = settingName;
        }

        protected override GPButtonRopeWinch FirstWinch => Winch;

        protected override void OnArrived()
        {
            var winch = Winch;
            if (winch == null)
            {
                Fail("no " + (What == Control.Pitch ? "reef" : "sheet") + " winch");
                return;
            }
            SetSteps(new[] { new Step { Kind = What == Control.Pitch ? Kind.Pitch : Kind.Ease, Winch = winch, Target = Target } }, false);
        }
    }

    /// <summary>
    /// Dip a Breathing Lateens lateen's yard across the mast, on the player's order or as part of
    /// the First Officer's heel plan (<see cref="HeelTrimDirector"/>). At the reef winch the deckhand
    /// reefs to under half if needed (Breathing Lateens dips only at 50% or less), lines the yard up with the mast
    /// (within ±10 degrees), dips it (the mod animates the dip and shifts the running shrouds), then puts the yard
    /// pitch and the reef back where they were. If the yard cannot be readied, nothing is dipped and the reef and
    /// pitch are still put back.
    /// </summary>
    public sealed class LateenDipTask : LateenWorkTask
    {
        /// <summary>
        /// The side of the mast to put the yard on (1 its usual side, -1 dipped across), looked at when the deckhand gets
        /// there: a yard already on it is left alone. Null: to the other side, whichever it is on.
        /// </summary>
        public int? ToSide { get; set; }

        /// <summary>Who gave it, in the label: "Heel Limit ", "Standing Order " (empty for the Captain's own).</summary>
        public string CommandPrefix { get; set; } = "";
        public override string CommandName => CommandPrefix + "Dip Yard";
        public override string Label => CommandName + " - " + (Sail?.getSailName() ?? "unknown");
        /// <summary><see cref="SailWorkTask.PrioritySailWork"/>; the First Officer's dips run at auto-trim priority.</summary>
        public int PriorityLevel { get; set; } = SailWorkTask.PrioritySailWork;
        public override int Priority => PriorityLevel;
        public override bool TakenInOrder => true;

        /// <summary>The reef and the pitch, both moved on the way: the sheet and its ease can be worked meanwhile.</summary>
        public override IEnumerable<object> Claims =>
            WinchClaim(Sail?.getHalyardWinch()).Concat(SailDimension.Of(Sail, SailDimensionKind.Pitch));
        /// <summary>
        /// The dip only: the reef and pitch it moves on the way are put back, and orders for them are kept in turn by
        /// its claims (docs/SailOrderDimensions.md).
        /// </summary>
        public override IEnumerable<object> Dimensions => SailDimension.Of(Sail, SailDimensionKind.Dip);
        /// <summary>Once started the yard is not left half dipped.</summary>
        public override bool Replaceable => Status == CrewTaskStatus.Open;

        public LateenDipTask(SimpleSail sail) : base(sail) { }

        protected override GPButtonRopeWinch FirstWinch => Sail?.getHalyardWinch();

        protected override void OnArrived()
        {
            var trim = Trim;
            if (trim == null || trim.IsDipping || trim.DipSide == ToSide)
            {
                Complete();
                return;
            }
            var steps = DipSteps();
            CrewDebugLog.Debug("Trim", "Lateen " + Sail.getSailName() + ": dip from side " + trim.DipSide + " in " + steps.Count + " steps");
            SetSteps(steps, false);
        }
    }
}
