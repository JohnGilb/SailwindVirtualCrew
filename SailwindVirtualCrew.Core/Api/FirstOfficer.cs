using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// A condition another mod reports, which the Captain can give standing orders for in the Standing Orders window,
    /// beside Heel &gt; 40 (docs/CrewApi.md, First officer: triggers). The mod says when it is true; the Captain says
    /// what the crew do then.
    /// </summary>
    public sealed class TriggerDefinition
    {
        /// <summary>The mod's id, a dot and a name: "dw.grappled". Standing orders are saved by it.</summary>
        public string Id;
        /// <summary>The window's button: "Grappled".</summary>
        public string DisplayName;
        /// <summary>The window's row for the mod's triggers: "Dangerous Waters". Null: the id's mod part.</summary>
        public string Group;
        /// <summary>How the first officer says it: "we're grappled". Null: <see cref="DisplayName"/>.</summary>
        public string SpokenName;
        /// <summary>
        /// The first officer's readings (one a second) the condition must stay true for before the orders are given:
        /// 1 gives them at the next reading. The built-in heel and water triggers wait 3.
        /// </summary>
        public int SustainReadings = 1;
        /// <summary>
        /// Other triggers of the mod this one stands in for, as Heel 40 stands in for Heel 20: when this fires they
        /// count as fired too, so their gentler orders don't follow and fight it.
        /// </summary>
        public string[] Supersedes;
    }

    /// <summary>
    /// The first officer's hooks (docs/CrewApi.md, First officer): triggers for standing orders, and routines on the
    /// game's clock. Everything here is cheap to call; nothing needs polling.
    /// </summary>
    public interface ICrewFirstOfficer
    {
        /// <summary>
        /// Adds a trigger to the Standing Orders window. Once per id; throws <see cref="ArgumentException"/> for a bad or
        /// repeated id. Orders the Captain gave it are kept in the save while the mod is missing.
        /// </summary>
        void RegisterTrigger(TriggerDefinition trigger);

        /// <summary>
        /// Says whether the trigger's condition holds now. It stays as set until set again, so call it when it
        /// changes, not every frame (calling it every frame is harmless, just pointless). The orders are given once
        /// the condition has held for the trigger's readings, and again only after it has stopped holding.
        /// </summary>
        void SetCondition(string triggerId, bool holds);

        /// <summary>The condition as last set (false for one never set).</summary>
        bool GetCondition(string triggerId);

        /// <summary>The triggers registered, in the order they were.</summary>
        IReadOnlyList<TriggerDefinition> Triggers { get; }

        /// <summary>
        /// Runs <paramref name="action"/> on the game's clock while a first officer is on duty: every
        /// <paramref name="interval"/>, at <paramref name="at"/> past midnight on the game's global clock
        /// (<see cref="GameHours.Now"/>, not the local solar hour at the ship's longitude) and each interval from then
        /// ("every 4 game hours at 2": 2, 6, 10 ...). A time missed (no first officer, or slept through) is skipped, not
        /// made up; a jump across several runs it once. It is called on the main thread, from the first officer's
        /// once-a-second tick, so keep it short. Dispose the result to stop it. An action that throws is logged and
        /// stopped.
        /// </summary>
        IDisposable Every(GameHours interval, GameHours at, Action action);

        /// <summary>
        /// Offers an operation: a button in the First Officer window, and an "also start" choice on each trigger in
        /// Standing Orders. Once per id; throws <see cref="ArgumentException"/> for a bad or repeated id.
        /// </summary>
        void RegisterOperation(OperationDefinition operation);

        /// <summary>The operations registered, in the order they were.</summary>
        IReadOnlyList<OperationDefinition> Operations { get; }

        /// <summary>The operations running now, VC's own (kedging) included.</summary>
        IReadOnlyList<CrewOperation> Running { get; }

        /// <summary>Null when the registered operation could start now, else why not ("no first officer on duty").</summary>
        string WhyNot(string operationId);

        /// <summary>Starts a registered operation, as the mod. Null, with why, when it can't.</summary>
        CrewOperation StartOperation(string operationId, out string why);

        /// <summary>
        /// Runs an operation the mod made itself (one that needs arguments: a target ship, a spot), as the mod, under
        /// <paramref name="operationId"/> (the mod's id, a dot and a name). False, with why, when it can't: one of its
        /// holds is taken. An operation runs once.
        /// </summary>
        bool RunOperation(CrewOperation operation, string operationId, out string why);
    }

    internal sealed class CrewFirstOfficerApi : ICrewFirstOfficer
    {
        private readonly StandingOrderTriggers _triggers;
        private readonly FirstOfficerRoutines _routines;

        private readonly OperationRunner _operations;

        internal CrewFirstOfficerApi(StandingOrderTriggers triggers, FirstOfficerRoutines routines, OperationRunner operations)
        {
            _triggers = triggers;
            _routines = routines;
            _operations = operations;
        }

        public void RegisterOperation(OperationDefinition operation) => _operations.Register(operation);
        public IReadOnlyList<OperationDefinition> Operations => _operations.Definitions;
        public IReadOnlyList<CrewOperation> Running => _operations.Running.ToList();
        public string WhyNot(string operationId) => _operations.WhyNot(operationId, CommandSource.Mod(OperationRunner.ModOf(operationId)));
        public CrewOperation StartOperation(string operationId, out string why) =>
            _operations.Start(operationId, CommandSource.Mod(OperationRunner.ModOf(operationId)), out why);

        public bool RunOperation(CrewOperation operation, string operationId, out string why)
        {
            if (operation == null) throw new ArgumentNullException(nameof(operation));
            if (string.IsNullOrEmpty(operationId) || operationId.IndexOf('.') <= 0 || operationId.StartsWith("vc.", StringComparison.Ordinal))
                throw new ArgumentException("An operation id is the mod's id, a dot and a name: \"dw.chase\".", nameof(operationId));
            operation.SetId(operationId);
            return _operations.Run(operation, CommandSource.Mod(OperationRunner.ModOf(operationId)), out why);
        }

        public void RegisterTrigger(TriggerDefinition trigger) => _triggers.Register(trigger);
        public void SetCondition(string triggerId, bool holds) => _triggers.SetCondition(triggerId, holds);
        public bool GetCondition(string triggerId) => _triggers.GetCondition(triggerId);
        public IReadOnlyList<TriggerDefinition> Triggers => _triggers.Definitions;
        public IDisposable Every(GameHours interval, GameHours at, Action action) =>
            _routines.Every(interval.Value, at.Value, action, action?.Method.DeclaringType?.Assembly.GetName().Name);
    }
}

