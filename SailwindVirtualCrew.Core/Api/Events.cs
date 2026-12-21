using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// What the crew do, as it happens. The events are the API's own read-only types, translated from VC's internal
    /// ones, so VC can change its internals without breaking subscribers. Handlers run synchronously on the main
    /// thread; one that throws is logged and the others still run.
    /// </summary>
    public interface ICrewEvents
    {
        /// <summary>Calls <paramref name="handler"/> for every event of this type until the result is disposed.</summary>
        /// <remarks>Handlers run at once, inside Virtual Crew's tick, so the crew wait on them: keep them short, and put
        /// slow work off to your own Update.</remarks>
        IDisposable Subscribe<T>(Action<T> handler) where T : CrewApiEvent;
    }

    /// <summary>The base of every event the API publishes.</summary>
    public abstract class CrewApiEvent
    {
    }

    /// <summary>A task was put on the board.</summary>
    public sealed class CrewTaskCreated : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public string Issuer { get; }
        public int Priority { get; }
        public CrewTaskCreated(long taskId, string label, string issuer, int priority)
        {
            TaskId = taskId; Label = label; Issuer = issuer; Priority = priority;
        }
    }

    /// <summary>Crew were given a task.</summary>
    public sealed class CrewTaskAssigned : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public IReadOnlyList<string> CrewIds { get; }
        public CrewTaskAssigned(long taskId, string label, IReadOnlyList<string> crewIds)
        {
            TaskId = taskId; Label = label; CrewIds = crewIds ?? Array.Empty<string>();
        }
    }

    /// <summary>A task moved from one status to another (Open, Positioning, Working, Finished).</summary>
    public sealed class CrewTaskStatusChanged : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public CrewTaskStatus From { get; }
        public CrewTaskStatus To { get; }
        public CrewTaskStatusChanged(long taskId, string label, CrewTaskStatus from, CrewTaskStatus to)
        {
            TaskId = taskId; Label = label; From = from; To = to;
        }
    }

    /// <summary>A task ended, with how and why.</summary>
    public sealed class CrewTaskFinished : CrewApiEvent
    {
        public long TaskId { get; }
        public string Label { get; }
        public string Issuer { get; }
        public CrewTaskOutcome Outcome { get; }
        public string Reason { get; }
        public CrewTaskFinished(long taskId, string label, string issuer, CrewTaskOutcome outcome, string reason)
        {
            TaskId = taskId; Label = label; Issuer = issuer; Outcome = outcome; Reason = reason;
        }
    }

    /// <summary>A crewman joined the crew.</summary>
    public sealed class CrewMemberHired : CrewApiEvent
    {
        public string CrewId { get; }
        public string Name { get; }
        public string RoleId { get; }
        public CrewMemberHired(string crewId, string name, string roleId) { CrewId = crewId; Name = name; RoleId = roleId; }
    }

    /// <summary>A crewman left the crew.</summary>
    public sealed class CrewMemberFired : CrewApiEvent
    {
        public string CrewId { get; }
        public string Name { get; }
        public string RoleId { get; }
        public CrewMemberFired(string crewId, string name, string roleId) { CrewId = crewId; Name = name; RoleId = roleId; }
    }

    /// <summary>How a crewman's figure changed (<see cref="CrewFigureChanged"/>).</summary>
    public enum FigureChange
    {
        /// <summary>He came aboard, or back from ashore: a new figure.</summary>
        Built,
        /// <summary>His figure was rebuilt in place (a still figure became a posed one once Player Model was ready).</summary>
        Remade,
        /// <summary>Same figure, new clothes: the parts were swapped.</summary>
        Redressed,
        /// <summary>He left the boat, was fired, or the game was reloaded.</summary>
        Removed,
    }

    /// <summary>
    /// A crewman's figure was built, remade, re-dressed or removed. Look the figure up again with CrewFigures; anything
    /// hung on the old one has gone with it (attachments made with CrewFigures.Attach are put back by Virtual Crew).
    /// </summary>
    public sealed class CrewFigureChanged : CrewApiEvent
    {
        public string CrewId { get; }
        public FigureChange How { get; }
        public CrewFigureChanged(string crewId, FigureChange how) { CrewId = crewId; How = how; }
    }

    /// <summary>A crewman was knocked down (CrewFigures.KnockDown), or got up again once his time was up.</summary>
    public sealed class CrewKnockDownChanged : CrewApiEvent
    {
        public string CrewId { get; }
        /// <summary>True when he went down; false when he is up again.</summary>
        public bool Down { get; }
        /// <summary>The reason given to KnockDown.</summary>
        public string Reason { get; }
        public CrewKnockDownChanged(string crewId, bool down, string reason) { CrewId = crewId; Down = down; Reason = reason; }
    }

    /// <summary>A standing post (the pilot at the helm, the lookout on watch) was taken or left.</summary>
    public sealed class CrewPostChanged : CrewApiEvent
    {
        /// <summary>"pilot" or "lookout".</summary>
        public string Post { get; }
        /// <summary>Who holds it now; null when it was left empty.</summary>
        public string CrewId { get; }
        public string Name { get; }
        public CrewPostChanged(string post, string crewId, string name) { Post = post; CrewId = crewId; Name = name; }
    }

    internal sealed class CrewEventsApi : ICrewEvents, IDisposable
    {
        private readonly EventBus _bus;
        private readonly List<IDisposable> _bridges = new List<IDisposable>();
        // Handlers by the event type they asked for, each wrapped to take the base type.
        private readonly Dictionary<Type, List<Handler>> _handlers = new Dictionary<Type, List<Handler>>();
        private bool _disposed;

        private sealed class Handler
        {
            internal Action<CrewApiEvent> Call;
            internal Delegate Original;
        }

        internal CrewEventsApi(EventBus bus)
        {
            _bus = bus;
            Bridge<TaskCreated>(e => new CrewTaskCreated(e.TaskId, e.Label, e.Issuer, e.Priority));
            Bridge<TaskAssigned>(e => new CrewTaskAssigned(e.TaskId, e.Label, SplitIds(e.CrewIds)));
            Bridge<TaskStatusChanged>(e => new CrewTaskStatusChanged(e.TaskId, e.Label, ParseStatus(e.From), ParseStatus(e.To)));
            Bridge<TaskFinished>(e => new CrewTaskFinished(e.TaskId, e.Label, e.Issuer, ParseOutcome(e.Outcome), e.Reason));
            Bridge<CrewHired>(e => new CrewMemberHired(e.CrewId, e.Name, e.Role));
            Bridge<CrewFired>(e => new CrewMemberFired(e.CrewId, e.Name, e.Role));
            Bridge<PostChanged>(e => new CrewPostChanged(e.Post, e.CrewId, e.Name));
            Bridge<FigureChanged>(e => new CrewFigureChanged(e.CrewId, ParseFigureChange(e.How)));
            Bridge<KnockDownChanged>(e => new CrewKnockDownChanged(e.CrewId, e.Down, e.Reason));
            Bridge<AlertChanged>(e => new CrewAlertChanged(e.AlertId, e.RaisedBy, (AlertLevel)e.From, (AlertLevel)e.To, e.Reason, e.How));
            Bridge<SightingChanged>(e => new CrewSightingChanged(e.SightingKind, e.Key, e.Thing, e.Identified, e.Bearing, e.Distance, e.How));
            Bridge<OperationChanged>(e => new CrewOperationChanged(e.OperationId, e.Label, e.Stage, (OperationStatus)e.Status, e.Outcome, e.How));
            Bridge<ControlChanged>(e => new CrewControlChanged(
                (ControlKind)e.Kind == ControlKind.Sail ? ControlKey.Sail(e.KeyId)
                : (ControlKind)e.Kind == ControlKind.AllSails ? ControlKey.AllSails
                : (ControlKind)e.Kind == ControlKind.Anchor ? ControlKey.Anchor : ControlKey.Helm,
                e.HolderId, e.ModId, (HoldStrength)e.Strength, e.How));
        }

        public IDisposable Subscribe<T>(Action<T> handler) where T : CrewApiEvent
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (_disposed) throw new InvalidOperationException("Virtual Crew's API is not ready (wait for VirtualCrewApi.Ready)");
            if (!_handlers.TryGetValue(typeof(T), out var list))
                _handlers[typeof(T)] = list = new List<Handler>();
            var wrapped = new Handler { Call = e => handler((T)e), Original = handler };
            list.Add(wrapped);
            return new Subscription(() => list.Remove(wrapped));
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var bridge in _bridges)
                bridge.Dispose();
            _bridges.Clear();
            _handlers.Clear();
        }

        // Translated only when someone listens, so a quiet API costs one check per event.
        private void Bridge<TInternal>(Func<TInternal, CrewApiEvent> translate) where TInternal : ICrewEvent
        {
            _bridges.Add(_bus.Subscribe<TInternal>(e =>
            {
                if (!HasListeners())
                    return;
                Dispatch(translate(e));
            }));
        }

        private bool HasListeners()
        {
            foreach (var list in _handlers.Values)
                if (list.Count > 0)
                    return true;
            return false;
        }

        private void Dispatch(CrewApiEvent e)
        {
            // Copies: a handler may subscribe or unsubscribe while it runs.
            foreach (var kv in new List<KeyValuePair<Type, List<Handler>>>(_handlers))
            {
                if (!kv.Key.IsInstanceOfType(e))
                    continue;
                foreach (var handler in kv.Value.ToArray())
                {
                    try
                    {
                        handler.Call(e);
                    }
                    catch (Exception ex)
                    {
                        VirtualCrewApi.ReportFailure(handler.Original.Method.DeclaringType?.Assembly.GetName().Name, ex);
                    }
                }
            }
        }

        private static IReadOnlyList<string> SplitIds(string ids) =>
            string.IsNullOrEmpty(ids) ? (IReadOnlyList<string>)Array.Empty<string>() : ids.Split(',');

        private static CrewTaskStatus ParseStatus(string s) =>
            Enum.TryParse(s, out CrewTaskStatus status) ? status : CrewTaskStatus.Open;

        private static CrewTaskOutcome ParseOutcome(string s) =>
            Enum.TryParse(s, out CrewTaskOutcome outcome) ? outcome : CrewTaskOutcome.Completed;

        private static FigureChange ParseFigureChange(string s) =>
            Enum.TryParse(s, true, out FigureChange how) ? how : FigureChange.Remade;

        private sealed class Subscription : IDisposable
        {
            private Action _dispose;
            public Subscription(Action dispose) { _dispose = dispose; }
            public void Dispose()
            {
                _dispose?.Invoke();
                _dispose = null;
            }
        }
    }
}
