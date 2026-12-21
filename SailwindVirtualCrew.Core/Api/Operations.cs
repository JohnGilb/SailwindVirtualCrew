using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    public enum OperationStatus { Running, Finished, Failed, Stopped }

    /// <summary>What a <see cref="OperationDefinition.CanStart"/> check can see.</summary>
    public sealed class OperationContext
    {
        internal OperationContext(ICrewQuery crew, bool firstOfficerOnDuty, CommandSource source)
        {
            Crew = crew;
            FirstOfficerOnDuty = firstOfficerOnDuty;
            Source = source;
        }

        /// <summary>The crew aboard (null without a running game).</summary>
        public ICrewQuery Crew { get; }
        public bool FirstOfficerOnDuty { get; }
        /// <summary>Who is starting it: the player, a trigger's standing orders, a mod.</summary>
        public CommandSource Source { get; }

        /// <summary>Whether anyone aboard is awake and could do the work <paramref name="who"/> describes.</summary>
        public bool HasCrew(Func<ICrewMember, bool> who) => Crew != null && Crew.CanDo(who);
    }

    /// <summary>
    /// An operation a mod offers (docs/CrewApi.md, First officer: operations). Once registered, the Captain can start
    /// it from the First Officer window, attach it to a trigger in Standing Orders, and the mod can start it itself.
    /// </summary>
    public sealed class OperationDefinition
    {
        /// <summary>The mod's id, a dot and a name: "dw.clear_for_action". Its lines are op.&lt;id&gt;.start and so on.</summary>
        public string Id;
        /// <summary>"Clear for action": the button.</summary>
        public string DisplayName;
        /// <summary>Only with a first officer on duty. False: the Captain can order it with deckhands alone.</summary>
        public bool NeedsFirstOfficer = true;
        /// <summary>Null when it can start now, else why not, as said to the Captain ("no hands to man the guns"). Optional.</summary>
        /// <remarks>Called on each start, and once a second while the First Officer window is open: keep it cheap.</remarks>
        public Func<OperationContext, string> CanStart;
        /// <summary>Makes a new operation each time it is started.</summary>
        public Func<CrewOperation> Create;
    }

    /// <summary>
    /// An order the Captain (or a mod) can give a running operation: "Fire larboard", "Hold fire" (docs/CrewApi.md,
    /// Orders during an operation). Shown as a button beside Stop in the First Officer window, greyed with the reason
    /// while it can't be given.
    /// </summary>
    public sealed class OperationCommand
    {
        /// <summary>Unique within the operation: "fire_larboard".</summary>
        public string Id;
        /// <summary>The button: "Fire larboard".</summary>
        public string Label;
        /// <summary>Null when it can be given now, else why not ("not loaded"). Optional.</summary>
        /// <remarks>Cost: called once a second while the First Officer window is open, and on each order: keep it cheap.</remarks>
        public Func<string> WhyNot;
        /// <summary>What the order does. Runs on the main thread; throwing fails the operation, as its other code does.</summary>
        public Action Run;

        public OperationCommand() { }

        public OperationCommand(string id, string label, Action run, Func<string> whyNot = null)
        {
            Id = id;
            Label = label;
            Run = run;
            WhyNot = whyNot;
        }

        public override string ToString() => Id;
    }

    /// <summary>
    /// Something the crew do in stages under the first officer: clearing for action, trawling, kedging (docs/CrewApi.md,
    /// First officer: operations). It may hold ship controls for as long as it runs, puts tasks on the board, and ends
    /// once: finished, failed or stopped. Main thread only. Not saved: a loaded game starts with none running.
    /// </summary>
    public abstract class CrewOperation
    {
        private string _id, _stage;
        private readonly List<CrewTask> _tasks = new List<CrewTask>();
        private OperationCommand[] _commands = new OperationCommand[0];

        internal OperationRunner Runner;

        /// <summary>The definition's id, or the operation's own for one started without a definition.</summary>
        public virtual string Id => _id;
        internal void SetId(string id) => _id = id;

        /// <summary>"Clear for action".</summary>
        public abstract string Label { get; }

        /// <summary>Where it has got to, shown and traced: "running out the guns". Setting it says op.&lt;id&gt;.stage.</summary>
        public string Stage
        {
            get => _stage;
            protected set
            {
                if (value == _stage) return;
                _stage = value;
                Runner?.StageChanged(this);
            }
        }

        /// <summary>The orders it takes while it runs (<see cref="SetCommands"/>), in button order.</summary>
        public IReadOnlyList<OperationCommand> Commands => _commands;

        /// <summary>
        /// Sets the orders it takes, replacing any before (none: no buttons). Call it in <see cref="OnStart"/>, or later
        /// when the choice really changes; for an order that is only unavailable for now, use its WhyNot.
        /// </summary>
        protected void SetCommands(params OperationCommand[] commands)
        {
            var list = (commands ?? new OperationCommand[0]).Where(c => c != null).ToArray();
            foreach (var c in list)
            {
                if (string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Label) || c.Run == null)
                    throw new ArgumentException("An operation's order needs an Id, a Label and Run.", nameof(commands));
                if (list.Count(x => x.Id == c.Id) > 1)
                    throw new ArgumentException("The order \"" + c.Id + "\" is given twice.", nameof(commands));
            }
            _commands = list;
            Runner?.CommandsChanged();
        }

        /// <summary>
        /// Gives the order <paramref name="commandId"/> as the mod (a hotkey, a trigger). Null when it was given, else why
        /// not. The window gives them as the Captain.
        /// </summary>
        public string Give(string commandId) =>
            Runner == null ? Label + " isn't under way" : Runner.Give(this, commandId, CommandSource.Mod(OperationRunner.ModOf(Id)));

        /// <summary>0 to 1 when the operation can tell, for the window.</summary>
        public virtual double? Progress => null;

        /// <summary>
        /// Ship controls it holds, with <see cref="HoldStrength.Block"/>, from start to end (see Control holds): other
        /// automation and other mods leave them alone, and another operation needing one can't start meanwhile. Read
        /// once, when it starts.
        /// </summary>
        public virtual IEnumerable<ControlKey> Holds => Array.Empty<ControlKey>();

        public OperationStatus Status { get; private set; } = OperationStatus.Running;
        public bool IsRunning => Status == OperationStatus.Running && Runner != null;
        /// <summary>How it ended: "cleared", or why it failed or was stopped.</summary>
        public string Outcome { get; private set; }
        /// <summary>Who started it.</summary>
        public CommandSource StartedBy { get; internal set; }

        /// <summary>What its own work is ordered as: its holds don't stop it.</summary>
        protected internal CommandSource Source => Runner != null ? Runner.SourceOf(this) : CommandSource.System();

        /// <summary>The tasks it submitted that are still unfinished.</summary>
        protected IReadOnlyList<CrewTask> Tasks => _tasks.Where(t => t.Status != CrewTaskStatus.Finished).ToList();

        /// <summary>
        /// True when the operation says everything itself: the base says no op.* lines for it (VC's kedging has its
        /// own). Default false.
        /// </summary>
        protected virtual bool SpeaksForItself => false;
        internal bool QuietBase => SpeaksForItself;

        /// <summary>Check, then submit the first tasks. Throwing, or calling <see cref="Fail"/>, ends it at once.</summary>
        protected abstract void OnStart();
        /// <summary>Once a second while it runs: advance the stages, react to the tasks' results.</summary>
        protected virtual void OnTick(double dtSeconds) { }
        /// <summary>Every frame while it runs, for steering or winch work that needs it.</summary>
        /// <remarks>Every frame: only what must follow the frame. The rest goes in <see cref="OnTick"/>.</remarks>
        protected virtual void OnFrame(double dtSeconds) { }
        /// <summary>
        /// Asked to stop (the Captain, a mod, all stop). Default: it ends at once, stopped. Override to wind down safely,
        /// then call <see cref="Finish"/> or <see cref="Fail"/> when done; until then it keeps running.
        /// </summary>
        protected virtual void OnStop(string why) => End(OperationStatus.Stopped, why);
        /// <summary>After it ended, its holds released and its unfinished tasks cancelled: tidy up what it made.</summary>
        protected virtual void OnEnded() { }
        /// <summary>A game is being loaded: it is dropped without ending. Destroy what it made in the scene; touch nothing of the game's.</summary>
        protected virtual void OnDiscarded() { }

        /// <summary>
        /// Puts a task on the board as this operation's: cancelled if it is still unfinished when the operation ends.
        /// Null when the board refuses it (another's block, or a stronger order on it): see <see cref="LastRefusal"/>.
        /// </summary>
        protected T Submit<T>(T task) where T : CrewTask
        {
            if (task == null) throw new ArgumentNullException(nameof(task));
            if (Runner == null) throw new InvalidOperationException("the operation is not running");
            var admission = Runner.Board.Admit(task, Source);
            if (!admission.Accepted)
            {
                LastRefusal = admission.Reason ?? "refused";
                return null;
            }
            Runner.Board.Submit(task, Source);
            _tasks.Add(task);
            return task;
        }

        /// <summary>Why the last <see cref="Submit"/> was refused.</summary>
        protected string LastRefusal { get; private set; }

        /// <summary>Says op.&lt;id&gt;.&lt;suffix&gt; (falling back to op.&lt;suffix&gt;), by the first officer, else a hand.</summary>
        protected void Say(string suffix, IDictionary<string, string> tokens = null) => Runner?.Say(this, suffix, tokens);

        protected void Finish(string outcome = null) => End(OperationStatus.Finished, outcome);
        protected void Fail(string reason) => End(OperationStatus.Failed, reason ?? "failed");
        /// <summary>Ends it as stopped: for an <see cref="OnStop"/> that wound down first.</summary>
        protected void StopNow(string why = null) => End(OperationStatus.Stopped, why ?? "stopped");

        /// <summary>Asks it to stop (see <see cref="OnStop"/>). Nothing for one already over.</summary>
        public void Stop(string why = null)
        {
            if (!IsRunning) return;
            Runner.Guard(this, () => OnStop(why ?? "stopped"));
        }

        internal void RunStart() => OnStart();
        internal void RunTick(double dt) => OnTick(dt);
        internal void RunFrame(double dt) => OnFrame(dt);
        internal void RunEnded() => OnEnded();
        internal void RunDiscarded() => OnDiscarded();
        internal IEnumerable<CrewTask> OwnTasks => _tasks;

        internal void End(OperationStatus status, string outcome)
        {
            if (Status != OperationStatus.Running) return;
            Status = status;
            Outcome = outcome;
            Runner?.Ended(this);
        }

        public override string ToString() => (Id ?? Label) + " " + Status + (Stage != null ? " (" + Stage + ")" : "") + (Outcome != null ? ": " + Outcome : "");
    }

    /// <summary>An operation started, changed stage or ended.</summary>
    public sealed class CrewOperationChanged : CrewApiEvent
    {
        public CrewOperationChanged(string operationId, string label, string stage, OperationStatus status, string outcome, string how)
        {
            OperationId = operationId;
            Label = label;
            Stage = stage;
            Status = status;
            Outcome = outcome;
            How = how;
        }

        public string OperationId { get; }
        public string Label { get; }
        public string Stage { get; }
        public OperationStatus Status { get; }
        public string Outcome { get; }
        /// <summary>started, stage, finished, failed or stopped; "order:&lt;id&gt;" when one of its orders is given.</summary>
        public string How { get; }
    }
}