namespace SailwindVirtualCrew.Core
{
    using SailwindVirtualCrew.Api;

    /// <summary>
    /// Mods' standing-order triggers. Each id gets a <see cref="StandingOrderWindState"/> value of its own from
    /// <see cref="FirstState"/> up, for this session only, so the window and the order book treat it as they treat Heel
    /// 40; the save keeps its orders by id. An id the save names whose mod is missing still gets a value, so its orders
    /// are written back.
    /// </summary>
    public sealed class StandingOrderTriggers
    {
        public const int FirstState = 1000;

        private sealed class Entry
        {
            internal string Id;
            internal TriggerDefinition Definition;
            internal StandingOrderWindState State;
            internal bool Holds;
        }

        private readonly Dictionary<string, Entry> _byId = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>The registry the static labels read (the running core's).</summary>
        public static StandingOrderTriggers Current { get; set; }

        /// <summary>A trigger was registered (the window adds its button).</summary>
        public event Action Changed;

        /// <summary>How many are registered (cheap: no list is made).</summary>
        public int RegisteredCount { get; private set; }

        public IReadOnlyList<TriggerDefinition> Definitions =>
            _entries.Where(e => e.Definition != null).Select(e => e.Definition).ToList();

        public static bool IsModState(StandingOrderWindState state) => (int)state >= FirstState;

        public void Register(TriggerDefinition trigger)
        {
            if (trigger == null) throw new ArgumentNullException(nameof(trigger));
            string id = trigger.Id;
            if (string.IsNullOrEmpty(id) || id.IndexOf('.') <= 0 || id.EndsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("A trigger id is the mod's id, a dot and a name: \"dw.grappled\".", nameof(trigger));
            if (id.StartsWith("vc.", StringComparison.Ordinal))
                throw new ArgumentException("\"vc.\" triggers are Virtual Crew's own.", nameof(trigger));
            if (string.IsNullOrEmpty(trigger.DisplayName))
                throw new ArgumentException("A trigger needs a DisplayName for its button.", nameof(trigger));
            if (_byId.TryGetValue(id, out var known) && known.Definition != null)
                throw new ArgumentException("The trigger \"" + id + "\" is registered already.", nameof(trigger));
            var entry = Slot(id);
            entry.Definition = trigger;
            RegisteredCount++;
            Changed?.Invoke();
        }

        /// <summary>The state standing for the id (a new one if the id is new), or None for an empty id.</summary>
        public StandingOrderWindState StateFor(string id) =>
            string.IsNullOrEmpty(id) ? StandingOrderWindState.None : Slot(id).State;

        /// <summary>The id a mod state stands for, or null.</summary>
        public string IdOf(StandingOrderWindState state)
        {
            int i = (int)state - FirstState;
            return i >= 0 && i < _entries.Count ? _entries[i].Id : null;
        }

        public TriggerDefinition DefinitionOf(StandingOrderWindState state)
        {
            int i = (int)state - FirstState;
            return i >= 0 && i < _entries.Count ? _entries[i].Definition : null;
        }

        /// <summary>The registered triggers' states, in the order they were registered.</summary>
        public IEnumerable<StandingOrderWindState> RegisteredStates => _entries.Where(e => e.Definition != null).Select(e => e.State);

        public void SetCondition(string id, bool holds)
        {
            if (id == null || !_byId.TryGetValue(id, out var entry) || entry.Definition == null)
                throw new ArgumentException("No trigger \"" + id + "\" is registered.", nameof(id));
            entry.Holds = holds;
        }

        public bool GetCondition(string id) => id != null && _byId.TryGetValue(id, out var e) && e.Holds;

        internal bool Holds(StandingOrderWindState state)
        {
            int i = (int)state - FirstState;
            return i >= 0 && i < _entries.Count && _entries[i].Holds;
        }

        /// <summary>Every condition back to false: a load, or standing orders switched off.</summary>
        public void ClearConditions()
        {
            foreach (var e in _entries)
                e.Holds = false;
        }

        public string Label(StandingOrderWindState state)
        {
            var d = DefinitionOf(state);
            return d != null ? d.DisplayName : IdOf(state) ?? state.ToString();
        }

        public string SpokenLabel(StandingOrderWindState state)
        {
            var d = DefinitionOf(state);
            return d == null ? Label(state) : d.SpokenName ?? d.DisplayName;
        }

        /// <summary>The window's row a trigger goes in: its Group, or its id's mod part.</summary>
        public static string GroupOf(TriggerDefinition d) =>
            !string.IsNullOrEmpty(d.Group) ? d.Group : d.Id.Substring(0, d.Id.IndexOf('.'));

        private Entry Slot(string id)
        {
            if (!_byId.TryGetValue(id, out var entry))
            {
                entry = new Entry { Id = id, State = (StandingOrderWindState)(FirstState + _entries.Count) };
                _byId[id] = entry;
                _entries.Add(entry);
            }
            return entry;
        }
    }

    /// <summary>The routines mods ask the first officer to run on the game's clock (<see cref="ICrewFirstOfficer.Every"/>).</summary>
    public sealed class FirstOfficerRoutines
    {
        private sealed class Routine : IDisposable
        {
            internal double Interval, At, Next = double.NaN;
            internal Action Action;
            internal string Who;
            internal FirstOfficerRoutines Owner;
            public void Dispose() => Owner?._routines.Remove(this);
        }

        private readonly List<Routine> _routines = new List<Routine>();

        public int Count => _routines.Count;

        public IDisposable Every(double intervalHours, double atHours, Action action, string who)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (!(intervalHours > 0) || double.IsInfinity(intervalHours))
                throw new ArgumentOutOfRangeException(nameof(intervalHours), "The interval must be more than zero game hours.");
            if (double.IsNaN(atHours) || double.IsInfinity(atHours))
                throw new ArgumentOutOfRangeException(nameof(atHours));
            var r = new Routine { Interval = intervalHours, At = atHours, Action = action, Who = who, Owner = this };
            _routines.Add(r);
            return r;
        }

        /// <summary>The first time after <paramref name="now"/> on the routine's beat.</summary>
        internal static double NextAfter(double interval, double at, double now)
        {
            double k = Math.Floor((now - at) / interval) + 1;
            return at + k * interval;
        }

        /// <summary>
        /// A reading of the clock. With <paramref name="onDuty"/> each routine whose time has come runs once; without,
        /// their times pass unrun. A routine's first reading only sets when it is next due.
        /// </summary>
        public void Advance(double gameHours, bool onDuty, Action<string, Exception> failed)
        {
            foreach (var r in _routines.ToList())
            {
                if (double.IsNaN(r.Next) || gameHours < r.Next - r.Interval)   // new, or the clock went back (a load)
                {
                    r.Next = NextAfter(r.Interval, r.At, gameHours);
                    continue;
                }
                if (gameHours < r.Next)
                    continue;
                r.Next = NextAfter(r.Interval, r.At, gameHours);
                if (!onDuty)
                    continue;
                try
                {
                    r.Action();
                }
                catch (Exception ex)
                {
                    _routines.Remove(r);
                    failed?.Invoke(r.Who, ex);
                }
            }
        }

        public string Describe() => string.Join(", ", _routines.Select(r =>
            (r.Who ?? "?") + " every " + r.Interval.ToString("0.##", CultureInfo.InvariantCulture) + " h, next "
            + r.Next.ToString("0.##", CultureInfo.InvariantCulture)).ToArray());
    }
}
