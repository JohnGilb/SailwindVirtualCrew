using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A crewman as the task board sees them. The plugin's Crewman implements it.</summary>
    [PublicApi]
    public interface ICrewMember
    {
        string Id { get; }
        string Name { get; }
        /// <summary>Role id ("Deckhand", "Pilot", ...; registered roles arrive in step 7).</summary>
        string Role { get; }
    }

    /// <summary>The crew the board can assign: who is free, and marking crew busy or free again.</summary>
    public interface ICrewRoster
    {
        IEnumerable<ICrewMember> Members { get; }
        /// <summary>Free for new work now (awake, aboard, not busy with anything, board task or not).</summary>
        bool IsFree(ICrewMember member);
        void Occupy(ICrewMember member, CrewTask task);
        void Release(ICrewMember member, CrewTask task);
    }

    [PublicApi]
    public enum CrewTaskStatus
    {
        /// <summary>Waiting for crew.</summary>
        Open,
        /// <summary>Crew assigned and on their way.</summary>
        Positioning,
        /// <summary>Crew at work.</summary>
        Working,
        /// <summary>Done; see <see cref="CrewTask.Result"/>.</summary>
        Finished,
    }

    [PublicApi]
    public enum CrewTaskOutcome
    {
        Completed,
        /// <summary>The task could not be done (unreachable, tool missing, ...).</summary>
        Failed,
        /// <summary>The issuer cancelled it.</summary>
        Cancelled,
        /// <summary>Interrupted: preempted, crewman fired or gone. Not resumed; the issuer re-issues if it wants.</summary>
        Abandoned,
    }

    [PublicApi]
    public struct CrewTaskResult
    {
        public readonly CrewTaskOutcome Outcome;
        public readonly string Reason;

        public CrewTaskResult(CrewTaskOutcome outcome, string reason = null)
        {
            Outcome = outcome;
            Reason = reason;
        }

        public static CrewTaskResult Completed => new CrewTaskResult(CrewTaskOutcome.Completed);
        public static CrewTaskResult Cancelled(string reason = null) => new CrewTaskResult(CrewTaskOutcome.Cancelled, reason);
        public static CrewTaskResult Abandoned(string reason) => new CrewTaskResult(CrewTaskOutcome.Abandoned, reason);
        public static CrewTaskResult Failed(string reason) => new CrewTaskResult(CrewTaskOutcome.Failed, reason);

        public override string ToString() => Reason == null ? Outcome.ToString() : Outcome + " (" + Reason + ")";
    }

    /// <summary>
    /// One piece of crew work on the <see cref="TaskBoard"/>: built-in tasks and (after 1.0) other mods' tasks alike.
    /// The board owns the lifecycle (open, assigned, positioning, working, finished) and raises an event on every
    /// transition; a task supplies what only it knows: who can do it, what it costs them, what it claims, and the
    /// work itself (<see cref="OnBegin"/>, <see cref="OnTick"/>, <see cref="OnFrame"/>, <see cref="OnCancel"/>).
    ///
    /// Tasks are not saved: they vanish on load, and issuers re-issue them (automatic issuers do so on their own
    /// next evaluation).
    /// </summary>
    [PublicApi]
    public abstract class CrewTask
    {
        private readonly List<ICrewMember> _assigned = new List<ICrewMember>();

        public long Id { get; internal set; }
        public CrewTaskStatus Status { get; private set; } = CrewTaskStatus.Open;
        /// <summary>Set once the task is Finished.</summary>
        public CrewTaskResult? Result { get; private set; }
        public IReadOnlyList<ICrewMember> Assigned => _assigned;
        /// <summary>Who submitted the task (the command source in effect at submission).</summary>
        public CommandSource Issuer { get; internal set; }
        [NotPublicApi]
        public TaskBoard Board { get; private set; }
        /// <summary>A cancel was requested and the task is finishing (e.g. returning cargo first).</summary>
        public bool Cancelling { get; private set; }
        public CrewTaskResult? PendingCancel { get; private set; }

        /// <summary>Short text for lists and the trace, e.g. "Bail (bucket)".</summary>
        public abstract string Label { get; }

        /// <summary>Higher runs first and may preempt lower (see <see cref="TaskBoard.PreemptFromPriority"/>); equal never preempts. Built-ins run from swab 10 to rescue line 110.</summary>
        public virtual int Priority => 0;

        /// <summary>
        /// True for orders that queue (sail work): among tasks of the same priority these are assigned in the order
        /// they were submitted, rather than nearest crewman first. Tasks without it go ahead of them at that priority.
        /// </summary>
        public virtual bool TakenInOrder => false;

        /// <summary>Crew needed at once (2 for square trims and heavy halyards).</summary>
        public virtual int CrewNeeded => 1;

        /// <summary>
        /// The full team: the board takes up to this many when they are free, and starts with no fewer than
        /// <see cref="CrewNeeded"/>. Defaults to <see cref="CrewNeeded"/>. A team isn't topped up once it has started.
        /// </summary>
        public virtual int CrewWanted => CrewNeeded;

        /// <summary>Whether this crewman could do the task (role, stamina, location). The board checks freedom itself.</summary>
        /// <remarks>Called once a second for each free crewman while the task waits for crew: keep it cheap, with no
        /// physics, path or scene searches (cache what those find when the task is made).</remarks>
        public abstract bool CanBeDoneBy(ICrewMember member);

        /// <summary>Relative cost for this crewman, usually the distance to walk. Lower is preferred.</summary>
        /// <remarks>Called as often as <see cref="CanBeDoneBy"/>, for those it allows: a straight-line distance is
        /// cheap enough, a path query is not.</remarks>
        public virtual double EstimateCost(ICrewMember member) => 0;

        /// <summary>
        /// Cost of this crewman taking a given place in a team (slot 0 is the lead, ranked with everything else;
        /// slot 1 the partner at the second winch, and so on). Defaults to <see cref="EstimateCost(ICrewMember)"/>.
        /// </summary>
        public virtual double EstimateCost(ICrewMember member, int slot) => EstimateCost(member);

        /// <summary>Things only one task may use at a time (a winch, an item, a bed, a station).</summary>
        public virtual IEnumerable<object> Claims => Array.Empty<object>();

        /// <summary>
        /// The settings this order sets (a sail's reef, sheet, yard pitch...), compared by value: one unfinished order
        /// per dimension (<see cref="TaskBoard.SubmitOrder"/>). Several may wait on one claim when their dimensions
        /// differ. Empty for work that is not an order.
        /// </summary>
        public virtual IEnumerable<object> Dimensions => Array.Empty<object>();

        /// <summary>
        /// False while a newer order on one of this task's dimensions must wait for it rather than replace it (a yard
        /// in the middle of a dip).
        /// </summary>
        public virtual bool Replaceable => true;

        /// <summary>
        /// True when there is nothing left to do (the deck is already clean): an open task then completes on the next
        /// tick without taking anyone.
        /// </summary>
        public virtual bool AlreadyDone => false;

        /// <summary>
        /// False for tasks that are a crewman's state rather than work (asleep in a bed, a standing post): the board
        /// never abandons them to make room; their issuer (the shift schedule) ends them.
        /// </summary>
        public virtual bool Preemptible => true;

        /// <summary>
        /// True for work that preempts lower-priority work even below <see cref="TaskBoard.PreemptFromPriority"/>
        /// (an emergency, or a reading that cannot wait for chart work to finish).
        /// </summary>
        public virtual bool PreemptsAtAnyPriority => false;

        /// <summary>
        /// True for work that ranks high to be taken first, but waits for crew to come free rather than take them
        /// off running work, whatever its priority (throwing a mooring line ranks above sail orders without
        /// interrupting them).
        /// </summary>
        public virtual bool NeverPreempts => false;

        /// <summary>
        /// True when the crewman is resting rather than working (asleep in a bed): no stamina drain, and not counted
        /// as awake crew for duties that need one.
        /// </summary>
        public virtual bool IsRest => false;

        /// <summary>
        /// True when the crewman doesn't tire while on this task. Resting tasks never do; a task can rest the crew
        /// without counting as asleep (shore leave: they still talk and count as awake).
        /// </summary>
        public virtual bool PausesStaminaDrain => IsRest;

        /// <summary>What the crew are doing now, for lists ("scooping", "walking to the bow"). Null: the status says it.</summary>
        public virtual string StatusText => null;

        /// <summary>Progress of the current step, 0..1, or null when there is none to show.</summary>
        public virtual double? Progress => null;

        // ------------------------------------------------------------------ hooks for task authors

        /// <summary>Crew are assigned and marked busy. Start moving them (stay Positioning) or start work (<see cref="StartWorking"/>).</summary>
        protected abstract void OnBegin();

        /// <summary>Once a second while Positioning or Working.</summary>
        protected virtual void OnTick(double dtSeconds) { }

        /// <summary>
        /// Once a second while Open (waiting for crew), after <see cref="AlreadyDone"/>: for work that can go away or
        /// fall through before anyone takes it (the boat left port). It may end the task with <see cref="Fail"/>.
        /// </summary>
        protected virtual void OnWaiting(double dtSeconds) { }

        /// <summary>Every frame while Positioning or Working.</summary>
        /// <remarks>Every frame, for every such task: only what must follow the frame (holding an item, a pose). Put
        /// the rest in <see cref="OnTick"/>.</remarks>
        protected virtual void OnFrame(double dtSeconds) { }

        /// <summary>
        /// Cancel requested while Positioning or Working. Default: finish at once. A task that needs time to reach a
        /// safe state (cargo set down, held item returned) overrides this and calls <see cref="Finish"/> when done.
        /// </summary>
        protected virtual void OnCancel(CrewTaskResult why) => Finish(why);

        /// <summary>Last call for a task, whatever the outcome: release anything held in the game.</summary>
        protected virtual void OnFinished() { }

        // ------------------------------------------------------------------ transitions for task authors

        protected void StartWorking()
        {
            if (Status == CrewTaskStatus.Positioning)
                SetStatus(CrewTaskStatus.Working);
        }

        /// <summary>Working, but the crew must move again first (new stations for a new command).</summary>
        protected void StartPositioning()
        {
            if (Status == CrewTaskStatus.Working)
                SetStatus(CrewTaskStatus.Positioning);
        }

        protected void Complete() => Finish(CrewTaskResult.Completed);

        protected void Fail(string reason) => Finish(CrewTaskResult.Failed(reason));

        /// <summary>Ends the task with this result; the board releases the crew and raises TaskFinished.</summary>
        protected void Finish(CrewTaskResult result)
        {
            if (Status == CrewTaskStatus.Finished)
                return;
            Result = result;
            SetStatus(CrewTaskStatus.Finished);
            try
            {
                OnFinished();
            }
            finally
            {
                Board?.OnTaskFinished(this);
            }
        }

        /// <summary>
        /// One of the team leaves while the rest carry on (a rower too worn out to pull): they are free for other work at once.
        /// False when they weren't on it. A task with nobody left has to be ended by the caller.
        /// </summary>
        [NotPublicApi]
        protected bool LetGo(ICrewMember member)
        {
            if (Status == CrewTaskStatus.Finished || !_assigned.Remove(member))
                return false;
            Board?.OnMemberLetGo(this, member);
            return true;
        }

        // ------------------------------------------------------------------ driven by the board

        internal void Attach(TaskBoard board) => Board = board;

        internal void BeginWith(IReadOnlyList<ICrewMember> crew)
        {
            _assigned.Clear();
            _assigned.AddRange(crew);
            SetStatus(CrewTaskStatus.Positioning);
            OnBegin();
        }

        internal void TickInternal(double dt)
        {
            if (Status == CrewTaskStatus.Open && !Cancelling)
            {
                if (AlreadyDone)
                    Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "nothing left to do"));
                else
                    OnWaiting(dt);
            }
            else if (Status == CrewTaskStatus.Positioning || Status == CrewTaskStatus.Working)
                OnTick(dt);
        }

        internal void FrameInternal(double dt)
        {
            if (Status == CrewTaskStatus.Positioning || Status == CrewTaskStatus.Working)
                OnFrame(dt);
        }

        internal void CancelInternal(CrewTaskResult why)
        {
            if (Status == CrewTaskStatus.Finished || Cancelling)
                return;
            if (Status == CrewTaskStatus.Open)
            {
                Finish(why);
                return;
            }
            Cancelling = true;
            PendingCancel = why;
            OnCancel(why);
        }

        private void SetStatus(CrewTaskStatus next)
        {
            if (next == Status)
                return;
            var previous = Status;
            Status = next;
            Board?.OnTaskStatusChanged(this, previous, next);
        }

        public override string ToString() => "#" + Id + " " + Label + " [" + Status + "]";
    }
}