namespace SailwindVirtualCrew.Core
{
    using SailwindVirtualCrew.Api;

    /// <summary>
    /// The running operations and the ones mods registered: starts them (taking their holds), ticks them, ends them
    /// (releasing holds, cancelling their tasks). One per control: an operation whose holds overlap a running one's
    /// can't start.
    /// </summary>
    public sealed class OperationRunner
    {
        /// <summary>Holds are taken for this long and renewed each tick.</summary>
        public const double HoldSeconds = 10;

        private readonly ControlBoard _controls;
        private readonly EventBus _events;
        private readonly List<OperationDefinition> _definitions = new List<OperationDefinition>();
        private readonly List<CrewOperation> _running = new List<CrewOperation>();
        private readonly Dictionary<CrewOperation, List<ControlKey>> _holds = new Dictionary<CrewOperation, List<ControlKey>>();

        public OperationRunner(TaskBoard board, ControlBoard controls, EventBus events)
        {
            Board = board ?? throw new ArgumentNullException(nameof(board));
            _controls = controls ?? throw new ArgumentNullException(nameof(controls));
            _events = events;
        }

        internal TaskBoard Board { get; }

        /// <summary>The crew aboard and whether a first officer is on duty (set by the plugin).</summary>
        public ICrewQuery Crew { get; set; }
        public Func<bool> FirstOfficerOnDuty { get; set; } = () => false;
        /// <summary>Speaks a line for an operation: section, then the tokens (set by the plugin).</summary>
        public Func<CrewOperation, string, IDictionary<string, string>, string> Speak { get; set; }
        /// <summary>A mod's code threw (who, what).</summary>
        public Action<string, Exception> Failed { get; set; }
        /// <summary>Diagnostic lines.</summary>
        public event Action<string> Log;
        /// <summary>A definition was registered, or one started or ended (windows rebuild).</summary>
        public event Action Changed;

