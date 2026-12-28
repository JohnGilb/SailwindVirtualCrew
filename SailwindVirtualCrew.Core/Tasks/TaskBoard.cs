using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The one list of crew work and its scheduler. Each tick: tasks at work tick, finished tasks are pruned and
    /// their crew released, then open work is assigned. Assignment ranks every (crewman, task) pair by priority
    /// (higher first), then submission order for tasks <see cref="CrewTask.TakenInOrder"/>, then cost (lower first),
    /// in a stable order, and starts each pair whose crewman and task are both still free. Then, for open tasks that found nobody, a lower-priority running task whose crew could do
    /// them is cancelled as Abandoned ("preempted by ..."); its crew are assigned once it has finished.
    /// </summary>
    public sealed class TaskBoard
    {
        private readonly List<CrewTask> _tasks = new List<CrewTask>();
        private readonly EventBus _events;
        private readonly CommandLog _commands;
        private ICrewRoster _roster;
        private long _nextId = 1;
        // Running tasks being abandoned to make room, and the waiting task each one makes room for.
        private readonly Dictionary<CrewTask, CrewTask> _preemptedFor = new Dictionary<CrewTask, CrewTask>();

        public TaskBoard(EventBus events, CommandLog commands)
        {
            _events = events ?? throw new ArgumentNullException(nameof(events));
            _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        }

        /// <summary>Supplied by the plugin once its crew exist.</summary>
        public ICrewRoster Roster
        {
            get => _roster;
            set => _roster = value;
        }

        /// <summary>When false, open tasks only wait for free crew. On by default (see the class summary).</summary>
        public bool PreemptionEnabled { get; set; } = true;

        /// <summary>
        /// Only open tasks at or above this priority preempt running work (plus those that ask to,
        /// <see cref="CrewTask.PreemptsAtAnyPriority"/>); the rest wait for a free crewman and only rank the next pick.
        /// Every priority by default; the mod sets it to sail work.
        /// </summary>
        public int PreemptFromPriority { get; set; } = int.MinValue;

        /// <summary>
        /// Open tasks ranking below this aren't started by <see cref="Assign"/> (battle stations); <see cref="AssignNow"/>,
        /// the player's direct orders, still is. Every priority by default.
        /// </summary>
        public int StartFloor { get; set; } = int.MinValue;

        /// <summary>Added to a task's own priority when ranking it (a mod's tasks at battle stations). Null: none.</summary>
        public Func<CrewTask, int> PriorityBonus { get; set; }

        /// <summary>The priority the board ranks a task at: its own plus <see cref="PriorityBonus"/>.</summary>
        public int PriorityOf(CrewTask task)
        {
            if (PriorityBonus == null)
                return task.Priority;
            try { return task.Priority + PriorityBonus(task); }
            catch { return task.Priority; }
        }

        /// <summary>
        /// Holds on ship controls (Crew API step F). With <see cref="ControlsOf"/>, orders on a control held against
        /// their issuer are refused, and work already given on one is stopped (cancelled, "held by ...").
        /// </summary>
        public ControlBoard Controls { get; set; }

        /// <summary>The ship controls a task works (the plugin reads them off its sail dimensions). Null: none.</summary>
        public Func<CrewTask, IEnumerable<Api.ControlKey>> ControlsOf { get; set; }

        /// <summary>The hold that stops <paramref name="task"/>, given by <paramref name="issuer"/>, or null.</summary>
        public Api.ControlHoldInfo BlockerFor(CrewTask task, CommandSource issuer)
        {
            if (Controls == null || ControlsOf == null || !Controls.AnyBlock)
                return null;
            IEnumerable<Api.ControlKey> keys;
            try { keys = ControlsOf(task)?.ToList(); }
            catch { return null; }
            if (keys == null)
                return null;
            foreach (var key in keys)
            {
                var hold = Controls.BlockerFor(key, issuer);
                if (hold != null)
                    return hold;
            }
            return null;
        }

        /// <summary>Stops unfinished work on controls held against its issuer. Runs every tick while a block is held.</summary>
        public int EndBlocked()
        {
            if (Controls == null || !Controls.AnyBlock)
                return 0;
            int ended = 0;
            foreach (var task in _tasks.ToList())
            {
                if (task.Status == CrewTaskStatus.Finished || task.Cancelling)
                    continue;
                var hold = BlockerFor(task, task.Issuer);
                if (hold == null)
                    continue;
                End(task, CrewTaskResult.Cancelled(Held(hold)));
                ended++;
            }
            return ended;
        }

        private static string Held(Api.ControlHoldInfo hold) =>
            hold.Key + " is held by " + hold.HolderId + (hold.Reason != null ? " (" + hold.Reason + ")" : "");

        /// <summary>Every task not yet pruned, in submission order (finished ones until the next tick).</summary>
        public IReadOnlyList<CrewTask> Tasks => _tasks;

        public IEnumerable<T> OfType<T>() where T : CrewTask => _tasks.OfType<T>().Where(t => t.Status != CrewTaskStatus.Finished);

        /// <summary>Unfinished tasks assigned to this crewman.</summary>
        public IEnumerable<CrewTask> TasksOf(ICrewMember member) =>
            _tasks.Where(t => t.Status != CrewTaskStatus.Finished && t.Assigned.Any(a => SameMember(a, member)));

        // ------------------------------------------------------------------ submitting and cancelling

        public T Submit<T>(T task, CommandSource? issuer = null) where T : CrewTask
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (task.Board != null) throw new InvalidOperationException("task already submitted");
            task.Id = _nextId++;
            task.Issuer = issuer ?? _commands.Current?.Source ?? CommandSource.System();
            task.Attach(this);
            _tasks.Add(task);
            _events.Publish(new TaskCreated { TaskId = task.Id, Label = task.Label, Issuer = task.Issuer.ToString(), Priority = task.Priority });
            return task;
        }

        /// <summary>
        /// Whether an order may go on the board, without submitting it. It may unless an unfinished, replaceable order
        /// on one of its <see cref="CrewTask.Dimensions"/> was given by a higher-ranked issuer
        /// (<see cref="OrderRank"/>); those it outranks or equals it would replace. Orders that are not replaceable
        /// just now are neither: the new one waits behind them on their claims.
        /// </summary>
        public OrderAdmission Admit(CrewTask task, CommandSource? issuer = null)
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            var source = issuer ?? _commands.Current?.Source ?? CommandSource.System();
            int rank = OrderRank(source);
            var held = BlockerFor(task, source);
            if (held != null)
                return OrderAdmission.Refuse(null, Held(held));
            var dims = new HashSet<object>(task.Dimensions);
            var replaced = new List<CrewTask>();
            var waitsBehind = new List<CrewTask>();
            if (dims.Count > 0)
            {
                foreach (var other in _tasks)
                {
                    if (other == task || other.Status == CrewTaskStatus.Finished || other.Cancelling)
                        continue;
                    if (!other.Dimensions.Any(dims.Contains))
                        continue;
                    if (!other.Replaceable)
                    {
                        waitsBehind.Add(other);
                        continue;
                    }
                    if (OrderRank(other.Issuer) > rank)
                        return OrderAdmission.Refuse(other, other.Label + " outranks it");
                    replaced.Add(other);
                }
            }
            return OrderAdmission.Accept(replaced, waitsBehind);
        }

        /// <summary>
        /// Submits an order after <see cref="Admit"/>: the orders it replaces are cancelled first. Refused orders are
        /// not submitted; the result says why.
        /// </summary>
        public OrderAdmission SubmitOrder(CrewTask task, CommandSource? issuer = null)
        {
            var admission = Admit(task, issuer);
            if (!admission.Accepted)
                return admission;
            foreach (var old in admission.Replaced)
                End(old, CrewTaskResult.Cancelled("replaced by " + task.Label));
            Submit(task, issuer);
            return admission;
        }

        /// <summary>The Captain (and the harness) over every automatic issuer, and those over auto-trim.</summary>
        public static int OrderRank(CommandSource source)
        {
            switch (source.Kind)
            {
                case CommandSourceKind.Player:
                case CommandSourceKind.Harness:
                    return 2;
                case CommandSourceKind.AutoTrim:
                    return 0;
                default:
                    return 1;
            }
        }

        /// <summary>Asks the task to stop. Open tasks finish at once; running ones may take a moment to reach a safe state.</summary>
        public void Cancel(CrewTask task, string reason = null) => End(task, CrewTaskResult.Cancelled(reason));

        /// <summary>Ends a task with the given (Cancelled, Abandoned or Failed) result.</summary>
        public void End(CrewTask task, CrewTaskResult result)
        {
            if (task == null || task.Board != this)
                return;
            task.CancelInternal(result);
        }

        /// <summary>The crewman left (fired, removed): every task they are on is abandoned.</summary>
        public void ReleaseMember(ICrewMember member, string reason)
        {
            foreach (var task in TasksOf(member).ToList())
                End(task, CrewTaskResult.Abandoned(reason));
        }

        // ------------------------------------------------------------------ the loop

        /// <summary>Once a second: tick running tasks, prune finished ones. Assignment is <see cref="Assign"/>.</summary>
        public void Tick(double dtSeconds)
        {
            EndBlocked();
            for (int i = 0; i < _tasks.Count; i++)
                _tasks[i].TickInternal(dtSeconds);
            Prune();
        }

        /// <summary>Every frame: per-frame work of running tasks.</summary>
        public void Frame(double dtSeconds)
        {
            for (int i = 0; i < _tasks.Count; i++)
                _tasks[i].FrameInternal(dtSeconds);
        }

        public void Prune() => _tasks.RemoveAll(t => t.Status == CrewTaskStatus.Finished);

        private struct Pairing
        {
            public CrewTask Task;
            public ICrewMember Crew;
            public int Priority;
            public double Cost;
        }

        /// <summary>
        /// Assigns open work to free crew in one ranked pass. <paramref name="eligibleCrew"/> limits who is
        /// considered (crew on watch); null means every free member of the roster.
        /// </summary>
        public void Assign(IEnumerable<ICrewMember> eligibleCrew = null)
        {
            if (_roster == null)
                return;

            var free = (eligibleCrew ?? _roster.Members).Where(m => _roster.IsFree(m)).ToList();
            var options = new List<Pairing>();
            var open = _tasks.Where(t => t.Status == CrewTaskStatus.Open && !t.Cancelling && PriorityOf(t) >= StartFloor).ToList();

            // Every (crewman, task) pair; ties keep this order: crew in roster order, tasks in submission order.
            foreach (var member in free)
            {
                foreach (var task in open)
                {
                    if (task.AlreadyDone || !task.CanBeDoneBy(member))
                        continue;
                    options.Add(new Pairing { Task = task, Crew = member, Priority = PriorityOf(task), Cost = task.EstimateCost(member) });
                }
            }

            // Queued orders (TakenInOrder) of one priority go first come, first served; each still gets its nearest crewman.
            var ranked = options.OrderByDescending(o => o.Priority)
                .ThenBy(o => o.Task.TakenInOrder ? o.Task.Id : 0L)
                .ThenBy(o => o.Cost).ToList();
            var claimed = new HashSet<object>(_tasks.Where(IsActive).SelectMany(t => t.Claims));
            foreach (var option in ranked)
            {
                if (!_roster.IsFree(option.Crew))
                    continue;

                CrewTask task = option.Task;
                if (task.Status != CrewTaskStatus.Open || task.Cancelling)
                    continue;
                var claims = task.Claims.ToList();
                if (claims.Any(claimed.Contains))
                    continue;

                var crew = new List<ICrewMember> { option.Crew };
                int wanted = Math.Max(task.CrewNeeded, task.CrewWanted);
                if (wanted > 1)
                {
                    // The rest of the team, place by place: the cheapest other free crew who can take each one.
                    // Places past CrewNeeded are optional: the task starts without them.
                    for (int slot = 1; slot < wanted; slot++)
                    {
                        int s = slot;
                        var next = free
                            .Where(m => !crew.Any(c => SameMember(c, m)) && _roster.IsFree(m) && task.CanBeDoneBy(m))
                            .OrderBy(m => task.EstimateCost(m, s))
                            .FirstOrDefault();
                        if (next == null)
                            break;
                        crew.Add(next);
                    }
                    if (crew.Count < task.CrewNeeded)
                        continue;
                }

                foreach (var c in claims) claimed.Add(c);
                Start(task, crew, "ranked", option.Cost);
            }

            if (PreemptionEnabled)
                Preempt(free);
        }

        /// <summary>
        /// Starts an open task now with this crewman, outside the ranked pass: for work given to someone in
        /// particular (the steward the player asked for). False, and the task stays open, when they are busy or
        /// cannot do it, or the task needs a team.
        /// </summary>
        public bool AssignNow(CrewTask task, ICrewMember member) =>
            member != null && task != null && task.CrewNeeded == 1 && AssignNow(task, new[] { member });

        /// <summary>
        /// Starts an open task now with a team the issuer picked (the skulling crew): every one of them must be free
        /// and able to do it. The task's <see cref="CrewTask.CrewNeeded"/> is not checked: the issuer sized the team.
        /// </summary>
        public bool AssignNow(CrewTask task, IEnumerable<ICrewMember> team)
        {
            var crew = team?.Where(m => m != null).Distinct().ToList();
            if (_roster == null || task == null || crew == null || crew.Count == 0 || task.Board != this
                || task.Status != CrewTaskStatus.Open || task.Cancelling
                || crew.Any(m => !_roster.IsFree(m) || !task.CanBeDoneBy(m)))
                return false;
            var claimed = new HashSet<object>(_tasks.Where(IsActive).SelectMany(t => t.Claims));
            if (task.Claims.Any(claimed.Contains))
                return false;
            Start(task, crew, "direct", 0);
            return true;
        }

        private void Start(CrewTask task, List<ICrewMember> crew, string decision, double cost)
        {
            foreach (var member in crew)
                _roster.Occupy(member, task);
            _events.Publish(new TaskAssigned
            {
                TaskId = task.Id,
                Label = task.Label,
                CrewIds = string.Join(",", crew.Select(c => c.Id).ToArray()),
                CrewNames = string.Join(", ", crew.Select(c => c.Name).ToArray()),
                Decision = decision,
                Priority = task.Priority,
                Cost = cost,
            });
            task.BeginWith(crew);
        }

        /// <summary>
        /// An open task that found nobody takes crew from a lower-priority running task they could leave: that task
        /// is abandoned now and its crew assigned on the next pass, once it has finished.
        /// </summary>
        private void Preempt(List<ICrewMember> considered)
        {
            foreach (var done in _preemptedFor.Keys.Where(v => v.Status == CrewTaskStatus.Finished).ToList())
                _preemptedFor.Remove(done);

            var waiting = _tasks.Where(t => t.Status == CrewTaskStatus.Open && !t.Cancelling && !t.NeverPreempts
                                            && PriorityOf(t) >= StartFloor
                                            && (PriorityOf(t) >= PreemptFromPriority || t.PreemptsAtAnyPriority))
                .OrderByDescending(PriorityOf).ToList();
            foreach (var task in waiting)
            {
                // What it claims (a winch) must be released by whoever holds it: possible only when every holder
                // ranks lower. Those holders go first.
                var wanted = new HashSet<object>(task.Claims);
                var holders = _tasks.Where(t => t != task && t.Status != CrewTaskStatus.Finished && t.Claims.Any(wanted.Contains)).ToList();
                if (holders.Any(h => PriorityOf(h) >= PriorityOf(task)))
                    continue;
                if (holders.Any(h => !h.Preemptible))
                    continue;
                var chosen = holders.Where(h => IsActive(h) && !h.Cancelling).ToList();
                bool claimsPending = holders.Any(h => h.Cancelling || h.Status == CrewTaskStatus.Open);

                // Otherwise preempting only helps when crew are what is missing, not when capable crew are still free
                // (a team task short of people).
                bool crewMissing = !considered.Any(m => _roster.IsFree(m) && task.CanBeDoneBy(m));
                if (!crewMissing && chosen.Count == 0)
                    continue;

                // Crew already on their way off a task abandoned for this one count towards it.
                int freed = _preemptedFor.Where(p => p.Value == task).Sum(p => p.Key.Assigned.Count)
                            + chosen.Where(h => h.Assigned.All(task.CanBeDoneBy)).Sum(h => h.Assigned.Count);
                if (!crewMissing)
                    freed = Math.Max(freed, task.CrewNeeded);
                foreach (var victim in _tasks
                    .Where(t => IsActive(t) && !t.Cancelling && t.Preemptible && PriorityOf(t) < PriorityOf(task)
                                && t.Assigned.Count > 0 && t.Assigned.All(task.CanBeDoneBy))
                    .OrderBy(PriorityOf))
                {
                    if (freed >= task.CrewNeeded)
                        break;
                    if (chosen.Contains(victim))
                        continue;
                    chosen.Add(victim);
                    freed += victim.Assigned.Count;
                }
                if (freed < task.CrewNeeded && !(claimsPending && chosen.Count == 0))
                    continue;
                foreach (var victim in chosen)
                {
                    _preemptedFor[victim] = task;
                    End(victim, CrewTaskResult.Abandoned("preempted by " + task.Label));
                }
            }
        }

        // ------------------------------------------------------------------ callbacks from tasks

        internal void OnTaskStatusChanged(CrewTask task, CrewTaskStatus from, CrewTaskStatus to)
        {
            if (to == CrewTaskStatus.Finished)
                return; // reported by OnTaskFinished with the result
            _events.Publish(new TaskStatusChanged { TaskId = task.Id, Label = task.Label, From = from.ToString(), To = to.ToString() });
        }

        internal void OnMemberLetGo(CrewTask task, ICrewMember member) => _roster?.Release(member, task);

        internal void OnTaskFinished(CrewTask task)
        {
            if (_roster != null)
                foreach (var member in task.Assigned)
                    _roster.Release(member, task);
            var result = task.Result ?? CrewTaskResult.Completed;
            _events.Publish(new TaskFinished
            {
                TaskId = task.Id,
                Label = task.Label,
                Outcome = result.Outcome.ToString(),
                Reason = result.Reason,
                Issuer = task.Issuer.ToString(),
            });
        }

        private static bool IsActive(CrewTask t) => t.Status == CrewTaskStatus.Positioning || t.Status == CrewTaskStatus.Working;

        private static bool SameMember(ICrewMember a, ICrewMember b) => ReferenceEquals(a, b) || (a != null && b != null && a.Id == b.Id);
    }
}
