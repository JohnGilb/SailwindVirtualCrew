using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The core's composition root: events, commands and the trace, wired together over the ports the plugin
    /// supplies. Every published event is recorded in the trace with the command that caused it. Services
    /// (roster, sailing, navigation, ...) join it as they move out of the plugin (step 6).
    /// </summary>
    public sealed class CrewCore
    {
        public EventBus Events { get; }
        public CommandLog Commands { get; }
        public TraceBuffer Trace { get; }
        public IGameClock Clock { get; }
        public IRandom Random { get; }
        /// <summary>The one list of crew work and its scheduler (step 4). Give it a roster before it can assign.</summary>
        public TaskBoard Tasks { get; }
        /// <summary>The registered crew roles (step 7); the plugin registers the built-in ones.</summary>
        public RoleRegistry Roles { get; } = new RoleRegistry();
        /// <summary>Ship-wide alerts (Crew API step E); times in play seconds.</summary>
        public AlertBoard Alerts { get; }
        /// <summary>Who holds which ship controls (Crew API step F); times in play seconds.</summary>
        public ControlBoard Controls { get; }
        /// <summary>Mods' standing-order triggers (docs/CrewApi.md, First officer: triggers).</summary>
        public StandingOrderTriggers Triggers { get; } = new StandingOrderTriggers();
        /// <summary>Mods' routines on the game's clock, run by the first officer.</summary>
        public FirstOfficerRoutines Routines { get; } = new FirstOfficerRoutines();
        /// <summary>Operations: mods' registered ones and those running (docs/CrewApi.md, First officer: operations).</summary>
        public OperationRunner Operations { get; }

        /// <summary>Subscriber failures, for the plugin to log (the core cannot reach the game's logger).</summary>
        public event Action<string> Warning;

        public CrewCore(IGameClock clock, IRandom random = null, int traceCapacity = 16384)
        {
            Clock = clock ?? throw new ArgumentNullException(nameof(clock));
            Random = random ?? new SystemRandom();
            Events = new EventBus();
            Commands = new CommandLog(Events);
            Trace = new TraceBuffer(traceCapacity);
            Tasks = new TaskBoard(Events, Commands);
            Alerts = new AlertBoard(() => Clock.PlaySeconds, Events);
            Controls = new ControlBoard(() => Clock.PlaySeconds, Events);
            StandingOrderTriggers.Current = Triggers;
            Operations = new OperationRunner(Tasks, Controls, Events);
            Tasks.Controls = Controls;
            Events.Published += e => Trace.Record(TraceKind.Event, e, Clock.GameHours, Clock.RealSeconds, Commands.Current?.Id ?? 0);
            Events.HandlerFailed += (ex, e) => Warning?.Invoke("Event subscriber failed on " + e.GetType().Name + ": " + ex);
        }

        /// <summary>A free-text trace entry (rare; prefer a typed event).</summary>
        public void Note(string text) =>
            Trace.Record(TraceKind.Note, text, Clock.GameHours, Clock.RealSeconds, Commands.Current?.Id ?? 0);
    }
}