        public IReadOnlyList<OperationDefinition> Definitions => _definitions;
        public IReadOnlyList<CrewOperation> Running => _running;
        /// <summary>How many are registered or running, and their orders (cheap: for a window's shape).</summary>
        public int Shape => unchecked(_definitions.Count * 1000 + _running.Count + _commandsVersion * 7919);

        private int _commandsVersion;

        internal void CommandsChanged()
        {
            _commandsVersion++;
            Changed?.Invoke();
        }

        /// <summary>Null when <paramref name="command"/> of <paramref name="op"/> can be given now, else why not.</summary>
        public string WhyNotCommand(CrewOperation op, OperationCommand command)
        {
            if (op == null || !op.IsRunning) return (op?.Label ?? "it") + " isn't under way";
            if (command == null) return "no such order";
            if (command.WhyNot == null) return null;
            try
            {
                return command.WhyNot();
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ModOf(op.Id), ex);
                return "it can't be given (an error)";
            }
        }

        /// <summary>Gives a running operation's order. Null when given, else why not.</summary>
        public string Give(CrewOperation op, string commandId, CommandSource source)
        {
            var command = op?.Commands.FirstOrDefault(c => c.Id == commandId);
            string why = WhyNotCommand(op, command);
            if (why != null) return why;
            Log?.Invoke(op.Id + ": " + command.Id + " ordered by " + source + ".");
            Publish(op, "order:" + command.Id);
            Guard(op, command.Run);
            return op.Status == OperationStatus.Failed ? op.Outcome : null;
        }

        public static string HolderIdOf(CrewOperation op) => "op:" + op.Id;
        public static string ModOf(string id) => id != null && id.IndexOf('.') > 0 ? id.Substring(0, id.IndexOf('.')) : id;

        /// <summary>
        /// A mod's operation works as the mod, so its own holds and the mod's other holds leave it free; VC's work as
        /// the operation's holder.
        /// </summary>
        internal CommandSource SourceOf(CrewOperation op)
        {
            string mod = ModOf(op.Id);
            return mod == "vc" ? CommandSource.Crew(HolderIdOf(op)) : CommandSource.Mod(mod);
        }

        public void Register(OperationDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            string id = definition.Id;
            if (string.IsNullOrEmpty(id) || id.IndexOf('.') <= 0 || id.EndsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("An operation id is the mod's id, a dot and a name: \"dw.clear_for_action\".", nameof(definition));
            if (id.StartsWith("vc.", StringComparison.Ordinal))
                throw new ArgumentException("\"vc.\" operations are Virtual Crew's own.", nameof(definition));
            if (string.IsNullOrEmpty(definition.DisplayName))
                throw new ArgumentException("An operation needs a DisplayName.", nameof(definition));
            if (definition.Create == null)
                throw new ArgumentException("An operation needs Create.", nameof(definition));
            if (_definitions.Any(d => d.Id == id))
                throw new ArgumentException("The operation \"" + id + "\" is registered already.", nameof(definition));
            _definitions.Add(definition);
            Changed?.Invoke();
        }

        public OperationDefinition Definition(string id) => _definitions.FirstOrDefault(d => d.Id == id);

        public CrewOperation RunningOf(string id) => _running.FirstOrDefault(o => o.Id == id);

        /// <summary>Null when <paramref name="id"/> could start now for <paramref name="source"/>, else why not.</summary>
        public string WhyNot(string id, CommandSource source)
        {
            var d = Definition(id);
            if (d == null) return "no such operation";
            if (RunningOf(id) != null) return d.DisplayName + " is under way already";
            bool fo = SafeFirstOfficer();
            if (d.NeedsFirstOfficer && !fo) return "there's no first officer on duty";
            if (d.CanStart == null) return null;
            try
            {
                return d.CanStart(new OperationContext(Crew, fo, source));
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ModOf(id), ex);
                return "it can't be started (an error)";
            }
        }

        /// <summary>Starts a registered operation. Null, with why, when it can't.</summary>
        public CrewOperation Start(string id, CommandSource source, out string why)
        {
            why = WhyNot(id, source);
            if (why != null) return null;
            var d = Definition(id);
            CrewOperation op;
            try
            {
                op = d.Create();
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ModOf(id), ex);
                why = "it can't be started (an error)";
                return null;
            }
            if (op == null)
            {
                why = "it can't be started";
                return null;
            }
            op.SetId(id);
            return Run(op, source, out why) ? op : null;
        }

        /// <summary>Runs an operation made directly (VC's own, or a mod's with arguments). False, with why, when it can't.</summary>
        public bool Run(CrewOperation op, CommandSource source, out string why)
        {
            if (op == null) throw new ArgumentNullException(nameof(op));
            if (op.Runner != null || op.Status != OperationStatus.Running) throw new InvalidOperationException("an operation runs once");
            if (string.IsNullOrEmpty(op.Id)) throw new InvalidOperationException("the operation has no id");
            op.StartedBy = source;

            List<ControlKey> keys;
            try
            {
                keys = (op.Holds ?? Enumerable.Empty<ControlKey>()).Distinct().ToList();
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ModOf(op.Id), ex);
                why = "it can't be started (an error)";
                return false;
            }
            why = Clash(op, keys);
            if (why != null) return false;

            op.Runner = this;
            _running.Add(op);
            _holds[op] = keys;
            RenewHolds(op);
            Publish(op, "started");
            Log?.Invoke(op.Id + " started by " + source + (keys.Count > 0 ? ", holding " + string.Join(", ", keys.Select(k => k.ToString()).ToArray()) : "") + ".");
            if (!op.QuietBase) Say(op, "start", null);
            Changed?.Invoke();
            Guard(op, op.RunStart);
            if (op.Status == OperationStatus.Failed)
            {
                why = op.Outcome;
                return false;
            }
            return true;
        }

        private string Clash(CrewOperation op, List<ControlKey> keys)
        {
            foreach (var key in keys)
            {
                var other = _running.FirstOrDefault(o => _holds.TryGetValue(o, out var held) && held.Any(k => k.Overlaps(key)));
                if (other != null) return other.Label + " has the " + Describe(key);
                var blocker = _controls.BlockerFor(key, SourceOf(op));
                if (blocker != null) return "the " + Describe(key) + " is held by " + blocker.HolderId + (blocker.Reason != null ? " (" + blocker.Reason + ")" : "");
            }
            return null;
        }

        private static string Describe(ControlKey key) =>
            key.Kind == ControlKind.Sail ? "sail" : key.Kind == ControlKind.AllSails ? "sails" : key.Kind == ControlKind.Anchor ? "anchor" : "helm";

        /// <summary>Once a second: holds renewed, each operation ticked.</summary>
        public void Tick(double dtSeconds)
        {
            foreach (var op in _running.ToList())
            {
                if (!op.IsRunning) continue;
                RenewHolds(op);
                Guard(op, () => op.RunTick(dtSeconds));
            }
        }

        /// <summary>Every frame.</summary>
        public void Frame(double dtSeconds)
        {
            foreach (var op in _running.ToList())
                if (op.IsRunning)
                    Guard(op, () => op.RunFrame(dtSeconds));
        }

        /// <summary>Asks every running operation to stop (all stop).</summary>
        public void StopAll(string why)
        {
            foreach (var op in _running.ToList())
                op.Stop(why);
        }

        /// <summary>A game is being loaded: every operation is dropped without ending; its tasks and holds go with the old game.</summary>
        public void Discard()
        {
            foreach (var op in _running.ToList())
            {
                try { op.RunDiscarded(); }
                catch (Exception ex) { Failed?.Invoke(ModOf(op.Id), ex); }
                op.Runner = null;
            }
            _running.Clear();
            _holds.Clear();
            Changed?.Invoke();
        }

        internal void Guard(CrewOperation op, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Failed?.Invoke(ModOf(op.Id), ex);
                op.End(OperationStatus.Failed, "an error: " + ex.Message);
            }
        }

        internal void StageChanged(CrewOperation op)
        {
            if (!op.IsRunning) return;
            Publish(op, "stage");
            Log?.Invoke(op.Id + ": " + op.Stage);
            if (!op.QuietBase) Say(op, "stage", new Dictionary<string, string> { { "stage", op.Stage ?? "" } });
        }

        internal void Ended(CrewOperation op)
        {
            if (!_running.Remove(op)) return;
            if (_holds.TryGetValue(op, out var keys))
                foreach (var key in keys)
                    _controls.Release(key, HolderIdOf(op));
            _holds.Remove(op);
            foreach (var task in op.OwnTasks.Where(t => t.Status != CrewTaskStatus.Finished).ToList())
                Board.Cancel(task, op.Label + ": " + (op.Outcome ?? op.Status.ToString().ToLowerInvariant()));
            try { op.RunEnded(); }
            catch (Exception ex) { Failed?.Invoke(ModOf(op.Id), ex); }
            string how = op.Status == OperationStatus.Finished ? "finished" : op.Status == OperationStatus.Failed ? "failed" : "stopped";
            Publish(op, how);
            Log?.Invoke(op.Id + " " + how + (op.Outcome != null ? ": " + op.Outcome : "") + ".");
            if (!op.QuietBase)
                Say(op, op.Status == OperationStatus.Finished ? "done" : op.Status == OperationStatus.Failed ? "failed" : "stopped",
                    new Dictionary<string, string> { { "reason", op.Outcome ?? "" } });
            op.Runner = null;
            Changed?.Invoke();
        }

        internal string Say(CrewOperation op, string suffix, IDictionary<string, string> tokens)
        {
            var tokensWithName = tokens != null ? new Dictionary<string, string>(tokens) : new Dictionary<string, string>();
            tokensWithName["operation"] = op.Label;
            try
            {
                return Speak?.Invoke(op, suffix, tokensWithName);
            }
            catch (Exception ex)
            {
                Failed?.Invoke("Virtual Crew", ex);
                return null;
            }
        }

        private void RenewHolds(CrewOperation op)
        {
            if (!_holds.TryGetValue(op, out var keys)) return;
            foreach (var key in keys)
                _controls.Hold(key, HolderIdOf(op), ModOf(op.Id), HoldStrength.Block, op.Label, HoldSeconds);
        }

        private bool SafeFirstOfficer()
        {
            try { return FirstOfficerOnDuty?.Invoke() ?? false; }
            catch { return false; }
        }

        private void Publish(CrewOperation op, string how) =>
            _events?.Publish(new OperationChanged { OperationId = op.Id, Label = op.Label, Stage = op.Stage, Status = (int)op.Status, Outcome = op.Outcome, How = how });
    }
}
